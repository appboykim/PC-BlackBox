using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace PCBlackBox
{
    enum TestState { Ready, Running, Done }
    enum StopReason { Goal, User, Overheat, WindowsShutdown }

    // 640×480 고정 화면. 좌표는 모두 96dpi 기준이고 화면 배율(s)만큼 확대한다.
    class MainForm : Form
    {
        [DllImport("kernel32.dll")] private static extern uint SetThreadExecutionState(uint flags);
        private const uint KeepAwake = 0x80000000 | 0x00000001 | 0x00000002;

        private static readonly Color Bg = Color.FromArgb(20, 23, 28), Panel = Color.FromArgb(28, 33, 40), Track = Color.FromArgb(42, 49, 59);
        private static readonly Color Ink = Color.FromArgb(232, 234, 237), Muted = Color.FromArgb(154, 163, 174);
        private static readonly Color Ok = Color.FromArgb(76, 195, 138), Bad = Color.FromArgb(242, 106, 94), Warn = Color.FromArgb(232, 176, 75), Accent = Color.FromArgb(47, 111, 222);
        private static readonly int[] HourChoices = { 1, 2, 4, 8 };

        private readonly float s;
        private readonly Settings settings;
        private readonly Recorder recorder;
        private readonly SystemMonitor monitor;
        private readonly SystemSpecs specs = new SystemSpecs();
        private readonly LoadEngine load;
        private readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        private readonly Dictionary<string, Font> fonts = new Dictionary<string, Font>();

        private readonly RadioButton[] levelButtons = new RadioButton[4];
        private readonly RadioButton[] hourButtons = new RadioButton[4];
        private TextBox customer, ticket;
        private Button action, pin, report, options;
        private readonly ToolTip tips = new ToolTip();

        private volatile TestState state = TestState.Ready;
        private readonly Stopwatch clock = new Stopwatch();
        private DateTime startedAt;
        private TimeSpan goal;
        private LoadLevel level;
        private string customerText = "", ticketText = "";
        private string headline = "검사 대기", detail = "";
        private Color headlineColor = Ink;
        private bool analyzing;
        private int hotTicks, blindTicks;
        private volatile bool loadLowered;
        private string shownTime = "00:00:00";

        public MainForm()
        {
            using (Graphics g = CreateGraphics()) s = g.DpiX / 96f;
            settings = new Settings(Program.DataDir);
            recorder = new Recorder(Program.DataDir);
            monitor = new SystemMonitor(Program.DataDir);
            load = new LoadEngine(delegate { return monitor.GpuLoad; });
            BuildUi();

            Dictionary<string, string> last = recorder.ReadLast();
            string st;
            if (last != null && last.TryGetValue("STATE", out st) && st == Recorder.Running)
            {
                analyzing = true;
                headline = "이전 검사 기록 분석 중";
                headlineColor = Warn;
                shownTime = Get(last, "ELAPSED", "00:00:00");
                action.Enabled = false;
                List<HistoryRow> history = recorder.ReadHistory();
                Shown += delegate { ThreadPool.QueueUserWorkItem(delegate { AnalyzePrevious(last, history); }); };
            }
            else if (Program.AutoStart) Shown += delegate { StartTest(); };

            specs.Loaded += delegate { Ui(delegate { Invalidate(); }); };
            specs.LoadAsync();
            monitor.Start();
            timer.Interval = 250;
            timer.Tick += delegate { OnTick(); };
            timer.Start();
        }

        private void Ui(Action a)
        {
            try { if (IsHandleCreated && !IsDisposed) BeginInvoke(a); } catch { }
        }

        private static string Get(Dictionary<string, string> d, string k, string fallback)
        {
            string v;
            return d.TryGetValue(k, out v) && v.Length > 0 ? v : fallback;
        }

        internal static string Clock(TimeSpan t)
        {
            // TimeSpan.Hours 는 24시간마다 0 으로 돌아가므로 전체 시간을 쓴다
            return string.Format("{0:00}:{1:00}:{2:00}", (int)t.TotalHours, t.Minutes, t.Seconds);
        }

        // ---------------- 화면 구성 ----------------
        private Rectangle R(float x, float y, float w, float h) { return Rectangle.Round(new RectangleF(x * s, y * s, w * s, h * s)); }

        private Font F(string family, float px, FontStyle style, bool scaled)
        {
            string key = family + px + style + scaled;
            Font f;
            if (!fonts.TryGetValue(key, out f)) fonts[key] = f = new Font(family, scaled ? px * s : px, style, GraphicsUnit.Pixel);
            return f;
        }

        private void BuildUi()
        {
            Text = "PC-BlackBox";
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            AutoScaleMode = AutoScaleMode.None;
            ClientSize = new Size((int)(640 * s), (int)(480 * s));
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Bg;
            ForeColor = Ink;
            DoubleBuffered = true;
            Font = F("Malgun Gothic", 12, FontStyle.Regular, true);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            pin = TextButton("항상 위", 446, 60);
            pin.Click += delegate { TopMost = !TopMost; pin.ForeColor = TopMost ? Ok : Muted; pin.Text = TopMost ? "항상 위 ✓" : "항상 위"; };
            report = TextButton("보고서", 516, 54);
            report.Click += delegate { try { Process.Start("explorer.exe", "\"" + Program.DataDir + "\""); } catch { } };
            options = TextButton("설정", 578, 44);
            options.Click += delegate { using (var d = new SettingsDialog(settings, s)) { d.TopMost = TopMost; d.ShowDialog(this); } };

            var levelBox = Group(50, 352, 252);
            for (int i = 0; i < 4; i++)
            {
                levelButtons[i] = Segment(levelBox, LoadEngine.Names[i], 3 + (i == 0 ? 0 : 66 + (i - 1) * 60), i == 0 ? 66 : 60);
                levelButtons[i].Checked = i == settings.Level;
            }
            var hourBox = Group(376, 352, 246);
            for (int i = 0; i < 4; i++)
            {
                hourButtons[i] = Segment(hourBox, HourChoices[i] + "시간", 3 + i * 60, 60);
                hourButtons[i].Checked = HourChoices[i] == settings.Hours;
            }
            foreach (RadioButton b in levelButtons) b.CheckedChanged += delegate { Invalidate(); };

            customer = Input("고객", 50, 130);
            ticket = Input("접수번호", 256, 120);
            action = new Button { Text = "검사 시작", Bounds = R(488, 418, 134, 42), FlatStyle = FlatStyle.Flat, BackColor = Ink, ForeColor = Bg, Font = F("Malgun Gothic", 14, FontStyle.Bold, true) };
            action.FlatAppearance.BorderSize = 0;
            action.Click += delegate { OnAction(); };
            Controls.Add(action);
            ActiveControl = action;
        }

        private Button TextButton(string text, int x, int w)
        {
            var b = new FlatTextButton { Text = text, Bounds = R(x, 8, w, 26), HoverColor = Panel, BackColor = Bg, ForeColor = Muted, Padding = Padding.Empty, Margin = Padding.Empty };
            Controls.Add(b);
            return b;
        }

        private System.Windows.Forms.Panel Group(int x, int y, int w)
        {
            var p = new System.Windows.Forms.Panel { Bounds = R(x, y, w, 34), BackColor = Panel };
            Controls.Add(p);
            return p;
        }

        private RadioButton Segment(Control parent, string text, int x, int w)
        {
            var b = new FlatRadio { Text = text, Appearance = Appearance.Button, CheckedColor = Accent, HoverColor = Track, Bounds = R(x, 3, w, 28), BackColor = Panel, ForeColor = Muted };
            parent.Controls.Add(b);
            return b;
        }

        private TextBox Input(string name, int x, int w)
        {
            var t = new TextBox { AccessibleName = name, MaxLength = 30, BorderStyle = BorderStyle.FixedSingle, BackColor = Panel, ForeColor = Ink, Bounds = R(x, 428, w, 24) };
            Controls.Add(t);
            return t;
        }

        private LoadLevel SelectedLevel()
        {
            for (int i = 0; i < 4; i++) if (levelButtons[i].Checked) return (LoadLevel)i;
            return LoadLevel.WatchOnly;
        }

        private void EnableInputs(bool on)
        {
            customer.Enabled = ticket.Enabled = options.Enabled = on;
            foreach (RadioButton b in hourButtons) b.Enabled = on || b.Checked;
            for (int i = 0; i < 4; i++) levelButtons[i].Enabled = on || levelButtons[i].Checked;
            if (on) UpdateHighAvailability();
        }

        // CPU 온도를 못 읽으면 과열 중지가 동작할 수 없으므로 "강"을 막는다
        private void UpdateHighAvailability()
        {
            bool ok = !float.IsNaN(monitor.CpuTemp);
            if (levelButtons[3].Enabled == ok) return;
            levelButtons[3].Enabled = ok;
            if (!ok && levelButtons[3].Checked) levelButtons[2].Checked = true;
            Invalidate();
        }

        // ---------------- 검사 진행 ----------------
        private void OnAction()
        {
            if (state != TestState.Running) { StartTest(); return; }
            if (MessageBox.Show(this, "검사를 여기서 끝낼까요?\n목표 시간을 채우지 않으면 결과는 \"중단\"으로 저장됩니다.", "PC-BlackBox", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes
                && state == TestState.Running)
                Finish(StopReason.User);
        }

        private void StartTest()
        {
            level = SelectedLevel();
            for (int i = 0; i < 4; i++) if (hourButtons[i].Checked) settings.Hours = HourChoices[i];
            settings.Level = (int)level;
            settings.Save();
            goal = Program.GoalSeconds > 0 ? TimeSpan.FromSeconds(Program.GoalSeconds) : TimeSpan.FromHours(settings.Hours);
            customerText = customer.Text.Trim();
            ticketText = ticket.Text.Trim();
            hotTicks = blindTicks = 0;
            loadLowered = false;
            startedAt = DateTime.Now;
            monitor.ResetSession();
            load.ResetCounters();
            clock.Restart();
            state = TestState.Running;
            // 부하를 걸기 전에 첫 기록부터 남긴다
            try { recorder.WritePulse(Pulse(Recorder.Running)); } catch { }
            recorder.Start(delegate { return Pulse(Recorder.Running); }, Sample);
            SetThreadExecutionState(KeepAwake);
            load.Start(level);
            action.Text = "검사 종료";
            EnableInputs(false);
            OnTick();
        }

        private int ErrorCount { get { return monitor.WheaFatal + monitor.Tdr + load.CpuErrors + load.GpuErrors + (load.RamErrors > 0 ? 1 : 0); } }

        private void OnTick()
        {
            if (state == TestState.Ready && !analyzing || state == TestState.Done) UpdateHighAvailability();
            if (state == TestState.Running)
            {
                shownTime = Clock(clock.Elapsed);
                int errors = ErrorCount;
                headline = errors > 0 ? "오류 감지" : "정상 작동 중";
                headlineColor = errors > 0 ? Bad : Ok;
                detail = !recorder.Healthy ? "기록 저장 실패, 디스크 확인 필요" : errors > 0 ? ErrorText() : monitor.WatcherOk ? "하드웨어 오류 0건" : "Windows 이벤트 감시 불가";

                bool hot = monitor.CpuTemp >= settings.CpuLimit || monitor.GpuTemp >= settings.GpuLimit;
                hotTicks = hot ? hotTicks + 1 : 0;
                if (hotTicks >= 20 && level != LoadLevel.WatchOnly) { Finish(StopReason.Overheat); return; } // 250ms × 20 = 5초

                // "강" 진행 중 CPU 온도를 10초간 못 읽으면 "중"으로 낮춘다
                blindTicks = level == LoadLevel.High && !loadLowered && float.IsNaN(monitor.CpuTemp) ? blindTicks + 1 : 0;
                if (blindTicks >= 40) { loadLowered = true; load.Start(LoadLevel.Medium); }

                if (clock.Elapsed >= goal) { Finish(StopReason.Goal); return; }
            }
            Invalidate();
        }

        private string ErrorText()
        {
            var p = new List<string>();
            if (monitor.WheaFatal > 0) p.Add("WHEA " + monitor.WheaFatal + "건");
            if (monitor.Tdr > 0) p.Add("GPU 응답 중지 " + monitor.Tdr + "건");
            else if (load.GpuErrors > 0) p.Add("GPU 부하 중 응답 중지");
            if (load.CpuErrors > 0) p.Add("CPU 계산 오류 " + load.CpuErrors + "건");
            if (load.RamErrors > 0) p.Add("RAM 오류");
            return string.Join(", ", p.ToArray());
        }

        private HistoryRow Sample()
        {
            return new HistoryRow { Time = DateTime.Now, CpuLoad = monitor.CpuLoad, CpuTemp = monitor.CpuTemp, GpuLoad = monitor.GpuLoad, GpuTemp = monitor.GpuTemp, Ram = monitor.RamLoad, DiskTemp = monitor.DiskTemp };
        }

        private Dictionary<string, string> Pulse(string st)
        {
            var d = new Dictionary<string, string>();
            d["STATE"] = st;
            d["TIME"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            d["START"] = startedAt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            d["ELAPSED"] = Clock(clock.Elapsed);
            d["GOAL"] = Clock(goal);
            d["LEVEL"] = LoadEngine.Names[(int)level] + (loadLowered ? " (온도 미확인으로 중으로 낮춤)" : "");
            d["CUSTOMER"] = customerText;
            d["TICKET"] = ticketText;
            d["ERRORS"] = ErrorCount > 0 ? ErrorText() : "";
            d["CPU"] = SystemMonitor.Na(monitor.CpuLoad, "F0", "");
            d["RAM"] = SystemMonitor.Na(monitor.RamLoad, "F0", "");
            d["DISK"] = SystemMonitor.Na(monitor.DiskLoad, "F0", "");
            d["DISKMS"] = SystemMonitor.Na(monitor.DiskMs, "F1", "");
            d["GPU"] = SystemMonitor.Na(monitor.GpuLoad, "F0", "");
            d["CPUTEMP"] = SystemMonitor.Na(monitor.CpuTemp, "F0", "");
            d["CPUTEMPMAX"] = SystemMonitor.Na(monitor.CpuTempMax, "F0", "");
            d["GPUTEMP"] = SystemMonitor.Na(monitor.GpuTemp, "F0", "");
            d["GPUTEMPMAX"] = SystemMonitor.Na(monitor.GpuTempMax, "F0", "");
            d["GPUHOT"] = SystemMonitor.Na(monitor.GpuHot, "F0", "");
            d["GPUHOTMAX"] = SystemMonitor.Na(monitor.GpuHotMax, "F0", "");
            d["DISKTEMP"] = SystemMonitor.Na(monitor.DiskTemp, "F0", "");
            d["DISKTEMPMAX"] = SystemMonitor.Na(monitor.DiskTempMax, "F0", "");
            d["SENSOR"] = monitor.SensorMode();
            return d;
        }

        private void Finish(StopReason why)
        {
            if (state != TestState.Running) return;
            clock.Stop();
            state = TestState.Done;
            recorder.Stop();
            Dictionary<string, string> last = Pulse(Recorder.Ended);
            try { recorder.WritePulse(last); } catch { }
            load.Stop();
            SetThreadExecutionState(0x80000000);
            shownTime = Clock(clock.Elapsed);

            int errors = ErrorCount;
            string reason = why == StopReason.Goal ? "목표 시간 " + GoalText() + " 완료"
                : why == StopReason.Overheat ? string.Format("과열로 자동 중지 (CPU {0}, GPU {1})", SystemMonitor.Na(monitor.CpuTemp, "F0", "°C"), SystemMonitor.Na(monitor.GpuTemp, "F0", "°C"))
                : why == StopReason.WindowsShutdown ? "Windows 종료로 중단" : "사용자가 중단";
            string verdict = errors > 0 ? "오류" : why == StopReason.Goal ? "통과" : "중단";
            headline = verdict == "통과" ? "통과" : verdict == "오류" ? "오류 발견" : why == StopReason.Overheat ? "과열로 중단" : "검사 중단";
            headlineColor = verdict == "통과" ? Ok : verdict == "오류" || why == StopReason.Overheat ? Bad : Warn;
            detail = errors > 0 ? ErrorText() : reason;

            var r = NewReport(last, recorder.ReadHistory());
            r.Verdict = verdict;
            r.Good = verdict == "통과";
            r.Summary = reason + (errors > 0 ? ". " + ErrorText() : "");
            if (monitor.WheaCorrected > 0) r.Notes.Add("WHEA 정정(복구된) 하드웨어 오류 " + monitor.WheaCorrected + "건. 반복되면 해당 부품 점검");
            if (!monitor.WatcherOk) r.Notes.Add("Windows 이벤트를 감시하지 못해 WHEA/GPU 응답 중지 여부는 확인되지 않음");
            if (float.IsNaN(monitor.CpuTemp)) r.Notes.Add("CPU 온도 확인 불가 (" + monitor.CpuTempReason() + ")");
            if (level != LoadLevel.WatchOnly)
            {
                Report.Add(r.Info, "RAM 검사량", string.Format("{0:F1} GB 쓰고 읽음, 오류 {1}건", load.RamTestedMb / 1024.0, load.RamErrors));
                Report.Add(r.Info, "CPU 계산 검증", "오류 " + load.CpuErrors + "건");
                if (load.RamTestedMb == 0) r.Notes.Add("RAM 검사는 진행되지 않음 (이미 사용 중인 메모리가 많거나 시간이 짧음)");
                if (level >= LoadLevel.Medium)
                {
                    Report.Add(r.Info, "GPU 부하", load.GpuStatus);
                    if (load.GpuStatus.StartsWith("GPU 부하 불가") || load.GpuStatus.StartsWith("부하를 걸")) r.Notes.Add("GPU 부하를 걸지 못해 GPU는 검사되지 않음");
                }
            }
            SaveReport(r);
            action.Text = "다시 검사";
            if (why != StopReason.WindowsShutdown) EnableInputs(true);
            if (why == StopReason.Goal || errors > 0 || why == StopReason.Overheat) System.Media.SystemSounds.Exclamation.Play();
            Invalidate();
        }

        private string GoalText() { return goal.TotalHours >= 1 ? string.Format("{0:0.#}시간", goal.TotalHours) : string.Format("{0:0}초", goal.TotalSeconds); }

        private bool SaveReport(Report r)
        {
            try
            {
                string path = r.Save(Program.DataDir);
                report.ForeColor = Ink;
                tips.SetToolTip(report, path);
                return true;
            }
            catch (Exception ex)
            {
                Program.LogException(ex);
                detail = "보고서 저장 실패: " + ex.Message;
                return false;
            }
        }

        private Report NewReport(Dictionary<string, string> p, List<HistoryRow> history)
        {
            var r = new Report { Shop = settings.Shop, Customer = Get(p, "CUSTOMER", ""), Ticket = Get(p, "TICKET", ""), History = history, Specs = specs.Sections() };
            Report.Add(r.Info, "시작", Get(p, "START", "기록 없음"));
            Report.Add(r.Info, "마지막 기록", Get(p, "TIME", "기록 없음"));
            Report.Add(r.Info, "진행 시간", Get(p, "ELAPSED", "기록 없음") + (p.ContainsKey("GOAL") ? " / 목표 " + p["GOAL"] : ""));
            Report.Add(r.Info, "부하 단계", Get(p, "LEVEL", "기록 없음"));
            Report.Add(r.Info, "센서", Get(p, "SENSOR", "기록 없음"));
            Func<string, string, string> v = delegate(string k, string unit)
            {
                float f;
                return float.TryParse(Get(p, k, ""), NumberStyles.Float, CultureInfo.InvariantCulture, out f) && !float.IsNaN(f) ? Get(p, k, "") + unit : "N/A";
            };
            Report.Add(r.Values, "CPU", string.Format("{0}, 온도 {1} (최고 {2})", v("CPU", "%"), v("CPUTEMP", "°C"), v("CPUTEMPMAX", "°C")));
            Report.Add(r.Values, "GPU", string.Format("{0}, 코어 {1} (최고 {2}), 핫스팟 {3} (최고 {4})", v("GPU", "%"), v("GPUTEMP", "°C"), v("GPUTEMPMAX", "°C"), v("GPUHOT", "°C"), v("GPUHOTMAX", "°C")));
            Report.Add(r.Values, "RAM", v("RAM", "%"));
            Report.Add(r.Values, "디스크", string.Format("활성 {0}, 응답 {1}, 온도 {2} (최고 {3})", v("DISK", "%"), v("DISKMS", "ms"), v("DISKTEMP", "°C"), v("DISKTEMPMAX", "°C")));
            return r;
        }

        // 이전 검사가 비정상 종료됐을 때: 이벤트 분석 → 사양 조회 완료 대기 → 보고서 저장
        private void AnalyzePrevious(Dictionary<string, string> last, List<HistoryRow> history)
        {
            DateTime death, start;
            bool hasDeath = DateTime.TryParseExact(Get(last, "TIME", ""), "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out death);
            bool hasStart = DateTime.TryParseExact(Get(last, "START", ""), "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out start);
            CrashAnalysis a = null;
            try { if (hasDeath) a = CrashAnalysis.Run(death, hasStart ? (DateTime?)start : null); }
            catch (Exception ex) { Program.LogException(ex); }
            for (int i = 0; i < 300 && !specs.IsLoaded; i++) Thread.Sleep(100);

            Ui(delegate
            {
                var r = NewReport(last, history);
                r.Verdict = a == null ? "비정상 종료" : a.Headline;
                r.Summary = a == null ? "마지막 기록 시각을 읽지 못해 원인 판단 불가" : a.Cause;
                if (a != null)
                {
                    Report.Add(r.Info, "PC 재부팅", a.Reboot);
                    r.Notes.AddRange(a.Actions);
                    r.Events = a.EventLines;
                }
                string earlier = Get(last, "ERRORS", "");
                if (earlier.Length > 0) r.Notes.Insert(0, "다운 전 감지된 오류: " + earlier);
                r.Notes.Add("이벤트 로그 기반 추정이며 확정 진단이 아님");

                bool down = a == null || a.PcWentDown;
                headline = r.Verdict;
                headlineColor = down ? Bad : Warn;
                detail = hasDeath ? "마지막 기록 " + death.ToString("MM-dd HH:mm:ss") : "";
                state = TestState.Done;
                analyzing = false;
                action.Enabled = true;
                // 보고서를 저장한 뒤에만 처리 완료로 표시한다. 저장 실패 시 다음 실행에서 다시 시도한다.
                if (SaveReport(r))
                {
                    var done = new Dictionary<string, string>(last);
                    done.Remove("SEQ");
                    done["STATE"] = Recorder.Ended;
                    try { recorder.WritePulse(done); } catch (Exception ex) { Program.LogException(ex); }
                }
                Invalidate();
            });
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (state == TestState.Running)
            {
                if (e.CloseReason == CloseReason.UserClosing)
                {
                    OnAction();
                    if (state == TestState.Running) e.Cancel = true;
                }
                else Finish(e.CloseReason == CloseReason.WindowsShutDown ? StopReason.WindowsShutdown : StopReason.User);
            }
            if (!e.Cancel) { timer.Stop(); monitor.Dispose(); }
            base.OnFormClosing(e);
        }

        // ---------------- 그리기 ----------------
        private void T(Graphics g, string text, float px, FontStyle style, Color c, float x, float y, float w, StringAlignment align)
        {
            using (var b = new SolidBrush(c))
            using (var f = new StringFormat(StringFormat.GenericTypographic) { Alignment = align, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                g.DrawString(text, F("Malgun Gothic", px, style, false), b, new RectangleF(x, y, w, px * 1.6f), f);
        }

        private static void Box(Graphics g, Color c, float x, float y, float w, float h, float r)
        {
            using (var p = new GraphicsPath())
            using (var b = new SolidBrush(c))
            {
                p.AddArc(x, y, r * 2, r * 2, 180, 90);
                p.AddArc(x + w - r * 2, y, r * 2, r * 2, 270, 90);
                p.AddArc(x + w - r * 2, y + h - r * 2, r * 2, r * 2, 0, 90);
                p.AddArc(x, y + h - r * 2, r * 2, r * 2, 90, 90);
                p.CloseFigure();
                g.FillPath(b, p);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.ScaleTransform(s, s);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            const StringAlignment L = StringAlignment.Near, Rt = StringAlignment.Far;

            T(g, "PC-BlackBox", 14, FontStyle.Bold, Ink, 18, 11, 200, L);

            // PC 사양
            Box(g, Panel, 18, 40, 604, 76, 6);
            bool ready = specs.IsLoaded;
            Spec(g, 30, 48, "CPU", ready ? specs.CpuShort : "읽는 중", Ink);
            Spec(g, 30, 69, "RAM", ready ? specs.RamShort : "읽는 중", Ink);
            Spec(g, 30, 90, "디스크", ready ? specs.DiskShort : "읽는 중", ready && specs.DiskWarning ? Warn : Ink);
            Spec(g, 326, 48, "GPU", ready ? specs.GpuShort : "읽는 중", Ink);
            Spec(g, 326, 69, "보드", ready ? specs.BoardShort : "읽는 중", Ink);
            Spec(g, 326, 90, "OS", ready ? specs.OsShort : "읽는 중", Ink);

            // 타이머: 글자마다 고정 칸에 그려 숫자가 흔들리지 않게 한다
            T(g, "진행 시간", 12, FontStyle.Regular, Muted, 18, 128, 200, L);
            Font big = F("Bahnschrift", 62, FontStyle.Bold, false);
            using (var b = new SolidBrush(state == TestState.Ready && !analyzing ? Muted : Ink))
            using (var f = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Center })
            {
                float x = 16;
                foreach (char ch in shownTime)
                {
                    float w = ch == ':' ? 18 : 37;
                    g.DrawString(ch.ToString(), big, b, new RectangleF(x - 10, 143, w + 20, 80), f);
                    x += w;
                }
            }
            T(g, headline, 19, FontStyle.Bold, headlineColor, 330, 142, 292, Rt);
            T(g, detail, 12, FontStyle.Regular, Muted, 330, 172, 292, Rt);
            if (state == TestState.Running)
                T(g, "종료 예정 " + startedAt.Add(goal).ToString("HH:mm"), 12, FontStyle.Regular, Muted, 330, 192, 292, Rt);
            else if (state == TestState.Done)
                T(g, "자세한 내용은 위쪽 [보고서]", 12, FontStyle.Regular, Muted, 330, 192, 292, Rt);

            // 진행 막대
            Box(g, Track, 18, 224, 604, 6, 3);
            bool ran = state != TestState.Ready && goal.TotalSeconds > 0;
            double ratio = ran ? Math.Min(1, clock.Elapsed.TotalSeconds / goal.TotalSeconds) : 0;
            if (ratio > 0.01) Box(g, headlineColor, 18, 224, (float)(604 * ratio), 6, 3);
            if (ran)
            {
                T(g, "목표 " + GoalText(), 12, FontStyle.Regular, Muted, 18, 236, 200, L);
                TimeSpan left = goal - clock.Elapsed;
                if (state == TestState.Running)
                    T(g, (left.TotalHours >= 1 ? (int)left.TotalHours + "시간 " : "") + left.Minutes + "분 남음", 12, FontStyle.Regular, Muted, 422, 236, 200, Rt);
            }

            // 측정값
            string cpuSub = float.IsNaN(monitor.CpuTemp) ? "온도: " + monitor.CpuTempReason() : Temp(monitor.CpuTemp, monitor.CpuTempMax);
            Tile(g, 18, "CPU 사용률", monitor.CpuLoad, cpuSub, monitor.CpuTemp >= settings.CpuLimit);
            Tile(g, 171, "GPU 사용률", monitor.GpuLoad, float.IsNaN(monitor.GpuTemp) ? "온도 N/A" : Temp(monitor.GpuTemp, monitor.GpuTempMax), monitor.GpuTemp >= settings.GpuLimit);
            MemoryStatus mem = MemoryStatus.Read();
            bool ramTest = load.RamTestedMb > 0 || state == TestState.Running && level != LoadLevel.WatchOnly;
            Tile(g, 324, "RAM 사용률", monitor.RamLoad, ramTest ? (load.RamErrors > 0 ? "검사 오류 " + load.RamErrors + "건" : string.Format("검사 {0:F0}GB, 오류 0건", load.RamTestedMb / 1024.0)) : mem == null ? "" : string.Format("{0:F1} / {1:F1}GB", (mem.TotalBytes - mem.AvailBytes) / 1073741824.0, mem.TotalBytes / 1073741824.0), load.RamErrors > 0);
            Tile(g, 477, "디스크 사용률", monitor.DiskLoad, float.IsNaN(monitor.DiskTemp) ? "온도 N/A" : Temp(monitor.DiskTemp, monitor.DiskTempMax), false);

            // 설정 줄
            T(g, "부하", 12, FontStyle.Regular, Muted, 18, 360, 40, L);
            T(g, "시간", 12, FontStyle.Regular, Muted, 344, 360, 40, L);
            string note = LoadEngine.Describe(state == TestState.Running ? level : SelectedLevel());
            if (loadLowered) note = "CPU 온도를 읽지 못해 중 단계로 낮춤";
            else if (state != TestState.Running && !levelButtons[3].Enabled) note += "   (강: CPU 온도 확인이 되어야 사용 가능)";
            T(g, note, 11, FontStyle.Regular, Muted, 50, 391, 570, L);
            T(g, "고객", 12, FontStyle.Regular, Muted, 18, 431, 40, L);
            T(g, "접수번호", 12, FontStyle.Regular, Muted, 198, 431, 60, L);
        }

        private void Spec(Graphics g, float x, float y, string k, string v, Color c)
        {
            T(g, k, 12, FontStyle.Regular, Muted, x, y, 44, StringAlignment.Near);
            T(g, v, 12, FontStyle.Regular, c, x + 48, y, 236, StringAlignment.Near);
        }

        private static string Temp(float now, float max) { return string.Format("{0:F0}°C, 최고 {1:F0}°C", now, max); }

        private void Tile(Graphics g, float x, string title, float value, string sub, bool alert)
        {
            Box(g, Panel, x, 264, 145, 78, 6);
            T(g, title, 12, FontStyle.Regular, Muted, x + 12, 271, 125, StringAlignment.Near);
            T(g, SystemMonitor.Na(value, "F0", "%"), 22, FontStyle.Bold, Ink, x + 12, 287, 125, StringAlignment.Near);
            T(g, sub, 11, FontStyle.Regular, alert ? Bad : Muted, x + 12, 320, 130, StringAlignment.Near);
        }
    }
}
