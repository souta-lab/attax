// State snapshot assembly: Hoiko's GetPPTBoard / GetPPTNext / GetPPTHold
// (PPTAI 4061-4166, PPT2AI 2557-2662) plus the versus metadata NextTurn
// reads (combo, b2b). Piece identity uses Hoiko's MinoType numbering
// throughout the adapter: I=0 J=1 L=2 O=3 T=4 S=5 Z=6 None=7.
using System;

namespace AttaxPpt
{
    public static class KindMap
    {
        public const int None = 7;

        // Game piece id -> MinoType (Hoiko's switch, identical in both games):
        // 0->S(5) 1->Z(6) 2->J(1) 3->L(2) 4->T(4) 5->O(3) 6->I(0), else None.
        private static readonly int[] GameToMino = { 5, 6, 1, 2, 4, 3, 0 };

        // MinoType -> pfserve wire kind (gpu-codec.ts KIND_INDEX:
        // I=0 O=1 T=2 S=3 Z=4 J=5 L=6), indexed by MinoType (I0 J1 L2 O3 T4 S5 Z6).
        private static readonly int[] MinoToWire = { 0, 5, 6, 1, 2, 3, 4 };

        // pfserve wire kind -> MinoType.
        private static readonly int[] WireToMino = { 0, 3, 4, 5, 6, 1, 2 };

        public static int FromGameId(int gameId)
        {
            return gameId >= 0 && gameId < 7 ? GameToMino[gameId] : None;
        }

        public static int ToWire(int mino)
        {
            return mino >= 0 && mino < 7 ? MinoToWire[mino] : 0;
        }

        public static int FromWire(int wire)
        {
            return wire >= 0 && wire < 7 ? WireToMino[wire] : None;
        }

        public static string Name(int mino)
        {
            switch (mino)
            {
                case 0: return "I";
                case 1: return "J";
                case 2: return "L";
                case 3: return "O";
                case 4: return "T";
                case 5: return "S";
                case 6: return "Z";
                default: return "-";
            }
        }
    }

    public sealed class GameSnapshot
    {
        // Occupancy [col, row], col 0..9 left-to-right, row 0..31 bottom-up.
        public readonly bool[,] Board = new bool[10, 32];
        // MinoType queue: [0] is the falling piece, then previews. Up to 14.
        public readonly int[] Next = new int[14];
        public int NextKnown;      // entries filled in Next (rest are None)
        public int Hold;           // MinoType or KindMap.None
        public int Combo;
        public int BtB;            // raw byte from the game (flag-like)
        public int BtBBuff;
        public int ComingGarbage;  // lines queued against this player
        public int OverheadGarbage;
        public int GameState;
        public int MatchFrames;
        public PieceState Piece;   // live falling piece at snapshot time

        public int StackHeight
        {
            get
            {
                int h = 0;
                for (int c = 0; c < 10; c++)
                    for (int r = 0; r < 32; r++)
                        if (Board[c, r] && r + 1 > h) h = r + 1;
                return h;
            }
        }

        // pfserve board row (bit c = column c), rows 0..39; rows 32+ are 0.
        public uint PfRow(int row)
        {
            if (row >= 32) return 0;
            uint mask = 0;
            for (int c = 0; c < 10; c++)
                if (Board[c, row]) mask |= 1u << c;
            return mask;
        }
    }

    public static class SnapshotReader
    {
        // viewNext mirrors Hoiko's config: 5 visible from the next pointer;
        // above 5 the remainder comes from the bag array (up to 14 total).
        public static GameSnapshot Read(PptProfile profile, IMemoryReader m, int player, int viewNext)
        {
            var s = new GameSnapshot();

            long boardPtr = profile.GetBoardPointer(m, player);
            if (boardPtr != 0)
            {
                for (int col = 0; col < 10; col++)
                {
                    long colPtr = m.ReadInt64(boardPtr + col * 8);
                    if (colPtr == 0) continue;
                    for (int row = 0; row < 32; row++)
                    {
                        // A cell is filled iff its int32 >= 0 (GetPPTBoard).
                        if (m.ReadInt32(colPtr + row * 4) >= 0)
                            s.Board[col, row] = true;
                    }
                }
            }

            for (int i = 0; i < 14; i++) s.Next[i] = KindMap.None;
            long nextPtr = profile.GetNextPointer(m, player);
            int known = 0;
            if (nextPtr != 0)
            {
                for (int i = 0; i < 5; i++)
                {
                    s.Next[i] = KindMap.FromGameId(m.ReadByte(nextPtr + i * profile.NextStride));
                    known = i + 1;
                }
            }
            if (viewNext > 5)
            {
                long bag = profile.GetNextBagPointer(m, player);
                int count = profile.GetNextCount(m, player);
                if (bag != 0 && count < 14)
                {
                    int fill = Math.Min(14 - count, 14 - 5);
                    for (int i = 0; i < fill; i++)
                    {
                        s.Next[5 + i] = KindMap.FromGameId(m.ReadByte(bag + (count + i) * 4));
                        if (5 + i + 1 > known) known = 5 + i + 1;
                    }
                }
            }
            s.NextKnown = known;

            s.Hold = KindMap.FromGameId(profile.GetHold(m, player));
            s.Combo = profile.GetCombo(m, player);
            s.BtB = profile.GetBtB(m, player);
            s.BtBBuff = profile.GetBtBBuff(m, player);
            s.ComingGarbage = profile.GetComingGarbage(m, player);
            s.OverheadGarbage = profile.GetOverheadGarbage(m, player);
            s.GameState = profile.GetGameState(m, player);
            s.MatchFrames = profile.GetMatchFrames(m);
            s.Piece = profile.GetPieceState(m, player);
            return s;
        }
    }
}
