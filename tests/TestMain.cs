// Verification for the Attax PPT adapter, runnable on Linux:
//  1. PPT2 + PPT1 recognition against synthetic address spaces laid out
//     exactly per Hoiko's pointer chains.
//  2. DecisionRecord encoding against the gpu-codec field layout.
//  3. Serve block parsing against pfserve.c's compact block.
//  4. Command planning (Hoiko template-path shape).
//  5. Closed-loop execution against a simulated game (executor tests).
//  6. One full turn: fake PPT2 memory -> snapshot -> record -> fake
//     brain -> plan -> simulated pad writing back into the same memory.
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using AttaxPpt;

namespace AttaxPpt.Tests
{
    internal static class TestMain
    {
        private static int _failures;

        private static void Check(bool cond, string what)
        {
            Console.WriteLine((cond ? "PASS " : "FAIL ") + what);
            if (!cond) _failures++;
        }

        private static void Eq(long actual, long expected, string what)
        {
            Check(actual == expected, what + " (expected " + expected + ", got " + actual + ")");
        }

        private static int Main()
        {
            TestPpt2Recognition();
            TestPpt1Recognition();
            TestRecordBuilder();
            TestServeBlockParser();
            TestServeBlockValidation();
            TestPlanner();
            TestExecutorSimulated();
            TestExecutorEdges();
            TestGateDeadline();
            TestServeReadTimeout();
            TestFullTurn();
            TestRestartingBrain();
            TestTurnLoopGiveUpAndStatus();
            TestManualPad();
            TestScpConnect();
            TestPadDisconnectOnce();
            TestCleanup();
            Console.WriteLine(_failures == 0 ? "ALL TESTS PASSED" : _failures + " FAILURES");
            return _failures == 0 ? 0 : 1;
        }

        // ---------- fake address-space builders ----------

        private sealed class Ppt2Space
        {
            public FakeMemoryReader Mem;
            public long MainAddr = 0x700000;
            public long BoardPtr = 0x900000;
            public long PieceBlock = 0xD00000;
            public long Root = 0x500000;

            public static Ppt2Space Build()
            {
                var s = new Ppt2Space();
                var m = new FakeMemoryReader(0x140000000);
                s.Mem = m;
                m.SetInt64(m.BaseAddress + 0x1DF0658, s.Root);              // root pointer
                m.SetInt64(s.Root + (0 + 22) * 24, 0x600000);               // player table entry
                m.SetInt64(0x600000 + 136, s.MainAddr);                     // player main
                m.SetInt64(s.MainAddr + 7352, 0x800000);
                m.SetInt64(0x800000 + 24, s.BoardPtr);                      // board pointer
                for (int col = 0; col < 10; col++)
                {
                    long colPtr = 0xA00000 + col * 0x1000;
                    m.SetInt64(s.BoardPtr + col * 8, colPtr);
                    for (int row = 0; row < 32; row++) m.SetInt32(colPtr + row * 4, -1); // empty
                }
                m.SetInt64(s.MainAddr + 7360, s.PieceBlock);                // piece block ptr
                m.SetInt64(s.MainAddr + 7368, 0xB00000);                    // hold ptr
                m.SetInt64(0x600000 + 152, 0xC00000);                       // next base
                return s;
            }

            public void SetCell(int col, int row, int v) { Mem.SetInt32(0xA00000 + col * 0x1000 + row * 4, v); }
            public long NextPtr { get { return 0xC00000 + 360; } }
        }

        private static void TestPpt2Recognition()
        {
            var s = Ppt2Space.Build();
            var m = s.Mem;
            // Board: an L tromino-ish stack in cols 0..2 + one cell at (9, 0).
            s.SetCell(0, 0, 3); s.SetCell(0, 1, 3); s.SetCell(1, 0, 3); s.SetCell(9, 0, 0);
            // Hold: game id 4 (T).
            m.SetInt32(0xB00000 + 8, 4);
            // Visible next (stride 8): game ids 6(I), 0(S), 5(O), 2(J), 1(Z).
            int[] ids = { 6, 0, 5, 2, 1 };
            for (int i = 0; i < 5; i++) m.SetByte(s.NextPtr + i * 8, ids[i]);
            // Bag extension: count = 9 -> fill next[5..9] from bag[9..13].
            long bag = s.MainAddr + 6908;
            m.SetByte(bag + 484, 9);
            int[] bagIds = { 3, 4, 6, 0, 2 };
            for (int i = 0; i < 5; i++) m.SetByte(bag + (9 + i) * 4, bagIds[i]);
            // Meta.
            m.SetByte(s.MainAddr + 7396, 3);   // combo
            m.SetByte(s.MainAddr + 7397, 1);   // btb
            m.SetByte(s.PieceBlock + 12, 4);   // piece X (spawn)
            m.SetByte(s.PieceBlock + 16, 18);  // piece Y
            m.SetByte(s.PieceBlock + 24, 0);   // rotation
            m.SetByte(s.PieceBlock + 28, 0);   // lockdown
            m.SetInt32(s.Root + 772, 123456);  // match frames
            // Coming garbage chain (player 0 -> q = 1).
            m.SetInt64(s.Root + 1 * 24 + 544, 0xE00000);
            m.SetInt64(1 * 16 + 0xE00000, 0xE10000);
            m.SetInt64(0xE10000 + 40, 0xE20000);
            m.SetInt64(0xE20000 + 176, 0xE30000);
            m.SetInt32(0xE30000 + 1 * 36 + 52, 7);
            // Overhead garbage.
            m.SetInt64(s.MainAddr + 96, 0xF00000);
            m.SetInt64(0xF00000 + 176, 0xF10000);
            m.SetInt32(0xF10000 + 336, 2);

            var snap = SnapshotReader.Read(new Ppt2Profile(), m, 0, 12);
            Check(snap.Board[0, 0] && snap.Board[0, 1] && snap.Board[1, 0] && snap.Board[9, 0], "ppt2 board cells");
            Check(!snap.Board[5, 5] && !snap.Board[9, 1], "ppt2 board empties");
            Eq(snap.Hold, 4, "ppt2 hold is T (mino 4)");
            Eq(snap.Next[0], 0, "ppt2 next[0] is I");
            Eq(snap.Next[1], 5, "ppt2 next[1] is S");
            Eq(snap.Next[2], 3, "ppt2 next[2] is O");
            Eq(snap.Next[5], 2, "ppt2 next[5] from bag is L");
            Eq(snap.NextKnown, 10, "ppt2 next known = 5 visible + 5 bag");
            Eq(snap.Combo, 3, "ppt2 combo");
            Eq(snap.BtB, 1, "ppt2 btb");
            Eq(snap.ComingGarbage, 7, "ppt2 coming garbage");
            Eq(snap.OverheadGarbage, 2, "ppt2 overhead garbage");
            Eq(snap.MatchFrames, 123456, "ppt2 match frames");
            Eq(snap.Piece.X, 4, "ppt2 piece X at spawn");
            Eq(snap.StackHeight, 2, "ppt2 stack height");
            Eq(snap.PfRow(0), (1 << 0) | (1 << 1) | (1 << 9), "ppt2 pfserve row 0 (bit = col)");
        }

