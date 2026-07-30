using System.Buffers.Binary;
using System;
using System.Linq;
using System.Text;

namespace DroneCam.Core
{

public static class InSimProtocol
{
    public const byte Version = 9;
    public const byte PacketTiny = 3;
    public const byte PacketCameraPosition = 9;
    public const byte TinySendCameraPosition = 6;
    public const byte TinyGetAllPlayers = 14;
    public const byte TinyGetMultiCarInfo = 17;
    public const ushort StateShiftU = 8;
    public const ushort StateShiftUFollow = 32;
    public const ushort StateViewOverride = 8192;
    public const double PositionUnitsPerMetre = 65536.0;
    public const double AngleUnitsPerTurn = 65536.0;

    // Since InSim v9, the first byte is packet size / 4. IS_CPP is 32 bytes, so it is 8.
    public static byte[] CreateInit(string name = "DroneCam")
    {
        var packet = new byte[44];
        packet[0] = 11;
        packet[1] = 1; // ISP_ISI
        packet[2] = 1; // request IS_VER
        // ISF_MCI (32): receive detailed car positions via TCP every 50 ms.
        BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(6), 32);
        packet[8] = Version;
        BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(10), 50);
        WriteFixedAscii(packet.AsSpan(28, 16), name);
        return packet;
    }

    public static byte[] CreateCameraRequest(byte requestId) => new byte[] { 1, PacketTiny, requestId, TinySendCameraPosition };
    public static byte[] CreateKeepAlive() => new byte[] { 1, PacketTiny, 0, 0 };
    public static byte[] CreatePlayersRequest(byte requestId) => new byte[] { 1, PacketTiny, requestId, TinyGetAllPlayers };
    public static byte[] CreateMultiCarRequest(byte requestId) => new byte[] { 1, PacketTiny, requestId, TinyGetMultiCarInfo };

    public static bool TryUnpackPlayer(ReadOnlySpan<byte> packet, out LfsPlayer player)
    {
        player = default;
        // IS_NPL is 76 bytes. PLID is byte 3, nickname bytes 8..31, car name 40..43.
        if (packet.Length != 76 || packet[1] != 21) return false;
        player = new LfsPlayer(packet[3], DecodeLfsText(packet.Slice(8, 24)), DecodeLfsText(packet.Slice(40, 4)));
        return true;
    }
    public static bool TryUnpackState(ReadOnlySpan<byte> packet, out LfsState state)
    {
        state = default;
        // IS_STA: flags at byte 8, InGameCam at 10, ViewPLID at 11.
        if (packet.Length != 28 || packet[1] != 5) return false;
        state = new LfsState((CameraFlags)BinaryPrimitives.ReadUInt16LittleEndian(packet.Slice(8, 2)), packet[10], packet[11]);
        return true;
    }
    public static bool TryUnpackMultiCarInfo(ReadOnlySpan<byte> packet, out LfsCar[] cars)
    {
        cars = Array.Empty<LfsCar>();
        if (packet.Length < 4 || packet[1] != 38 || packet.Length < 4 + packet[3] * 28) return false;
        cars = new LfsCar[packet[3]];
        for (var index = 0; index < cars.Length; index++)
        {
            var offset = 4 + index * 28;
            cars[index] = new LfsCar(packet[offset + 4], new Vector3d(FromPositionUnits(BinaryPrimitives.ReadInt32LittleEndian(packet.Slice(offset + 8, 4))), FromPositionUnits(BinaryPrimitives.ReadInt32LittleEndian(packet.Slice(offset + 12, 4))), FromPositionUnits(BinaryPrimitives.ReadInt32LittleEndian(packet.Slice(offset + 16, 4)))), FromAngleUnits(BinaryPrimitives.ReadUInt16LittleEndian(packet.Slice(offset + 24, 2))));
        }
        return true;
    }

    public static byte[] PackCamera(CameraState camera, ushort interpolationMs)
    {
        var packet = new byte[32];
        packet[0] = 8;
        packet[1] = PacketCameraPosition;
        BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(4), ToPositionUnits(camera.Position.X));
        BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(8), ToPositionUnits(camera.Position.Y));
        BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(12), ToPositionUnits(camera.Position.Z));
        BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(16), ToAngleUnits(camera.HeadingRadians));
        BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(18), ToAngleUnits(camera.PitchRadians));
        BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(20), ToAngleUnits(camera.RollRadians));
        packet[22] = camera.ViewPlayerId;
        packet[23] = camera.InGameCamera;
        BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(24), BitConverter.SingleToInt32Bits(camera.FieldOfViewDegrees));
        BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(28), interpolationMs);
        BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(30), (ushort)camera.Flags);
        return packet;
    }

    public static bool TryUnpackCamera(ReadOnlySpan<byte> packet, out CameraState camera)
    {
        camera = default;
        if (packet.Length != 32 || packet[0] != 8 || packet[1] != PacketCameraPosition) return false;
        camera = new CameraState(
            new Vector3d(FromPositionUnits(BinaryPrimitives.ReadInt32LittleEndian(packet[4..])), FromPositionUnits(BinaryPrimitives.ReadInt32LittleEndian(packet[8..])), FromPositionUnits(BinaryPrimitives.ReadInt32LittleEndian(packet[12..]))),
            FromAngleUnits(BinaryPrimitives.ReadUInt16LittleEndian(packet[16..])),
            FromAngleUnits(BinaryPrimitives.ReadUInt16LittleEndian(packet[18..])),
            FromAngleUnits(BinaryPrimitives.ReadUInt16LittleEndian(packet[20..])),
            BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(packet[24..])),
            packet[22], packet[23], (CameraFlags)BinaryPrimitives.ReadUInt16LittleEndian(packet[30..]));
        return true;
    }

    public static int ToPositionUnits(double metres) => checked((int)Math.Round(metres * PositionUnitsPerMetre));
    public static double FromPositionUnits(int units) => units / PositionUnitsPerMetre;
    public static ushort ToAngleUnits(double radians) => unchecked((ushort)Math.Round(NormalizeRadians(radians) * AngleUnitsPerTurn / (Math.PI * 2)));
    public static double FromAngleUnits(ushort units) => units * Math.PI * 2 / AngleUnitsPerTurn;
    public static double NormalizeRadians(double radians) => radians - Math.Floor(radians / (Math.PI * 2)) * Math.PI * 2;

    private static void WriteFixedAscii(Span<byte> destination, string value)
    {
        foreach (var (character, index) in value.Take(destination.Length).Select((c, i) => (c, i))) destination[index] = character <= 127 ? (byte)character : (byte)'?';
    }
    private static string DecodeLfsText(ReadOnlySpan<byte> value)
    {
        var terminator = value.IndexOf((byte)0);
        if (terminator >= 0) value = value.Slice(0, terminator);
        return Encoding.ASCII.GetString(value).Trim();
    }
}

