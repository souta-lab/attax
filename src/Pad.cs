// Pad output seam. The shipping implementation (ScpPad, in the net48
// project only) talks to ScpDriverInterface.dll exactly like Hoiko's
// Xbox class: ScpBus.PlugIn(4) with 3/2/1 fallback, X360Controller
// Buttons + GetReport() -> ScpBus.Report(slot, report).
// NullPad logs instead of reporting, for --dry-run and tests.
using System;
using System.IO;
using System.Threading;

namespace AttaxPpt
{
    // X360 button bits — identical numbering to ScpDriverInterface.X360Buttons
    // (see the API surface transcribed in tools/hoiko-oracle/ScpDriverStub.cs).
    [Flags]
    public enum PadButtons
    {
        None = 0,
        Up = 1,
        Down = 2,
        Left = 4,
        Right = 8,
        Start = 0x10,
        Back = 0x20,
        LeftStick = 0x40,
        RightStick = 0x80,
        LeftBumper = 0x100,
        RightBumper = 0x200,
        Logo = 0x400,
        A = 0x1000,
        B = 0x2000,
        X = 0x4000,
        Y = 0x8000,
    }

    public interface IPad
    {
        bool Connect();          // plug the virtual controller in
        void Disconnect();       // unplug
        void Set(PadButtons buttons); // one report with exactly these buttons
        void Release();          // report None if anything is held
    }

    public static class PadMapping
    {
        public static PadButtons For(PadCommand cmd)
        {
            switch (cmd)
            {
                case PadCommand.Hold: return PadButtons.LeftBumper;
                case PadCommand.RotateCw: return PadButtons.B;
                case PadCommand.RotateCcw: return PadButtons.A;
                case PadCommand.MoveLeft: return PadButtons.Left;
                case PadCommand.MoveRight: return PadButtons.Right;
                case PadCommand.HardDrop: return PadButtons.Up;
                default: return PadButtons.None;
            }
        }
    }

    // Thread-safe pad facade: every report — the executor's automatic
    // play and the GUI's manual pad panel alike — passes through one
    // gate, so the two can never interleave on the wire. A manual tap is
    // a single operation under the gate (press -> brief hold -> release):
    // no automatic report can land inside it, and it cannot tear an
    // automatic report pair apart. The executor's own press is confirmed
    // by memory read-back and its watchdog re-plans on a clobbered step,
    // so a tap that lands between an automatic press and its release is
    // a lost step at worst, never a corrupt report stream.
    public sealed class SynchronizedPad : IPad
    {
        private readonly IPad _inner;
        private readonly object _gate = new object();
        // Disconnect is exactly-once per successful Connect: several
        // exit paths (the session's finally, the form's close
        // fallback, the ProcessExit net) can all fire for one
        // shutdown, and the inner pad must still see a single
        // Disconnect. Starts "done" so a Disconnect before any
        // Connect (or after a failed one) is a no-op.
        private bool _disconnectDone = true;

        public SynchronizedPad(IPad inner) { _inner = inner; }

        public bool Connect()
        {
            lock (_gate)
            {
                bool ok = _inner.Connect();
                if (ok) _disconnectDone = false;
                return ok;
            }
        }

        public void Disconnect()
        {
            lock (_gate)
            {
                if (_disconnectDone) return;
                _disconnectDone = true;
                _inner.Disconnect();
            }
        }
        public void Set(PadButtons buttons) { lock (_gate) { _inner.Set(buttons); } }
        public void Release() { lock (_gate) { _inner.Release(); } }

        // One manual tap: exactly these buttons, held briefly, then an
        // all-None report — atomically under the same gate.
        public void Tap(PadButtons buttons, int holdMs)
        {
            lock (_gate)
            {
                _inner.Set(buttons);
                if (holdMs > 0) Thread.Sleep(holdMs);
                _inner.Set(PadButtons.None);
            }
        }
    }

    // The bus operations ScpPad needs, abstracted so the connect
    // sequence can be verified offline with a fake bus. Implementations
    // never throw: a failed operation returns false and describes
    // itself in LastDetail ("" when the last operation succeeded).
    public interface IScpBus
    {
        bool PlugIn(int slot);
        bool Unplug(int slot);
        // One neutral (no buttons) report on an already-plugged slot.
        // A plug the driver accepted but that refuses reports is a
        // half-broken leftover, not a usable controller.
        bool Report(int slot);
        string LastDetail { get; }
        // Win32 error code of the last failed operation (0 when the
        // last operation succeeded or failed without one). The connect
        // sequence matches on 87 (ERROR_INVALID_PARAMETER — what the
        // driver returns for a PlugIn on an already-plugged slot,
        // measured on a real machine).
        int LastWin32Error { get; }
    }

    // How an SCP controller gets plugged in: try slots 4 -> 3 -> 2 -> 1
    // (Hoiko's order). A plug-in is only accepted once a neutral report
    // goes through on the slot: a leftover in a half-broken state can
    // accept the plug-in yet refuse every report, and playing on such a
    // slot would look like a dead controller. A slot that fails the
    // report check is unplugged on the spot and the next slot is tried.
    // Plugged child devices are state of the ScpVBus driver, not of
    // the process that plugged them: they survive that process and are
    // cleared only by an Unplug IOCTL or a reboot. A plug leaked by a
    // crashed or killed run therefore makes its slot refuse every
    // later PlugIn with win32 87 (ERROR_INVALID_PARAMETER, measured on
    // a real machine: each leaked run consumed exactly one more slot).
    // Two recoveries, in order of how sure we are whose plug it is:
    // (1) the slot this app itself used last run (persisted in the
    // ini) refusing with 87 is treated as its own leftover — unplug
    // just that slot and retry it. Foreign slots are never guessed
    // at: another app's live pad refuses with the same 87.
    // (2) when every slot refuses, clear all four slots once and
    // retry. That path is only reached when no slot could be plugged
    // at all; a healthy foreign pad (Hoiko holds one slot, the rest
    // would have plugged) never triggers it.
    // Every step is logged: the per-slot results and the bus's own
    // error detail are the diagnostic record for a failed connect.
    public static class ScpConnectSequence
    {
        // ERROR_INVALID_PARAMETER: the driver's answer to a PlugIn on
        // a slot that is already plugged.
        public const int ErrorInvalidParameter = 87;