        private static void TestPpt1Recognition()
        {
            var m = new FakeMemoryReader(0x140000000);
            long root = 0x500000, main = 0x700000;
            m.SetInt64(m.BaseAddress + 0x461B20, root);
            m.SetInt64(root + (0 + 111) * 8, 0x600000);
            m.SetInt64(0x600000 + 168, main);
            m.SetInt64(main + 960, 0x800000);
            m.SetInt64(0x800000 + 24, 0x900000);
            for (int col = 0; col < 10; col++)
            {
                long colPtr = 0xA00000 + col * 0x1000;
                m.SetInt64(0x900000 + col * 8, colPtr);
                for (int row = 0; row < 32; row++) m.SetInt32(colPtr + row * 4, -1);
            }
            m.SetInt32(0xA00000 + 4 * 0x1000 + 0, 1); // cell (4,0) filled
            m.SetInt64(main + 968, 0xD00000);          // piece block
            m.SetByte(0xD00000 + 12, 4);
            // Hold pointer 0 -> empty.
            m.SetInt64(main + 976, 0);
            // Next (stride 4 in PPT1): ids 4(T), 6(I), 0(S), 3(L), 5(O).
            m.SetInt64(0x600000 + 184, 0xC00000);
            long np = 0xC00000 + 348;
            int[] ids = { 4, 6, 0, 3, 5 };
            for (int i = 0; i < 5; i++) m.SetByte(np + i * 4, ids[i]);
            m.SetByte(main + 988, 2); // combo

            var snap = SnapshotReader.Read(new Ppt1Profile(), m, 0, 5);
            Check(snap.Board[4, 0] && !snap.Board[4, 1], "ppt1 board cell");
            Eq(snap.Hold, KindMap.None, "ppt1 hold empty");
            Eq(snap.Next[0], 4, "ppt1 next[0] is T");
            Eq(snap.Next[1], 0, "ppt1 next[1] is I");
            Eq(snap.Next[4], 3, "ppt1 next[4] is O");
            Eq(snap.Combo, 2, "ppt1 combo");
            Eq(snap.Piece.X, 4, "ppt1 piece X at spawn");
        }

        // ---------- record / block ----------

        private static uint Word(byte[] rec, int i)
        {
            return BitConverter.ToUInt32(rec, i * 4);
        }

        private static void TestRecordBuilder()
        {
            var s = new GameSnapshot();
            for (int c = 0; c < 10; c++) if (c != 4) s.Board[c, 0] = true; // bottom row, well at 4
            int[] next = { 4, 0, 3, 5, 6 }; // T I O S Z
            for (int i = 0; i < next.Length; i++) s.Next[i] = next[i];
            s.NextKnown = 5;
            s.Hold = 5; // S
            s.Combo = 2;
            s.BtB = 1;
            s.ComingGarbage = 3;
            s.MatchFrames = 12345;

            var rec = DecisionRecordBuilder.Build(s, true);
            Eq(rec.Length, 432, "record is 432 bytes");
            Eq(Word(rec, 0), 0x3FF & ~(1 << 4), "record row 0 mask");
            Eq(Word(rec, 80), 40, "record board rows");
            Eq(Word(rec, 81), 5, "record 1 + preview count");
            Eq(Word(rec, 82), 2, "record active kind = wire T");
            Eq(Word(rec, 83), 0, "record preview[0] = wire I");
            Eq(Word(rec, 96), 0, "record active rotation");
            Eq(Word(rec, 97), 3, "record active x = spawn 3");
            Eq(Word(rec, 98), 19, "record active y = 19 (40 rows)");
            Eq(Word(rec, 99), 3, "record hold = wire S");
            Eq(Word(rec, 100), 1, "record canHold");
            Eq(Word(rec, 101), 2, "record combo");
            Eq(Word(rec, 102), 3, "record pending garbage");
            Eq(Word(rec, 103), 1, "record b2b chain (flag)");
            Eq(Word(rec, 106), 12345, "record frame low word");

            var rec2 = DecisionRecordBuilder.Build(s, false);
            Eq(Word(rec2, 100), 0, "record canHold off");
            var s2 = new GameSnapshot();
            s2.Next[0] = 0; s2.NextKnown = 1; s2.Hold = KindMap.None;
            var rec3 = DecisionRecordBuilder.Build(s2, true);
            Eq(Word(rec3, 99), 0xFFFFFFFF, "record hold none = -1");
        }

        private static void TestServeBlockParser()
        {
            var block = new List<byte>();
            Action<int> i32 = v => block.AddRange(BitConverter.GetBytes(v));
            Action<uint> u32 = v => block.AddRange(BitConverter.GetBytes(v));
            Action<double> f64 = v => block.AddRange(BitConverter.GetBytes(v));
            i32(0);              // status
            i32(2);              // kind = wire T
            i32(1);              // rotation
            i32(4);              // x
            i32(19);             // y
            i32(0);              // srs
            i32(0);              // tspin
            u32(1);              // usedHold
            f64(1.5);            // value
            block.AddRange(BitConverter.GetBytes(123456L)); // nodes
            i32(9);              // depth
            i32(0);              // nCand
            i32(0);              // nPlies
            f64(0.25); f64(0.2); f64(0.0); f64(0.05);       // trailer
            var d = ServeBlockParser.Parse(block.ToArray());
            Eq(d.Status, 0, "block status");
            Eq(d.Kind, 4, "block kind is T (mino)");
            Eq(d.Rotation, 1, "block rotation");
            Eq(d.X, 4, "block x");
            Check(d.UsedHold, "block usedHold");
            Eq(d.Nodes, 123456, "block nodes");
            Eq(d.Depth, 9, "block depth");
            Check(Math.Abs(d.WallMs - 0.25) < 1e-9, "block wall ms");
        }

