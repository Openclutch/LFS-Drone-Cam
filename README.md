# DroneCam

DroneCam is a Windows desktop utility, built on .NET 6 / C# 8, for a SpaceMouse-controlled cinematic camera in Live for Speed. Its reusable core remains cross-platform; the compact Windows Forms UI hosts the local HID and LFS controls.

## Prerequisite

Install the .NET 6 SDK. The repository pins SDK `6.0.428` in `global.json`, targets `net6.0`, and enforces C# language version 8.0.

## LFS setup

In LFS, run `/insim 29999`, then enter free camera with `Shift+U`. DroneCam requests the existing `IS_CPP` camera state before sending any control packets.

## Run

Launch the desktop utility:

```powershell
dotnet run --project DroneCam\DroneCam.csproj
```

The window displays SpaceMouse and LFS connection states, six live axes, dead zone, packet rate, interpolation, speed, flight inertia, native car-follow selection, camera levelling, and up to ten saved presets. Flight inertia makes the camera accelerate and coast like a drone; set it to `0` for direct movement. Tap the SpaceMouse's left or right button to step the persistent speed down or up through five levels; holding a button counts as one tap. Press both SpaceMouse buttons together to stop all camera movement and rotation immediately. Set the InSim host/port (defaults to `127.0.0.1:29999`) and click **Connect LFS + Enable camera**. The **Players in LFS** list is populated from the current map/replay; selecting an entry immediately enables native car-follow from 8 m behind and 5 m above that player. Clear **Car-follow** to return to free flight. Settings are saved to `config/settings.json`. FOV, follow and preset actions are sent even while the SpaceMouse is unavailable; movement remains suspended for safety.

## Run diagnostics

```powershell
dotnet build DroneCam\DroneCam.csproj
dotnet run --project src\DroneCam.Console -- --packet-diagnostic
dotnet run --project src\DroneCam.Console -- --lfs-diagnostic
dotnet run --project src\DroneCam.Console -- --spacemouse-diagnostic
dotnet run --project src\DroneCam.Console -- --control
dotnet run --project tests/DroneCam.Tests
```

## Implemented foundation

- InSim v9 initialization, `TINY_SCP` request and `IS_CPP` packing/unpacking
- Absolute and native car-relative camera flags
- Frame-time based local/world movement, squared dead-zone response, speed modes and roll clamp
- Framed InSim TCP receive path and a safety-first runtime that synchronises before control and reconnects after an LFS failure
- Persistent JSON configuration plus mock and raw-HID SpaceMouse input providers
- Windows desktop UI with status display, emergency stop, free/follow selection, speed choice, levelling and ten rolling presets
- Explicit opt-in live control loop; it synchronises LFS's camera position first and suspends transmissions if the SpaceMouse disconnects

## Live control

1. Start LFS and type `/insim 29999`.
2. Enter the free camera with `Shift+U`.
3. Launch the DroneCam desktop app, select the desired speed/follow settings, then click **Enable camera**.
4. Click **EMERGENCY STOP** at any time. If the SpaceMouse disconnects, camera transmissions are suspended.

`Ctrl+Shift+Space` is also registered as a system-wide emergency stop while DroneCam is open.

## Logs and troubleshooting

Use **Open logs** in the desktop app or inspect `DroneCam\bin\Debug\net6.0-windows\logs\dronecam.log` when running from Visual Studio. The log records HID discovery, TCP/InSim connection attempts, incoming packet types, camera synchronisation, and reconnect errors. **Scan HID** lists every device Windows exposes to the HID reader; a SpaceMouse should normally appear with `VID=0x256F`. It intentionally does not record every 60 Hz camera packet.

## Publish a Windows executable

```powershell
.\publish-win-x64.ps1
```

The output is a single-file framework-dependent executable in `artifacts\publish\win-x64`. For a standalone build that includes the .NET runtime, use:

```powershell
.\publish-win-x64.ps1 -SelfContained
```

## Next stages

Native LFS car-follow is used when enabled. Manual MCI-based following is intentionally not enabled because native `IS_CPP` follow preserves the camera coordinate frame without duplicating LFS telemetry logic.

See [the confirmed protocol notes](docs/insim-camera-protocol.md).
