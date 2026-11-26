// Shipping pad: ScpDriverInterface.dll (mogzol v1.1), used the way
// Hoiko's Xbox class uses it (Hoiko.all.cs 6154-6210): one ScpBus,
// PlugIn(4) first, falling back 3 -> 2 -> 1; every input is Buttons +
// GetReport() -> Report(slot, report).
//
// v0.1.3: the v0.1.2 diagnostic form, plus the hardening the real-
// machine logs called for. The connect sequence verifies each fresh
// plug with a neutral report before accepting the slot (a half-
// broken leftover can accept the plug-in and still refuse reports),
// reclaims this app's own previous slot when it refuses with win32
// 87 (the measured signature of a leaked plug), and disconnect is
// guaranteed on every exit path (session finally, a ProcessExit
// net, and the form's close fallback), because a plug that is not
// unplugged stays in the driver and blocks later runs — on the
// first user's machine each leaked run consumed exactly one more
// slot. UnplugAll below backs the GUI's manual cleanup button.
// What the library actually does (mogzol
// source, tag 1.1): the ScpBus constructor opens the bus device at
// once (CreateFile with FILE_SHARE_READ | FILE_SHARE_WRITE — the
// handle is shareable, other processes are not locked out) and throws
// IOException when the device is absent or cannot be opened. PlugIn
// is a single DeviceIoControl (0x2A4000); it returns false exactly
// when the driver refuses, and the P/Invoke is SetLastError=true, so
// the Win32 error captured right after the call is the driver's
// reason. Earlier builds recorded none of this — a failed connect
// produced one generic line and no way to tell a missing driver from
// a refused slot. Here every step lands in the log: the bus-open
// result, the environment (user / elevation), each slot's PlugIn
// result with its Win32 error, the stale-plug cleanup, and the
// Unplug result on disconnect (a silent Unplug failure is how a
// plug leaks into the driver and blocks later runs).
// This file is part of the net48 shipping project only (it needs the
// real ScpDriverInterface.dll reference); tests use NullPad and the
// fake-bus form of ScpConnectSequence.
using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using ScpDriverInterface;

namespace AttaxPpt
{
    public sealed class ScpPad : IPad, IScpBus
    {
        private readonly TextWriter _log;
        private readonly int _previousSlot;  // this app's slot last run (0 = none recorded)
        private ScpBus _bus;                 // created inside Connect, not before
        private X360Controller _controller;
        private int _slot;
        private bool _connected;
        private string _lastDetail = "";
        private int _lastWin32Error;
        private bool _reportFailureLogged;

        public ScpPad(TextWriter log, int previousSlot)
        {
            _log = log;
            _previousSlot = previousSlot;
        }

        // The slot this pad is plugged into (0 while not connected).
        // The session persists it so the next run can recognise its
        // own leftover.
        public int ConnectedSlot { get { return _connected ? _slot : 0; } }

        // Manual cleanup for the GUI button: open the bus without
        // plugging anything and unplug every slot. Foreign pads are
        // removed too — that is the point of the button, and why it
        // only runs on an explicit press.
        public static void UnplugAll(TextWriter log)
        {
            var pad = new ScpPad(log, 0);
            try
            {
                pad._bus = new ScpBus();
            }
            catch (Exception ex)
            {
                log.WriteLine("[pad] cleanup: scp bus open failed: " + ex.GetType().Name + ": " + ex.Message);
                return;
            }
            ScpCleanup.UnplugAll(pad, log);
        }

        public bool Connect()
        {
            LogEnvironment();
            try
            {
                _bus = new ScpBus();
                _controller = new X360Controller();
            }
            catch (Exception ex)
            {
                // The library's two IOException messages separate the
                // cases: "SCP Virtual Bus Device not found" (driver
                // absent) vs "Unable to get SCP Virtual Bus Device
                // handle" (device present, open refused).
                _log.WriteLine("[pad] scp bus open failed: " + ex.GetType().Name + ": " + ex.Message);
                return false;
            }
            _log.WriteLine("[pad] scp bus opened");
            int slot = ScpConnectSequence.Connect(this, _log, _previousSlot);
            if (slot == 0) return false;
            _slot = slot;
            _connected = true;
            Set(PadButtons.None);
            return true;
        }