        // ---------- serve block structural validation (v0.1.4) ----------

        private static byte[] BuildBlock(int status, int nCand, int nPlies, double wall, double gpu)
        {
            var block = new List<byte>();
            Action<int> i32 = v => block.AddRange(BitConverter.GetBytes(v));
            Action<uint> u32 = v => block.AddRange(BitConverter.GetBytes(v));
            Action<double> f64 = v => block.AddRange(BitConverter.GetBytes(v));
            i32(status);         // status
            i32(2);              // kind = wire T
            i32(1);              // rotation
            i32(4);              // x
            i32(19);             // y
            i32(0);              // srs
            i32(0);              // tspin
            u32(1);              // usedHold
            f64(1.5);            // value
            block.AddRange(BitConverter.GetBytes(123456L)); // nodes
            i32(9);              // depth
            i32(nCand);
            for (int i = 0; i < nCand * 36; i++) block.Add(0);
            i32(nPlies);
            f64(wall); f64(gpu); f64(0.0); f64(wall - gpu);
            return block.ToArray();
        }

        private static bool ThrowsServeProtocol(byte[] block)
        {
            try { ServeBlockParser.Parse(block); return false; }
            catch (ServeProtocolException) { return true; }
        }

        private static void TestServeBlockValidation()
        {
            var ok = BuildBlock(0, 2, 0, 3.5, 3.0);
            Eq(ok.Length, 164, "validation: nCand=2 block is 164 bytes");
            var d = ServeBlockParser.Parse(ok);
            Eq(d.X, 4, "validation: nCand=2 block parses x");
            Check(Math.Abs(d.WallMs - 3.5) < 1e-9, "validation: trailer read at the nCand-shifted offset");

            Check(ThrowsServeProtocol(BuildBlock(0, 0, 0, -1.36e203, 0.5)),
                "validation: garbage wallMs (-1.36e203) is a protocol violation");
            Check(ThrowsServeProtocol(BuildBlock(0, 0, 0, double.NaN, 0.5)),
                "validation: NaN wallMs is a protocol violation");
            var truncated = BuildBlock(0, 1, 0, 1.0, 0.5);
            Array.Resize(ref truncated, truncated.Length - 4);
            Check(ThrowsServeProtocol(truncated), "validation: length/nCand mismatch is a protocol violation");
            Check(ThrowsServeProtocol(BuildBlock(0, 0, 1, 1.0, 0.5)),
                "validation: nPlies=1 is a protocol violation");
            Check(ThrowsServeProtocol(new byte[60]), "validation: short block is a protocol violation");

            bool kernel = false;
            try { ServeBlockParser.Parse(BuildBlock(2, 0, 0, 1.0, 0.5)); }
            catch (InvalidOperationException) { kernel = true; }
            Check(kernel, "validation: status 2 stays a kernel error, not a protocol violation");
        }

        // ---------- planner ----------

        private static void TestPlanner()
        {
            var s = new GameSnapshot();
            s.Next[0] = 4; s.NextKnown = 1;
            var d = new Decision { Status = 0, Kind = 4, Rotation = 3, X = 1, UsedHold = true };
            var plan = CommandPlanner.Plan(s, d);
            var expect = new[]
            {
                PadCommand.Hold, PadCommand.RotateCcw,
                PadCommand.MoveLeft, PadCommand.MoveLeft, PadCommand.HardDrop,
            };
            Eq(plan.Commands.Count, expect.Length, "planner command count (hold/ccw/leftx2/drop)");
            bool same = plan.Commands.Count == expect.Length;
            for (int i = 0; i < expect.Length && same; i++) same = plan.Commands[i] == expect[i];
            Check(same, "planner sequence for rot3 x1 via hold");

            var d2 = new Decision { Status = 0, Kind = 0, Rotation = 2, X = 8, UsedHold = false };
            var plan2 = CommandPlanner.Plan(s, d2);
            Eq(plan2.Commands.Count, 2 + 5 + 1, "planner count rot2 x8");
            Check(plan2.Commands[0] == PadCommand.RotateCw && plan2.Commands[2] == PadCommand.MoveRight
                  && plan2.Commands[7] == PadCommand.HardDrop, "planner sequence rot2 x8");
        }

        // ---------- executor against a simulated game ----------

        private sealed class ModelProfile : PptProfile
        {
            public int PieceX = 4;   // game byte (anchor + 1)
            public int Rotation;
            public int LockDown;
            public int HoldGame = -1;
            public int Frames;
            public int FrameStep = 1;   // -1 models a counter that changes but never increases
            public bool KickOnFirstRotate;
            public int MinPieceX = 0;   // game byte floor: the wall the game refuses to cross

            public override string Name { get { return "model"; } }
            public override string ProcessName { get { return "model"; } }
            public override int NextStride { get { return 8; } }
            public override long GetPlayerMainAddress(IMemoryReader m, int p) { return 0; }
            public override long GetBoardPointer(IMemoryReader m, int p) { return 0; }
            public override int GetHold(IMemoryReader m, int p) { return HoldGame; }
            public override long GetNextPointer(IMemoryReader m, int p) { return 0; }
            public override long GetNextBagPointer(IMemoryReader m, int p) { return 0; }
            public override int GetNextCount(IMemoryReader m, int p) { return 0; }
            public override int GetCombo(IMemoryReader m, int p) { return 0; }
            public override int GetBtB(IMemoryReader m, int p) { return 0; }
            public override int GetBtBBuff(IMemoryReader m, int p) { return 0; }
            public override int GetComingGarbage(IMemoryReader m, int p) { return 0; }
            public override int GetOverheadGarbage(IMemoryReader m, int p) { return 0; }
            public override int GetGameState(IMemoryReader m, int p) { return 0; }
            public override int GetMatchFrames(IMemoryReader m) { return Frames += FrameStep; } // every read = a new frame
            public override bool GetStartAnimation(IMemoryReader m) { return false; }
            public override bool GetIsOnline(IMemoryReader m) { return false; }
            public override bool GetMatching(IMemoryReader m) { return true; }
            public override PieceState GetPieceState(IMemoryReader m, int p)
            {
                return new PieceState { X = PieceX, Y = 18, GhostY = 0, Rotation = Rotation, LockDown = LockDown };
            }
        }

