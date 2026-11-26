// Match loop: Hoiko's NextTurn cycle (snapshot -> search -> operate),
// with pfserve as the search. Hoiko's prediction-reuse fast path
// (RootNode.IsSameAs) is a search-internal optimisation and is not
// replicated; every turn takes a fresh snapshot and asks the brain,
// which is also the desync-safe choice.
using System;
using System.IO;
using System.Threading;

namespace AttaxPpt
{
    public sealed class TurnLoop
    {
        private readonly PptProfile _profile;
        private readonly IMemoryReader _mem;
        private readonly int _player;
        private readonly IBrain _brain;
        private readonly Executor _executor;
        private readonly int _viewNext;
        private readonly TextWriter _log;

        public int MaxTurns;        // 0 = forever
        public int TurnsPlayed { get; private set; }
        public volatile bool StopRequested;

        public int SpawnTimeoutMs = 30000;   // test seam; production keeps 30 s
        public Action<string> StatusCallback; // GUI status line (may be null)
        public string LastStopReason { get; private set; }
        public int GiveUps { get; private set; }
        private bool _matchSeen;

        private void SetStatus(string s)
        {
            LastStopReason = s;
            if (StatusCallback != null) StatusCallback(s);
        }

        public TurnLoop(PptProfile profile, IMemoryReader mem, int player, IBrain brain,
                        Executor executor, int viewNext, TextWriter log)
        {
            _profile = profile;
            _mem = mem;
            _player = player;
            _brain = brain;
            _executor = executor;
            _viewNext = viewNext;
            _log = log;
        }

        // Returns false when the match appears over (no move / no game).
        public bool RunTurn()
        {
            if (!_executor.WaitForSpawn(SpawnTimeoutMs))
            {
                // Two different waits share this timeout and must not
                // be confused in the status line: before the first
                // piece of a session the match simply has not started
                // (the adapter sends no menu inputs by design); after
                // a match was seen, the match is over and a rematch is
                // a manual A press away.
                if (!_matchSeen)
                {
                    _log.WriteLine("[turn] no spawn within 30 s (match not started yet)");
                    SetStatus("Waiting for a match — start a match in the game; the bot plays from the first piece.");
                }
                else
                {
                    _log.WriteLine("[turn] no spawn within 30 s (match appears over; waiting for a rematch)");
                    SetStatus("Match over — press A on the pad panel to rematch (menus are not automated).");
                }
                return false;
            }
            _matchSeen = true;

            var ctx = new ExecContext();
            for (int attempt = 0; attempt < 3; attempt++)
            {
                var snap = SnapshotReader.Read(_profile, _mem, _player, _viewNext);
                if (snap.Next[0] == KindMap.None)
                {
                    _log.WriteLine("[turn] no falling piece in snapshot");
                    SetStatus("No falling piece visible (see log)");
                    return false;
                }
                var record = DecisionRecordBuilder.Build(snap, !ctx.HoldUsed);
                var decision = _brain.Decide(record);
                if (decision.Status == 2)
                    throw new InvalidOperationException("pfserve kernel error");
                if (decision.Status == 1)
                {
                    _log.WriteLine("[turn] brain reports no move (game over?)");
                    SetStatus("Brain reports no move — match over?");
                    return false;
                }
                var plan = CommandPlanner.Plan(snap, decision);
                _log.WriteLine("[turn] piece " + KindMap.Name(snap.Next[0])
                    + " hold=" + KindMap.Name(snap.Hold)
                    + " -> place " + KindMap.Name(decision.Kind)
                    + " rot=" + decision.Rotation + " x=" + decision.X
                    + (decision.UsedHold ? " (via hold)" : "")
                    + " value=" + decision.Value.ToString("0.###")
                    + " depth=" + decision.Depth
                    + " wallMs=" + decision.WallMs.ToString("0.###"));

                var result = _executor.Execute(plan, ctx);
                if (result == ExecResult.Done || result == ExecResult.LockedEarly)
                {
                    TurnsPlayed++;
                    return true;
                }
                _log.WriteLine("[turn] execution timed out; re-planning from live state (attempt " + (attempt + 1) + ")");
            }
            // Give up the PLAN, not the piece: drop it where it sits.
            // Abandoning it undropped lets gravity lock it off-plan
            // mid-fall, and the stray lock desynchronises the next
            // piece's step confirmations (the failure cascades into
            // the following turns, as anya's full log showed).
            bool dropped = _executor.DropAtCurrentPosition();
            GiveUps++;
            if (dropped)
            {
                int anchor = _profile.GetPieceState(_mem, _player).X - 1;
                _log.WriteLine("[turn] giving up this piece after 3 attempts; dropped at live position (anchor x=" + anchor + ")");
            }
            else
            {
                _log.WriteLine("[turn] giving up this piece after 3 attempts; drop at live position unconfirmed");
            }
            return true;
        }

        public void Run()
        {
            // Hoiko's posture: built for offline play, refuses online.
            if (_profile.GetIsOnline(_mem))
                throw new InvalidOperationException("the game is online; the adapter refuses to operate (Hoiko parity)");

            while (!StopRequested)
            {
                if (!_mem.CheckProcess())
                {
                    _log.WriteLine("[loop] game process not found; waiting");
                    Thread.Sleep(1000);
                    continue;
                }
                bool inMatch = RunTurn();
                if (!inMatch) Thread.Sleep(500);
                if (MaxTurns > 0 && TurnsPlayed >= MaxTurns) return;
            }
        }
    }
}