        public void Disconnect()
        {
            if (_connected)
            {
                bool ok = ((IScpBus)this).Unplug(_slot);
                _log.WriteLine("[pad] disconnect: unplug slot " + _slot + " -> "
                    + (ok ? "ok" : "failed") + (ok ? "" : DetailSuffix()));
                _connected = false;
            }
        }

        public void Set(PadButtons buttons)
        {
            if (!_connected) throw new InvalidOperationException("pad not connected");
            _controller.Buttons = (X360Buttons)(int)buttons;
            bool ok = _bus.Report(_slot, _controller.GetReport());
            if (!ok && !_reportFailureLogged)
            {
                // Report runs at play speed; log only the first failure
                // (with its Win32 error) instead of flooding the log.
                _reportFailureLogged = true;
                _log.WriteLine("[pad] report failed (first occurrence): " + Win32Detail(Marshal.GetLastWin32Error()));
            }
        }

        public void Release()
        {
            if (_connected && _controller.Buttons != X360Buttons.None)
                Set(PadButtons.None);
        }

        // ---- IScpBus: the real bus, guarded. Never throws; a failure
        // leaves its reason in LastDetail (the exception, or the Win32
        // error read immediately after the library's SetLastError
        // P/Invoke returns). ----

        bool IScpBus.PlugIn(int slot) { return Guarded(() => _bus.PlugIn(slot)); }

        bool IScpBus.Unplug(int slot) { return Guarded(() => _bus.Unplug(slot)); }

        bool IScpBus.Report(int slot)
        {
            // A throwaway controller: the session's own controller is
            // only bound once the sequence has settled on a slot.
            return Guarded(() =>
            {
                var probe = new X360Controller();
                probe.Buttons = X360Buttons.None;
                return _bus.Report(slot, probe.GetReport());
            });
        }

        string IScpBus.LastDetail { get { return _lastDetail; } }

        int IScpBus.LastWin32Error { get { return _lastWin32Error; } }

        private bool Guarded(Func<bool> op)
        {
            try
            {
                bool ok = op();
                // Capture the error immediately: the library's
                // P/Invoke is SetLastError=true, so this is the
                // driver's own reason for a refusal.
                _lastWin32Error = ok ? 0 : Marshal.GetLastWin32Error();
                _lastDetail = ok ? "" : Win32Detail(_lastWin32Error);
                return ok;
            }
            catch (Exception ex)
            {
                _lastWin32Error = 0;
                _lastDetail = ex.GetType().Name + ": " + ex.Message;
                return false;
            }
        }

        private string DetailSuffix()
        {
            return string.IsNullOrEmpty(_lastDetail) ? "" : " (" + _lastDetail + ")";
        }

        private static string Win32Detail(int err)
        {
            string message;
            try { message = new Win32Exception(err).Message; }
            catch { message = "unknown error"; }
            return "win32 " + err + " (" + message + ")";
        }

        private void LogEnvironment()
        {
            try
            {
                var identity = WindowsIdentity.GetCurrent();
                var principal = new WindowsPrincipal(identity);
                bool admin = principal.IsInRole(WindowsBuiltInRole.Administrator);
                _log.WriteLine("[pad] scp connect: user=" + identity.Name
                    + " elevated=" + admin
                    + " process=" + (Environment.Is64BitProcess ? "x64" : "x86")
                    + " os=" + (Environment.Is64BitOperatingSystem ? "x64" : "x86"));
            }
            catch (Exception ex)
            {
                _log.WriteLine("[pad] scp connect: (environment probe failed: " + ex.Message + ")");
            }
        }
    }
}