        private sealed class ModelPad : IPad
        {
            private readonly ModelProfile _g;
            public ModelPad(ModelProfile g) { _g = g; }
            public bool Connect() { return true; }
            public void Disconnect() { }
            public void Release() { }
            public void Set(PadButtons b)
            {
                if (b == PadButtons.Left) { if (_g.PieceX > _g.MinPieceX) _g.PieceX -= 1; }
                else if (b == PadButtons.Right) _g.PieceX += 1;
                else if (b == PadButtons.B)
                {
                    _g.Rotation = (_g.Rotation + 1) & 3;
                    if (_g.KickOnFirstRotate) { _g.KickOnFirstRotate = false; _g.PieceX += 1; }
                }
                else if (b == PadButtons.A) _g.Rotation = (_g.Rotation + 3) & 3;
                else if (b == PadButtons.LeftBumper) _g.HoldGame = _g.HoldGame == 6 ? 0 : 6;
                else if (b == PadButtons.Up) _g.LockDown = 1;
            }
        }

        private static void TestExecutorSimulated()
        {
            var g = new ModelProfile();
            var exec = new Executor(g, new FakeMemoryReader(0), 0, new ModelPad(g), 25, 2000);
            var plan = new Plan { TargetRotation = 1, TargetX = 6, Piece = 4 };
            plan.Commands.Add(PadCommand.RotateCw);
            plan.Commands.Add(PadCommand.MoveRight);
            plan.Commands.Add(PadCommand.MoveRight);
            plan.Commands.Add(PadCommand.MoveRight);
            plan.Commands.Add(PadCommand.HardDrop);
            var res = exec.Execute(plan, new ExecContext());
            Check(res == ExecResult.Done, "executor completes a simple plan");
            Eq(g.PieceX - 1, 6, "executor final anchor x");
            Eq(g.Rotation, 1, "executor final rotation");
            Eq(g.LockDown, 1, "executor locked the piece");

            // Kick case: rotation also shifts X +1; the verify loop must fix it.
            var g2 = new ModelProfile { KickOnFirstRotate = true };
            var exec2 = new Executor(g2, new FakeMemoryReader(0), 0, new ModelPad(g2), 25, 2000);
            var plan2 = new Plan { TargetRotation = 1, TargetX = 5, Piece = 4 };
            plan2.Commands.Add(PadCommand.RotateCw);
            plan2.Commands.Add(PadCommand.MoveRight);
            plan2.Commands.Add(PadCommand.MoveRight);
            plan2.Commands.Add(PadCommand.HardDrop);
            var res2 = exec2.Execute(plan2, new ExecContext());
            Check(res2 == ExecResult.Done, "executor completes despite a kick");
            Eq(g2.PieceX - 1, 5, "executor corrected the kick displacement");

            // Hold case.
            var g3 = new ModelProfile();
            var exec3 = new Executor(g3, new FakeMemoryReader(0), 0, new ModelPad(g3), 25, 2000);
            var plan3 = new Plan { TargetRotation = 0, TargetX = 3, Piece = 0, UseHold = true };
            plan3.Commands.Add(PadCommand.Hold);
            plan3.Commands.Add(PadCommand.HardDrop);
            var ctx3 = new ExecContext();
            var res3 = exec3.Execute(plan3, ctx3);
            Check(res3 == ExecResult.Done && ctx3.HoldUsed, "executor hold registers in context");
        }

        // ---------- executor edges: wall refusal + non-spawn start (v0.1.4) ----------

        private static void TestExecutorEdges()
        {
            // Wall: the O piece's target anchor -1 would need byte 0,
            // which the game never reports; the last left step is
            // refused with zero movement. The old executor timed out
            // here on every attempt (anya's log). Execution must
            // accept the stable edge and drop at byte 1 (anchor 0).
            var gw = new ModelProfile { MinPieceX = 1 };
            var logW = new StringWriter();
            var execW = new Executor(gw, new FakeMemoryReader(0), 0, new ModelPad(gw), 25, 300);
            execW.Log = logW;
            var planW = new Plan { TargetRotation = 0, TargetX = -1, Piece = 3 };
            planW.Commands.Add(PadCommand.HardDrop);
            var resW = execW.Execute(planW, new ExecContext());
            Check(resW == ExecResult.Done, "executor accepts a stable edge at the wall");
            Eq(gw.PieceX, 1, "executor stops at byte 1 for an anchor -1 target");
            Check(logW.ToString().Contains("refused"), "executor logs the refused step");

            // Non-spawn start: the piece is already off spawn (byte 2,
            // e.g. a re-plan after a kick). The spawn-counting plan
            // could never succeed; absolute driving reaches the target.
            var gn = new ModelProfile { PieceX = 2 };
            var execN = new Executor(gn, new FakeMemoryReader(0), 0, new ModelPad(gn), 25, 300);
            var planN = new Plan { TargetRotation = 0, TargetX = 6, Piece = 4 };
            planN.Commands.Add(PadCommand.HardDrop);
            var resN = execN.Execute(planN, new ExecContext());
            Check(resN == ExecResult.Done, "executor drives from a non-spawn position");
            Eq(gn.PieceX, 7, "executor reaches byte 7 (anchor 6) from byte 2");

            // DropAtCurrentPosition drops immediately (give-up path).
            var gd = new ModelProfile();
            var execD = new Executor(gd, new FakeMemoryReader(0), 0, new ModelPad(gd), 25, 300);
            Check(execD.DropAtCurrentPosition(), "drop-at-current-position confirms");
            Eq(gd.LockDown, 1, "drop-at-current-position locks the piece");
        }

        // ---------- gate absolute deadline (v0.1.5) ----------

