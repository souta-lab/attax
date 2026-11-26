// Session wiring for the adapter: options (ini + command line) and the
// attach -> probe / pad -> brain -> turn-loop flow. Program.cs (console)
// and MainForm.cs (GUI) both drive an AdapterSession; the flow itself —
// wait for the game, plug the pad in, start pfserve, run the loop,
// clean up in the same order — is the one the console entry has always
// run (see DESIGN-PPT-ADAPTER-2026-11-25.md).
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace AttaxPpt
{
    public static class SessionOptions
    {
        public static Dictionary<string, string> Load(string[] args)
        {
            var opts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string ini = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "attax-ppt.ini");
            if (File.Exists(ini))
            {
                foreach (var raw in File.ReadAllLines(ini))
                {
                    var line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#") || line.StartsWith(";")) continue;
                    int eq = line.IndexOf('=');
                    if (eq > 0) opts[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
                }
            }
            if (args != null)
            {
                for (int i = 0; i < args.Length; i++)
                {
                    if (!args[i].StartsWith("--")) continue;
                    string key = args[i].Substring(2);
                    if (i + 1 < args.Length && !args[i + 1].StartsWith("--"))
                        opts[key] = args[++i];
                    else
                        opts[key] = "true";
                }
            }
            return opts;
        }

        public static string Get(Dictionary<string, string> opts, string key, string fallback)
        {
            string v;
            return opts.TryGetValue(key, out v) ? v : fallback;
        }

        public static bool Has(Dictionary<string, string> opts, string key)
        {
            return opts.ContainsKey(key);
        }

        // Persist the player's choices back to attax-ppt.ini (the GUI saves
        // on Start so console runs inherit them). Only the known player
        // keys are written, plus padslot when a run recorded one: the
        // bus slot this app plugged into, so the next run can tell its
        // own leftover from another app's live controller.
        public static void SavePlayerSettings(Dictionary<string, string> opts)
        {
            string ini = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "attax-ppt.ini");
            var lines = new System.Collections.Generic.List<string>
            {
                "# AttaxPpt settings (command-line flags override these)",
                "player=" + Get(opts, "player", "1"),
                "game=" + Get(opts, "game", "ppt"),
                "speed=" + Get(opts, "speed", "25"),
                "viewnext=" + Get(opts, "viewnext", "12"),
                "profile=" + Get(opts, "profile", "guideline"),
            };
            string padSlot;
            if (opts.TryGetValue("padslot", out padSlot)) lines.Add("padslot=" + padSlot);
            File.WriteAllLines(ini, lines.ToArray());
        }
    }

    public sealed class AdapterSession
    {
        private readonly Dictionary<string, string> _opts;
        private readonly TextWriter _log;
        private readonly Action<string> _status;   // may be null (console)
        private readonly bool _waitForever;
        private volatile bool _stopRequested;
        private TurnLoop _loop;
        private volatile SynchronizedPad _pad;   // owned from just before Connect() on, so the exit nets can always reach it
        private volatile bool _padLive;          // true only while the pad is plugged in and manual taps are safe

        // How long a manual pad-panel tap holds its button (ms): long
        // enough for the game's menu polling to see it, short enough to
        // feel like a click.
        public const int ManualHoldMs = 150;

        public AdapterSession(Dictionary<string, string> opts, TextWriter log,
                              Action<string> status, bool waitForever)
        {
            _opts = opts;
            _log = log;
            _status = status;
            _waitForever = waitForever;
            // Last-resort net: a plugged controller is driver state and
            // survives the process, so an exit that skips Run()'s
            // finally (console window closed, abrupt termination)
            // would leak the plug and block every later run. ProcessExit
            // still fires on those paths; unplug from there too.
            AppDomain.CurrentDomain.ProcessExit += (s, e) => ForceDisconnectPad();
        }

        // Unplug the pad from outside the session thread. Goes through
        // the same SynchronizedPad gate as live reports, and ScpPad's
        // Disconnect is a no-op once it has run, so calling this after
        // a normal stop changes nothing. For the GUI's close path,
        // when the worker does not stop in time.
        public void ForceDisconnectPad()
        {
            var pad = _pad;
            _padLive = false;
            if (pad == null) return;
            try
            {
                pad.Disconnect();
            }
            catch (Exception ex)
            {
                try { _log.WriteLine("[pad] force disconnect failed: " + ex.Message); }
                catch { /* the log itself may already be gone on exit paths */ }
            }
        }

        public int TurnsPlayed { get { return _loop != null ? _loop.TurnsPlayed : 0; } }
        public int GiveUps { get { return _loop != null ? _loop.GiveUps : 0; } }

        // True while a pad is plugged in and manual taps can be sent
        // (menus, character select — anywhere the bot itself is idle).
        public bool ManualPadAvailable { get { return _padLive && _pad != null; } }

        // One manual tap from the GUI's pad panel, through the same
        // SynchronizedPad gate the automatic play reports through.
        // Returns false when no pad is live (not started / probing).
        public bool ManualPress(PadButtons buttons)
        {
            var pad = _pad;
            if (!_padLive || pad == null) return false;
            pad.Tap(buttons, ManualHoldMs);
            return true;
        }

        public void RequestStop()
        {
            _stopRequested = true;
            if (_loop != null) _loop.StopRequested = true;
        }

        private void Status(string phase)
        {
            if (_status != null) _status(phase);
        }

        // Every exit path out of Run() ends with exactly one of these:
        // a [session] stopped line in the log and the reason on the
        // status line. A session that just goes quiet is
        // indistinguishable from a crash in a pasted log tail.
        private void EndReason(string reason)
        {
            _log.WriteLine("[session] stopped: " + reason);
            Status("Stopped — " + reason);
        }

        private PptProfile Profile()
        {
            return SessionOptions.Get(_opts, "game", "ppt") == "ppt2"
                ? (PptProfile)new Ppt2Profile() : new Ppt1Profile();
        }

        private int PlayerIndex()
        {
            return int.Parse(SessionOptions.Get(_opts, "player", "1")) - 1;
        }

        // Attach to the game process. Returns false on timeout / stop.
        private bool Attach(PptProfile profile, Win32MemoryReader mem)
        {
            Status("Waiting for " + profile.ProcessName + " ...");
            _log.WriteLine("AttaxPpt: waiting for " + profile.ProcessName + " ...");
            var deadline = DateTime.UtcNow.AddSeconds(120);
            while (!mem.CheckProcess())
            {
                if (_stopRequested) return false;
                if (!_waitForever && DateTime.UtcNow > deadline)
                {
                    _log.WriteLine("game process not found (is PPT running?)");
                    Status("Game not found");
                    return false;
                }
                Thread.Sleep(500);
            }
            _log.WriteLine("attached. base=0x" + mem.BaseAddress.ToString("X"));
            Status("Attached to " + profile.ProcessName);
            return true;
        }

        private void DumpSnapshots(PptProfile profile, Win32MemoryReader mem)
        {
            int player = PlayerIndex();
            int viewNext = int.Parse(SessionOptions.Get(_opts, "viewnext", "12"));
            for (int i = 0; i < 3; i++)
            {
                var s = SnapshotReader.Read(profile, mem, player, viewNext);
                _log.WriteLine("--- snapshot " + i + " (frames=" + s.MatchFrames + ", gameState=" + s.GameState + ")");
                for (int r = 19; r >= 0; r--)
                {
                    var line = new char[10];
                    for (int c = 0; c < 10; c++) line[c] = s.Board[c, r] ? '#' : '.';
                    _log.WriteLine("  |" + new string(line) + "|");
                }
                var next = "";
                for (int k = 0; k < s.NextKnown; k++) next += KindMap.Name(s.Next[k]) + " ";
                _log.WriteLine("  next: " + next);
                _log.WriteLine("  hold: " + KindMap.Name(s.Hold)
                    + "  combo: " + s.Combo + "  btb: " + s.BtB
                    + "  comingGarbage: " + s.ComingGarbage
                    + "  overheadGarbage: " + s.OverheadGarbage);
                _log.WriteLine("  piece: x=" + s.Piece.X + " y=" + s.Piece.Y
                    + " ghostY=" + s.Piece.GhostY + " rot=" + s.Piece.Rotation
                    + " lock=" + s.Piece.LockDown);
                if (_stopRequested) break;
                Thread.Sleep(1000);
            }
            Status("Probe done");
        }

        public int RunProbe()
        {
            PptProfile profile = Profile();
            var mem = new Win32MemoryReader(profile.ProcessName);
            if (!Attach(profile, mem)) return _stopRequested ? 0 : 2;
            DumpSnapshots(profile, mem);
            return 0;
        }

        public int Run()
        {
            int player = PlayerIndex();
            int speed = int.Parse(SessionOptions.Get(_opts, "speed", "25"));
            int viewNext = int.Parse(SessionOptions.Get(_opts, "viewnext", "12"));
            int confirmTimeout = int.Parse(SessionOptions.Get(_opts, "confirm-timeout", "2000"));
            bool dryRun = SessionOptions.Has(_opts, "dry-run");
            string dir = AppDomain.CurrentDomain.BaseDirectory;

            PptProfile profile = Profile();
            var mem = new Win32MemoryReader(profile.ProcessName);
            if (!Attach(profile, mem))
            {
                EndReason(_stopRequested ? "user requested stop. turns=0 give-ups=0" : "game not found");
                return _stopRequested ? 0 : 2;
            }
            if (SessionOptions.Has(_opts, "probe"))
            {
                DumpSnapshots(profile, mem);
                return 0;
            }

            // All pad traffic — automatic play and the GUI's manual pad
            // panel — goes through one SynchronizedPad gate. The slot
            // this app used last run (persisted in the ini) goes to the
            // pad so the connect sequence can reclaim its own leftover
            // without ever guessing at another app's controller.
            int previousSlot;
            if (!int.TryParse(SessionOptions.Get(_opts, "padslot", "0"), out previousSlot)
                || previousSlot < 0 || previousSlot > 4)
                previousSlot = 0;
            var scpPad = dryRun ? null : new ScpPad(_log, previousSlot);
            var syncPad = new SynchronizedPad(dryRun ? (IPad)new NullPad(_log) : scpPad);
            IPad pad = syncPad;
            // Own the pad before connecting: from here on, every exit
            // path (the finally below, the form's close fallback, the
            // ProcessExit net) can reach it and unplug. A plug that
            // outlives the process stays in the driver and eats one
            // bus slot per leaked run.
            _pad = syncPad;
            if (!pad.Connect())
            {
                _pad = null;
                _log.WriteLine("could not plug in the virtual controller (the [pad] lines above hold the per-slot results and error details)");
                EndReason("controller failed");
                return 3;
            }
            _padLive = true;
            _log.WriteLine("virtual controller plugged in.");
            Status("Controller plugged in");
            if (scpPad != null && scpPad.ConnectedSlot > 0)
            {
                _opts["padslot"] = scpPad.ConnectedSlot.ToString();
                try { SessionOptions.SavePlayerSettings(_opts); }
                catch (Exception ex) { _log.WriteLine("[pad] could not save attax-ppt.ini: " + ex.Message); }
            }

            // Everything after the plug is inside the try: a failure
            // while starting the brain or building the loop must
            // unplug just like a failure inside the loop does.
            RestartingBrain brain = null;
            TurnLoop loop = null;
            try
            {
                string pfserveExe = SessionOptions.Get(_opts, "pfserve", Path.Combine(dir, "pfserve.exe"));
                string spvPath = SessionOptions.Get(_opts, "spv", Path.Combine(dir, "pfl_r15_serve.spv"));
                string tablesPath = SessionOptions.Get(_opts, "tables", Path.Combine(dir, "tables.bin"));
                string gpuProfile = SessionOptions.Get(_opts, "profile", "guideline");
                string gpuDevice = _opts.ContainsKey("gpu") ? _opts["gpu"] : null;
                var client = new PfServeClient(pfserveExe, spvPath, tablesPath, gpuProfile, gpuDevice);
                _log.WriteLine("brain ready: " + client.DeviceBanner);
                Status("Playing — " + client.DeviceBanner);
                brain = new RestartingBrain(client,
                    () => new PfServeClient(pfserveExe, spvPath, tablesPath, gpuProfile, gpuDevice),
                    _log, s => Status(s));

                var executor = new Executor(profile, mem, player, pad, speed, confirmTimeout);
                executor.Log = _log;
                loop = new TurnLoop(profile, mem, player, brain, executor, viewNext, _log);
                loop.StatusCallback = _status;
                loop.MaxTurns = int.Parse(SessionOptions.Get(_opts, "turns", "0"));
                _loop = loop;
                if (_stopRequested) loop.StopRequested = true;
                loop.Run();
            }
            catch (Exception ex)
            {
                _log.WriteLine("fatal: " + ex.Message);
                EndReason("error: " + ex.Message);
                return 1;
            }
            finally
            {
                _pad = null;
                _padLive = false;
                pad.Release();
                pad.Disconnect();
                if (brain != null) brain.Dispose();
            }
            _log.WriteLine("done. turns played: " + loop.TurnsPlayed
                + (loop.GiveUps > 0 ? " (give-ups: " + loop.GiveUps + ")" : ""));
            EndReason((_stopRequested ? "user requested stop" : "finished")
                + ". turns=" + loop.TurnsPlayed + " give-ups=" + loop.GiveUps);
            return 0;
        }
    }
}
