using System;

namespace DroneCam.Core
{

public enum ResponseCurve { Linear, Squared, Cubic }
public enum SpeedMode { Precision, Normal, Fast, Faster, Fastest }
public readonly struct SpaceMouseState
{
    public SpaceMouseState(double x, double y, double z, double roll, double pitch, double yaw, bool button1, bool button2) { X=x; Y=y; Z=z; Roll=roll; Pitch=pitch; Yaw=yaw; Button1=button1; Button2=button2; }
    public double X { get; } public double Y { get; } public double Z { get; } public double Roll { get; } public double Pitch { get; } public double Yaw { get; } public bool Button1 { get; } public bool Button2 { get; }
}
public sealed class CameraSettings
{
    public CameraSettings(double deadZone = 0.06, ResponseCurve responseCurve = ResponseCurve.Squared, bool worldRelativeVertical = true, double precisionSpeed = 1.5, double normalSpeed = 8, double fastSpeed = 28, double precisionRotationDegPerSec = 20, double normalRotationDegPerSec = 60, double fastRotationDegPerSec = 100, double maxRollDegrees = 15, bool levelPitchWithButton2 = false, double inputSmoothing = 0.15, AxisConfiguration[]? axes = null, double speedSensitivity = 1, double flightInertiaSeconds = 0)
    { DeadZone=deadZone; ResponseCurve=responseCurve; WorldRelativeVertical=worldRelativeVertical; PrecisionSpeed=precisionSpeed; NormalSpeed=normalSpeed; FastSpeed=fastSpeed; PrecisionRotationDegPerSec=precisionRotationDegPerSec; NormalRotationDegPerSec=normalRotationDegPerSec; FastRotationDegPerSec=fastRotationDegPerSec; MaxRollDegrees=maxRollDegrees; LevelPitchWithButton2=levelPitchWithButton2; InputSmoothing=Math.Max(0, Math.Min(1, inputSmoothing)); Axes=axes != null && axes.Length == 6 ? axes : AxisConfiguration.CreateDefaults(); SpeedSensitivity=Math.Clamp(speedSensitivity, .25, 5); FlightInertiaSeconds=Math.Clamp(flightInertiaSeconds, 0, 5); }
    public double DeadZone { get; } public ResponseCurve ResponseCurve { get; } public bool WorldRelativeVertical { get; } public double PrecisionSpeed { get; } public double NormalSpeed { get; } public double FastSpeed { get; } public double PrecisionRotationDegPerSec { get; } public double NormalRotationDegPerSec { get; } public double FastRotationDegPerSec { get; } public double MaxRollDegrees { get; } public bool LevelPitchWithButton2 { get; } public double InputSmoothing { get; } public AxisConfiguration[] Axes { get; } public double SpeedSensitivity { get; } public double FlightInertiaSeconds { get; }
}

public sealed class CameraController
{
    private CameraSettings settings;
    private readonly double[] filtered = new double[6];
    private Vector3d translationVelocity;
    private double yawVelocity;
    private double pitchVelocity;
    private double rollVelocity;
    private bool levelRequested;
    private bool leftButtonWasPressed;
    private bool rightButtonWasPressed;
    public CameraController(CameraSettings settings) { this.settings = settings; }
    public void UpdateSettings(CameraSettings value) { settings = value; Array.Clear(filtered, 0, filtered.Length); }
    public CameraState State { get; private set; } = new CameraState(Vector3d.Zero, 0, 0, 0, 90, 255, 255, CameraFlags.ShiftU);
    public bool IsLevelling { get { return levelRequested; } }
    public bool GimbalLocked { get; set; }
    public SpeedMode SpeedMode { get; set; } = SpeedMode.Normal;
    public void Adopt(CameraState state) => State = state;
    public void RequestLevel() { levelRequested = true; }
    public void SetFollowMode(bool follow, byte playerId)
    {
        var flags = CameraFlags.ShiftU | (follow ? CameraFlags.ShiftUFollow : CameraFlags.None);
        State = new CameraState(State.Position, State.HeadingRadians, State.PitchRadians, State.RollRadians, State.FieldOfViewDegrees, playerId, State.InGameCamera, flags);
    }
    public void AdjustFieldOfView(float deltaDegrees)
    {
        var fov = Math.Max(2, Math.Min(160, State.FieldOfViewDegrees + deltaDegrees));
        State = new CameraState(State.Position, State.HeadingRadians, State.PitchRadians, State.RollRadians, fov, State.ViewPlayerId, State.InGameCamera, State.Flags);
    }
    public void Update(SpaceMouseState input, double deltaSeconds)
    {
        if (deltaSeconds <= 0 || deltaSeconds > 1) return;
        if (input.Button1 && input.Button2)
        {
            StopMotion();
            leftButtonWasPressed = true;
            rightButtonWasPressed = true;
            return;
        }
        if (input.Button1 && !leftButtonWasPressed) StepSpeed(-1);
        if (input.Button2 && !rightButtonWasPressed) StepSpeed(1);
        leftButtonWasPressed = input.Button1;
        rightButtonWasPressed = input.Button2;
        var raw = new[] { input.X, input.Y, input.Z, input.Roll, input.Pitch, input.Yaw };
        var mode = SpeedMode;
        var translationSpeed = (mode switch { SpeedMode.Precision => settings.PrecisionSpeed, SpeedMode.Fast => settings.FastSpeed, SpeedMode.Faster => settings.FastSpeed * 1.5, SpeedMode.Fastest => settings.FastSpeed * 2, _ => settings.NormalSpeed }) * settings.SpeedSensitivity;
        // The selected speed mode and sensitivity affect positional movement only.
        // Keep camera orientation at its normal configured rate regardless of speed.
        var rotationSpeed = settings.NormalRotationDegPerSec * Math.PI / 180;
        var yawRate = Process(raw, 5, deltaSeconds) * rotationSpeed;
        var pitchRate = Process(raw, 4, deltaSeconds) * rotationSpeed;
        var rollRate = Process(raw, 3, deltaSeconds) * rotationSpeed;
        var response = settings.FlightInertiaSeconds <= 0 ? 1 : 1 - Math.Exp(-deltaSeconds / settings.FlightInertiaSeconds);
        yawVelocity += (yawRate - yawVelocity) * response;
        pitchVelocity += (pitchRate - pitchVelocity) * response;
        rollVelocity += (rollRate - rollVelocity) * response;
        var yaw = State.HeadingRadians + yawVelocity * deltaSeconds;
        var pitch = Math.Clamp(State.PitchRadians + pitchVelocity * deltaSeconds, -Math.PI / 2 + .01, Math.PI / 2 - .01);
        var rollLimit = settings.MaxRollDegrees * Math.PI / 180;
        var roll = Math.Clamp(State.RollRadians + rollVelocity * deltaSeconds, -rollLimit, rollLimit);
        if (GimbalLocked) roll = 0;
        // LFS headings increase anticlockwise when viewed from above, with zero along +Y.
        // Forward flight uses heading only: pitching the camera changes its view, never its
        // altitude. This keeps drone-style forward movement on the horizontal plane.
        var forward = new Vector3d(-Math.Sin(yaw), Math.Cos(yaw), 0);
        var right = new Vector3d(Math.Cos(yaw), Math.Sin(yaw), 0);
        var up = settings.WorldRelativeVertical ? new Vector3d(0, 0, 1) : new Vector3d(Math.Sin(yaw) * Math.Sin(pitch), -Math.Cos(yaw) * Math.Sin(pitch), Math.Cos(pitch));
        var targetVelocity = (forward * Process(raw, 2, deltaSeconds) + right * Process(raw, 0, deltaSeconds) + up * Process(raw, 1, deltaSeconds)) * translationSpeed;
        translationVelocity += (targetVelocity - translationVelocity) * response;
        var delta = translationVelocity * deltaSeconds;
        if (levelRequested)
        {
            var levelAmount = 1 - Math.Exp(-10 * deltaSeconds);
            roll += (0 - roll) * levelAmount;
            if (settings.LevelPitchWithButton2) pitch += (0 - pitch) * levelAmount;
            if (Math.Abs(roll) < .001 && (!settings.LevelPitchWithButton2 || Math.Abs(pitch) < .001)) levelRequested = false;
        }
        State = new CameraState(State.Position + delta, InSimProtocol.NormalizeRadians(yaw), pitch, roll, State.FieldOfViewDegrees, State.ViewPlayerId, State.InGameCamera, State.Flags);
    }
    public void StopMotion()
    {
        translationVelocity = Vector3d.Zero;
        yawVelocity = 0;
        pitchVelocity = 0;
        rollVelocity = 0;
        Array.Clear(filtered, 0, filtered.Length);
    }
    public double Filter(double raw)
    {
        var value = Math.Clamp(raw, -1, 1); var magnitude = Math.Abs(value);
        if (magnitude <= settings.DeadZone) return 0;
        magnitude = (magnitude - settings.DeadZone) / (1 - settings.DeadZone);
        magnitude = settings.ResponseCurve switch { ResponseCurve.Squared => magnitude * magnitude, ResponseCurve.Cubic => magnitude * magnitude * magnitude, _ => magnitude };
        return Math.CopySign(magnitude, value);
    }
    private void StepSpeed(int direction)
    {
        var next = Math.Clamp((int)SpeedMode + direction, (int)SpeedMode.Precision, (int)SpeedMode.Fastest);
        SpeedMode = (SpeedMode)next;
    }
    private double Process(double[] raw, int axisIndex, double deltaSeconds)
    {
        var axis = settings.Axes[axisIndex];
        var sourceIndex = Math.Max(0, Math.Min(5, axis.SourceAxis));
        // Sensitivity is deliberately applied before the response curve; strength is
        // applied afterwards so it scales the resulting camera movement independently.
        var target = Filter(raw[sourceIndex] * (axis.Inverted ? -1 : 1) * Math.Max(0, axis.Sensitivity)) * Math.Max(0, axis.Strength);
        var smoothing = Math.Max(0, axis.Smoothing ?? settings.InputSmoothing);
        var amount = smoothing <= 0 ? 1 : 1 - Math.Exp(-deltaSeconds / smoothing);
        filtered[axisIndex] += (target - filtered[axisIndex]) * amount;
        return filtered[axisIndex];
    }
}
}