[Flags]
public enum CameraFlags : ushort { None = 0, ShiftU = InSimProtocol.StateShiftU, ShiftUFollow = InSimProtocol.StateShiftUFollow, ViewOverride = InSimProtocol.StateViewOverride }
public readonly struct Vector3d
{
    public Vector3d(double x, double y, double z) { X = x; Y = y; Z = z; }
    public double X { get; }
    public double Y { get; }
    public double Z { get; }
    public static readonly Vector3d Zero = new Vector3d(0, 0, 0);
    public static Vector3d operator +(Vector3d a, Vector3d b) => new Vector3d(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static Vector3d operator -(Vector3d a, Vector3d b) => new Vector3d(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static Vector3d operator *(Vector3d a, double b) => new Vector3d(a.X * b, a.Y * b, a.Z * b);
}
public readonly struct CameraState
{
    public CameraState(Vector3d position, double headingRadians, double pitchRadians, double rollRadians, float fieldOfViewDegrees, byte viewPlayerId, byte inGameCamera, CameraFlags flags)
    { Position = position; HeadingRadians = headingRadians; PitchRadians = pitchRadians; RollRadians = rollRadians; FieldOfViewDegrees = fieldOfViewDegrees; ViewPlayerId = viewPlayerId; InGameCamera = inGameCamera; Flags = flags; }
    public Vector3d Position { get; }
    public double HeadingRadians { get; }
    public double PitchRadians { get; }
    public double RollRadians { get; }
    public float FieldOfViewDegrees { get; }
    public byte ViewPlayerId { get; }
    public byte InGameCamera { get; }
    public CameraFlags Flags { get; }
}
public readonly struct LfsPlayer
{
    public LfsPlayer(byte playerId, string name, string carName) { PlayerId = playerId; Name = name; CarName = carName; }
    public byte PlayerId { get; }
    public string Name { get; }
    public string CarName { get; }
    public override string ToString() { return string.Format("{0}: {1} ({2})", PlayerId, string.IsNullOrEmpty(Name) ? "unnamed" : Name, string.IsNullOrEmpty(CarName) ? "no car" : CarName); }
}
public readonly struct LfsState
{
    public LfsState(CameraFlags flags, byte inGameCamera, byte viewPlayerId) { Flags = flags; InGameCamera = inGameCamera; ViewPlayerId = viewPlayerId; }
    public CameraFlags Flags { get; }
    public byte InGameCamera { get; }
    public byte ViewPlayerId { get; }
}
public readonly struct LfsCar
{
    public LfsCar(byte playerId, Vector3d position, double headingRadians) { PlayerId = playerId; Position = position; HeadingRadians = headingRadians; }
    public byte PlayerId { get; }
    public Vector3d Position { get; }
    public double HeadingRadians { get; }
}
}