        private static void TestGateDeadline()
        {
            // Frame counter that changes on every read but never
            // increases (FrameStep -1): the accumulator never reaches
            // 100 and the 3 s stall escape never fires, because every
            // change restarts it. Pre-v0.1.5 Gate() blocked here
            // forever with no log line. The absolute deadline must
            // release the gate, log the fact, and let the drop land.
            var g = new ModelProfile { Frames = 100000, FrameStep = -1 };
            var log = new StringWriter();
            var exec = new Executor(g, new FakeMemoryReader(0), 0, new ModelPad(g), 25, 300);
            exec.Log = log;
            exec.GateDeadlineMs = 300;
            var plan = new Plan { TargetRotation = 0, TargetX = 3, Piece = 4 };
            plan.Commands.Add(PadCommand.HardDrop);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var res = exec.Execute(plan, new ExecContext());
            sw.Stop();
            Check(res == ExecResult.Done, "gate deadline: execution completes despite a chattering counter");
            Check(log.ToString().Contains("gate deadline exceeded"), "gate deadline: the release is logged");
            Check(sw.ElapsedMilliseconds < 5000, "gate deadline: released promptly (took " + sw.ElapsedMilliseconds + " ms)");
            Eq(g.LockDown, 1, "gate deadline: the piece still drops after the release");
        }

        // ---------- one full turn over fake PPT2 memory ----------

        private sealed class FakeBrain : IBrain
        {
            public byte[] LastRecord;
            public Decision Next = new Decision { Status = 0, Kind = 4, Rotation = 0, X = 5, Y = 19, UsedHold = false };
            public Decision Decide(byte[] record) { LastRecord = record; return Next; }
        }

        private sealed class MemoryPad : IPad
        {
            private readonly Ppt2Space _s;
            private readonly PptProfile _profile;
            public MemoryPad(Ppt2Space s, PptProfile profile) { _s = s; _profile = profile; }
            public bool Connect() { return true; }
            public void Disconnect() { }
            public void Release() { }
            public void Set(PadButtons b)
            {
                var m = _s.Mem;
                long blk = _s.PieceBlock;
                if (b == PadButtons.Left) m.SetByte(blk + 12, m.ReadByte(blk + 12) - 1);
                else if (b == PadButtons.Right) m.SetByte(blk + 12, m.ReadByte(blk + 12) + 1);
                else if (b == PadButtons.B) m.SetByte(blk + 24, (m.ReadByte(blk + 24) + 1) & 3);
                else if (b == PadButtons.A) m.SetByte(blk + 24, (m.ReadByte(blk + 24) + 3) & 3);
                else if (b == PadButtons.Up) m.SetByte(blk + 28, 1);
            }
        }

        private static void TestFullTurn()
        {
            var s = Ppt2Space.Build();
            var m = s.Mem;
            // Falling piece is T (game id 4); next visible starts with it too.
            int[] ids = { 4, 6, 0, 5, 2 };
            for (int i = 0; i < 5; i++) m.SetByte(s.NextPtr + i * 8, ids[i]);
            m.SetInt32(0xB00000 + 8, 6); // hold = I (game id 6)
            m.SetByte(s.PieceBlock + 12, 4);
            m.SetByte(s.PieceBlock + 16, 18);
            m.SetInt32(s.Root + 772, 1000);
            // Start-animation chain must read 0: pointers left at 0 already.

            // Advance match frames on a thread, like the real game clock.
            var stop = new ManualResetEvent(false);
            var clock = new Thread(() =>
            {
                int f = 1000;
                while (!stop.WaitOne(16)) { f++; m.SetInt32(s.Root + 772, f); }
            });
            clock.IsBackground = true;
            clock.Start();

            var profile = new Ppt2Profile();
            var brain = new FakeBrain();
            var pad = new MemoryPad(s, profile);
            var exec = new Executor(profile, m, 0, pad, 25, 5000);
            var loop = new TurnLoop(profile, m, 0, brain, exec, 5, new StringWriter());
            bool ok = loop.RunTurn();
            stop.Set();
            Check(ok, "full turn completes");
            Eq(loop.TurnsPlayed, 1, "full turn counted");
            Check(brain.LastRecord != null && brain.LastRecord.Length == 432, "brain received a 432-byte record");
            Eq(Word(brain.LastRecord, 82), 2, "full-turn record active = wire T");
            // The decision was x=5 (anchor): game X byte must be 6, then locked.
            Eq(m.ReadByte(s.PieceBlock + 12), 6, "piece moved to anchor x=5 (game byte 6)");
            Eq(m.ReadByte(s.PieceBlock + 28), 1, "piece locked");
        }

        // ---------- brain restart on protocol violation (v0.1.4) ----------

        private sealed class StubBrain : IBrain
        {
            private readonly Exception _toThrow;
            private readonly Decision _decision;
            public int Calls;
            public StubBrain(Exception toThrow) { _toThrow = toThrow; }
            public StubBrain(Decision decision) { _decision = decision; }
            public Decision Decide(byte[] record)
            {
                Calls++;
                if (_toThrow != null) throw _toThrow;
                return _decision;
            }
        }

        private static void TestRestartingBrain()
        {
            int factoryCalls = 0;
            var log = new StringWriter();
            var good = new StubBrain(new Decision { Status = 0, Kind = 4, X = 5 });
            var rb = new RestartingBrain(
                new StubBrain(new ServeProtocolException("serve block length mismatch")),
                () => { factoryCalls++; return good; },
                log, null);
            var d = rb.Decide(new byte[432]);
            Eq(d.X, 5, "restarting brain: decision comes from the fresh brain");
            Eq(factoryCalls, 1, "restarting brain: factory called exactly once");
            Check(log.ToString().Contains("protocol violation"), "restarting brain: restart is logged");

            int factoryCalls2 = 0;
            var rb2 = new RestartingBrain(
                new StubBrain(new InvalidOperationException("pfserve: kernel error (serve status 2)")),
                () => { factoryCalls2++; return good; },
                new StringWriter(), null);
            bool propagated = false;
            try { rb2.Decide(new byte[432]); }
            catch (InvalidOperationException) { propagated = true; }
            Check(propagated, "restarting brain: kernel error propagates (no restart)");
            Eq(factoryCalls2, 0, "restarting brain: factory untouched on kernel error");
        }

        // ---------- serve read timeout + brain restart on timeout (v0.1.5) ----------

