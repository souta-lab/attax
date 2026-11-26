// Closed-loop pad executor: the Attax counterpart of Hoiko's
// PPT2AI.OperateController + InputButton + WaitForMovement
// (Hoiko.all.cs 2735-3130).
//
// Hoiko's rules, kept:
//  - Commands are metered by the game's match-frame counter: each new
//    frame adds (speed + 1) to an accumulator; a command may fire when
//    the accumulator reaches 100. Default speed = 25 (Hoiko's shipped
//    config), i.e. one command roughly every 4 frames.
//  - A press is HELD until a memory read-back confirms its effect, then
//    released with an all-None report. No blind DAS/ARR timing anywhere.
//
// Deliberate deviations (design memo §5): Hoiko waits forever for a
// confirmation; we add a watchdog — on timeout the pad is released and
// the turn loop re-plans from the live board. Hoiko also confirms every
// single step; we confirm every step AND run a final verify-and-correct
// loop against the plan's target (rotation, anchor x) before dropping,
// which absorbs wall-kick displacement.
using System;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace AttaxPpt
{
    public enum ExecResult
    {
        Done,        // hard drop confirmed by the lockdown byte
        TimedOut,    // a confirmation never arrived; pad released
        LockedEarly, // the piece locked on its own mid-plan (gravity)
    }

    public sealed class ExecContext
    {
        public bool HoldUsed; // set once a hold press is confirmed this piece
    }

    public sealed class Executor
    {
        private readonly PptProfile _profile;
        private readonly IMemoryReader _mem;
        private readonly int _player;
        private readonly IPad _pad;
        private readonly int _speed;
        private readonly int _confirmTimeoutMs;
        private int _lastFrame = -1;
        private int _acc;

        // Step-timeout diagnostics go here when set (Session wires the
        // session log). May be null.
        public TextWriter Log;

        // Absolute ceiling for one Gate() call (ms). The 3 s stall
        // escape below only fires when the frame counter is perfectly
        // still; a counter that keeps CHANGING without ever increasing
        // (a degraded pointer read, e.g. a decaying timer value) restarts
        // the stall timer on every read and never feeds the accumulator,
        // so without this ceiling Gate() blocked forever and silently
        // (anya's v0.1.4 live log ends exactly there). Tests may lower
        // it; production keeps the default.
        public int GateDeadlineMs = 10000;

        public Executor(PptProfile profile, IMemoryReader mem, int player, IPad pad, int speed, int confirmTimeoutMs)
        {
            _profile = profile;
            _mem = mem;
            _player = player;
            _pad = pad;
            _speed = speed;
            _confirmTimeoutMs = confirmTimeoutMs;
        }

        private PieceState Piece() { return _profile.GetPieceState(_mem, _player); }

        // Frame gate (Hoiko OperateController): wait until the accumulator
        // permits the next command. If the frame counter stops advancing
        // (pause/menu), proceed after 3 s rather than deadlocking. The
        // whole gate is also capped by GateDeadlineMs: a counter that
        // changes without increasing defeats the stall escape, so on the
        // deadline the accumulator is reset, a line is logged, and the
        // command proceeds anyway.
        private void Gate()
        {
            var sw = Stopwatch.StartNew();
            var total = Stopwatch.StartNew();
            int lastSeen = _profile.GetMatchFrames(_mem);
            while (true)
            {
                if (total.ElapsedMilliseconds > GateDeadlineMs)
                {
                    _acc = 0;
                    if (Log != null)
                        Log.WriteLine("[exec] gate deadline exceeded after "
                            + total.ElapsedMilliseconds + " ms; proceeding");
                    return;
                }
                int f = _profile.GetMatchFrames(_mem);
                if (f != lastSeen)
                {
                    lastSeen = f;
                    sw.Restart();
                    if (_lastFrame >= 0 && f > _lastFrame) _acc += _speed + 1;
                    _lastFrame = f;
                    if (_acc >= 100) { _acc = 0; return; }
                }
                if (sw.ElapsedMilliseconds > 3000) { _acc = 0; return; }
                Thread.Sleep(1);
            }
        }

        // Wait until the falling piece sits at spawn (game X byte == 4,
        // Hoiko OperateController's entry condition) and no start
        // animation is running. False on timeout.
        public bool WaitForSpawn(int timeoutMs)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                if (!_profile.GetStartAnimation(_mem))
                {
                    var st = Piece();
                    if (st.X == 4 && st.LockDown == 0) return true;
                }
                Thread.Sleep(5);
            }
            return false;
        }

        private bool Step(PadCommand cmd, string name, Func<bool> confirm)
        {
            Gate();
            int xBefore = Piece().X;
            _pad.Set(PadMapping.For(cmd));
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < _confirmTimeoutMs)
            {
                if (confirm()) { _pad.Release(); return true; }
                Thread.Sleep(1);
            }
            _pad.Release();
            if (Log != null)
            {
                var st = Piece();
                Log.WriteLine("[exec] step timeout: " + name
                    + " xBefore=" + xBefore + " xNow=" + st.X
                    + " rot=" + st.Rotation + " lock=" + st.LockDown);
            }
            return false;
        }

        private bool StepMove(bool right)
        {
            int x0 = Piece().X;
            return Step(right ? PadCommand.MoveRight : PadCommand.MoveLeft,
                        right ? "MoveRight" : "MoveLeft",
                        () => Piece().X != x0);
        }

        private bool StepRotate(bool cw)
        {
            int target = (Piece().Rotation + (cw ? 1 : 3)) & 3;
            return Step(cw ? PadCommand.RotateCw : PadCommand.RotateCcw,
                        cw ? "RotateCw" : "RotateCcw",
                        () => Piece().Rotation == target);
        }

        // Absolute-target driving: the plan's spawn-relative command
        // list is NOT replayed step by step. Counting steps from spawn
        // (anchor 3) can never succeed for a piece that is not at spawn
        // — a re-plan after a timeout, a piece displaced by a wall
        // kick — which is exactly where the old executor burned all 3
        // attempts. Instead the live piece is driven to the plan's
        // absolute target (rotation, anchor x) and dropped, the same
        // shape the old verify-and-correct loop already used.
        //
        // A move step the game refuses with zero X change is a stable
        // edge (wall / collision), not a failure: the piece is as far
        // as it can go (e.g. an O piece whose target anchor -1 would
        // need byte 0), so execution accepts the position and drops.
        public ExecResult Execute(Plan plan, ExecContext ctx)
        {
            if (plan.UseHold)
            {
                int h0 = _profile.GetHold(_mem, _player);
                bool held = Step(PadCommand.Hold, "Hold", () => _profile.GetHold(_mem, _player) != h0);
                if (Piece().LockDown == 1) return ExecResult.LockedEarly;
                if (!held) return ExecResult.TimedOut;
                ctx.HoldUsed = true;
            }

            var rot = DriveRotation(plan.TargetRotation);
            if (rot != ExecResult.Done) return rot;

            bool reached;
            var mv = DriveToX(plan.TargetX, out reached);
            if (mv != ExecResult.Done) return mv;

            if (!plan.Commands.Contains(PadCommand.HardDrop)) return ExecResult.Done; // plan without a drop (not expected)
            bool dropped = Step(PadCommand.HardDrop, "HardDrop", () => Piece().LockDown == 1);
            return dropped ? ExecResult.Done : ExecResult.TimedOut;
        }

        private ExecResult DriveRotation(int target)
        {
            for (int i = 0; i < 8; i++)
            {
                var st = Piece();
                if (st.LockDown == 1) return ExecResult.LockedEarly;
                if (st.Rotation == target) return ExecResult.Done;
                int cwDist = (target - st.Rotation + 4) & 3;
                if (!StepRotate(cwDist <= 2))
                {
                    if (Piece().LockDown == 1) return ExecResult.LockedEarly;
                    return ExecResult.TimedOut;
                }
            }
            var last = Piece();
            if (last.LockDown == 1) return ExecResult.LockedEarly;
            return last.Rotation == target ? ExecResult.Done : ExecResult.TimedOut;
        }

        private ExecResult DriveToX(int targetAnchor, out bool reachedTarget)
        {
            reachedTarget = false;
            for (int i = 0; i < 24; i++)
            {
                var st = Piece();
                if (st.LockDown == 1) return ExecResult.LockedEarly;
                int anchor = st.X - 1; // game byte = anchor + 1 (design memo §4.3)
                if (anchor == targetAnchor) { reachedTarget = true; return ExecResult.Done; }
                int xBefore = st.X;
                bool ok = StepMove(anchor < targetAnchor);
                if (Piece().LockDown == 1) return ExecResult.LockedEarly;
                if (!ok)
                {
                    if (Piece().X == xBefore)
                    {
                        // Refused with zero movement: a stable edge.
                        if (Log != null)
                            Log.WriteLine("[exec] move toward anchor x=" + targetAnchor
                                + " refused at byte " + xBefore + " (anchor " + (xBefore - 1)
                                + "); accepting stable edge");
                        return ExecResult.Done;
                    }
                    return ExecResult.TimedOut;
                }
            }
            var last = Piece();
            if (last.LockDown == 1) return ExecResult.LockedEarly;
            reachedTarget = (last.X - 1 == targetAnchor);
            return reachedTarget ? ExecResult.Done : ExecResult.TimedOut;
        }

        // Drop the piece wherever it currently sits. Used when a turn
        // gives up on its plan: abandoning the piece undropped lets
        // gravity lock it off-plan mid-fall, which desynchronises the
        // next piece's step confirmations (the failure cascades), so a
        // give-up always tries to drop at the live position first.
        public bool DropAtCurrentPosition()
        {
            if (Piece().LockDown == 1) return true;
            return Step(PadCommand.HardDrop, "HardDrop", () => Piece().LockDown == 1);
        }
    }
}
