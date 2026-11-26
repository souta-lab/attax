// AttaxPpt — Attax (pfserve) playing Puyo Puyo Tetris / PPT2 through a
// virtual Xbox 360 controller, modelled on Hoiko's implementation.
// See DESIGN-PPT-ADAPTER-2026-11-25.md for the full design and sources.
//
// Usage:
//   AttaxPpt.exe                      open the GUI (settings / start /
//                                     stop / probe / log)
//   AttaxPpt.exe --gui                same, explicitly
//   AttaxPpt.exe [--game ppt|ppt2] [--player 1-4] [--speed 25]
//                [--viewnext 12] [--turns N] [--dry-run] [--probe]
//                [--pfserve path] [--spv path] [--tables path]
//                [--profile guideline] [--gpu "RTX 4070"]
//                [--confirm-timeout 2000]
//                                     run in the console (any flag
//                                     selects console mode)
// Settings may also come from attax-ppt.ini next to the exe (key=value);
// command-line values win.
using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace AttaxPpt
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            var opts = SessionOptions.Load(args);
            bool gui = args.Length == 0 || SessionOptions.Has(opts, "gui");
            if (gui)
            {
                HideOwnConsoleWindow();
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new MainForm(opts));
                return 0;
            }

            var session = new AdapterSession(opts, Console.Out, null, false);
            Console.CancelKeyPress += (s, e) =>
            {
                e.Cancel = true;
                session.RequestStop();
            };
            return session.Run();
        }

        // The exe is a console-subsystem binary so CLI runs keep their
        // console. When it was launched by double-click (this process is
        // the only one attached to the console), hide the console window
        // behind the GUI; when launched from a shell, leave it alone.
        private static void HideOwnConsoleWindow()
        {
            try
            {
                var pids = new uint[2];
                if (GetConsoleProcessList(pids, 2) == 1)
                {
                    IntPtr hwnd = GetConsoleWindow();
                    if (hwnd != IntPtr.Zero) ShowWindow(hwnd, 0 /* SW_HIDE */);
                }
            }
            catch { /* cosmetic only */ }
        }

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetConsoleWindow();

        [DllImport("kernel32.dll")]
        private static extern uint GetConsoleProcessList(uint[] pids, uint count);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    }
}
