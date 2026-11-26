// Game memory profiles: the pointer chains of Hoiko's Memory (PPT1) and
// Memory2 (PPT2), transcribed from Hoiko.all.cs. Every offset below cites
// the decompile function it came from. PPT1's chains are absolute VAs in
// the binary (preferred base 0x140000000); they are written here as
// base-relative offsets, identical whenever the game loads at its
// preferred base (the only case Hoiko ever ran in).
using System;

namespace AttaxPpt
{
    // Live falling-piece state from the piece state block. The block layout
    // is shared by both games: X +12, Y +16, ghostY +20, rotation +24,
    // lockdown +28 (Memory.GetPiecePositionX.., Memory2.GetPiecePositionX..).
    public struct PieceState
    {
        public int X;        // game byte space: spawn reads 4 (anchor x + 1)
        public int Y;
        public int GhostY;
        public int Rotation; // SRS space 0..3, same numbering as the search
        public int LockDown; // 1 once the piece has locked
    }

    public abstract class PptProfile
    {
        public abstract string Name { get; }
        public abstract string ProcessName { get; }
        // Stride between visible-next piece bytes: PPT1 = 4, PPT2 = 8
        // (PPTAI.GetPPTNext vs PPT2AI.GetPPTNext).
        public abstract int NextStride { get; }

        public abstract long GetPlayerMainAddress(IMemoryReader m, int player);
        public abstract long GetBoardPointer(IMemoryReader m, int player);
        public abstract int GetHold(IMemoryReader m, int player);
        public abstract long GetNextPointer(IMemoryReader m, int player);
        public abstract long GetNextBagPointer(IMemoryReader m, int player);
        public abstract int GetNextCount(IMemoryReader m, int player);
        public abstract int GetCombo(IMemoryReader m, int player);
        public abstract int GetBtB(IMemoryReader m, int player);
        public abstract int GetBtBBuff(IMemoryReader m, int player);
        public abstract int GetComingGarbage(IMemoryReader m, int player);
        public abstract int GetOverheadGarbage(IMemoryReader m, int player);
        public abstract int GetGameState(IMemoryReader m, int player);
        public abstract int GetMatchFrames(IMemoryReader m);
        public abstract bool GetStartAnimation(IMemoryReader m);
        public abstract bool GetIsOnline(IMemoryReader m);
        public abstract bool GetMatching(IMemoryReader m);
        public abstract PieceState GetPieceState(IMemoryReader m, int player);

        protected static PieceState ReadPieceBlock(IMemoryReader m, long blockPtr)
        {
            var s = new PieceState();
            if (blockPtr == 0) return s;
            s.X = m.ReadByte(blockPtr + 12);
            s.Y = m.ReadByte(blockPtr + 16);
            s.GhostY = m.ReadByte(blockPtr + 20);
            s.Rotation = m.ReadByte(blockPtr + 24);
            s.LockDown = m.ReadByte(blockPtr + 28);
            return s;
        }

    }

    // PPT2 — "puyopuyotetris2" (Memory2, Hoiko.all.cs 5518-5827).
    public sealed class Ppt2Profile : PptProfile
    {
        private const long RootOff = 0x1DF0658;      // base + 31393368
        private const long WholeFramesOff = 0x1F2F8DC; // base + 32700636

        public override string Name { get { return "ppt2"; } }
        public override string ProcessName { get { return "puyopuyotetris2"; } }
        public override int NextStride { get { return 8; } }

        private static long Root(IMemoryReader m) { return m.ReadInt64(m.BaseAddress + RootOff); }

        public override long GetPlayerMainAddress(IMemoryReader m, int player)
        {
            long root = Root(m);
            return m.ReadInt64(m.ReadInt64(root + (player + 22) * 24) + 136);
        }

        public override long GetBoardPointer(IMemoryReader m, int player)
        {
            long main = GetPlayerMainAddress(m, player);
            return m.ReadInt64(m.ReadInt64(main + 7352) + 24);
        }

        public override int GetHold(IMemoryReader m, int player)
        {
            long main = GetPlayerMainAddress(m, player);
            long num = m.ReadInt64(main + 7368) + 8;
            return num < 8388608 ? -1 : m.ReadInt32(num);
        }

        public override long GetNextPointer(IMemoryReader m, int player)
        {
            long root = Root(m);
            return m.ReadInt64(m.ReadInt64(root + (player + 22) * 24) + 152) + 360;
        }

        public override long GetNextBagPointer(IMemoryReader m, int player)
        {
            return GetPlayerMainAddress(m, player) + 6908;
        }

        public override int GetNextCount(IMemoryReader m, int player)
        {
            return m.ReadByte(GetPlayerMainAddress(m, player) + 6908 + 484);
        }

        public override int GetCombo(IMemoryReader m, int player) { return m.ReadByte(GetPlayerMainAddress(m, player) + 7396); }
        public override int GetBtB(IMemoryReader m, int player) { return m.ReadByte(GetPlayerMainAddress(m, player) + 7397); }
        public override int GetBtBBuff(IMemoryReader m, int player) { return m.ReadByte(GetPlayerMainAddress(m, player) + 7412); }
        public override int GetGameState(IMemoryReader m, int player) { return m.ReadInt32(GetPlayerMainAddress(m, player) + 752); }