        // A stream whose every read stalls: models a pfserve that
        // wedges mid-response. Read() itself sleeps, so the caller's
        // asynchronous wait is what has to give up.
        private sealed class StallStream : Stream
        {
            private readonly int _delayMs;
            public StallStream(int delayMs) { _delayMs = delayMs; }
            public override bool CanRead { get { return true; } }
            public override bool CanSeek { get { return false; } }
            public override bool CanWrite { get { return false; } }
            public override long Length { get { throw new NotSupportedException(); } }
            public override long Position { get { return 0; } set { throw new NotSupportedException(); } }
            public override void Flush() { }
            public override int Read(byte[] buffer, int offset, int count)
            {
                Thread.Sleep(_delayMs);
                if (count > 0) buffer[offset] = 0xAB;
                return count > 0 ? 1 : 0;
            }
            public override long Seek(long offset, SeekOrigin origin) { throw new NotSupportedException(); }
            public override void SetLength(long value) { throw new NotSupportedException(); }
            public override void Write(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }
        }

        private static void TestServeReadTimeout()
        {
            // Ordinary stream: the full read lands well inside budget.
            var ms = new MemoryStream(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 });
            var hdr = PfServeClient.ReadExact(ms, 8, 1000);
            Eq(hdr.Length, 8, "read timeout: plain stream reads fully");
            Eq(hdr[7], 8, "read timeout: plain stream bytes are intact");

            // Slow but alive: partial reads inside the total budget
            // still complete (the budget spans chunks, it is not
            // per-chunk).
            var slow = PfServeClient.ReadExact(new StallStream(10), 3, 5000);
            Eq(slow.Length, 3, "read timeout: slow partial reads complete within budget");

            // Wedged: no response inside the budget -> TimeoutException
            // instead of an infinite block.
            bool timedOut = false;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try { PfServeClient.ReadExact(new StallStream(600), 4, 150); }
            catch (TimeoutException) { timedOut = true; }
            sw.Stop();
            Check(timedOut, "read timeout: wedged stream throws TimeoutException");
            Check(sw.ElapsedMilliseconds < 4000, "read timeout: thrown promptly (took " + sw.ElapsedMilliseconds + " ms)");

            // The timeout rides the RestartingBrain path: fresh child,
            // one retry, decision comes from the replacement.
            int factoryCalls = 0;
            var log = new StringWriter();
            var good = new StubBrain(new Decision { Status = 0, Kind = 4, X = 5 });
            var rb = new RestartingBrain(
                new StubBrain(new TimeoutException("pfserve response timed out after 15000 ms")),
                () => { factoryCalls++; return good; },
                log, null);
            var d = rb.Decide(new byte[432]);
            Eq(d.X, 5, "read timeout: decision comes from the restarted brain");
            Eq(factoryCalls, 1, "read timeout: factory called exactly once");
            Check(log.ToString().Contains("response timeout"), "read timeout: restart is logged as a timeout");

            // If the replacement also times out, the exception
            // propagates out of Decide: the session records it as its
            // stop reason rather than hanging or going silent.
            var rb2 = new RestartingBrain(
                new StubBrain(new TimeoutException("first")),
                () => new StubBrain(new TimeoutException("second")),
                new StringWriter(), null);
            bool propagated = false;
            try { rb2.Decide(new byte[432]); }
            catch (TimeoutException) { propagated = true; }
            Check(propagated, "read timeout: a second timeout propagates to the session");
        }

        // ---------- turn loop: give-up + between-match status (v0.1.4) ----------

        private sealed class NoopPad : IPad
        {
            public bool Connect() { return true; }
            public void Disconnect() { }
            public void Release() { }
            public void Set(PadButtons b) { }
        }

        private static void TestTurnLoopGiveUpAndStatus()
        {
            // Give-up: the pad never confirms anything, so every
            // attempt times out. The loop must count the give-up, try
            // the drop at the live position, and keep the match going.
            var s = Ppt2Space.Build();
            var m = s.Mem;
            int[] ids = { 4, 6, 0, 5, 2 };
            for (int i = 0; i < 5; i++) m.SetByte(s.NextPtr + i * 8, ids[i]);
            m.SetInt32(0xB00000 + 8, 6);
            m.SetByte(s.PieceBlock + 12, 4);
            m.SetByte(s.PieceBlock + 16, 18);
            m.SetInt32(s.Root + 772, 1000);
            var stop = new ManualResetEvent(false);
            var clock = new Thread(() =>
            {
                int f = 1000;
                while (!stop.WaitOne(16)) { f++; m.SetInt32(s.Root + 772, f); }
            });
            clock.IsBackground = true;
            clock.Start();

            var profile = new Ppt2Profile();
            var exec = new Executor(profile, m, 0, new NoopPad(), 25, 150);
            var log = new StringWriter();
            var loop = new TurnLoop(profile, m, 0, new FakeBrain(), exec, 5, log);
            bool ok = loop.RunTurn();
            stop.Set();
            Check(ok, "give-up turn still returns true (the match continues)");
            Eq(loop.GiveUps, 1, "give-up is counted");
            Check(log.ToString().Contains("giving up this piece"), "give-up is logged");

            // Status before any match: the wait must say the match
            // has not started, not that it is over.
            var s2 = Ppt2Space.Build();
            var m2 = s2.Mem;
            m2.SetByte(s2.PieceBlock + 12, 7); // piece not at the spawn byte
            m2.SetInt32(s2.Root + 772, 1000);
            var stop2 = new ManualResetEvent(false);
            var clock2 = new Thread(() =>
            {
                int f = 1000;
                while (!stop2.WaitOne(16)) { f++; m2.SetInt32(s2.Root + 772, f); }
            });
            clock2.IsBackground = true;
            clock2.Start();
            var exec2 = new Executor(profile, m2, 0, new NoopPad(), 25, 150);
            string status = null;
            var loop2 = new TurnLoop(profile, m2, 0, new FakeBrain(), exec2, 5, new StringWriter());
            loop2.SpawnTimeoutMs = 300;
            loop2.StatusCallback = st => status = st;
            bool ok2 = loop2.RunTurn();
            stop2.Set();
            Check(!ok2, "no-spawn turn returns false");
            Check(status != null && status.Contains("Waiting for a match"), "status before any match says waiting");
            Check(loop2.LastStopReason == status, "last stop reason mirrors the status callback");
        }

        // ---------- manual pad panel path (SynchronizedPad) ----------

        private sealed class RecordingPad : IPad
        {
            public readonly List<PadButtons> Reports = new List<PadButtons>();
            private PadButtons _held = PadButtons.None;
            public bool Connect() { return true; }
            public void Disconnect() { }
            public void Set(PadButtons b)
            {
                _held = b;
                lock (Reports) Reports.Add(b);
            }
            public void Release() { if (_held != PadButtons.None) Set(PadButtons.None); }
        }