        public static int Connect(IScpBus bus, TextWriter log)
        {
            return Connect(bus, log, 0);
        }

        public static int Connect(IScpBus bus, TextWriter log, int previousSlot)
        {
            int slot = TryAll(bus, log, "plug-in", previousSlot);
            if (slot != 0) return slot;
            log.WriteLine("[pad] all slots failed; clearing possibly stale plugs (unplug 4..1) and retrying once");
            for (int n = 4; n >= 1; n--)
            {
                bool ok = bus.Unplug(n);
                log.WriteLine("[pad] unplug slot " + n + " -> " + (ok ? "ok" : "failed") + (ok ? "" : Detail(bus)));
            }
            return TryAll(bus, log, "plug-in retry", previousSlot);
        }

        private static int TryAll(IScpBus bus, TextWriter log, string phase, int previousSlot)
        {
            for (int n = 4; n >= 1; n--)
            {
                bool ok = bus.PlugIn(n);
                log.WriteLine("[pad] " + phase + " slot " + n + " -> " + (ok ? "ok" : "failed") + (ok ? "" : Detail(bus)));
                if (!ok && n == previousSlot && bus.LastWin32Error == ErrorInvalidParameter)
                {
                    // This app's own slot from last run, still plugged:
                    // its own leftover. Unplug only that slot and
                    // retry it once.
                    log.WriteLine("[pad] slot " + n + " was this app's slot last run and refuses with win32 87; treating as its own leftover");
                    bool un = bus.Unplug(n);
                    log.WriteLine("[pad] unplug own slot " + n + " -> " + (un ? "ok" : "failed") + (un ? "" : Detail(bus)));
                    if (un)
                    {
                        ok = bus.PlugIn(n);
                        log.WriteLine("[pad] " + phase + " own slot " + n + " retry -> " + (ok ? "ok" : "failed") + (ok ? "" : Detail(bus)));
                    }
                }
                if (!ok) continue;
                bool verified = bus.Report(n);
                log.WriteLine("[pad] verify slot " + n + " (neutral report) -> " + (verified ? "ok" : "failed") + (verified ? "" : Detail(bus)));
                if (verified) return n;
                bool un2 = bus.Unplug(n);
                log.WriteLine("[pad] slot " + n + " plugged but refuses reports; treating as stale: unplug -> "
                    + (un2 ? "ok" : "failed") + (un2 ? "" : Detail(bus)));
            }
            return 0;
        }

        private static string Detail(IScpBus bus)
        {
            string d = bus.LastDetail;
            return string.IsNullOrEmpty(d) ? "" : " (" + d + ")";
        }
    }

    // Manual cleanup behind the GUI's "Clean up leftover controllers"
    // button: unplug every slot, 4 -> 1, and log each result. This is
    // the one place foreign pads are unplugged too — it exists
    // because leftover plugs can also disturb the game's controller
    // order (a pad plugged behind several ghosts may never reach the
    // seat it should play), so a user who is about to set up a match
    // needs a way to start from an empty bus. It only ever runs on an
    // explicit button press, never automatically.
    public static class ScpCleanup
    {
        // ERROR_NOT_FOUND: the driver's answer to an Unplug on a slot
        // that holds nothing — a normal outcome here, not a failure.
        public const int ErrorNotFound = 1168;

        public static void UnplugAll(IScpBus bus, TextWriter log)
        {
            log.WriteLine("[pad] cleanup: unplugging all slots 4..1 (controllers plugged by other apps are removed too)");
            for (int n = 4; n >= 1; n--)
            {
                bool ok = bus.Unplug(n);
                if (ok)
                    log.WriteLine("[pad] cleanup: unplug slot " + n + " -> ok");
                else if (bus.LastWin32Error == ErrorNotFound)
                    log.WriteLine("[pad] cleanup: unplug slot " + n + " -> nothing plugged");
                else
                    log.WriteLine("[pad] cleanup: unplug slot " + n + " -> failed" + Detail(bus));
            }
        }

        private static string Detail(IScpBus bus)
        {
            string d = bus.LastDetail;
            return string.IsNullOrEmpty(d) ? "" : " (" + d + ")";
        }
    }

    public sealed class NullPad : IPad
    {
        private readonly TextWriter _log;
        private PadButtons _held = PadButtons.None;
        public int ReportCount;

        public NullPad(TextWriter log) { _log = log; }

        public bool Connect() { _log.WriteLine("[pad] (dry-run) plug in"); return true; }
        public void Disconnect() { _log.WriteLine("[pad] (dry-run) unplug"); }

        public void Set(PadButtons buttons)
        {
            _held = buttons;
            ReportCount++;
            _log.WriteLine("[pad] report " + buttons);
        }

        public void Release()
        {
            if (_held != PadButtons.None) Set(PadButtons.None);
        }
    }
}