        public override int GetComingGarbage(IMemoryReader m, int player)
        {
            if (player > 1) return 0;
            int q = 1 - player;
            long root = Root(m);
            long t1 = m.ReadInt64(root + q * 24 + 544);
            long t2 = m.ReadInt64(q * 16 + t1);
            long t3 = m.ReadInt64(t2 + 40);
            long t4 = m.ReadInt64(t3 + 176);
            return m.ReadInt32(q * 36 + t4 + 52);
        }

        public override int GetOverheadGarbage(IMemoryReader m, int player)
        {
            long main = GetPlayerMainAddress(m, player);
            return m.ReadInt32(m.ReadInt64(m.ReadInt64(main + 96) + 176) + 336);
        }

        public override int GetMatchFrames(IMemoryReader m)
        {
            return m.ReadInt32(Root(m) + 772);
        }

        public override bool GetStartAnimation(IMemoryReader m)
        {
            return m.ReadInt64(m.ReadInt64(m.ReadInt64(Root(m) + 640) + 192)) != 0;
        }

        public override bool GetIsOnline(IMemoryReader m)
        {
            return m.ReadByte(m.BaseAddress + 0x1F281D0) > 0
                && m.ReadInt64(m.ReadInt64(m.BaseAddress + 0x1E01F58) + 24) != 0;
        }

        public override bool GetMatching(IMemoryReader m) { return Root(m) != 0; }

        public override PieceState GetPieceState(IMemoryReader m, int player)
        {
            long main = GetPlayerMainAddress(m, player);
            return ReadPieceBlock(m, m.ReadInt64(main + 7360));
        }
    }

    // PPT1 — "puyopuyotetris" (Memory, Hoiko.all.cs 5201-5497).
    // Absolute VAs in the binary converted to base-relative (base 0x140000000).
    public sealed class Ppt1Profile : PptProfile
    {
        private const long RootPtrOff = 0x461B20;    // absolute 0x140461B20 (5373303584)
        private const long WholeFramesOff = 0x461B7C; // absolute 0x140461B7C

        public override string Name { get { return "ppt"; } }
        public override string ProcessName { get { return "puyopuyotetris"; } }
        public override int NextStride { get { return 4; } }

        private static long Root(IMemoryReader m) { return m.ReadInt64(m.BaseAddress + RootPtrOff); }

        public override long GetPlayerMainAddress(IMemoryReader m, int player)
        {
            long root = Root(m);
            return m.ReadInt64(m.ReadInt64(root + (player + 111) * 8) + 168);
        }

        public override long GetBoardPointer(IMemoryReader m, int player)
        {
            long main = GetPlayerMainAddress(m, player);
            return m.ReadInt64(m.ReadInt64(main + 960) + 24);
        }

        public override int GetHold(IMemoryReader m, int player)
        {
            long main = GetPlayerMainAddress(m, player);
            long num = m.ReadInt64(main + 976) + 8;
            return num < 8388608 ? -1 : m.ReadInt32(num);
        }

        public override long GetNextPointer(IMemoryReader m, int player)
        {
            long root = Root(m);
            return m.ReadInt64(m.ReadInt64(root + (player + 111) * 8) + 184) + 348;
        }

        public override long GetNextBagPointer(IMemoryReader m, int player)
        {
            return GetPlayerMainAddress(m, player) + 800;
        }

        public override int GetNextCount(IMemoryReader m, int player)
        {
            return m.ReadByte(GetPlayerMainAddress(m, player) + 800 + 184);
        }

        public override int GetCombo(IMemoryReader m, int player) { return m.ReadByte(GetPlayerMainAddress(m, player) + 988); }
        public override int GetBtB(IMemoryReader m, int player) { return m.ReadByte(GetPlayerMainAddress(m, player) + 989); }
        public override int GetBtBBuff(IMemoryReader m, int player) { return m.ReadByte(GetPlayerMainAddress(m, player) + 1002); }
        public override int GetGameState(IMemoryReader m, int player) { return m.ReadInt32(GetPlayerMainAddress(m, player) + 128); }

        public override int GetComingGarbage(IMemoryReader m, int player)
        {
            // Memory.GetComingGarbage(playerNo) -> (playerNo, from = 1 - playerNo);
            // the inner form returns a BYTE (PPT2 returns an int32).
            int from = 1 - player;
            long root = Root(m);
            long t = m.ReadInt64(root + (player + 111) * 8);
            return m.ReadByte(from * 36 + m.ReadInt64(t + 208) + 52);
        }

        public override int GetOverheadGarbage(IMemoryReader m, int player)
        {
            long root = Root(m);
            long t = m.ReadInt64(root + (player + 111) * 8);
            return m.ReadInt32(m.ReadInt64(t + 208) + 96);
        }

        public override int GetMatchFrames(IMemoryReader m)
        {
            return m.ReadInt32(Root(m) + 1060);
        }

        public override bool GetStartAnimation(IMemoryReader m)
        {
            return m.ReadInt64(m.ReadInt64(m.ReadInt64(Root(m) + 936) + 184)) != 0;
        }

        public override bool GetIsOnline(IMemoryReader m)
        {
            return m.ReadByte(m.BaseAddress + 0x59894C) > 0;
        }

        public override bool GetMatching(IMemoryReader m) { return Root(m) != 0; }

        public override PieceState GetPieceState(IMemoryReader m, int player)
        {
            long main = GetPlayerMainAddress(m, player);
            return ReadPieceBlock(m, m.ReadInt64(main + 968));
        }
    }
}
