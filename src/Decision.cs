// Brain side: the pfserve child-process protocol.
// Record layout: tools/s2-lab/gpu-codec.ts encodeDecisionRecord (108 u32).
// Serve block layout: persistent/pfserve.c run_decision_r15 (compact form).
// Spawn convention: tools/s2-lab/board.ts:41 — a 40-row board carries the
// active piece at rotation 0, x 3, y 19 (rows - 21).
using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace AttaxPpt
{
    public struct Decision
    {
        public int Status;      // 0 ok, 1 no move, 2 kernel error
        public int Kind;        // MinoType of the placed piece
        public int Rotation;
        public int X;
        public int Y;
        public int LastSrs;
        public int Tspin;
        public bool UsedHold;
        public double Value;
        public long Nodes;
        public int Depth;
        public double WallMs;
        public double GpuMs;
    }

    public static class DecisionRecordBuilder
    {
        public const int Words = 108;

        // canHold: whether hold is still available for this piece (the game
        // only exposes it implicitly; the turn loop tracks it).
        public static byte[] Build(GameSnapshot s, bool canHold)
        {
            var w = new uint[Words];
            for (int r = 0; r < 40; r++) w[r] = s.PfRow(r);
            // Words 40..79 (garbage-row masks) stay 0: PPT memory exposes a
            // pending-garbage COUNT, not per-row masks (design memo §3).
            w[80] = 40;
            int preview = Math.Min(s.NextKnown - 1, 13);
            if (preview < 0) preview = 0;
            w[81] = (uint)(1 + preview);
            w[82] = (uint)KindMap.ToWire(s.Next[0]);
            for (int i = 0; i < 13; i++)
            {
                // Beyond the known preview the lab's encoder writes 0.
                w[83 + i] = i < preview ? (uint)KindMap.ToWire(s.Next[1 + i]) : 0u;
            }
            w[96] = 0;   // active rotation (spawn)
            w[97] = 3;   // active x (spawn anchor)
            w[98] = 19;  // active y (40 rows - 21, board.ts:41)
            w[99] = s.Hold == KindMap.None ? 0xFFFFFFFFu : (uint)KindMap.ToWire(s.Hold);
            w[100] = canHold ? 1u : 0u;
            w[101] = (uint)s.Combo;
            w[102] = (uint)s.ComingGarbage;
            // PPT tracks B2B as a flag, not a chain count (design memo §3).
            w[103] = s.BtB != 0 ? 1u : 0u;
            w[104] = 0;  // dueThisLock: not exposed by PPT memory in this form
            w[105] = 0;  // root T-slot feature: not computed by the adapter (memo §3)
            ulong frame = s.MatchFrames < 0 ? 0UL : (ulong)s.MatchFrames;
            w[106] = (uint)(frame & 0xFFFFFFFF);
            w[107] = (uint)(frame >> 32);

            var bytes = new byte[Words * 4];
            Buffer.BlockCopy(w, 0, bytes, 0, bytes.Length);
            return bytes;
        }
    }

    public static class ServeBlockParser
    {
        // Compact block: u32 status; head (6 i32 placement, u32 usedHold,
        // f64 value, u64 nodes, u32 depth); u32 nCand; candidates (36 B
        // each); u32 nPlies (0); trailer 4 x f64 (wall, gpu, 0, wall-gpu).
        public static Decision Parse(byte[] block)
        {
            if (block.Length < 56) throw new InvalidDataException("serve block too short: " + block.Length);
            var d = new Decision();
            d.Status = BitConverter.ToInt32(block, 0);
            if (d.Status == 2) throw new InvalidOperationException("pfserve: kernel error (serve status 2)");
            d.Kind = KindMap.FromWire(BitConverter.ToInt32(block, 4));
            d.Rotation = BitConverter.ToInt32(block, 8);
            d.X = BitConverter.ToInt32(block, 12);
            d.Y = BitConverter.ToInt32(block, 16);
            d.LastSrs = BitConverter.ToInt32(block, 20);
            d.Tspin = BitConverter.ToInt32(block, 24);
            d.UsedHold = BitConverter.ToUInt32(block, 28) != 0;
            d.Value = BitConverter.ToDouble(block, 32);
            d.Nodes = BitConverter.ToInt64(block, 40);
            d.Depth = BitConverter.ToInt32(block, 48);
            int trailer = block.Length - 32;
            if (trailer >= 56)
            {
                d.WallMs = BitConverter.ToDouble(block, trailer);
                d.GpuMs = BitConverter.ToDouble(block, trailer + 8);
            }
            return d;
        }
    }

    public interface IBrain
    {
        Decision Decide(byte[] record);
    }

    public sealed class PfServeClient : IBrain, IDisposable
    {
        private readonly Process _proc;
        private readonly Stream _stdin;
        private readonly Stream _stdout;
        public string DeviceBanner { get; private set; }

        // exe: path to pfserve.exe; spv/tables: engine data files.
        // gpuProfile: "guideline" for PPT (env ATTAX_GPU_PROFILE).
        // gpuDevice: optional device-name substring (pfserve argv[4] slot is
        // G-or-device; a non-numeric string is taken as the device name).
        public PfServeClient(string exe, string spv, string tables, string gpuProfile, string gpuDevice)
        {
            var psi = new ProcessStartInfo();
            psi.FileName = exe;
            psi.Arguments = "serve " + Quote(spv) + " " + Quote(tables) + (gpuDevice != null ? " " + Quote(gpuDevice) : "");
            psi.UseShellExecute = false;
            psi.RedirectStandardInput = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.EnvironmentVariables["ATTAX_GPU_PROFILE"] = gpuProfile;
            _proc = Process.Start(psi);
            _stdin = _proc.StandardInput.BaseStream;
            _stdout = _proc.StandardOutput.BaseStream;

            // Readiness is the stderr banner: "selected: <device> (...)".
            var banner = new StringBuilder();
            var ready = new ManualResetEvent(false);
            var thread = new Thread(() =>
            {
                string line;
                while ((line = _proc.StandardError.ReadLine()) != null)
                {
                    banner.AppendLine(line);
                    if (line.Contains("selected:")) { ready.Set(); }
                }
            });
            thread.IsBackground = true;
            thread.Start();
            if (!ready.WaitOne(30000))
                throw new TimeoutException("pfserve did not report a device within 30 s. stderr: " + banner);
            DeviceBanner = banner.ToString().Trim();
        }

        private static string Quote(string s) { return "\"" + s + "\""; }

        public Decision Decide(byte[] record)
        {
            if (record.Length != DecisionRecordBuilder.Words * 4)
                throw new ArgumentException("record must be 432 bytes");
            _stdin.Write(record, 0, record.Length);
            _stdin.Flush();
            var hdr = ReadExact(8);
            int status = BitConverter.ToInt32(hdr, 0);
            int len = BitConverter.ToInt32(hdr, 4);
            if (len < 0 || len > 16 * 1024 * 1024) throw new InvalidDataException("serve block length implausible: " + len);
            var block = ReadExact(len);
            var d = ServeBlockParser.Parse(block);
            if (d.Status != status) d.Status = status;
            return d;
        }

        private byte[] ReadExact(int n)
        {
            var buf = new byte[n];
            int off = 0;
            while (off < n)
            {
                int got = _stdout.Read(buf, off, n - off);
                if (got == 0) throw new EndOfStreamException("pfserve closed stdout");
                off += got;
            }
            return buf;
        }

        public void Dispose()
        {
            try { _stdin.Close(); } catch { }
            try { if (!_proc.HasExited) _proc.Kill(); } catch { }
            _proc.Dispose();
        }
    }
}
