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
        // (pause/menu), proceed after 3 s rather than deadlocking.
        private void Gate()
        {
            var sw = Stopwatch.StartNew();
            int lastSeen = _profile.GetMatchFrames(_mem);
            while (true)
            {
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

        private bool Step(PadCommand cmd, Func<bool> confirm)
        {
            Gate();
            _pad.Set(PadMapping.For(cmd));
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < _confirmTimeoutMs)
            {
                if (confirm()) { _pad.Release(); return true; }
                Thread.Sleep(1);
            }
            _pad.Release();
            return false;
        }

        private bool StepMove(bool right)
        {
            int x0 = Piece().X;
            return Step(right ? PadCommand.MoveRight : PadCommand.MoveLeft,
                        () => Piece().X != x0);
        }

        private bool StepRotate(bool cw)
        {
            int target = (Piece().Rotation + (cw ? 1 : 3)) & 3;
            return Step(cw ? PadCommand.RotateCw : PadCommand.RotateCcw,
                        () => Piece().Rotation == target);
        }

        public ExecResult Execute(Plan plan, ExecContext ctx)
        {
            bool dropDeferred = false;
            foreach (var cmd in plan.Commands)
            {
                if (cmd == PadCommand.HardDrop) { dropDeferred = true; continue; }
                bool ok;
                switch (cmd)
                {
                    case PadCommand.Hold:
                        {
                            int h0 = _profile.GetHold(_mem, _player);
                            ok = Step(PadCommand.Hold, () => _profile.GetHold(_mem, _player) != h0);
                            if (ok) ctx.HoldUsed = true;
                            break;
                        }
                    case PadCommand.MoveLeft: ok = StepMove(false); break;
                    case PadCommand.MoveRight: ok = StepMove(true); break;
                    case PadCommand.RotateCw: ok = StepRotate(true); break;
                    case PadCommand.RotateCcw: ok = StepRotate(false); break;
                    default: ok = true; break;
                }
                if (Piece().LockDown == 1) return ExecResult.LockedEarly;
                if (!ok) return ExecResult.TimedOut;
            }

            // Verify-and-correct against the plan target, from live memory.
            for (int iter = 0; iter < 16; iter++)
            {
                var st = Piece();
                if (st.LockDown == 1) return ExecResult.LockedEarly;
                if (st.Rotation != plan.TargetRotation)
                {
                    int cwDist = (plan.TargetRotation - st.Rotation + 4) & 3;
                    if (!StepRotate(cwDist <= 2)) return ExecResult.TimedOut;
                    continue;
                }
                int anchorX = st.X - 1; // game byte = anchor + 1 (design memo §4.3)
                if (anchorX != plan.TargetX)
                {
                    if (!StepMove(anchorX < plan.TargetX)) return ExecResult.TimedOut;
                    continue;
                }
                break;
            }

            if (!dropDeferred) return ExecResult.Done; // plan without a drop (not expected)
            bool dropped = Step(PadCommand.HardDrop, () => Piece().LockDown == 1);
            return dropped ? ExecResult.Done : ExecResult.TimedOut;
        }
    }
}
