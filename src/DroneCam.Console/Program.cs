using DroneCam.Core;
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HidSharp;

namespace DroneCam.Console
{
    internal static class Program
    {
        private static async Task Main(string[] args)
        {
            if (args.Contains("--packet-diagnostic"))
            {
                var camera = new CameraState(new Vector3d(1.5, -2, 3.25), 0, 0, 0, 90, 255, 255, CameraFlags.ShiftU);
                System.Console.WriteLine(Convert.ToHexString(InSimProtocol.PackCamera(camera, 80)));
                return;
            }
            if (args.Contains("--lfs-diagnostic"))
            {
                var config = DroneCamConfiguration.Load(Path.Combine("config", "default-settings.json"));
                using (var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
                await using (var client = new InSimClient())
                {
                    await client.ConnectAsync(config.LfsHost, config.LfsPort, cancellation.Token);
                    while (true)
                    {
                        var packet = await client.ReceiveAsync(cancellation.Token);
                        if (InSimProtocol.TryUnpackCamera(packet, out var camera))
                        {
                            System.Console.WriteLine("Camera: {0:F2}, {1:F2}, {2:F2}; FOV {3:F1}", camera.Position.X, camera.Position.Y, camera.Position.Z, camera.FieldOfViewDegrees);
                            return;
                        }
                    }
                }
            }
            if (args.Contains("--spacemouse-diagnostic"))
            {
                using (var input = new HidSpaceMouseInput())
                {
                    System.Console.WriteLine("Searching for a 3Dconnexion SpaceMouse. Press Ctrl+C to stop.");
                    while (true)
                    {
                        var value = input.Read();
                        System.Console.Write("\r{0,-12} X:{1,6:F2} Y:{2,6:F2} Z:{3,6:F2} R:{4,6:F2} P:{5,6:F2} Y:{6,6:F2} B1:{7} B2:{8}", input.IsConnected ? "Connected" : "Disconnected", value.X, value.Y, value.Z, value.Roll, value.Pitch, value.Yaw, value.Button1 ? 1 : 0, value.Button2 ? 1 : 0);
                        Thread.Sleep(50);
                    }
                }
            }
            if (args.Contains("--hid-scan"))
            {
                foreach (var device in DeviceList.Local.GetHidDevices(0x256F))
                {
                    var descriptor = device.GetRawReportDescriptor();
                    System.Console.WriteLine(
                        "PID=0x{0:X4} InputLength={1} HasReport1={2} HasReport2={3}{4}  {5}",
                        device.ProductID,
                        device.GetMaxInputReportLength(),
                        HasReportId(descriptor, 1),
                        HasReportId(descriptor, 2),
                        Environment.NewLine,
                        device.DevicePath);
                }
                return;
            }
            if (args.Contains("--control"))
            {
                var config = DroneCamConfiguration.Load(Path.Combine("config", "default-settings.json"));
                using (var cancellation = new CancellationTokenSource())
                await using (var runtime = new CameraRuntime(new InSimClient(), new HidSpaceMouseInput(), config))
                {
                    System.Console.CancelKeyPress += delegate(object? sender, ConsoleCancelEventArgs eventArgs) { eventArgs.Cancel = true; cancellation.Cancel(); };
                    runtime.StatusChanged += delegate(CameraRuntimeStatus status) { System.Console.WriteLine("Camera status: {0}", status); };
                    System.Console.WriteLine("DroneCam control starting. Ensure LFS has /insim 29999 and is in Shift+U. Press Ctrl+C for emergency stop.");
                    try { await runtime.RunAsync(cancellation.Token); }
                    catch (OperationCanceledException) { }
                    catch (Exception exception) { System.Console.Error.WriteLine("Camera control stopped: {0}", exception.Message); }
                }
                return;
            }
            System.Console.WriteLine("DroneCam Stage 1/2 diagnostics");
            System.Console.WriteLine("Use --packet-diagnostic to inspect a verified IS_CPP packet.");
            System.Console.WriteLine("Use --lfs-diagnostic after /insim 29999 in LFS to read and print its current camera state.");
            System.Console.WriteLine("Use --spacemouse-diagnostic to inspect all six SpaceMouse axes and buttons.");
            System.Console.WriteLine("Use --hid-scan to list the 3Dconnexion HID interfaces.");
            System.Console.WriteLine("Use --control to enable live camera control (Ctrl+C is the emergency stop). ");
        }

        private static bool HasReportId(byte[] descriptor, byte reportId)
        {
            for (var index = 0; index < descriptor.Length - 1; index++)
                if (descriptor[index] == 0x85 && descriptor[index + 1] == reportId) return true;
            return false;
        }
    }
}
