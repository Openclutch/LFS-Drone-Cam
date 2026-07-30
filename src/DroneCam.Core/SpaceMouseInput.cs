using System;
using System.IO;
using System.Threading;
using System.Collections.Generic;
using HidSharp;

namespace DroneCam.Core
{
    /// <summary>Hardware-independent input seam. A HID provider can be added without changing camera logic.</summary>
    public interface ISpaceMouseInput : IDisposable
    {
        bool IsConnected { get; }
        SpaceMouseState Read();
    }

    /// <summary>Thread-safe source for diagnostics and tests without a physical SpaceMouse.</summary>
    public sealed class MockSpaceMouseInput : ISpaceMouseInput
    {
        private readonly object gate = new object();
        private SpaceMouseState state;
        public bool IsConnected { get; private set; } = true;
        public void SetState(SpaceMouseState value) { lock (gate) state = value; }
        public void SetConnected(bool value) { IsConnected = value; }
        public SpaceMouseState Read() { lock (gate) return state; }
        public void Dispose() { IsConnected = false; }
    }

    /// <summary>
    /// Raw HID provider for 3Dconnexion SpaceMouse devices (USB vendor ID 0x256F).
    /// Older devices send signed 16-bit translation and rotation triples in reports 1 and 2;
    /// newer receivers may provide all six axes together in a 13-byte report 1.
    /// The provider reconnects automatically when a USB or wireless receiver is unplugged.
    /// </summary>
    public sealed class HidSpaceMouseInput : ISpaceMouseInput
    {
        private const int ThreeDConnexionVendorId = 0x256F;
        private const double NormalisationRange = 350.0;
        private readonly object gate = new object();
        private readonly Thread readerThread;
        private volatile bool disposed;
        private SpaceMouseState state;
        private HidStream? stream;
        private bool unavailableLogged;

        public HidSpaceMouseInput()
        {
            readerThread = new Thread(ReadLoop) { IsBackground = true, Name = "DroneCam SpaceMouse HID" };
            readerThread.Start();
        }

        public bool IsConnected { get; private set; }
        public static int LogAvailableHidDevices()
        {
            var count = 0;
            foreach (var device in DeviceList.Local.GetHidDevices())
            {
                count++;
                DroneCamLog.Info(string.Format("HID device: VID=0x{0:X4} PID=0x{1:X4} InputLength={2} Name={3} Path={4}", device.VendorID, device.ProductID, device.GetMaxInputReportLength(), device.GetProductName() ?? "(unnamed)", device.DevicePath));
            }
            DroneCamLog.Info("HID scan complete: " + count + " device(s) exposed to HidSharp.");
            return count;
        }
        public SpaceMouseState Read() { lock (gate) return state; }
        public void Dispose()
        {
            disposed = true;
            CloseStream();
            if (readerThread.IsAlive) readerThread.Join(250);
            IsConnected = false;
        }

        private void ReadLoop()
        {
            while (!disposed)
            {
                try
                {
                    if (stream == null && !TryConnect()) { Thread.Sleep(1000); continue; }
                    var activeStream = stream;
                    if (activeStream == null) continue;
                    var report = new byte[Math.Max(7, activeStream.Device.GetMaxInputReportLength())];
                    var count = activeStream.Read(report, 0, report.Length);
                    if (count > 0) ProcessReport(report, count);
                }
                // HidSharp signals an idle read using TimeoutException when ReadTimeout expires.
                // This leaves the HID stream usable, so keep it open and wait for the next report.
                catch (TimeoutException) { }
                catch (IOException exception) { HandleStreamFailure("HID I/O error", exception); }
                catch (UnauthorizedAccessException exception) { HandleStreamFailure("HID access error", exception); }
                catch (ObjectDisposedException exception) { if (!disposed) HandleStreamFailure("HID stream was disposed", exception); }
            }
        }

        private bool TryConnect()
        {
            foreach (var device in DeviceList.Local.GetHidDevices(ThreeDConnexionVendorId))
            {
                if (!IsMotionInterface(device)) continue;
                HidStream? opened;
                if (!device.TryOpen(out opened) || opened == null) { DroneCamLog.Error(string.Format("Could not open 3Dconnexion HID device PID=0x{0:X4} ({1}).", device.ProductID, device.GetProductName() ?? "unnamed")); continue; }
                opened.ReadTimeout = 250;
                stream = opened;
                IsConnected = true;
                unavailableLogged = false;
                DroneCamLog.Info("3Dconnexion HID device connected.");
                return true;
            }
            IsConnected = false;
            if (!unavailableLogged) { DroneCamLog.Info("No 3Dconnexion HID device found; retrying. Use Scan HID in DroneCam to list what Windows exposes."); unavailableLogged = true; }
            return false;
        }

        // Some SpaceMouse receivers expose separate HID interfaces for motion and buttons.
        // The motion interface always uses report 1; older models also have report 2 for rotation.
        private static bool IsMotionInterface(HidDevice device)
        {
            try
            {
                var descriptor = device.GetRawReportDescriptor();
                return device.GetMaxInputReportLength() >= 7 && HasReportId(descriptor, 1);
            }
            catch (Exception exception)
            {
                DroneCamLog.Error("Could not inspect 3Dconnexion HID report descriptor: " + exception.Message);
                return false;
            }
        }

        private static bool HasReportId(byte[] descriptor, byte reportId)
        {
            for (var index = 0; index < descriptor.Length - 1; index++)
                if (descriptor[index] == 0x85 && descriptor[index + 1] == reportId) return true;
            return false;
        }

        private void ProcessReport(byte[] report, int count)
        {
            if (count < 2) return;
            lock (gate)
            {
                if (report[0] == 1 && count >= 13)
                {
                    // SpaceMouse Wireless receiver C652 uses a different physical-axis
                    // convention to DroneCam/LFS. Normalise it here so the calibration
                    // view and the default camera mapping both use intuitive axes.
                    state = new SpaceMouseState(Axis(report, 1), -Axis(report, 5), Axis(report, 3), Axis(report, 9), -Axis(report, 7), -Axis(report, 11), state.Button1, state.Button2);
                }
                else if (report[0] == 1 && count >= 7)
                    state = new SpaceMouseState(Axis(report, 1), Axis(report, 3), Axis(report, 5), state.Roll, state.Pitch, state.Yaw, state.Button1, state.Button2);
                else if (report[0] == 2 && count >= 7)
                    state = new SpaceMouseState(state.X, state.Y, state.Z, Axis(report, 1), Axis(report, 3), Axis(report, 5), state.Button1, state.Button2);
                else if (report[0] == 3)
                {
                    var buttons = report[1];
                    state = new SpaceMouseState(state.X, state.Y, state.Z, state.Roll, state.Pitch, state.Yaw, (buttons & 1) != 0, (buttons & 2) != 0);
                }
            }
        }

        private static double Axis(byte[] report, int offset)
        {
            var raw = (short)(report[offset] | report[offset + 1] << 8);
            return Math.Max(-1, Math.Min(1, raw / NormalisationRange));
        }

        private void CloseStream()
        {
            var activeStream = stream;
            stream = null;
            var wasConnected = IsConnected;
            IsConnected = false;
            if (activeStream != null || wasConnected) DroneCamLog.Info("3Dconnexion HID device disconnected.");
            if (activeStream != null) activeStream.Dispose();
        }

        private void HandleStreamFailure(string context, Exception exception)
        {
            DroneCamLog.Error(context + "; reconnecting: " + exception.Message);
            CloseStream();
        }
    }
}
