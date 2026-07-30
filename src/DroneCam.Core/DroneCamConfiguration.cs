using System;
using System.IO;
using System.Text.Json;
using System.Collections.Generic;

namespace DroneCam.Core
{
    public sealed class DroneCamConfiguration
    {
        public string LfsHost { get; set; } = "127.0.0.1";
        public int LfsPort { get; set; } = 29999;
        public int UpdateRateHz { get; set; } = 60;
        public int LfsInterpolationMs { get; set; } = 80;
        public double DeadZone { get; set; } = 0.06;
        public bool WorldRelativeVertical { get; set; } = true;
        public double PrecisionTranslationSpeedMps { get; set; } = 1.5;
        public double NormalTranslationSpeedMps { get; set; } = 8;
        public double FastTranslationSpeedMps { get; set; } = 28;
        public double PrecisionRotationSpeedDegS { get; set; } = 20;
        public double NormalRotationSpeedDegS { get; set; } = 60;
        public double FastRotationSpeedDegS { get; set; } = 100;
        public double SpeedSensitivity { get; set; } = 1;
        public double MaxRollDeg { get; set; } = 15;
        public bool LevelPitchWithButton2 { get; set; } = false;
        public bool GimbalLock { get; set; } = true;
        public double InputSmoothing { get; set; } = 0.15;
        public double FlightInertiaSeconds { get; set; } = 0.75;
        public double FollowDistanceM { get; set; } = 8;
        public double FollowHeightM { get; set; } = 5;
        public AxisConfiguration[] Axes { get; set; } = AxisConfiguration.CreateDefaults();
        public List<CameraPreset> Presets { get; set; } = new List<CameraPreset>();

        public CameraSettings ToCameraSettings()
        {
            return new CameraSettings(DeadZone, ResponseCurve.Squared, WorldRelativeVertical, PrecisionTranslationSpeedMps, NormalTranslationSpeedMps, FastTranslationSpeedMps, PrecisionRotationSpeedDegS, NormalRotationSpeedDegS, FastRotationSpeedDegS, MaxRollDeg, LevelPitchWithButton2, InputSmoothing, Axes, SpeedSensitivity, FlightInertiaSeconds);
        }

        public static DroneCamConfiguration Load(string path)
        {
            if (!File.Exists(path)) return new DroneCamConfiguration();
            var config = JsonSerializer.Deserialize<DroneCamConfiguration>(File.ReadAllText(path), new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            return config ?? new DroneCamConfiguration();
        }

        public void Save(string path)
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            File.WriteAllText(path, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
    }

    public sealed class AxisConfiguration
    {
        public int SourceAxis { get; set; }
        public bool Inverted { get; set; }
        public double Sensitivity { get; set; } = 1;
        public double Strength { get; set; } = 1;
        // Null preserves the configuration-wide smoothing value for older settings files.
        public double? Smoothing { get; set; }
        public static AxisConfiguration[] CreateDefaults()
        {
            return new[] { new AxisConfiguration { SourceAxis = 0 }, new AxisConfiguration { SourceAxis = 1 }, new AxisConfiguration { SourceAxis = 2 }, new AxisConfiguration { SourceAxis = 3 }, new AxisConfiguration { SourceAxis = 4 }, new AxisConfiguration { SourceAxis = 5 } };
        }
    }

    public sealed class CameraPreset
    {
        public string Name { get; set; } = "Untitled";
        public double X { get; set; }
        public double Y { get; set; }
        public double Z { get; set; }
        public double HeadingRadians { get; set; }
        public double PitchRadians { get; set; }
        public double RollRadians { get; set; }
        public float FieldOfViewDegrees { get; set; } = 90;
        public byte ViewPlayerId { get; set; } = 255;
        public bool FollowMode { get; set; }
        public SpeedMode SpeedMode { get; set; } = SpeedMode.Normal;

        public static CameraPreset FromCamera(string name, CameraState state, SpeedMode speedMode)
        {
            return new CameraPreset { Name = name, X = state.Position.X, Y = state.Position.Y, Z = state.Position.Z, HeadingRadians = state.HeadingRadians, PitchRadians = state.PitchRadians, RollRadians = state.RollRadians, FieldOfViewDegrees = state.FieldOfViewDegrees, ViewPlayerId = state.ViewPlayerId, FollowMode = (state.Flags & CameraFlags.ShiftUFollow) != 0, SpeedMode = speedMode };
        }
        public CameraState ToCameraState()
        {
            var flags = CameraFlags.ShiftU | (FollowMode ? CameraFlags.ShiftUFollow : CameraFlags.None);
            return new CameraState(new Vector3d(X, Y, Z), HeadingRadians, PitchRadians, RollRadians, FieldOfViewDegrees, ViewPlayerId, 255, flags);
        }
    }
}