        private static void TestManualPad()
        {
            // A single tap is exactly press -> release, nothing else.
            var rec = new RecordingPad();
            var pad = new SynchronizedPad(rec);
            pad.Tap(PadButtons.A, 20);
            Eq(rec.Reports.Count, 2, "manual tap sends exactly two reports");
            Check(rec.Reports.Count == 2 && rec.Reports[0] == PadButtons.A
                  && rec.Reports[1] == PadButtons.None, "manual tap is A then None");

            // Under concurrency a tap's pair is never split: while two
            // threads tap and a third sends raw automatic-style reports
            // through the same gate, every Up/Down in the stream is
            // immediately followed by its own None.
            var rec2 = new RecordingPad();
            var pad2 = new SynchronizedPad(rec2);
            var threads = new List<Thread>();
            for (int t = 0; t < 2; t++)
            {
                var btn = t == 0 ? PadButtons.Up : PadButtons.Down;
                threads.Add(new Thread(() =>
                {
                    for (int i = 0; i < 25; i++) pad2.Tap(btn, 2);
                }));
            }
            threads.Add(new Thread(() =>
            {
                for (int i = 0; i < 50; i++) { pad2.Set(PadButtons.X); pad2.Release(); }
            }));
            foreach (var th in threads) th.Start();
            foreach (var th in threads) th.Join();
            bool atomic = true;
            lock (rec2.Reports)
            {
                for (int i = 0; i < rec2.Reports.Count; i++)
                {
                    var b = rec2.Reports[i];
                    if (b == PadButtons.Up || b == PadButtons.Down)
                    {
                        if (i + 1 >= rec2.Reports.Count || rec2.Reports[i + 1] != PadButtons.None)
                            atomic = false;
                    }
                }
            }
            Check(atomic, "manual tap pairs stay atomic under concurrent automatic reports");
        }

        // ---------- SCP connect sequence (fake bus) ----------

        // A bus whose plugged slots are driver state: PlugIn refuses a
        // number that is already plugged, and a plug survives until an
        // explicit Unplug — exactly the ScpVBus semantics the connect
        // sequence is built against.
        private sealed class FakeScpBus : IScpBus
        {
            public readonly HashSet<int> Plugged = new HashSet<int>();
            public readonly List<string> Calls = new List<string>();
            // Slots that accept a plug-in but refuse reports (the
            // half-broken leftover state the verify step exists for).
            public readonly HashSet<int> ReportFails = new HashSet<int>();
            // Slots whose plug-in is refused with a specific Win32
            // error (to prove only 87 triggers the own-leftover path).
            public readonly Dictionary<int, int> PlugInErrors = new Dictionary<int, int>();
            public bool UnplugWorks = true;
            private string _lastDetail = "";
            private int _lastError;

            public FakeScpBus(params int[] prePlugged)
            {
                foreach (var n in prePlugged) Plugged.Add(n);
            }

            public string LastDetail { get { return _lastDetail; } }
            public int LastWin32Error { get { return _lastError; } }

            private bool Fail(int err, string what)
            {
                _lastError = err;
                _lastDetail = "win32 " + err + " (fake: " + what + ")";
                return false;
            }

            public bool PlugIn(int slot)
            {
                Calls.Add("plug " + slot);
                int forced;
                if (PlugInErrors.TryGetValue(slot, out forced))
                    return Fail(forced, "plug-in refused");
                if (Plugged.Contains(slot))
                    return Fail(87, "slot already plugged");
                Plugged.Add(slot);
                _lastError = 0;
                _lastDetail = "";
                return true;
            }

            public bool Unplug(int slot)
            {
                Calls.Add("unplug " + slot);
                if (!UnplugWorks)
                    return Fail(5, "unplug refused");
                bool was = Plugged.Remove(slot);
                if (!was) return Fail(1168, "slot was not plugged");
                _lastError = 0;
                _lastDetail = "";
                return true;
            }

            public bool Report(int slot)
            {
                Calls.Add("report " + slot);
                if (!Plugged.Contains(slot))
                    return Fail(1168, "report on unplugged slot");
                if (ReportFails.Contains(slot))
                    return Fail(1168, "slot refuses reports");
                _lastError = 0;
                _lastDetail = "";
                return true;
            }
        }

