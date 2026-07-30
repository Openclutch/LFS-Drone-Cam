using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Linq;

namespace DroneCam.Core
{
    public enum CameraRuntimeStatus { Disconnected, Synchronising, Ready, Controlling, InputDisconnected, Faulted }

    /// <summary>Owns the control loop. It never transmits a camera state until LFS has supplied one.</summary>
    public sealed class CameraRuntime : IAsyncDisposable
    {
        private readonly InSimClient client;
        private readonly ISpaceMouseInput input;
        private readonly CameraController controller;
        private readonly DroneCamConfiguration configuration;
        private readonly object cameraGate = new object();
        private bool pendingCameraSend;
        private bool hasRequestedMode;
        private bool requestedFollow;
        private byte requestedPlayerId;
        private bool useDefaultFollowOffset;
        private readonly Dictionary<byte, LfsPlayer> players = new Dictionary<byte, LfsPlayer>();
        private readonly Dictionary<byte, LfsCar> cars = new Dictionary<byte, LfsCar>();
        private CancellationTokenSource? receiveCancellation;
        public CameraRuntimeStatus Status { get; private set; } = CameraRuntimeStatus.Disconnected;
        public CameraState CameraState { get { lock (cameraGate) return controller.State; } }
        public SpeedMode SpeedMode { get { lock (cameraGate) return controller.SpeedMode; } set { lock (cameraGate) controller.SpeedMode = value; } }
        public event Action<CameraRuntimeStatus>? StatusChanged;
        public event Action<IReadOnlyList<LfsPlayer>>? PlayersChanged;

        public CameraRuntime(InSimClient client, ISpaceMouseInput input, DroneCamConfiguration configuration)
        {
            this.client = client; this.input = input; this.configuration = configuration;
            controller = new CameraController(configuration.ToCameraSettings());
        }

        public async Task ConnectAndSynchroniseAsync(CancellationToken cancellationToken)
        {
            SetStatus(CameraRuntimeStatus.Synchronising);
            await client.ConnectAsync(configuration.LfsHost, configuration.LfsPort, cancellationToken);
            while (true)
            {
                var packet = await client.ReceiveAsync(cancellationToken);
                if (InSimProtocol.TryUnpackCamera(packet, out var state))
                {
                    lock (cameraGate)
                    {
                        controller.Adopt(state);
                        if (hasRequestedMode)
                        {
                            if (!requestedFollow) { controller.SetFollowMode(false, 0); pendingCameraSend = true; }
                        }
                    }
                    DroneCamLog.Info(string.Format("Camera synchronised at X:{0:F2} Y:{1:F2} Z:{2:F2}, FOV:{3:F1}, flags:{4}.", state.Position.X, state.Position.Y, state.Position.Z, state.FieldOfViewDegrees, state.Flags));
                    SetStatus(input.IsConnected ? CameraRuntimeStatus.Ready : CameraRuntimeStatus.InputDisconnected);
                    StartReceiveLoop(cancellationToken);
                    await client.SendAsync(InSimProtocol.CreatePlayersRequest(2), cancellationToken);
                    await client.SendAsync(InSimProtocol.CreateMultiCarRequest(3), cancellationToken);
                    DroneCamLog.Info("Requested current LFS player list with TINY_NPL.");
                    return;
                }
            }
        }

