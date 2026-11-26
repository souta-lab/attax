// Minimal GUI for AttaxPpt, in Hoiko's shape: a small window with the
// player settings, Start / Stop / Probe buttons, a status line and a
// scrolling log. All engine work runs on a background thread through
// AdapterSession (Session.cs) — the same flow the console entry runs.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace AttaxPpt
{
    internal sealed class MainForm : Form
    {
        private readonly Dictionary<string, string> _initial;

        private ComboBox _game;
        private NumericUpDown _player;
        private NumericUpDown _speed;
        private NumericUpDown _viewNext;
        private TextBox _gpu;
        private CheckBox _dryRun;
        private Button _start;
        private Button _stop;
        private Button _probe;
        private Button _cleanup;
        private Button[] _padButtons;
        private Label _status;
        private TextBox _log;
        private System.Windows.Forms.Timer _timer;

        private AdapterSession _session;
        private Thread _worker;
        private volatile bool _running;
        private string _phase = "Idle";

        public MainForm(Dictionary<string, string> initial)
        {
            _initial = initial;
            BuildUi();
            LoadSettings();
            _timer = new System.Windows.Forms.Timer();
            _timer.Interval = 300;
            _timer.Tick += (s, e) => RefreshStatus();
            _timer.Start();
        }

        private void BuildUi()
        {
            Text = "Attax for PPT";
            ClientSize = new Size(460, 680);
            MinimumSize = new Size(420, 560);
            FormBorderStyle = FormBorderStyle.Sizable;
            StartPosition = FormStartPosition.CenterScreen;

            var settings = new GroupBox();
            settings.Text = "Settings";
            settings.SetBounds(8, 8, 444, 118);
            settings.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            Controls.Add(settings);

            AddLabel(settings, "Game", 12, 24);
            _game = new ComboBox();
            _game.DropDownStyle = ComboBoxStyle.DropDownList;
            _game.Items.AddRange(new object[] { "PPT", "PPT2" });
            _game.SetBounds(64, 20, 80, 24);
            settings.Controls.Add(_game);

            AddLabel(settings, "Player", 164, 24);
            _player = new NumericUpDown();
            _player.Minimum = 1; _player.Maximum = 4;
            _player.SetBounds(216, 20, 52, 24);
            settings.Controls.Add(_player);

            AddLabel(settings, "Speed", 292, 24);
            _speed = new NumericUpDown();
            _speed.Minimum = 1; _speed.Maximum = 100;
            _speed.SetBounds(344, 20, 60, 24);
            settings.Controls.Add(_speed);

            AddLabel(settings, "Next", 12, 56);
            _viewNext = new NumericUpDown();
            _viewNext.Minimum = 5; _viewNext.Maximum = 14;
            _viewNext.SetBounds(64, 52, 52, 24);
            settings.Controls.Add(_viewNext);

            AddLabel(settings, "GPU", 164, 56);
            _gpu = new TextBox();
            _gpu.SetBounds(216, 52, 188, 24);
            settings.Controls.Add(_gpu);

            _dryRun = new CheckBox();
            _dryRun.Text = "Dry run (log only, no controller)";
            _dryRun.SetBounds(12, 86, 260, 22);
            settings.Controls.Add(_dryRun);

            _start = new Button();
            _start.Text = "Start";
            _start.SetBounds(8, 134, 100, 30);
            _start.Click += (s, e) => StartSession(false);
            Controls.Add(_start);

            _stop = new Button();
            _stop.Text = "Stop";
            _stop.SetBounds(116, 134, 100, 30);
            _stop.Enabled = false;
            _stop.Click += (s, e) => { if (_session != null) _session.RequestStop(); };
            Controls.Add(_stop);

            _probe = new Button();
            _probe.Text = "Probe";
            _probe.SetBounds(224, 134, 100, 30);
            _probe.Click += (s, e) => StartSession(true);
            Controls.Add(_probe);

            // Manual cleanup for leftover virtual controllers: plugs
            // a crashed or killed run left in the driver can block
            // every slot and can also push a fresh pad out of the
            // game's controller order. The button unplugs ALL of
            // them — including controllers other apps (Hoiko) made —
            // so the caution sits right next to it, and it is
            // disabled while a session is running.
            _cleanup = new Button();
            _cleanup.Text = "Clean up leftover controllers";
            _cleanup.SetBounds(8, 170, 220, 28);
            _cleanup.Click += (s, e) => CleanupPads();
            Controls.Add(_cleanup);

            var cleanupHint = new Label();
            cleanupHint.Text = "Unplugs every virtual controller,\nincluding Hoiko's. Press it before\nstarting Hoiko or this app.";
            cleanupHint.SetBounds(236, 168, 216, 32);
            Controls.Add(cleanupHint);

            // Manual pad panel (Hoiko's shape): the bot never drives
            // menus, so character select is done by hand here — D-pad to
            // move, A to confirm. Taps go through the session's pad gate,
            // the same lock automatic play reports through.
            var padBox = new GroupBox();
            padBox.Text = "Pad (manual — menus / character select)";
            padBox.SetBounds(8, 206, 444, 140);
            padBox.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            Controls.Add(padBox);

            var padList = new System.Collections.Generic.List<Button>();
            // D-pad cross on the left.
            padList.Add(AddPadButton(padBox, "↑", 56, 20, PadButtons.Up));
            padList.Add(AddPadButton(padBox, "←", 18, 58, PadButtons.Left));
            padList.Add(AddPadButton(padBox, "→", 94, 58, PadButtons.Right));
            padList.Add(AddPadButton(padBox, "↓", 56, 96, PadButtons.Down));
            // ABXY diamond on the right (Xbox layout: Y top, X left, B right, A bottom).
            padList.Add(AddPadButton(padBox, "Y", 333, 20, PadButtons.Y));
            padList.Add(AddPadButton(padBox, "X", 295, 58, PadButtons.X));
            padList.Add(AddPadButton(padBox, "B", 371, 58, PadButtons.B));
            padList.Add(AddPadButton(padBox, "A", 333, 96, PadButtons.A));
            _padButtons = padList.ToArray();

            var padHint = new Label();
            padHint.Text = "Menus are not automated.\nAt character select: move with\nthe pad, press A to confirm.\nThe bot plays from the first piece.";
            padHint.SetBounds(142, 36, 148, 72);
            padBox.Controls.Add(padHint);

            _status = new Label();
            _status.Text = "Status: Idle";
            _status.SetBounds(8, 354, 444, 22);
            _status.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            Controls.Add(_status);

            _log = new TextBox();
            _log.Multiline = true;
            _log.ReadOnly = true;
            _log.ScrollBars = ScrollBars.Vertical;
            _log.Font = new Font("Consolas", 9f);
            _log.SetBounds(8, 380, 444, 292);
            _log.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            Controls.Add(_log);
        }

        private Button AddPadButton(Control parent, string text, int x, int y, PadButtons buttons)
        {
            var button = new Button();
            button.Text = text;
            button.SetBounds(x, y, 34, 34);
            button.Enabled = false;
            var captured = buttons;
            button.Click += (s, e) => ManualTap(captured);
            parent.Controls.Add(button);
            return button;
        }

        // Fire one manual tap off the UI thread (the tap holds briefly
        // under the pad gate; the click must not block the window).
        private void ManualTap(PadButtons buttons)
        {
            var session = _session;
            if (session == null) return;
            ThreadPool.QueueUserWorkItem(_ => session.ManualPress(buttons));
        }

        // The cleanup button: unplug every virtual controller on the
        // bus (see ScpCleanup). Runs off the UI thread; disabled while
        // a session is running so it can never pull the live
        // controller mid-match.
        private void CleanupPads()
        {
            if (_running) return;
            _cleanup.Enabled = false;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try { ScpPad.UnplugAll(new GuiTextWriter(this)); }
                catch (Exception ex) { AppendLog("[pad] cleanup failed: " + ex.Message); }
                finally
                {
                    if (IsHandleCreated)
                        BeginInvoke((Action)(() => { if (!_running) _cleanup.Enabled = true; }));
                }
            });
        }

        private static void AddLabel(Control parent, string text, int x, int y)
        {
            var label = new Label();
            label.Text = text;
            label.SetBounds(x, y + 3, 52, 18);
            parent.Controls.Add(label);
        }

        private void LoadSettings()
        {
            _game.SelectedIndex = SessionOptions.Get(_initial, "game", "ppt") == "ppt2" ? 1 : 0;
            _player.Value = Clamp(int.Parse(SessionOptions.Get(_initial, "player", "1")), 1, 4);
            _speed.Value = Clamp(int.Parse(SessionOptions.Get(_initial, "speed", "25")), 1, 100);
            _viewNext.Value = Clamp(int.Parse(SessionOptions.Get(_initial, "viewnext", "12")), 5, 14);
            string gpu;
            if (_initial.TryGetValue("gpu", out gpu)) _gpu.Text = gpu;
            _dryRun.Checked = SessionOptions.Has(_initial, "dry-run");
        }

        private static decimal Clamp(int v, int lo, int hi)
        {
            return v < lo ? lo : (v > hi ? hi : v);
        }

        private Dictionary<string, string> CollectOptions()
        {
            var opts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in _initial) opts[kv.Key] = kv.Value;
            opts["game"] = _game.SelectedIndex == 1 ? "ppt2" : "ppt";
            opts["player"] = ((int)_player.Value).ToString();
            opts["speed"] = ((int)_speed.Value).ToString();
            opts["viewnext"] = ((int)_viewNext.Value).ToString();
            if (_gpu.Text.Trim().Length > 0) opts["gpu"] = _gpu.Text.Trim();
            else opts.Remove("gpu");
            if (_dryRun.Checked) opts["dry-run"] = "true";
            else opts.Remove("dry-run");
            opts.Remove("probe");
            opts.Remove("turns");
            return opts;
        }

        private void StartSession(bool probe)
        {
            if (_running) return;
            var opts = CollectOptions();
            if (!probe)
            {
                try { SessionOptions.SavePlayerSettings(opts); }
                catch (Exception ex) { AppendLog("could not save attax-ppt.ini: " + ex.Message); }
            }
            _session = new AdapterSession(opts, new GuiTextWriter(this), SetPhase, true);
            _running = true;
            SetControlsRunning(true);
            _phase = probe ? "Probing" : "Starting";
            RefreshStatus();
            var session = _session;
            _worker = new Thread(() =>
            {
                try
                {
                    if (probe) session.RunProbe();
                    else session.Run();
                }
                catch (Exception ex)
                {
                    AppendLog("fatal: " + ex.Message);
                    SetPhase("Error: " + ex.Message);
                }
                finally
                {
                    BeginInvoke((Action)(() =>
                    {
                        _running = false;
                        SetControlsRunning(false);
                        RefreshStatus();
                    }));
                }
            });
            _worker.IsBackground = true;
            _worker.Start();
        }

        private void SetControlsRunning(bool running)
        {
            _start.Enabled = !running;
            _probe.Enabled = !running;
            _cleanup.Enabled = !running;
            _stop.Enabled = running;
            _game.Enabled = !running;
            _player.Enabled = !running;
            _speed.Enabled = !running;
            _viewNext.Enabled = !running;
            _gpu.Enabled = !running;
            _dryRun.Enabled = !running;
        }

        private void SetPhase(string phase)
        {
            _phase = phase;
            if (IsHandleCreated) BeginInvoke((Action)RefreshStatus);
        }

        private void RefreshStatus()
        {
            string text = "Status: " + _phase;
            if (_running && _session != null && _session.TurnsPlayed > 0)
            {
                text += "  (turns: " + _session.TurnsPlayed;
                if (_session.GiveUps > 0) text += ", give-ups: " + _session.GiveUps;
                text += ")";
            }
            _status.Text = text;
            // The manual pad is live only while a session owns a
            // plugged-in controller (never during Probe).
            bool padLive = _running && _session != null && _session.ManualPadAvailable;
            if (_padButtons != null)
                foreach (var b in _padButtons) b.Enabled = padLive;
        }

        internal void AppendLog(string line)
        {
            if (!IsHandleCreated) return;
            BeginInvoke((Action)(() =>
            {
                _log.AppendText(line + Environment.NewLine);
                // Keep the log bounded on long sessions.
                if (_log.TextLength > 65536)
                    _log.Text = _log.Text.Substring(_log.TextLength - 32768);
            }));
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (_running && _session != null)
            {
                _session.RequestStop();
                if (_worker != null && !_worker.Join(3000))
                {
                    // The worker is a background thread: once the form
                    // closes, the process exits and its finally (which
                    // unplugs the controller) may never run. A plug
                    // left in the driver blocks every later run, so
                    // unplug from here instead of trusting the thread.
                    _session.ForceDisconnectPad();
                }
            }
            base.OnFormClosing(e);
        }

        // TextWriter that forwards session log lines into the form's log box.
        private sealed class GuiTextWriter : TextWriter
        {
            private readonly MainForm _form;
            private readonly StringBuilder _pending = new StringBuilder();

            public GuiTextWriter(MainForm form) { _form = form; }

            public override Encoding Encoding { get { return Encoding.UTF8; } }

            public override void Write(char c)
            {
                if (c == '\n')
                {
                    FlushLine();
                }
                else if (c != '\r')
                {
                    _pending.Append(c);
                }
            }

            public override void Write(string value)
            {
                if (value == null) return;
                foreach (char c in value) Write(c);
            }

            public override void WriteLine(string value)
            {
                if (value != null) _pending.Append(value);
                FlushLine();
            }

            public override void WriteLine()
            {
                FlushLine();
            }

            private void FlushLine()
            {
                _form.AppendLog(_pending.ToString());
                _pending.Length = 0;
            }
        }
    }
}