        private static void TestScpConnect()
        {
            // Free bus: slot 4 plugs at once and passes the neutral-
            // report verification; no unplug is issued.
            var free = new FakeScpBus();
            Eq(ScpConnectSequence.Connect(free, new StringWriter()), 4, "scp connect: free bus takes slot 4");
            Eq(free.Calls.Count, 2, "scp connect: free bus costs one plug-in and one verify report");

            // Slot 4 held by someone else: fall back to 3, still no cleanup.
            var partial = new FakeScpBus(4);
            Eq(ScpConnectSequence.Connect(partial, new StringWriter()), 3, "scp connect: busy slot 4 falls back to 3");
            Check(!partial.Calls.Exists(c => c.StartsWith("unplug")), "scp connect: no cleanup while a slot still plugs");

            // All four slots held by stale plugs (nothing is running,
            // the driver just kept them): cleanup clears them and the
            // retry takes slot 4.
            var stale = new FakeScpBus(4, 3, 2, 1);
            Eq(ScpConnectSequence.Connect(stale, new StringWriter()), 4, "scp connect: stale plugs are cleared and slot 4 retaken");
            Eq(stale.Calls.FindAll(c => c.StartsWith("unplug")).Count, 4, "scp connect: cleanup unplugs all four slots once");
            Check(stale.Plugged.Count == 1 && stale.Plugged.Contains(4), "scp connect: after cleanup only the retaken slot stays plugged");

            // Cleanup refused by the driver too: connect fails cleanly
            // with 0 instead of throwing or looping.
            var stuck = new FakeScpBus(4, 3, 2, 1);
            stuck.UnplugWorks = false;
            Eq(ScpConnectSequence.Connect(stuck, new StringWriter()), 0, "scp connect: refused cleanup fails as 0");

            // Slot 4 plugs but refuses reports (half-broken leftover):
            // it is unplugged on the spot and slot 3 is taken instead.
            // This is a fall-through inside the pass, not the all-slots
            // cleanup — exactly one unplug is issued.
            var half = new FakeScpBus();
            half.ReportFails.Add(4);
            Eq(ScpConnectSequence.Connect(half, new StringWriter()), 3, "scp connect: report-refusing slot 4 falls through to 3");
            Eq(half.Calls.FindAll(c => c.StartsWith("unplug")).Count, 1, "scp connect: only the stale slot is unplugged");
            Check(half.Plugged.Count == 1 && half.Plugged.Contains(3), "scp connect: after fall-through only slot 3 stays plugged");

            // Every slot plugs but refuses reports: each is unplugged
            // as the pass goes, the cleanup + retry cannot revive
            // them, and the connect fails as 0 leaving nothing plugged.
            var deaf = new FakeScpBus();
            deaf.ReportFails.Add(4); deaf.ReportFails.Add(3); deaf.ReportFails.Add(2); deaf.ReportFails.Add(1);
            Eq(ScpConnectSequence.Connect(deaf, new StringWriter()), 0, "scp connect: all slots refusing reports fails as 0");
            Eq(deaf.Plugged.Count, 0, "scp connect: report-refusing slots are not left plugged");

            // The verify step also guards the retry pass: after the
            // stale-plug cleanup, slot 4 plugs but refuses reports, so
            // the retry falls through to slot 3.
            var retry = new FakeScpBus(4, 3, 2, 1);
            retry.ReportFails.Add(4);
            Eq(ScpConnectSequence.Connect(retry, new StringWriter()), 3, "scp connect: retry verifies too, falls through to 3");
            Check(retry.Plugged.Count == 1 && retry.Plugged.Contains(3), "scp connect: after guarded retry only slot 3 stays plugged");

            // Own leftover: last run's slot (4) is still plugged and
            // refuses with win32 87. It is unplugged and retaken —
            // exactly one unplug, of that slot only.
            var own = new FakeScpBus(4);
            Eq(ScpConnectSequence.Connect(own, new StringWriter(), 4), 4, "scp connect: own leftover slot is reclaimed");
            Eq(own.Calls.FindAll(c => c.StartsWith("unplug")).Count, 1, "scp connect: own reclaim unplugs exactly once");
            Check(own.Calls.Contains("unplug 4") && own.Plugged.Count == 1 && own.Plugged.Contains(4),
                "scp connect: own reclaim touches only the own slot");

            // Same refusal on a slot that is NOT the recorded own
            // slot (another app's live pad): never unplugged, the
            // sequence just falls back.
            var foreign = new FakeScpBus(4);
            Eq(ScpConnectSequence.Connect(foreign, new StringWriter(), 2), 3, "scp connect: foreign slot falls back to 3");
            Check(!foreign.Calls.Exists(c => c.StartsWith("unplug")), "scp connect: foreign pad is never unplugged");

            // Own slot refusing with a different error (not the 87
            // leftover signature): no reclaim attempt either.
            var other = new FakeScpBus();
            other.PlugInErrors[4] = 5;
            Eq(ScpConnectSequence.Connect(other, new StringWriter(), 4), 3, "scp connect: own slot with non-87 error falls back to 3");
            Check(!other.Calls.Exists(c => c.StartsWith("unplug")), "scp connect: non-87 refusal is not reclaimed");

            // Own leftover whose unplug is refused: the reclaim fails
            // and the sequence falls back to the next slot.
            var refused = new FakeScpBus(4);
            refused.UnplugWorks = false;
            Eq(ScpConnectSequence.Connect(refused, new StringWriter(), 4), 3, "scp connect: refused own reclaim falls back to 3");
            Eq(refused.Calls.FindAll(c => c.StartsWith("unplug")).Count, 1, "scp connect: refused reclaim tried exactly one unplug");
        }

        // ---------- pad disconnect exactly-once (exit paths) ----------

        // A pad with NO internal guard: if the SynchronizedPad gate
        // did not make Disconnect exactly-once per Connect, the
        // stacked exit paths (session finally + form close fallback
        // + ProcessExit net) would each land an unplug here.
        private sealed class CountingPad : IPad
        {
            public int DisconnectCalls;
            public bool ConnectResult = true;
            public bool Connect() { return ConnectResult; }
            public void Disconnect() { DisconnectCalls++; }
            public void Set(PadButtons buttons) { }
            public void Release() { }
        }

        private static void TestPadDisconnectOnce()
        {
            var inner = new CountingPad();
            var pad = new SynchronizedPad(inner);
            pad.Disconnect();
            Eq(inner.DisconnectCalls, 0, "pad disconnect: before connect is a no-op");
            Check(pad.Connect(), "pad disconnect: connect succeeds");
            pad.Disconnect();
            pad.Disconnect();
            pad.Disconnect();
            Eq(inner.DisconnectCalls, 1, "pad disconnect: stacked exit paths unplug exactly once");
            Check(pad.Connect(), "pad disconnect: reconnect succeeds");
            pad.Disconnect();
            Eq(inner.DisconnectCalls, 2, "pad disconnect: second connection unplugs once more");

            var failing = new CountingPad();
            failing.ConnectResult = false;
            var pad2 = new SynchronizedPad(failing);
            Check(!pad2.Connect(), "pad disconnect: failed connect reports false");
            pad2.Disconnect();
            Eq(failing.DisconnectCalls, 0, "pad disconnect: after failed connect is a no-op");
        }

        // ---------- manual cleanup (GUI button) ----------

        private static void TestCleanup()
        {
            // A bus full of leftovers: all four are unplugged.
            var full = new FakeScpBus(4, 3, 2, 1);
            ScpCleanup.UnplugAll(full, new StringWriter());
            Eq(full.Plugged.Count, 0, "cleanup: full bus is emptied");
            Eq(full.Calls.FindAll(c => c.StartsWith("unplug")).Count, 4, "cleanup: every slot is attempted");

            // A bus with one live plug: it is removed too (that is
            // the button's documented point), the rest report empty.
            var one = new FakeScpBus(3);
            ScpCleanup.UnplugAll(one, new StringWriter());
            Eq(one.Plugged.Count, 0, "cleanup: the one plugged slot is removed");
            Eq(one.Calls.FindAll(c => c.StartsWith("unplug")).Count, 4, "cleanup: empty slots are attempted too");

            // An empty bus: nothing to remove, no error.
            var empty = new FakeScpBus();
            ScpCleanup.UnplugAll(empty, new StringWriter());
            Eq(empty.Plugged.Count, 0, "cleanup: empty bus stays empty");
        }
    }
}
