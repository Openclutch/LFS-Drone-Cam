using System;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Runtime.InteropServices;
using System.Diagnostics;
using System.Collections.Generic;
using DroneCam.Core;

namespace DroneCam.Desktop
{
    internal sealed class MainForm : Form
    {
        private readonly string settingsPath = Path.Combine("config", "settings.json");
        private readonly Label lfsStatus = new Label();
        private readonly Label mouseStatus = new Label();
        private readonly Label cameraStatus = new Label();
        private readonly Label fovStatus = new Label();
        private readonly Label inputStatus = new Label();
        private readonly TextBox host = new TextBox { Width = 180 };
        private readonly NumericUpDown port = Number(1, 65535, 29999);
        private readonly NumericUpDown deadZone = Number(0, 50, 6);
        private readonly NumericUpDown packetRate = Number(1, 120, 60);
        private readonly NumericUpDown interpolation = Number(0, 1000, 80);
        private readonly NumericUpDown speedSensitivity = new NumericUpDown { Minimum = 25, Maximum = 500, Value = 100, Increment = 5, Width = 120 };
        private readonly NumericUpDown flightInertia = new NumericUpDown { Minimum = 0, Maximum = 5, Value = .75m, DecimalPlaces = 2, Increment = .05m, Width = 120 };
        private readonly ComboBox playerList = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260 };
        private readonly CheckBox followMode = new CheckBox { Text = "Car-follow", AutoSize = true };
        private readonly CheckBox gimbalLock = new CheckBox { Text = "Horizon lock (no roll)", AutoSize = true };
        private readonly CheckBox cameraRelativeVertical = new CheckBox { Text = "Camera-relative vertical", AutoSize = true };
        private readonly ComboBox speedMode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 120 };
        private readonly ComboBox presets = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 180 };
        private readonly Button startButton = new Button { Text = "Connect LFS + Enable camera", AutoSize = true, BackColor = Color.FromArgb(46, 125, 50), ForeColor = Color.White, FlatStyle = FlatStyle.Flat, Padding = new Padding(8, 4, 8, 4) };
        private readonly Button stopButton = new Button { Text = "EMERGENCY STOP", BackColor = Color.IndianRed, ForeColor = Color.White, FlatStyle = FlatStyle.Flat, Padding = new Padding(8, 4, 8, 4), Enabled = false };
        private readonly System.Windows.Forms.Timer inputTimer = new System.Windows.Forms.Timer { Interval = 50 };
        private DroneCamConfiguration configuration = new DroneCamConfiguration();
        private HidSpaceMouseInput? input;
        private CameraRuntime? runtime;
        private CancellationTokenSource? cancellation;
        private Task? controlTask;
        private const int EmergencyHotkeyId = 1;
        private const int WmHotkey = 0x0312;
        private const uint ModControl = 0x0002;
        private const uint ModShift = 0x0004;
        private const uint VkSpace = 0x20;

        public MainForm()
        {
            Text = "DroneCam — LFS SpaceMouse Camera"; ClientSize = new Size(940, 760); MinimumSize = new Size(760, 620); StartPosition = FormStartPosition.CenterScreen; FormBorderStyle = FormBorderStyle.Sizable; KeyPreview = true;
            speedMode.Items.AddRange(new object[] { SpeedMode.Precision, SpeedMode.Normal, SpeedMode.Fast, SpeedMode.Faster, SpeedMode.Fastest });
            LoadConfiguration();
            var actionPanel = BuildActionPanel();
            var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = SystemColors.Control };
            var layout = new TableLayoutPanel { Dock = DockStyle.Top, Padding = new Padding(16, 12, 16, 16), ColumnCount = 2, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 38)); layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 62));
            AddRow(layout, "InSim host", host); AddRow(layout, "InSim port", port);
            AddRow(layout, "SpaceMouse", mouseStatus); AddRow(layout, "LFS InSim", lfsStatus); AddRow(layout, "Camera", cameraStatus); AddRow(layout, "Field of view", fovStatus); AddRow(layout, "Input", inputStatus);
            AddRow(layout, "Dead zone (%)", deadZone); AddRow(layout, "Packet rate (Hz)", packetRate); AddRow(layout, "Interpolation (ms)", interpolation); AddRow(layout, "Speed sensitivity (%)", speedSensitivity); AddRow(layout, "Flight inertia (s)", flightInertia); AddRow(layout, "Speed", speedMode);
            AddRow(layout, "Players in LFS", playerList); AddRow(layout, "Mode", followMode); AddRow(layout, "Camera horizon", gimbalLock); AddRow(layout, "Movement frame", cameraRelativeVertical);
            AddRow(layout, "Presets", presets);
            scroll.Controls.Add(layout); Controls.Add(scroll); Controls.Add(actionPanel);
            startButton.Click += async delegate { await StartAsync(); };
            stopButton.Click += async delegate { await StopAsync(); };
            speedMode.SelectedIndexChanged += delegate { if (runtime != null && speedMode.SelectedItem is SpeedMode mode) runtime.SpeedMode = mode; };
            speedSensitivity.ValueChanged += delegate { configuration.SpeedSensitivity = (double)speedSensitivity.Value / 100; runtime?.RefreshInputSettings(); PersistConfiguration(); };
            flightInertia.ValueChanged += delegate { configuration.FlightInertiaSeconds = (double)flightInertia.Value; runtime?.RefreshInputSettings(); PersistConfiguration(); };
            followMode.CheckedChanged += delegate { if (runtime != null && !followMode.Checked) runtime.SetFollowMode(false, 0); };
            gimbalLock.CheckedChanged += delegate { configuration.GimbalLock = gimbalLock.Checked; if (runtime != null) runtime.SetGimbalLock(gimbalLock.Checked); PersistConfiguration(); };
            cameraRelativeVertical.CheckedChanged += delegate { configuration.WorldRelativeVertical = !cameraRelativeVertical.Checked; runtime?.RefreshInputSettings(); PersistConfiguration(); };
            playerList.SelectionChangeCommitted += delegate { if (playerList.SelectedItem is LfsPlayer player) { followMode.Checked = true; if (runtime != null) runtime.SetFollowMode(true, player.PlayerId); } };
            inputTimer.Tick += delegate { UpdateInputMonitor(); };
            lfsStatus.Text = "Not connected — click Connect LFS + Enable camera"; cameraStatus.Text = "Inactive"; fovStatus.Text = "--"; mouseStatus.Text = "Searching when enabled";
            inputTimer.Start();
            KeyDown += async delegate(object? sender, KeyEventArgs eventArgs) { if (eventArgs.Control && eventArgs.Shift && eventArgs.KeyCode == Keys.Space) { eventArgs.SuppressKeyPress = true; await StopAsync(); } };
            HandleCreated += delegate { RegisterHotKey(Handle, EmergencyHotkeyId, ModControl | ModShift, VkSpace); };
            FormClosing += delegate { UnregisterHotKey(Handle, EmergencyHotkeyId); if (cancellation != null) cancellation.Cancel(); input?.Dispose(); };
        }

        private Control BuildActionPanel()
        {
            var panel = new Panel { Dock = DockStyle.Bottom, Height = 136, Padding = new Padding(16, 8, 16, 12), BackColor = Color.FromArgb(235, 239, 243) };
            var caption = new Label { Text = "CAMERA CONTROLS", AutoSize = true, Font = new Font(Font, FontStyle.Bold), ForeColor = Color.FromArgb(65, 75, 85), Location = new Point(16, 9) };
            var controls = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 96, WrapContents = true, AutoScroll = false, Padding = new Padding(0, 3, 0, 0) };
            var level = ActionButton("Level camera");
            var fovDown = ActionButton("FOV −");
            var fovUp = ActionButton("FOV +");
            var calibrate = ActionButton("Calibrate axes");
            var savePreset = ActionButton("Save preset");
            var recallPreset = ActionButton("Recall preset");
            var openLogs = ActionButton("Open logs");
            var scanHid = ActionButton("Scan HID");
            controls.Controls.AddRange(new Control[] { startButton, stopButton, level, fovDown, fovUp, calibrate, savePreset, recallPreset, openLogs, scanHid });
            level.Click += delegate { runtime?.RequestLevel(); };
            fovDown.Click += delegate { runtime?.AdjustFieldOfView(-5); };
            fovUp.Click += delegate { runtime?.AdjustFieldOfView(5); };
            calibrate.Click += delegate { EnsureInput(); using (var dialog = new AxisSettingsDialog(configuration, () => input == null ? default : input.Read(), () => input != null && input.IsConnected)) dialog.ShowDialog(this); runtime?.RefreshInputSettings(); PersistConfiguration(); };
            savePreset.Click += SavePreset;
            recallPreset.Click += RecallPreset;
            openLogs.Click += delegate { Directory.CreateDirectory(Path.GetDirectoryName(DroneCamLog.FilePath)!); Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + DroneCamLog.FilePath + "\"") { UseShellExecute = true }); };
            scanHid.Click += delegate { var count = HidSpaceMouseInput.LogAvailableHidDevices(); MessageBox.Show(this, count + " HID device(s) were added to the log. Look for VID=0x256F.", "HID scan", MessageBoxButtons.OK, MessageBoxIcon.Information); };
            panel.Controls.Add(caption); panel.Controls.Add(controls);
            return panel;
        }

        private static Button ActionButton(string text) { return new Button { Text = text, AutoSize = true, FlatStyle = FlatStyle.System, Margin = new Padding(0, 0, 8, 8), Padding = new Padding(5, 3, 5, 3) }; }

        private static NumericUpDown Number(decimal min, decimal max, decimal value) { return new NumericUpDown { Minimum = min, Maximum = max, Value = value, DecimalPlaces = value == 6 ? 2 : 0, Increment = value == 6 ? .01m : 1, Width = 120 }; }
        private static void AddRow(TableLayoutPanel layout, string name, Control control) { layout.RowStyles.Add(new RowStyle(SizeType.AutoSize)); layout.Controls.Add(new Label { Text = name, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 7, 3, 3) }, 0, layout.RowCount); layout.Controls.Add(control, 1, layout.RowCount); layout.RowCount++; }
        private void LoadConfiguration()
        {
            configuration = DroneCamConfiguration.Load(File.Exists(settingsPath) ? settingsPath : Path.Combine("config", "default-settings.json"));
            host.Text = configuration.LfsHost; port.Value = configuration.LfsPort; deadZone.Value = (decimal)(configuration.DeadZone * 100); packetRate.Value = configuration.UpdateRateHz; interpolation.Value = configuration.LfsInterpolationMs; speedSensitivity.Value = (decimal)(Math.Clamp(configuration.SpeedSensitivity, .25, 5) * 100); flightInertia.Value = (decimal)Math.Clamp(configuration.FlightInertiaSeconds, 0, 5); gimbalLock.Checked = configuration.GimbalLock; cameraRelativeVertical.Checked = !configuration.WorldRelativeVertical; speedMode.SelectedItem = SpeedMode.Normal; RefreshPresets();
        }
        private void PersistConfiguration()
        {
            configuration.LfsHost = host.Text.Trim(); configuration.LfsPort = (int)port.Value; configuration.DeadZone = (double)deadZone.Value / 100; configuration.UpdateRateHz = (int)packetRate.Value; configuration.LfsInterpolationMs = (int)interpolation.Value; configuration.SpeedSensitivity = (double)speedSensitivity.Value / 100; configuration.FlightInertiaSeconds = (double)flightInertia.Value; configuration.Save(settingsPath);
        }
        private void RefreshPresets() { presets.Items.Clear(); foreach (var preset in configuration.Presets) presets.Items.Add(preset.Name); if (presets.Items.Count > 0) presets.SelectedIndex = 0; }
        private void UpdateInputMonitor()
        {
            if (input == null) { mouseStatus.Text = "Not opened"; inputStatus.Text = "X: --  Y: --  Z: --  Roll: --  Pitch: --  Yaw: --"; return; }
            mouseStatus.Text = input.IsConnected ? "Connected" : "Disconnected — reconnecting";
            var state = input.Read(); inputStatus.Text = string.Format("X:{0:F2}  Y:{1:F2}  Z:{2:F2}  Roll:{3:F2}  Pitch:{4:F2}  Yaw:{5:F2}  B1:{6} B2:{7}", state.X, state.Y, state.Z, state.Roll, state.Pitch, state.Yaw, state.Button1 ? 1 : 0, state.Button2 ? 1 : 0);
            fovStatus.Text = runtime == null ? "--" : runtime.CameraState.FieldOfViewDegrees.ToString("F1") + " degrees";
            if (runtime != null && !Equals(speedMode.SelectedItem, runtime.SpeedMode)) speedMode.SelectedItem = runtime.SpeedMode;
        }
        private void EnsureInput()
        {
            if (input == null) input = new HidSpaceMouseInput();
        }
        private async Task StartAsync()
        {
            if (controlTask != null) return;
            PersistConfiguration(); DroneCamLog.Info("DroneCam UI requested camera enable."); EnsureInput(); cancellation = new CancellationTokenSource(); runtime = new CameraRuntime(new InSimClient(), input!, configuration); runtime.SpeedMode = (SpeedMode)speedMode.SelectedItem; runtime.SetGimbalLock(gimbalLock.Checked);
            runtime.StatusChanged += delegate(CameraRuntimeStatus status) { BeginInvoke(new Action(delegate { cameraStatus.Text = status.ToString(); lfsStatus.Text = status == CameraRuntimeStatus.Faulted ? "Disconnected" : "Connected"; })); };
            runtime.PlayersChanged += delegate(IReadOnlyList<LfsPlayer> players) { BeginInvoke(new Action(delegate { var selected = playerList.SelectedItem is LfsPlayer selectedPlayer ? selectedPlayer.PlayerId : (byte)0; playerList.BeginUpdate(); playerList.Items.Clear(); foreach (var player in players) playerList.Items.Add(player); playerList.EndUpdate(); for (var index = 0; index < playerList.Items.Count; index++) { var player = (LfsPlayer)playerList.Items[index]; if (player.PlayerId == selected) { playerList.SelectedIndex = index; break; } } })); };
            startButton.Enabled = false; stopButton.Enabled = true; host.Enabled = false; port.Enabled = false; cameraStatus.Text = "Synchronising (requesting current camera)"; lfsStatus.Text = "Connecting to " + configuration.LfsHost + ":" + configuration.LfsPort;
            controlTask = RunControlAsync(); await Task.Yield();
        }
        private async Task RunControlAsync()
        {
            try { if (runtime != null && cancellation != null) await runtime.RunAsync(cancellation.Token); }
            catch (OperationCanceledException) { }
            catch (Exception exception) { BeginInvoke(new Action(delegate { MessageBox.Show(this, exception.Message, "DroneCam connection error", MessageBoxButtons.OK, MessageBoxIcon.Warning); })); }
            finally { if (runtime != null) await runtime.DisposeAsync(); BeginInvoke(new Action(delegate { input = null; runtime = null; cancellation = null; controlTask = null; startButton.Enabled = true; stopButton.Enabled = false; host.Enabled = true; port.Enabled = true; lfsStatus.Text = "Not connected — click Connect LFS + Enable camera"; cameraStatus.Text = "Inactive"; })); }
        }
        private async Task StopAsync() { if (cancellation != null) cancellation.Cancel(); if (controlTask != null) await controlTask; }
        private void SavePreset(object? sender, EventArgs eventArgs)
        {
            if (runtime == null) return;
            var name = "Preset " + (configuration.Presets.Count + 1); configuration.Presets.Add(CameraPreset.FromCamera(name, runtime.CameraState, runtime.SpeedMode)); if (configuration.Presets.Count > 10) configuration.Presets.RemoveAt(0); PersistConfiguration(); RefreshPresets();
        }
        private void RecallPreset(object? sender, EventArgs eventArgs)
        {
            if (runtime == null || presets.SelectedIndex < 0) return;
            runtime.RecallPreset(configuration.Presets[presets.SelectedIndex]); followMode.Checked = configuration.Presets[presets.SelectedIndex].FollowMode; speedMode.SelectedItem = runtime.SpeedMode;
        }
        protected override void WndProc(ref Message message)
        {
            if (message.Msg == WmHotkey && message.WParam.ToInt32() == EmergencyHotkeyId) { if (cancellation != null) cancellation.Cancel(); }
            base.WndProc(ref message);
        }
        [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterHotKey(IntPtr windowHandle, int id, uint modifiers, uint virtualKey);
        [DllImport("user32.dll", SetLastError = true)] private static extern bool UnregisterHotKey(IntPtr windowHandle, int id);
    }

    internal sealed class AxisSettingsDialog : Form
    {
        private readonly DroneCamConfiguration configuration;
        private readonly Func<SpaceMouseState> readInput;
        private readonly Func<bool> isConnected;
        private readonly Label liveInput = new Label { AutoSize = true };
        private readonly System.Windows.Forms.Timer inputTimer = new System.Windows.Forms.Timer { Interval = 50 };
        private readonly CheckBox[] inverted = new CheckBox[6];
        private readonly NumericUpDown[] sensitivity = new NumericUpDown[6];
        private readonly NumericUpDown[] strength = new NumericUpDown[6];
        private readonly NumericUpDown[] smoothing = new NumericUpDown[6];
        private readonly ComboBox[] source = new ComboBox[6];
        public AxisSettingsDialog(DroneCamConfiguration configuration, Func<SpaceMouseState> readInput, Func<bool> isConnected)
        {
            this.configuration = configuration; this.readInput = readInput; this.isConnected = isConnected; Text = "Calibrate SpaceMouse axes"; ClientSize = new Size(720, 350); FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false;
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(10), ColumnCount = 6 };
            var instruction = new Label { Text = "Move, tilt, or twist the cap one direction at a time. Use the changing raw value to choose a source axis.", AutoSize = true, MaximumSize = new Size(690, 0) };
            layout.Controls.Add(instruction, 0, 0); layout.SetColumnSpan(instruction, 6);
            layout.Controls.Add(liveInput, 0, 1); layout.SetColumnSpan(liveInput, 6);
            layout.Controls.Add(new Label { Text = "Camera action", AutoSize = true, Font = new Font(Font, FontStyle.Bold) }, 0, 2);
            layout.Controls.Add(new Label { Text = "Raw source", AutoSize = true, Font = new Font(Font, FontStyle.Bold) }, 1, 2);
            layout.Controls.Add(new Label { Text = "Direction", AutoSize = true, Font = new Font(Font, FontStyle.Bold) }, 2, 2);
            layout.Controls.Add(new Label { Text = "Sensitivity", AutoSize = true, Font = new Font(Font, FontStyle.Bold) }, 3, 2);
            layout.Controls.Add(new Label { Text = "Strength", AutoSize = true, Font = new Font(Font, FontStyle.Bold) }, 4, 2);
            layout.Controls.Add(new Label { Text = "Smoothing (s)", AutoSize = true, Font = new Font(Font, FontStyle.Bold) }, 5, 2);
            var names = new[] { "X / strafe", "Y / vertical", "Z / forward", "Roll", "Pitch", "Yaw" };
            for (var index = 0; index < 6; index++)
            {
                var row = index + 3; layout.RowStyles.Add(new RowStyle(SizeType.AutoSize)); layout.Controls.Add(new Label { Text = names[index], AutoSize = true, Margin = new Padding(3, 7, 3, 3) }, 0, row);
                source[index] = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 70 }; source[index].Items.AddRange(new object[] { "X", "Y", "Z", "Roll", "Pitch", "Yaw" }); source[index].SelectedIndex = Math.Max(0, Math.Min(5, configuration.Axes[index].SourceAxis)); layout.Controls.Add(source[index], 1, row);
                inverted[index] = new CheckBox { Text = "Invert", Checked = configuration.Axes[index].Inverted, AutoSize = true }; layout.Controls.Add(inverted[index], 2, row);
                sensitivity[index] = new NumericUpDown { Minimum = 0, Maximum = 3, DecimalPlaces = 2, Increment = .05m, Value = (decimal)configuration.Axes[index].Sensitivity, Width = 80 }; layout.Controls.Add(sensitivity[index], 3, row);
                strength[index] = new NumericUpDown { Minimum = 0, Maximum = 5, DecimalPlaces = 2, Increment = .05m, Value = (decimal)configuration.Axes[index].Strength, Width = 80 }; layout.Controls.Add(strength[index], 4, row);
                smoothing[index] = new NumericUpDown { Minimum = 0, Maximum = 2, DecimalPlaces = 2, Increment = .01m, Value = (decimal)(configuration.Axes[index].Smoothing ?? configuration.InputSmoothing), Width = 90 }; layout.Controls.Add(smoothing[index], 5, row);
            }
            var save = new Button { Text = "Save", DialogResult = DialogResult.OK, AutoSize = true }; save.Click += delegate { for (var index = 0; index < 6; index++) { configuration.Axes[index].SourceAxis = source[index].SelectedIndex; configuration.Axes[index].Inverted = inverted[index].Checked; configuration.Axes[index].Sensitivity = (double)sensitivity[index].Value; configuration.Axes[index].Strength = (double)strength[index].Value; configuration.Axes[index].Smoothing = (double)smoothing[index].Value; } }; layout.Controls.Add(save, 5, 9); AcceptButton = save; Controls.Add(layout);
            inputTimer.Tick += delegate { var state = readInput(); liveInput.Text = string.Format("{0}   X: {1,6:F2}   Y: {2,6:F2}   Z: {3,6:F2}   Roll: {4,6:F2}   Pitch: {5,6:F2}   Yaw: {6,6:F2}   B1: {7}  B2: {8}", isConnected() ? "Connected" : "Searching", state.X, state.Y, state.Z, state.Roll, state.Pitch, state.Yaw, state.Button1 ? 1 : 0, state.Button2 ? 1 : 0); };
            inputTimer.Start(); FormClosed += delegate { inputTimer.Stop(); };
        }
    }
}