        public async Task RunAsync(CancellationToken cancellationToken)
        {
            var tick = TimeSpan.FromSeconds(1.0 / Math.Clamp(configuration.UpdateRateHz, 1, 120));
            var clock = Stopwatch.StartNew(); var previous = clock.Elapsed;
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    if (!client.IsConnected) { StopReceiveLoop(); await ConnectAndSynchroniseAsync(cancellationToken); }
                    var now = clock.Elapsed; var elapsed = (now - previous).TotalSeconds; previous = now;
                    CameraState camera;
                    bool shouldSend;
                    lock (cameraGate)
                    {
                        if (input.IsConnected)
                        {
                            controller.Update(input.Read(), elapsed);
                            shouldSend = true;
                        }
                        else
                        {
                            if (controller.IsLevelling) controller.Update(new SpaceMouseState(0, 0, 0, 0, 0, 0, false, false), elapsed);
                            shouldSend = pendingCameraSend || controller.IsLevelling;
                        }
                        camera = controller.State;
                        pendingCameraSend = false;
                    }
                    if (shouldSend)
                    {
                        await client.SendCameraAsync(camera, (ushort)Math.Clamp(configuration.LfsInterpolationMs, 0, ushort.MaxValue), cancellationToken);
                        DroneCamLog.Info("Sent explicit camera update: FOV=" + camera.FieldOfViewDegrees.ToString("F1") + ", flags=" + camera.Flags + ", view PLID=" + camera.ViewPlayerId + ".");
                    }
                    if (!input.IsConnected) SetStatus(CameraRuntimeStatus.InputDisconnected);
                    else
                    {
                        SetStatus(CameraRuntimeStatus.Controlling);
                    }
                    await Task.Delay(tick, cancellationToken);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception exception)
                {
                    DroneCamLog.Error("InSim control loop failed; reconnecting in one second.", exception);
                    await client.DisconnectAsync();
                    SetStatus(CameraRuntimeStatus.Faulted);
                    await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
                }
            }
        }
        public void RequestLevel() { lock (cameraGate) { controller.RequestLevel(); pendingCameraSend = true; } }
        public void RefreshInputSettings() { lock (cameraGate) controller.UpdateSettings(configuration.ToCameraSettings()); }
        public void SetGimbalLock(bool enabled) { lock (cameraGate) controller.GimbalLocked = enabled; }
        public void SetFollowMode(bool follow, byte playerId)
        {
            requestedFollow = follow; requestedPlayerId = playerId; hasRequestedMode = true; useDefaultFollowOffset = follow;
            LfsCar car;
            lock (cars) cars.TryGetValue(playerId, out car);
            lock (cameraGate)
            {
                if (!follow) ApplyFollowLocked(false, car);
                else if (car.PlayerId != 0) ApplyFollowLocked(true, car);
                else DroneCamLog.Info("Waiting for MCI telemetry before enabling follow for PLID " + playerId + ".");
            }
        }
        public void AdjustFieldOfView(float deltaDegrees) { lock (cameraGate) { controller.AdjustFieldOfView(deltaDegrees); pendingCameraSend = true; } }
        public void RecallPreset(CameraPreset preset) { lock (cameraGate) { controller.Adopt(preset.ToCameraState()); controller.SpeedMode = preset.SpeedMode; pendingCameraSend = true; } }
        private void ApplyQueuedFollow(LfsCar car)
        {
            if (!requestedFollow || requestedPlayerId != car.PlayerId) return;
            lock (cameraGate)
            {
                if ((controller.State.Flags & CameraFlags.ShiftUFollow) == 0) ApplyFollowLocked(true, car);
            }
        }
        private void ApplyFollowLocked(bool follow, LfsCar targetCar)
        {
            var state = controller.State;
            var worldPosition = state.Position;
            if ((state.Flags & CameraFlags.ShiftUFollow) != 0)
            {
                LfsCar currentCar;
                lock (cars) cars.TryGetValue(state.ViewPlayerId, out currentCar);
                if (currentCar.PlayerId != 0) worldPosition = ToWorldPosition(state.Position, currentCar);
            }
            if (follow)
            {
                var relative = useDefaultFollowOffset ? new Vector3d(0, -configuration.FollowDistanceM, configuration.FollowHeightM) : ToCarRelativePosition(worldPosition, targetCar);
                controller.Adopt(new CameraState(relative, state.HeadingRadians, state.PitchRadians, state.RollRadians, state.FieldOfViewDegrees, targetCar.PlayerId, state.InGameCamera, CameraFlags.ShiftU | CameraFlags.ShiftUFollow));
                DroneCamLog.Info("Enabled native follow for PLID " + targetCar.PlayerId + " with relative camera offset X:" + relative.X.ToString("F1") + " Y:" + relative.Y.ToString("F1") + " Z:" + relative.Z.ToString("F1") + ".");
                useDefaultFollowOffset = false;
            }
            else
            {
                controller.Adopt(new CameraState(worldPosition, state.HeadingRadians, state.PitchRadians, state.RollRadians, state.FieldOfViewDegrees, 0, state.InGameCamera, CameraFlags.ShiftU));
                DroneCamLog.Info("Returned camera to world-space free flight.");
            }
            pendingCameraSend = true;
        }
        private static Vector3d ToCarRelativePosition(Vector3d world, LfsCar car)
        {
            var dx = world.X - car.Position.X; var dy = world.Y - car.Position.Y;
            var rightX = Math.Cos(car.HeadingRadians); var rightY = Math.Sin(car.HeadingRadians);
            var forwardX = -Math.Sin(car.HeadingRadians); var forwardY = Math.Cos(car.HeadingRadians);
            return new Vector3d(dx * rightX + dy * rightY, dx * forwardX + dy * forwardY, world.Z - car.Position.Z);
        }
        private static Vector3d ToWorldPosition(Vector3d relative, LfsCar car)
        {
            var rightX = Math.Cos(car.HeadingRadians); var rightY = Math.Sin(car.HeadingRadians);
            var forwardX = -Math.Sin(car.HeadingRadians); var forwardY = Math.Cos(car.HeadingRadians);
            return new Vector3d(car.Position.X + relative.X * rightX + relative.Y * forwardX, car.Position.Y + relative.X * rightY + relative.Y * forwardY, car.Position.Z + relative.Z);
        }
        private void StartReceiveLoop(CancellationToken cancellationToken)
        {
            StopReceiveLoop(); receiveCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _ = ReceiveLoopAsync(receiveCancellation.Token);
        }
        private async Task ReceiveLoopAsync(CancellationToken cancellationToken)
        {
            try
            {
                while (!cancellationToken.IsCancellationRequested)
                {
                    var packet = await client.ReceiveAsync(cancellationToken);
                    LfsPlayer player;
                    LfsState state;
                    LfsCar[] multiCar;
                    if (InSimProtocol.TryUnpackPlayer(packet, out player))
                    {
                        IReadOnlyList<LfsPlayer> snapshot;
                        lock (players) { players[player.PlayerId] = player; snapshot = players.Values.OrderBy(value => value.PlayerId).ToArray(); }
                        DroneCamLog.Info("Player listed: " + player);
                        var handler = PlayersChanged; if (handler != null) handler(snapshot);
                    }
                    else if (InSimProtocol.TryUnpackState(packet, out state))
                    {
                        DroneCamLog.Info("LFS state: flags=" + state.Flags + ", view PLID=" + state.ViewPlayerId + ".");
                    }
                    else if (InSimProtocol.TryUnpackMultiCarInfo(packet, out multiCar))
                    {
                        foreach (var car in multiCar)
                        {
                            lock (cars) cars[car.PlayerId] = car;
                            ApplyQueuedFollow(car);
                        }
                    }
                    else if (packet.Length == 4 && packet[1] == InSimProtocol.PacketTiny && packet[3] == 0)
                    {
                        await client.SendAsync(InSimProtocol.CreateKeepAlive(), cancellationToken);
                        DroneCamLog.Info("Replied to LFS TINY_NONE keep-alive.");
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception exception) { DroneCamLog.Error("InSim receive loop stopped.", exception); await client.DisconnectAsync(); }
        }
        private void StopReceiveLoop()
        {
            var cancellation = receiveCancellation; receiveCancellation = null;
            if (cancellation != null) { cancellation.Cancel(); cancellation.Dispose(); }
        }

        private void SetStatus(CameraRuntimeStatus value) { if (Status != value) { Status = value; DroneCamLog.Info("Camera runtime status: " + value + "."); var handler = StatusChanged; if (handler != null) handler(value); } }
        public async ValueTask DisposeAsync() { StopReceiveLoop(); input.Dispose(); await client.DisposeAsync(); SetStatus(CameraRuntimeStatus.Disconnected); }
    }
}
