using System.Net.Sockets;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace DroneCam.Core
{

public sealed class InSimClient : IAsyncDisposable
{
    private TcpClient? client;
    private NetworkStream? stream;
    private readonly SemaphoreSlim sendGate = new SemaphoreSlim(1, 1);
    public bool IsConnected => client?.Connected == true;
    public async Task ConnectAsync(string host, int port, CancellationToken cancellationToken)
    {
        DroneCamLog.Info("Connecting to LFS InSim at " + host + ":" + port + ".");
        await DisconnectAsync(); client = new TcpClient(); await client.ConnectAsync(host, port, cancellationToken); stream = client.GetStream();
        await SendAsync(InSimProtocol.CreateInit(), cancellationToken); await SendAsync(InSimProtocol.CreateCameraRequest(1), cancellationToken);
        DroneCamLog.Info("InSim TCP connected; sent IS_ISI and TINY_SCP camera request.");
    }
    public async Task SendCameraAsync(CameraState state, ushort interpolationMs, CancellationToken cancellationToken) => await SendAsync(InSimProtocol.PackCamera(state, interpolationMs), cancellationToken);
    public async Task SendAsync(ReadOnlyMemory<byte> packet, CancellationToken cancellationToken)
    {
        await sendGate.WaitAsync(cancellationToken);
        try
        {
            if (stream is null) throw new InvalidOperationException("Not connected to LFS.");
            await stream.WriteAsync(packet, cancellationToken);
        }
        finally { sendGate.Release(); }
    }
    public async Task<byte[]> ReceiveAsync(CancellationToken cancellationToken)
    {
        if (stream == null) throw new InvalidOperationException("Not connected to LFS.");
        var header = new byte[1];
        await ReadExactlyAsync(stream, header, cancellationToken);
        var length = header[0] * 4;
        if (length < 4 || length > 1020) throw new InvalidOperationException("LFS sent an invalid InSim packet length.");
        var packet = new byte[length];
        packet[0] = header[0];
        await ReadExactlyAsync(stream, new Memory<byte>(packet, 1, length - 1), cancellationToken);
        if (packet[1] != 38) DroneCamLog.Info("Received InSim packet type " + packet[1] + " (" + length + " bytes).");
        return packet;
    }
    public async Task DisconnectAsync() { if (stream != null) await stream.DisposeAsync(); client?.Dispose(); stream = null; client = null; DroneCamLog.Info("InSim TCP disconnected."); }
    public async ValueTask DisposeAsync() { await DisconnectAsync(); sendGate.Dispose(); }

    private static async Task ReadExactlyAsync(NetworkStream networkStream, Memory<byte> buffer, CancellationToken cancellationToken)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await networkStream.ReadAsync(buffer.Slice(offset), cancellationToken);
            if (read == 0) throw new IOException("LFS closed the InSim connection.");
            offset += read;
        }
    }
}
}
