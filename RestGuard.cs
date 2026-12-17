using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace RestGuard
{
    // ===================== 配置 / 会话 / 日志 =====================

    internal static class J
    {
        public static string GetString(string json, string key, string def)
        {
            Match m = Regex.Match(json, "\"" + Regex.Escape(key) + "\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"");
            if (!m.Success) return def;
            return m.Groups[1].Value.Replace("\\\"", "\"").Replace("\\\\", "\\");
        }

        public static int GetInt(string json, string key, int def)
        {
            Match m = Regex.Match(json, "\"" + Regex.Escape(key) + "\"\\s*:\\s*(-?\\d+)");
            int v;
            return m.Success && int.TryParse(m.Groups[1].Value, out v) ? v : def;
        }

        public static bool GetBool(string json, string key, bool def)
        {
            Match m = Regex.Match(json, "\"" + Regex.Escape(key) + "\"\\s*:\\s*(true|false)", RegexOptions.IgnoreCase);
            if (!m.Success) return def;
            return m.Groups[1].Value.ToLowerInvariant() == "true";
        }
    }

    internal sealed class Settings
    {
        public string TriggerTime = "23:45";
        public int IdleRequiredMinutes = 20;
        public int RestCompleteMinutes = 180;
        public int BreakMinutes = 10;
        public int MaxHoldMinutes = 240;
        public string TrayStartTime = "";
        public string TrayExitTime = "";

        public static Settings Load(string path)
        {
            Settings s = new Settings();
            string json = "";
            try { if (File.Exists(path)) json = File.ReadAllText(path, Encoding.UTF8); }
            catch { }
            s.TriggerTime = J.GetString(json, "triggerTime", s.TriggerTime);
            s.IdleRequiredMinutes = J.GetInt(json, "idleRequiredMinutes", s.IdleRequiredMinutes);
            s.RestCompleteMinutes = J.GetInt(json, "restCompleteMinutes", s.RestCompleteMinutes);
            s.BreakMinutes = J.GetInt(json, "breakMinutes", s.BreakMinutes);
            s.MaxHoldMinutes = J.GetInt(json, "maxHoldMinutes", s.MaxHoldMinutes);
            s.TrayStartTime = J.GetString(json, "trayStartTime", "");
            s.TrayExitTime = J.GetString(json, "trayExitTime", "");
            if (s.IdleRequiredMinutes < 1) s.IdleRequiredMinutes = 20;
            if (s.RestCompleteMinutes < 5) s.RestCompleteMinutes = 180;
            if (s.BreakMinutes < 1) s.BreakMinutes = 10;
            if (s.MaxHoldMinutes < 10) s.MaxHoldMinutes = 240;
            return s;
        }

        public void Save(string path)
        {
            string j = "{\r\n" +
                "  \"triggerTime\": \"" + TriggerTime + "\",\r\n" +
                "  \"idleRequiredMinutes\": " + IdleRequiredMinutes + ",\r\n" +
                "  \"restCompleteMinutes\": " + RestCompleteMinutes + ",\r\n" +
                "  \"breakMinutes\": " + BreakMinutes + ",\r\n" +
                "  \"maxHoldMinutes\": " + MaxHoldMinutes + ",\r\n" +
                "  \"trayStartTime\": \"" + TrayStartTime + "\",\r\n" +
                "  \"trayExitTime\": \"" + TrayExitTime + "\"\r\n" +
                "}\r\n";
            File.WriteAllText(path, j, new UTF8Encoding(false));
        }
    }

    internal sealed class Session
    {
        public string Date = "";
        public bool RestConfirmed;
        public bool Ended;
        public bool BreakUsed;
        public int Relaunches;
        public DateTime StartedAt = DateTime.Now;

        static string B(bool v) { return v ? "true" : "false"; }

        public static Session Load(string path)
        {
            if (!File.Exists(path)) return null;
            string j;
            try { j = File.ReadAllText(path, Encoding.UTF8); }
            catch { return null; }
            Session s = new Session();
            s.Date = J.GetString(j, "date", "");
            if (s.Date.Length == 0) return null;
            s.RestConfirmed = J.GetBool(j, "restConfirmed", false);
            s.Ended = J.GetBool(j, "ended", false);
            s.BreakUsed = J.GetBool(j, "breakUsed", false);
            s.Relaunches = J.GetInt(j, "relaunches", 0);
            DateTime st;
            if (DateTime.TryParse(J.GetString(j, "startedAt", ""), out st)) s.StartedAt = st;
            return s;
        }

        public void Save(string path)
        {
            string j = "{\"date\":\"" + Date + "\",\"restConfirmed\":" + B(RestConfirmed) + ",\"ended\":" + B(Ended)
                + ",\"breakUsed\":" + B(BreakUsed) + ",\"relaunches\":" + Relaunches
                + ",\"startedAt\":\"" + StartedAt.ToString("yyyy-MM-dd HH:mm:ss") + "\"}";
            File.WriteAllText(path, j, new UTF8Encoding(false));
        }
    }

    internal sealed class GuardLog
    {
        readonly string path;
        readonly object gate = new object();

        public GuardLog(string path) { this.path = path; }

        public void Write(string evt, string detail)
        {
            string line = string.Format("{0:yyyy-MM-dd HH:mm:ss.fff} [{1}]{2}\r\n", DateTime.Now, evt, string.IsNullOrEmpty(detail) ? "" : " " + detail);
            lock (gate)
            {
                try { File.AppendAllText(path, line, new UTF8Encoding(true)); }
                catch { }
            }
        }
    }

    // ===================== 计划任务 / 开机自启 =====================

    internal static class TaskOps
    {
        public const string TaskName = "RestGuard-DailyRest";
        public const string TrayStartTaskName = "RestGuard-TrayStart";
        const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string RunValueName = "RestGuardTray";

        public static bool GuardRunning()
        {
            try
            {
                using (Mutex.OpenExisting("Local\\RestGuard.Guard")) return true;
            }
            catch { return false; }
        }

        public static int RunHidden(string file, string args, out string output)
        {
            output = "";
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(file, args);
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                using (Process p = Process.Start(psi))
                {
                    string so = p.StandardOutput.ReadToEnd();
                    string se = p.StandardError.ReadToEnd();
                    p.WaitForExit();
                    output = (so + " " + se).Trim();
                    return p.ExitCode;
                }
            }
            catch (Exception ex)
            {
                output = ex.Message;
                return -1;
            }
        }

        public static bool TaskExists()
        {
            return TaskExists(TaskName);
        }

        public static bool TaskExists(string taskName)
        {
            string o;
            return RunHidden("schtasks.exe", "/Query /TN \"" + taskName + "\"", out o) == 0;
        }

        static string EscapeXml(string v)
        {
            return v.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
        }

        static bool RegisterTaskXml(string taskName, string exePath, string hhmm, string arguments, string description, bool repeatEveryMinute, out string msg)
        {
            msg = "";
            string sid = "";
            try { sid = WindowsIdentity.GetCurrent().User.Value; }
            catch (Exception ex) { msg = "无法获取当前用户 SID: " + ex.Message; return false; }
            if (string.IsNullOrEmpty(sid)) { msg = "无法获取当前用户 SID"; return false; }

            DateTime t;
            if (!DateTime.TryParseExact(hhmm, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out t))
            {
                msg = "时间格式无效: " + hhmm;
                return false;
            }
            DateTime start = DateTime.Today.AddHours(t.Hour).AddMinutes(t.Minute);
            string repetition = repeatEveryMinute
                ? "      <Repetition><Interval>PT1M</Interval><Duration>PT7H</Duration><StopAtDurationEnd>false</StopAtDurationEnd></Repetition>\r\n"
                : "";
            string argsXml = string.IsNullOrEmpty(arguments) ? "" : "      <Arguments>" + EscapeXml(arguments) + "</Arguments>\r\n";
            string xml =
                "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
                "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n" +
                "  <RegistrationInfo><Description>" + EscapeXml(description) + "</Description></RegistrationInfo>\r\n" +
                "  <Triggers>\r\n" +
                "    <CalendarTrigger>\r\n" +
                "      <StartBoundary>" + start.ToString("yyyy-MM-ddTHH:mm:ss") + "</StartBoundary>\r\n" +
                repetition +
                "      <ScheduleByDay><DaysInterval>1</DaysInterval></ScheduleByDay>\r\n" +
                "    </CalendarTrigger>\r\n" +
                "  </Triggers>\r\n" +
                "  <Principals>\r\n" +
                "    <Principal id=\"Author\">\r\n" +
                "      <UserId>" + EscapeXml(sid) + "</UserId>\r\n" +
                "      <LogonType>InteractiveToken</LogonType>\r\n" +
                "      <RunLevel>LeastPrivilege</RunLevel>\r\n" +
                "    </Principal>\r\n" +
                "  </Principals>\r\n" +
                "  <Settings>\r\n" +
                "    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>\r\n" +
                "    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>\r\n" +
                "    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>\r\n" +
                "    <AllowHardTerminate>true</AllowHardTerminate>\r\n" +
                "    <StartWhenAvailable>false</StartWhenAvailable>\r\n" +
                "    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>\r\n" +
                "    <IdleSettings><StopOnIdleEnd>false</StopOnIdleEnd><RestartOnIdle>false</RestartOnIdle></IdleSettings>\r\n" +
                "    <AllowStartOnDemand>true</AllowStartOnDemand>\r\n" +
                "    <Enabled>true</Enabled>\r\n" +
                "    <Hidden>false</Hidden>\r\n" +
                "    <RunOnlyIfIdle>false</RunOnlyIfIdle>\r\n" +
                "  </Settings>\r\n" +
                "  <Actions Context=\"Author\">\r\n" +
                "    <Exec>\r\n" +
                "      <Command>" + EscapeXml(exePath) + "</Command>\r\n" +
                argsXml +
                "    </Exec>\r\n" +
                "  </Actions>\r\n" +
                "</Task>\r\n";

            string tmp = Path.Combine(Path.GetTempPath(), "restguard-task-" + Guid.NewGuid().ToString("N") + ".xml");
            try
            {
                File.WriteAllText(tmp, xml, Encoding.Unicode);
                string o;
                int code = RunHidden("schtasks.exe", "/Create /F /TN \"" + taskName + "\" /XML \"" + tmp + "\"", out o);
                if (code != 0) { msg = string.IsNullOrEmpty(o) ? ("schtasks exit=" + code) : o; return false; }
                return true;
            }
            catch (Exception ex) { msg = ex.Message; return false; }
            finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
        }

        public static bool RegisterTask(string exePath, string hhmm, out string msg)
        {
            return RegisterTaskXml(TaskName, exePath, hhmm, "--guard", "Rest Guard daily forced rest reminder", true, out msg);
        }

        public static bool RegisterTrayStartTask(string exePath, string hhmm, out string msg)
        {
            if (string.IsNullOrEmpty(hhmm)) return RemoveTrayStartTask(out msg);
            return RegisterTaskXml(TrayStartTaskName, exePath, hhmm, "", "Rest Guard tray auto start", false, out msg);
        }

        public static bool RemoveTrayStartTask(out string msg)
        {
            return RemoveTaskByName(TrayStartTaskName, out msg);
        }

        public static bool RemoveTaskByName(string taskName, out string msg)
        {
            if (!TaskExists(taskName)) { msg = ""; return true; }
            string o;
            int code = RunHidden("schtasks.exe", "/Delete /TN \"" + taskName + "\" /F", out o);
            msg = o;
            return code == 0;
        }

        public static bool RemoveTask(out string msg)
        {
            return RemoveTaskByName(TaskName, out msg);
        }

        public static bool GetAutoStart(string exePath)
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKeyPath, false))
                {
                    if (k == null) return false;
                    string v = k.GetValue(RunValueName) as string;
                    if (v == null) return false;
                    return v.Trim().Trim('"').Equals(exePath, StringComparison.OrdinalIgnoreCase);
                }
            }
            catch { return false; }
        }

        public static void SetAutoStart(string exePath, bool on)
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKeyPath, true))
            {
                if (k == null) throw new InvalidOperationException("无法打开注册表自启动项");
                if (on) k.SetValue(RunValueName, "\"" + exePath + "\"");
                else k.DeleteValue(RunValueName, false);
            }
        }

        public static DateTime NextTrigger(string hhmm)
        {
            DateTime t;
            if (!DateTime.TryParseExact(hhmm, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out t)) return DateTime.MinValue;
            DateTime cand = DateTime.Today.Add(t.TimeOfDay);
            if (cand <= DateTime.Now) cand = cand.AddDays(1);
            return cand;
        }
    }

    // ===================== 通用绘制 =====================

    internal static class Ui
    {
        public static GraphicsPath RoundRect(RectangleF r, float radius)
        {
            GraphicsPath path = new GraphicsPath();
            float d = radius * 2f;
            if (d > r.Width) d = r.Width;
            if (d > r.Height) d = r.Height;
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        public static void DrawText(Graphics g, string text, Font f, Brush b, float x, float y, float w, float h, StringAlignment align, StringAlignment vAlign)
        {
            using (StringFormat sf = new StringFormat())
            {
                sf.Alignment = align;
                sf.LineAlignment = vAlign;
                sf.FormatFlags = StringFormatFlags.NoWrap;
                g.DrawString(text, f, b, new RectangleF(x, y, w, h), sf);
            }
        }

        public static void DrawButton(Graphics g, RectangleF r, string label, Font f, bool primary, bool disabled, bool hovered, float s)
        {
            Color fillC, borderC, textC;
            if (primary)
            {
                if (disabled) { fillC = Color.FromArgb(30, 255, 255, 255); borderC = Color.FromArgb(40, 150, 165, 220); textC = Color.FromArgb(120, 135, 175); }
                else { fillC = Color.FromArgb(250, 204, 21); borderC = Color.FromArgb(250, 204, 21); textC = Color.FromArgb(38, 26, 4); }
            }
            else
            {
                fillC = hovered ? Color.FromArgb(34, 255, 255, 255) : Color.FromArgb(16, 255, 255, 255);
                borderC = Color.FromArgb(hovered ? 200 : 86, 150, 168, 226);
                textC = hovered ? Color.FromArgb(240, 246, 255) : Color.FromArgb(196, 208, 240);
            }
            using (GraphicsPath p = RoundRect(r, r.Height / 2f))
            {
                using (SolidBrush fill = new SolidBrush(fillC)) g.FillPath(fill, p);
                using (Pen pen = new Pen(borderC, 1.3f * s)) g.DrawPath(pen, p);
            }
            using (SolidBrush tb = new SolidBrush(textC))
                DrawText(g, label, f, tb, r.X, r.Y, r.Width, r.Height, StringAlignment.Center, StringAlignment.Center);
        }
    }

    // ===================== 全屏强制休息遮罩 =====================

    internal sealed class GuardForm : Form
    {
        enum Mode { Overlay, Break, Rest }

        [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hWnd);

        [StructLayout(LayoutKind.Sequential)]
        struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }

        static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        const uint SWP_NOMOVE = 0x0002;
        const uint SWP_NOSIZE = 0x0001;
        const uint SWP_SHOWWINDOW = 0x0040;
        const int WM_SYSCOMMAND = 0x0112;
        const int WM_SYSCOMMAND_CLOSE = 0xF060;
        const int WM_SYSCOMMAND_MINIMIZE = 0xF020;

        static readonly SolidBrush BrWhite = new SolidBrush(Color.FromArgb(245, 248, 255));
        static readonly SolidBrush BrBody = new SolidBrush(Color.FromArgb(228, 235, 255));
        static readonly SolidBrush BrBodySoft = new SolidBrush(Color.FromArgb(198, 211, 245));
        static readonly SolidBrush BrTextSoft = new SolidBrush(Color.FromArgb(201, 212, 240));
        static readonly SolidBrush BrSoftBlue = new SolidBrush(Color.FromArgb(175, 196, 255));
        static readonly SolidBrush BrMuted = new SolidBrush(Color.FromArgb(140, 162, 208));
        static readonly SolidBrush BrDim = new SolidBrush(Color.FromArgb(112, 128, 172));
        static readonly SolidBrush BrHeader = new SolidBrush(Color.FromArgb(159, 176, 224));
        static readonly SolidBrush BrRose = new SolidBrush(Color.FromArgb(255, 180, 196));
        static readonly SolidBrush BrAmber = new SolidBrush(Color.FromArgb(253, 230, 138));
        static readonly SolidBrush BrRed = new SolidBrush(Color.FromArgb(252, 165, 165));

        static readonly string[] Slogans = new string[]
        {
            "身体才是革命的本钱，心脏更需要休息。",
            "你有心脏神经官能症，熬夜会让它更辛苦。",
            "今晚少熬一小时，明天清醒一整天。",
            "工作做不完，但心脏只有一颗。",
            "让你焦虑的事，睡一觉会轻很多。",
            "放下鼠标，站起来，喝口水，去床上躺着。",
            "不必把今天的事全部做完，你已经够努力了。",
            "心跳加快、胸口发闷，是身体在喊你停下来。"
        };

        static readonly string[] Steps = new string[]
        {
            "① 保存并放下手头的事",
            "② 关掉屏幕，喝口温水",
            "③ 去床上躺着，别再刷手机"
        };

        readonly Settings cfg;
        readonly Session session;
        readonly string sessionPath;
        readonly GuardLog log;

        Mode mode = Mode.Overlay;
        DateTime breakEnd;
        DateTime sloganNext;
        int sloganIndex;
        double restElapsedMs;
        long lastIdleMs;
        int topTick;
        string notice = "";
        DateTime noticeUntil = DateTime.MinValue;
        string exitReason = "";

        bool unlockOpen;
        DateTime unlockReadyAt;
        string unlockError = "";
        TextBox unlockInput;
        readonly string unlockPhrase = "我知道熬夜伤心脏，但我现在必须继续";

        RectangleF rBtnBreak = RectangleF.Empty;
        RectangleF rBtnUnlock = RectangleF.Empty;
        RectangleF rBtnConfirm = RectangleF.Empty;
        RectangleF rBtnCancel = RectangleF.Empty;
        string hover = "";

        System.Windows.Forms.Timer timer;
        NotifyIcon tray;
        bool closingOk;

        Font fTitle, fHeart, fClock, fHead, fSlogan, fCardTitle, fCardBody, fStep, fSmall, fTiny, fBtn, fPanelTitle, fPhrase, fBody2, fInput;
        float fontScale = -1f;

        public string ExitReason { get { return exitReason; } }

        public GuardForm(Settings cfg, Session session, string sessionPath, GuardLog log)
        {
            this.cfg = cfg;
            this.session = session;
            this.sessionPath = sessionPath;
            this.log = log;

            sloganIndex = (int)(DateTime.Now.Ticks % Slogans.Length);
            sloganNext = DateTime.Now.AddSeconds(9);

            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Bounds = Screen.PrimaryScreen.Bounds;
            ShowInTaskbar = false;
            TopMost = true;
            KeyPreview = true;
            DoubleBuffered = true;
            Text = "Rest Guard";
            BackColor = Color.FromArgb(7, 11, 28);
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);

            unlockInput = new TextBox();
            unlockInput.Visible = false;
            unlockInput.AutoSize = false;
            unlockInput.MaxLength = unlockPhrase.Length + 4;
            unlockInput.ShortcutsEnabled = false;
            unlockInput.BorderStyle = BorderStyle.FixedSingle;
            unlockInput.TextAlign = HorizontalAlignment.Center;
            unlockInput.ForeColor = Color.White;
            unlockInput.BackColor = Color.FromArgb(26, 34, 66);
            unlockInput.KeyDown += OnUnlockInputKeyDown;
            Controls.Add(unlockInput);

            timer = new System.Windows.Forms.Timer();
            timer.Interval = 250;
            timer.Tick += OnTick;
            Resize += delegate { PositionUnlockInput(); };
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Activate();
            BringToFront();
            timer.Start();
            log.Write("OVERLAY_SHOWN", string.Format("screen={0}x{1} idleRequired={2}m restComplete={3}m break={4}m maxHold={5}m",
                Width, Height, cfg.IdleRequiredMinutes, cfg.RestCompleteMinutes, cfg.BreakMinutes, cfg.MaxHoldMinutes));
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!closingOk && e.CloseReason != CloseReason.WindowsShutDown)
            {
                e.Cancel = true;
                base.OnFormClosing(e);
                return;
            }
            closingOk = true;
            base.OnFormClosing(e);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_SYSCOMMAND)
            {
                int cmd = m.WParam.ToInt32() & 0xFFF0;
                if (cmd == WM_SYSCOMMAND_CLOSE || cmd == WM_SYSCOMMAND_MINIMIZE) return;
            }
            base.WndProc(ref m);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (mode == Mode.Overlay && !unlockOpen) return true;
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (mode == Mode.Overlay && !unlockOpen)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                return;
            }
            base.OnKeyDown(e);
        }

        void CloseGuard()
        {
            closingOk = true;
            timer.Stop();
            Close();
        }

        // ---------- 核心守护循环 ----------

        static long GetIdleMs()
        {
            LASTINPUTINFO lii = new LASTINPUTINFO();
            lii.cbSize = (uint)Marshal.SizeOf(typeof(LASTINPUTINFO));
            if (!GetLastInputInfo(ref lii)) return 0;
            uint tick = unchecked((uint)Environment.TickCount);
            return unchecked((uint)(tick - lii.dwTime));
        }

        void AssertTop()
        {
            topTick++;
            if (topTick % 4 != 0) return;
            try
            {
                if (!Visible) Show();
                SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
                IntPtr fg = GetForegroundWindow();
                if (fg != Handle)
                {
                    Activate();
                    BringToFront();
                    SetForegroundWindow(Handle);
                }
                if (unlockOpen && !unlockInput.Focused) unlockInput.Focus();
            }
            catch { }
        }

        void OnTick(object sender, EventArgs e)
        {
            try
            {
                DateTime now = DateTime.Now;

                if (mode == Mode.Overlay)
                {
                    AssertTop();
                    if (!unlockOpen)
                    {
                        lastIdleMs = GetIdleMs();
                        if (lastIdleMs >= (long)cfg.IdleRequiredMinutes * 60000L) EnterRest(now);
                    }
                }
                else if (mode == Mode.Break)
                {
                    TimeSpan remain = breakEnd - now;
                    if (remain.TotalSeconds <= 0) EndBreak();
                    else UpdateTray(remain);
                }
                else
                {
                    lastIdleMs = GetIdleMs();
                    if (lastIdleMs < 1200)
                    {
                        if (restElapsedMs >= (double)cfg.RestCompleteMinutes * 60000.0) CompleteRest();
                        else InterruptRest();
                    }
                    else
                    {
                        restElapsedMs += timer.Interval;
                        if (restElapsedMs >= (double)cfg.RestCompleteMinutes * 60000.0) CompleteRest();
                    }
                }

                if (now >= sloganNext)
                {
                    sloganIndex = (sloganIndex + 1) % Slogans.Length;
                    sloganNext = now.AddSeconds(9);
                }

                if (mode == Mode.Overlay)
                {
                    if (unlockOpen) PositionUnlockInput();
                    Invalidate();
                }
            }
            catch (Exception ex)
            {
                log.Write("TICK_ERROR", ex.ToString());
            }
        }

        void EnterRest(DateTime now)
        {
            mode = Mode.Rest;
            restElapsedMs = 0;
            Hide();
            log.Write("REST_MODE_STARTED", string.Format("idle_sec={0} restComplete_min={1} overlay_hidden", lastIdleMs / 1000, cfg.RestCompleteMinutes));
        }

        void InterruptRest()
        {
            log.Write("REST_INTERRUPTED", string.Format("rested_sec={0} required_sec={1} 检测到输入，重新计时", (long)(restElapsedMs / 1000), cfg.RestCompleteMinutes * 60));
            mode = Mode.Overlay;
            restElapsedMs = 0;
            topTick = 0;
            Show();
            Activate();
            BringToFront();
            try { SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW); }
            catch { }
        }

        void CompleteRest()
        {
            log.Write("REST_CONFIRMED", string.Format("rested_min={0} 连续静置达标，今晚的守护自动结束", (long)(restElapsedMs / 60000.0)));
            session.RestConfirmed = true;
            session.Save(sessionPath);
            exitReason = "restConfirmed";
            CloseGuard();
        }

        void RequestBreak()
        {
            if (mode != Mode.Overlay) return;
            if (session.BreakUsed)
            {
                ShowNotice("今天的临时休息已经用完了，明天再来。");
                log.Write("BREAK_DENIED", "already_used_today");
                return;
            }
            session.BreakUsed = true;
            session.Save(sessionPath);
            mode = Mode.Break;
            breakEnd = DateTime.Now.AddMinutes(cfg.BreakMinutes);
            Hide();
            tray = new NotifyIcon();
            tray.Icon = SystemIcons.Information;
            tray.Visible = true;
            UpdateTray(breakEnd - DateTime.Now);
            tray.ShowBalloonTip(4000, "临时休息窗口", string.Format("{0} 分钟后会自动回来提醒你睡觉。", cfg.BreakMinutes), ToolTipIcon.Info);
            log.Write("BREAK_STARTED", string.Format("minutes={0} end_at={1:HH:mm:ss}", cfg.BreakMinutes, breakEnd));
        }

        void UpdateTray(TimeSpan remain)
        {
            if (tray == null) return;
            int totalSec = (int)Math.Ceiling(Math.Max(0.0, remain.TotalSeconds));
            string txt = string.Format("临时休息中 · 剩余 {0:00}:{1:00} · 结束后回来提醒睡觉", totalSec / 60, totalSec % 60);
            if (txt.Length > 60) txt = txt.Substring(0, 60);
            try { tray.Text = txt; }
            catch { }
        }

        void EndBreak()
        {
            if (tray != null)
            {
                try { tray.Visible = false; tray.Dispose(); }
                catch { }
                tray = null;
            }
            mode = Mode.Overlay;
            topTick = 0;
            Show();
            Activate();
            BringToFront();
            try { SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW); }
            catch { }
            log.Write("BREAK_ENDED", "overlay_restored");
        }

        void OpenUnlockPanel()
        {
            if (mode != Mode.Overlay || unlockOpen) return;
            unlockOpen = true;
            unlockError = "";
            unlockReadyAt = DateTime.Now.AddSeconds(5);
            unlockInput.Text = "";
            PositionUnlockInput();
            unlockInput.Visible = true;
            unlockInput.Focus();
            log.Write("UNLOCK_PANEL_OPENED", "cooldown_sec=5");
        }

        void CloseUnlockPanel()
        {
            if (!unlockOpen) return;
            unlockOpen = false;
            unlockInput.Visible = false;
            unlockError = "";
            unlockInput.Text = "";
            log.Write("UNLOCK_PANEL_CLOSED", "user_returned");
            Focus();
        }

        void OnUnlockInputKeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape)
            {
                CloseUnlockPanel();
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
            else if (e.KeyCode == Keys.Enter)
            {
                TryUnlock();
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
        }

        void TryUnlock()
        {
            if (!unlockOpen) return;
            if (DateTime.Now < unlockReadyAt)
            {
                unlockError = "先深呼吸，倒计时结束才能确认。";
                return;
            }
            string typed = unlockInput.Text.Trim();
            if (typed == unlockPhrase)
            {
                log.Write("UNLOCK_GRANTED", "typed_confirmation_ok");
                session.Ended = true;
                session.Save(sessionPath);
                exitReason = "unlocked_by_user";
                CloseGuard();
            }
            else
            {
                unlockError = "文字没对上，请照着上面完整输入。";
                log.Write("UNLOCK_FAILED", "typed=" + typed);
                unlockInput.Text = "";
            }
        }

        void ShowNotice(string msg)
        {
            notice = msg;
            noticeUntil = DateTime.Now.AddSeconds(5);
        }

        // ---------- 鼠标交互 ----------

        string HitTest(Point p)
        {
            if (mode != Mode.Overlay) return "";
            if (unlockOpen)
            {
                if (rBtnConfirm.Contains(p)) return "confirm";
                if (rBtnCancel.Contains(p)) return "cancel";
                return "";
            }
            if (rBtnBreak.Contains(p)) return "break";
            if (rBtnUnlock.Contains(p)) return "unlock";
            return "";
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            string hov = HitTest(e.Location);
            if (hov != hover)
            {
                hover = hov;
                Cursor = hov.Length > 0 ? Cursors.Hand : Cursors.Default;
                Invalidate();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hover.Length > 0)
            {
                hover = "";
                Invalidate();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left || mode != Mode.Overlay) return;
            string hov = HitTest(e.Location);
            if (hov == "break") RequestBreak();
            else if (hov == "unlock") OpenUnlockPanel();
            else if (hov == "confirm") TryUnlock();
            else if (hov == "cancel") CloseUnlockPanel();
            Invalidate();
        }

        // ---------- 绘制 ----------

        RectangleF PanelRect(float w, float h, float s)
        {
            float pw = 860f * s, ph = 620f * s;
            return new RectangleF((w - pw) / 2f, (h - ph) / 2f, pw, ph);
        }

        RectangleF PhraseRect(float w, float h, float s)
        {
            RectangleF p = PanelRect(w, h, s);
            return new RectangleF(p.X + 56f * s, p.Y + 272f * s, p.Width - 112f * s, 58f * s);
        }

        RectangleF UnlockInputRect(float w, float h, float s)
        {
            RectangleF p = PanelRect(w, h, s);
            return new RectangleF(p.X + 56f * s, p.Y + 346f * s, p.Width - 112f * s, 50f * s);
        }

        void PositionUnlockInput()
        {
            if (unlockInput == null) return;
            float s = ClientSize.Height / 1080f;
            if (s <= 0.1f) return;
            RectangleF r = UnlockInputRect(ClientSize.Width, ClientSize.Height, s);
            unlockInput.Bounds = new Rectangle((int)Math.Round(r.X), (int)Math.Round(r.Y), (int)Math.Round(r.Width), (int)Math.Round(r.Height));
        }

        void DisposeFonts()
        {
            Font[] all = new Font[] { fTitle, fHeart, fClock, fHead, fSlogan, fCardTitle, fCardBody, fStep, fSmall, fTiny, fBtn, fPanelTitle, fPhrase, fBody2, fInput };
            for (int i = 0; i < all.Length; i++)
            {
                if (all[i] != null) { try { all[i].Dispose(); } catch { } }
            }
            fTitle = fHeart = fClock = fHead = fSlogan = fCardTitle = fCardBody = fStep = fSmall = fTiny = fBtn = fPanelTitle = fPhrase = fBody2 = fInput = null;
        }

        void EnsureFonts(float s)
        {
            if (Math.Abs(s - fontScale) < 0.0005f) return;
            fontScale = s;
            DisposeFonts();
            fTitle = new Font("Microsoft YaHei UI", 16f * s, FontStyle.Bold, GraphicsUnit.Pixel);
            fHeart = new Font("Segoe UI Symbol", 20f * s, FontStyle.Regular, GraphicsUnit.Pixel);
            fClock = new Font("Segoe UI", 160f * s, FontStyle.Regular, GraphicsUnit.Pixel);
            fHead = new Font("Microsoft YaHei UI", 64f * s, FontStyle.Bold, GraphicsUnit.Pixel);
            fSlogan = new Font("Microsoft YaHei UI", 28f * s, FontStyle.Regular, GraphicsUnit.Pixel);
            fCardTitle = new Font("Microsoft YaHei UI", 19f * s, FontStyle.Bold, GraphicsUnit.Pixel);
            fCardBody = new Font("Microsoft YaHei UI", 21f * s, FontStyle.Regular, GraphicsUnit.Pixel);
            fStep = new Font("Microsoft YaHei UI", 18f * s, FontStyle.Regular, GraphicsUnit.Pixel);
            fSmall = new Font("Microsoft YaHei UI", 16f * s, FontStyle.Regular, GraphicsUnit.Pixel);
            fTiny = new Font("Microsoft YaHei UI", 13f * s, FontStyle.Regular, GraphicsUnit.Pixel);
            fBtn = new Font("Microsoft YaHei UI", 17f * s, FontStyle.Regular, GraphicsUnit.Pixel);
            fPanelTitle = new Font("Microsoft YaHei UI", 32f * s, FontStyle.Bold, GraphicsUnit.Pixel);
            fPhrase = new Font("Microsoft YaHei UI", 23f * s, FontStyle.Bold, GraphicsUnit.Pixel);
            fBody2 = new Font("Microsoft YaHei UI", 20f * s, FontStyle.Regular, GraphicsUnit.Pixel);
            fInput = new Font("Microsoft YaHei UI", 21f * s, FontStyle.Regular, GraphicsUnit.Pixel);
            if (unlockInput != null) unlockInput.Font = fInput;
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            if (timer != null) { timer.Stop(); timer.Dispose(); timer = null; }
            if (tray != null) { try { tray.Visible = false; tray.Dispose(); } catch { } tray = null; }
            DisposeFonts();
            base.OnFormClosed(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            float w = ClientSize.Width, h = ClientSize.Height;
            float s = h / 1080f;
            EnsureFonts(s);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            DateTime now = DateTime.Now;
            DrawBackground(g, w, h);
            DrawHeader(g, w, s, now);
            DrawMain(g, w, h, s, now);
            if (unlockOpen) DrawUnlockPanel(g, w, h, s, now);
            else { rBtnConfirm = RectangleF.Empty; rBtnCancel = RectangleF.Empty; }
        }

        void DrawBackground(Graphics g, float w, float h)
        {
            using (LinearGradientBrush bg = new LinearGradientBrush(new RectangleF(-1, -1, w + 2, h + 2), Color.FromArgb(5, 8, 22), Color.FromArgb(31, 18, 56), 55f))
            {
                ColorBlend cb = new ColorBlend();
                cb.Colors = new Color[] { Color.FromArgb(5, 8, 22), Color.FromArgb(13, 20, 48), Color.FromArgb(31, 18, 56) };
                cb.Positions = new float[] { 0f, 0.55f, 1f };
                bg.InterpolationColors = cb;
                g.FillRectangle(bg, 0, 0, w, h);
            }
            DrawGlow(g, w * 0.50f, h * 0.32f, w * 0.42f, Color.FromArgb(70, 59, 130, 246));
            DrawGlow(g, w * 0.08f, h * 0.94f, w * 0.30f, Color.FromArgb(44, 20, 184, 166));
            DrawGlow(g, w * 0.93f, h * 0.06f, w * 0.26f, Color.FromArgb(38, 236, 72, 153));

            Random rnd = new Random(20261216);
            using (SolidBrush star = new SolidBrush(Color.FromArgb(34, 255, 255, 255)))
            {
                for (int i = 0; i < 90; i++)
                {
                    float x = (float)rnd.NextDouble() * w;
                    float y = (float)rnd.NextDouble() * h * 0.75f;
                    float r = (float)(rnd.NextDouble() * 1.4 + 0.5);
                    g.FillEllipse(star, x, y, r * 2f, r * 2f);
                }
            }
        }

        static void DrawGlow(Graphics g, float cx, float cy, float radius, Color color)
        {
            if (radius < 4f) return;
            using (GraphicsPath path = new GraphicsPath())
            {
                path.AddEllipse(cx - radius, cy - radius, radius * 2f, radius * 2f);
                using (PathGradientBrush pgb = new PathGradientBrush(path))
                {
                    pgb.CenterColor = color;
                    pgb.SurroundColors = new Color[] { Color.FromArgb(0, color) };
                    g.FillPath(pgb, path);
                }
            }
        }

        void DrawHeader(Graphics g, float w, float s, DateTime now)
        {
            float pad = 76f * s;
            double tSec = now.TimeOfDay.TotalSeconds;
            int ha = 122 + (int)(106 * (0.5 + 0.5 * Math.Sin(tSec * 5.0)));
            if (ha > 250) ha = 250;
            using (SolidBrush hb = new SolidBrush(Color.FromArgb(ha, 251, 113, 133)))
                g.DrawString("♥", fHeart, hb, pad, 38f * s);
            Ui.DrawText(g, string.Format("REST GUARD  ·  {0} 强制休息", cfg.TriggerTime), fTitle, BrHeader, pad + 34f * s, 34f * s, 600f * s, 34f * s, StringAlignment.Near, StringAlignment.Center);
            string dateText = now.ToString("yyyy年M月d日") + "  星期" + "日一二三四五六"[(int)now.DayOfWeek];
            Ui.DrawText(g, dateText, fTitle, BrHeader, w - pad - 420f * s, 34f * s, 420f * s, 34f * s, StringAlignment.Far, StringAlignment.Center);
        }

        string FormatHours(int minutes)
        {
            if (minutes % 60 == 0) return (minutes / 60) + " 小时";
            return (minutes / 60.0).ToString("0.#") + " 小时";
        }

        void DrawMain(Graphics g, float w, float h, float s, DateTime now)
        {
            Ui.DrawText(g, now.ToString("HH:mm:ss"), fClock, BrWhite, 0, 20f * s, w, 200f * s, StringAlignment.Center, StringAlignment.Center);
            Ui.DrawText(g, "该睡觉了。", fHead, BrWhite, 0, 222f * s, w, 92f * s, StringAlignment.Center, StringAlignment.Center);
            Ui.DrawText(g, Slogans[sloganIndex], fSlogan, BrSoftBlue, 0, 316f * s, w, 54f * s, StringAlignment.Center, StringAlignment.Center);

            DrawHealthCard(g, w, s);
            DrawSteps(g, w, s);
            DrawStatus(g, w, h, s, now);
            DrawButtons(g, w, h, s, now);

            Ui.DrawText(g, string.Format("连续 {0} 分钟无操作 → 自动隐藏遮罩进入休息模式   ·   静置满 {1}，今晚的守护自动结束", cfg.IdleRequiredMinutes, FormatHours(cfg.RestCompleteMinutes)),
                fTiny, BrDim, 0, h - 42f * s, w, 24f * s, StringAlignment.Center, StringAlignment.Center);
        }

        void DrawHealthCard(Graphics g, float w, float s)
        {
            float cw = 1080f * s, ch = 164f * s;
            RectangleF card = new RectangleF((w - cw) / 2f, 404f * s, cw, ch);
            using (GraphicsPath path = Ui.RoundRect(card, 26f * s))
            {
                using (SolidBrush fill = new SolidBrush(Color.FromArgb(22, 255, 255, 255))) g.FillPath(fill, path);
                using (Pen pen = new Pen(Color.FromArgb(46, 160, 180, 255), 1.2f * s)) g.DrawPath(pen, path);
            }
            RectangleF bar = new RectangleF(card.X + 30f * s, card.Y + 28f * s, 4f * s, ch - 56f * s);
            using (GraphicsPath bp = Ui.RoundRect(bar, 2f * s))
            using (LinearGradientBrush lb = new LinearGradientBrush(new RectangleF(bar.X, bar.Y - 1f, bar.Width, bar.Height + 2f), Color.FromArgb(251, 113, 133), Color.FromArgb(244, 114, 182), 90f))
                g.FillPath(lb, bp);
            float tx = card.X + 58f * s;
            Ui.DrawText(g, "给自己的健康提醒", fCardTitle, BrRose, tx, card.Y + 22f * s, 480f * s, 32f * s, StringAlignment.Near, StringAlignment.Center);
            Ui.DrawText(g, "你有心脏神经官能症 —— 熬夜、久坐和持续紧张，都会让心悸、胸闷更容易出现。", fCardBody, BrBody, tx, card.Y + 58f * s, cw - 100f * s, 40f * s, StringAlignment.Near, StringAlignment.Center);
            Ui.DrawText(g, "今晚的事明天还在。身体才是革命的本钱，先睡个好觉，比什么都重要。", fCardBody, BrBodySoft, tx, card.Y + 102f * s, cw - 100f * s, 40f * s, StringAlignment.Near, StringAlignment.Center);
        }

        void DrawSteps(Graphics g, float w, float s)
        {
            float gap = 20f * s, padX = 34f * s, total = 0f;
            float[] widths = new float[Steps.Length];
            for (int i = 0; i < Steps.Length; i++)
            {
                widths[i] = g.MeasureString(Steps[i], fStep).Width + padX * 2f;
                total += widths[i] + (i > 0 ? gap : 0f);
            }
            float x = (w - total) / 2f, y = 612f * s, ph = 58f * s;
            for (int i = 0; i < Steps.Length; i++)
            {
                RectangleF r = new RectangleF(x, y, widths[i], ph);
                using (GraphicsPath p = Ui.RoundRect(r, ph / 2f))
                {
                    using (SolidBrush fill = new SolidBrush(Color.FromArgb(16, 255, 255, 255))) g.FillPath(fill, p);
                    using (Pen pen = new Pen(Color.FromArgb(40, 150, 170, 255), 1f * s)) g.DrawPath(pen, p);
                }
                Ui.DrawText(g, Steps[i], fStep, BrSoftBlue, r.X, r.Y, r.Width, r.Height, StringAlignment.Center, StringAlignment.Center);
                x += widths[i] + gap;
            }
        }

        void DrawStatus(Graphics g, float w, float h, float s, DateTime now)
        {
            float x = 76f * s;
            TimeSpan held = now - session.StartedAt;
            if (held.TotalSeconds < 0) held = TimeSpan.Zero;
            if (held.TotalMinutes >= cfg.MaxHoldMinutes)
            {
                Ui.DrawText(g, string.Format("已经超过 {0} 分钟了。真的该停了，身体扛不住的。", cfg.MaxHoldMinutes), fSmall, BrRed, x, h - 206f * s, 800f * s, 32f * s, StringAlignment.Near, StringAlignment.Center);
            }
            string heldText = string.Format("本次提醒已持续  {0:00}:{1:00}:{2:00}", (int)held.TotalHours, held.Minutes, held.Seconds);
            Ui.DrawText(g, heldText, fSmall, BrTextSoft, x, h - 156f * s, 520f * s, 32f * s, StringAlignment.Near, StringAlignment.Center);

            long reqMs = (long)cfg.IdleRequiredMinutes * 60000L;
            long idle = Math.Min(lastIdleMs, reqMs);
            string idleText = string.Format("连续无操作  {0:00}:{1:00} / {2:00}:00 · 达标后进入休息模式", (int)(idle / 60000), (int)((idle / 1000) % 60), cfg.IdleRequiredMinutes);
            Ui.DrawText(g, idleText, fSmall, BrMuted, x, h - 122f * s, 620f * s, 30f * s, StringAlignment.Near, StringAlignment.Center);

            RectangleF barBg = new RectangleF(x, h - 86f * s, 380f * s, 8f * s);
            using (GraphicsPath pb = Ui.RoundRect(barBg, 4f * s))
            using (SolidBrush b = new SolidBrush(Color.FromArgb(40, 255, 255, 255)))
                g.FillPath(b, pb);
            float ratio = reqMs > 0 ? (float)Math.Min(1.0, (double)lastIdleMs / reqMs) : 0f;
            if (ratio > 0.01f)
            {
                RectangleF fillR = new RectangleF(barBg.X, barBg.Y, Math.Max(barBg.Height, barBg.Width * ratio), barBg.Height);
                using (GraphicsPath pf = Ui.RoundRect(fillR, 4f * s))
                using (LinearGradientBrush lb = new LinearGradientBrush(new RectangleF(fillR.X, fillR.Y - 1f, fillR.Width, fillR.Height + 2f), Color.FromArgb(45, 212, 191), Color.FromArgb(96, 165, 250), 0f))
                    g.FillPath(lb, pf);
            }
        }

        void DrawButtons(Graphics g, float w, float h, float s, DateTime now)
        {
            float bh = 52f * s, y = h - 150f * s, right = w - 76f * s;
            RectangleF rUnlock = new RectangleF(right - 176f * s, y, 176f * s, bh);
            RectangleF rBreak = new RectangleF(rUnlock.X - 16f * s - 306f * s, y, 306f * s, bh);
            rBtnUnlock = rUnlock;
            rBtnBreak = rBreak;
            string breakLabel = session.BreakUsed
                ? "今日临时休息已用完"
                : string.Format("临时休息 {0} 分钟（每日一次）", cfg.BreakMinutes);
            Ui.DrawButton(g, rBreak, breakLabel, fBtn, false, session.BreakUsed, hover == "break" && !session.BreakUsed, s);
            Ui.DrawButton(g, rUnlock, "紧急解锁…", fBtn, false, false, hover == "unlock", s);
            if (now < noticeUntil && notice.Length > 0)
            {
                Ui.DrawText(g, notice, fSmall, BrAmber, right - 700f * s, y - 44f * s, 700f * s, 34f * s, StringAlignment.Far, StringAlignment.Center);
            }
        }

        void DrawUnlockPanel(Graphics g, float w, float h, float s, DateTime now)
        {
            rBtnBreak = RectangleF.Empty;
            rBtnUnlock = RectangleF.Empty;
            using (SolidBrush dim = new SolidBrush(Color.FromArgb(214, 3, 6, 18))) g.FillRectangle(dim, 0, 0, w, h);
            RectangleF p = PanelRect(w, h, s);
            using (GraphicsPath path = Ui.RoundRect(p, 28f * s))
            {
                using (SolidBrush fill = new SolidBrush(Color.FromArgb(248, 15, 22, 48))) g.FillPath(fill, path);
                using (Pen pen = new Pen(Color.FromArgb(110, 130, 150, 220), 1.4f * s)) g.DrawPath(pen, path);
            }
            float x = p.X + 56f * s;
            float tw = p.Width - 112f * s;
            Ui.DrawText(g, "紧急解锁", fPanelTitle, BrWhite, x, p.Y + 40f * s, 300f * s, 46f * s, StringAlignment.Near, StringAlignment.Center);
            Ui.DrawText(g, "EMERGENCY UNLOCK", fTiny, BrDim, x + 196f * s, p.Y + 52f * s, 300f * s, 26f * s, StringAlignment.Near, StringAlignment.Center);
            Ui.DrawText(g, "先深呼吸，慢慢数 5 秒。", fBody2, BrBody, x, p.Y + 100f * s, tw, 36f * s, StringAlignment.Near, StringAlignment.Center);
            Ui.DrawText(g, "绝大多数「现在非做不可」的事，睡醒再做也不会更糟。", fBody2, BrBody, x, p.Y + 140f * s, tw, 36f * s, StringAlignment.Near, StringAlignment.Center);
            Ui.DrawText(g, "如果此刻心悸、胸痛或头晕 —— 请立刻停下，去休息或就医。", fBody2, BrRose, x, p.Y + 180f * s, tw, 36f * s, StringAlignment.Near, StringAlignment.Center);
            Ui.DrawText(g, "如果仍然确认要使用电脑，请完整输入下面这句话：", fSmall, BrMuted, x, p.Y + 232f * s, tw, 30f * s, StringAlignment.Near, StringAlignment.Center);

            RectangleF ph = PhraseRect(w, h, s);
            using (GraphicsPath pp = Ui.RoundRect(ph, 14f * s))
            {
                using (SolidBrush fill = new SolidBrush(Color.FromArgb(24, 250, 204, 21))) g.FillPath(fill, pp);
                using (Pen pen = new Pen(Color.FromArgb(120, 250, 204, 21), 1.2f * s)) g.DrawPath(pen, pp);
            }
            Ui.DrawText(g, unlockPhrase, fPhrase, BrAmber, ph.X, ph.Y, ph.Width, ph.Height, StringAlignment.Center, StringAlignment.Center);

            if (unlockError.Length > 0)
            {
                Ui.DrawText(g, unlockError, fSmall, BrRed, x, p.Y + 404f * s, tw, 30f * s, StringAlignment.Near, StringAlignment.Center);
            }

            float bh = 52f * s, by = p.Bottom - 92f * s;
            RectangleF rCancel = new RectangleF(p.Right - 56f * s - 214f * s, by, 214f * s, bh);
            RectangleF rConfirm = new RectangleF(rCancel.X - 16f * s - 300f * s, by, 300f * s, bh);
            rBtnConfirm = rConfirm;
            rBtnCancel = rCancel;
            bool ready = now >= unlockReadyAt;
            int wait = (int)Math.Ceiling((unlockReadyAt - now).TotalSeconds);
            string confirmLabel = ready ? "确认解锁，继续使用电脑" : string.Format("深呼吸… {0}", Math.Max(0, wait));
            Ui.DrawButton(g, rConfirm, confirmLabel, fBtn, true, !ready, hover == "confirm" && ready, s);
            Ui.DrawButton(g, rCancel, "返回，我去休息", fBtn, false, false, hover == "cancel", s);
        }
    }

    // ===================== 设置窗口 =====================

    internal sealed class SettingsForm : Form
    {
        [DllImport("user32.dll")] static extern bool ReleaseCapture();
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        static readonly SolidBrush BrWhite = new SolidBrush(Color.FromArgb(245, 248, 255));
        static readonly SolidBrush BrBody = new SolidBrush(Color.FromArgb(228, 235, 255));
        static readonly SolidBrush BrText = new SolidBrush(Color.FromArgb(196, 208, 240));
        static readonly SolidBrush BrMuted = new SolidBrush(Color.FromArgb(140, 162, 208));
        static readonly SolidBrush BrDim = new SolidBrush(Color.FromArgb(112, 128, 172));
        static readonly SolidBrush BrHeader = new SolidBrush(Color.FromArgb(159, 176, 224));
        static readonly SolidBrush BrRose = new SolidBrush(Color.FromArgb(255, 180, 196));
        static readonly SolidBrush BrAmber = new SolidBrush(Color.FromArgb(253, 230, 138));
        static readonly SolidBrush BrGreen = new SolidBrush(Color.FromArgb(134, 239, 172));
        static readonly SolidBrush BrRed = new SolidBrush(Color.FromArgb(252, 165, 165));

        static readonly string[] RowLabels = new string[]
        {
            "每日提醒时间",
            "连续无操作判定（分钟）",
            "判定真的睡着（分钟）",
            "临时休息时长（分钟）",
            "最多持续提醒（分钟）",
            "托盘定时启动",
            "托盘定时退出"
        };

        static readonly string[] RowDescs = new string[]
        {
            "24 小时制 HH:mm · 每天到这个时间弹出全屏强制休息",
            "连续多久没有键鼠输入，就隐藏遮罩进入休息模式",
            "休息模式下连续静置满这么久，今晚的守护自动结束",
            "每天一次的临时休息通道可以使用多久",
            "超过后界面加重警示，提醒你别再硬撑",
            "24 小时制 HH:mm · 每天到这个时间自动启动托盘（留空不启用）",
            "24 小时制 HH:mm · 每天到这个时间自动退出托盘（留空不启用）"
        };

        readonly string configPath;
        readonly string exePath;
        readonly string rootDir;
        readonly Action<bool> onClosed;

        Settings cfg;
        readonly TextBox[] boxes = new TextBox[7];
        bool autoStart;
        bool taskExists;
        bool trayTaskExists;
        bool savedFlag;

        string notice = "";
        Color noticeColor = Color.FromArgb(252, 165, 165);
        string hover = "";

        Font fHeart, fTitle, fSub, fSection, fLabel, fDesc, fBox, fBtn, fNotice, fCheck, fSmall;

        RectangleF rClose, rTask, rRemove, rCheckBox, rRest, rLogs, rSave, rCancel;
        readonly RectangleF[] rMinus = new RectangleF[7];
        readonly RectangleF[] rPlus = new RectangleF[7];

        static int RowY(int i) { return 170 + 50 * i; }
        static RectangleF FieldRect(int i) { return new RectangleF(604f, RowY(i) + 3f, 112f, 36f); }

        public SettingsForm(string configPath, string exePath, string rootDir, Action<bool> onClosed)
        {
            this.configPath = configPath;
            this.exePath = exePath;
            this.rootDir = rootDir;
            this.onClosed = onClosed;
            cfg = Settings.Load(configPath);
            autoStart = TaskOps.GetAutoStart(exePath);
            taskExists = TaskOps.TaskExists();
            trayTaskExists = TaskOps.TaskExists(TaskOps.TrayStartTaskName);

            MakeFonts();

            Text = "Rest Guard 设置";
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(800, 800);
            BackColor = Color.FromArgb(9, 13, 30);
            DoubleBuffered = true;
            KeyPreview = true;
            ShowInTaskbar = true;
            TopMost = true;
            try { Icon = Icon.ExtractAssociatedIcon(exePath); }
            catch { }
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);

            string[] vals = new string[]
            {
                cfg.TriggerTime,
                cfg.IdleRequiredMinutes.ToString(),
                cfg.RestCompleteMinutes.ToString(),
                cfg.BreakMinutes.ToString(),
                cfg.MaxHoldMinutes.ToString(),
                cfg.TrayStartTime,
                cfg.TrayExitTime
            };
            for (int i = 0; i < 7; i++)
            {
                int idx = i;
                bool isTime = (idx == 0 || idx == 5 || idx == 6);
                TextBox b = new TextBox();
                b.Text = vals[i];
                b.BorderStyle = BorderStyle.None;
                b.BackColor = Color.FromArgb(27, 36, 72);
                b.ForeColor = Color.FromArgb(240, 245, 255);
                b.Font = fBox;
                b.TextAlign = HorizontalAlignment.Center;
                b.AutoSize = false;
                b.MaxLength = isTime ? 5 : 4;
                b.TabIndex = i;
                RectangleF fr = FieldRect(i);
                b.Bounds = new Rectangle((int)fr.X + 6, (int)fr.Y + 2, (int)fr.Width - 12, (int)fr.Height - 4);
                b.KeyPress += delegate(object s, KeyPressEventArgs ke)
                {
                    if (char.IsControl(ke.KeyChar)) return;
                    if (char.IsDigit(ke.KeyChar)) return;
                    if ((idx == 0 || idx == 5 || idx == 6) && (ke.KeyChar == ':' || ke.KeyChar == '：')) return;
                    ke.Handled = true;
                };
                b.GotFocus += delegate { Invalidate(); };
                b.LostFocus += delegate { Invalidate(); };
                b.TextChanged += delegate { if (notice.Length > 0) { notice = ""; } Invalidate(); };
                Controls.Add(b);
                boxes[i] = b;
            }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            ActiveControl = null;
        }

        void MakeFonts()
        {
            fHeart = new Font("Segoe UI Symbol", 22f, FontStyle.Regular, GraphicsUnit.Pixel);
            fTitle = new Font("Microsoft YaHei UI", 30f, FontStyle.Bold, GraphicsUnit.Pixel);
            fSub = new Font("Microsoft YaHei UI", 14f, FontStyle.Regular, GraphicsUnit.Pixel);
            fSection = new Font("Microsoft YaHei UI", 15f, FontStyle.Bold, GraphicsUnit.Pixel);
            fLabel = new Font("Microsoft YaHei UI", 16f, FontStyle.Bold, GraphicsUnit.Pixel);
            fDesc = new Font("Microsoft YaHei UI", 13f, FontStyle.Regular, GraphicsUnit.Pixel);
            fBox = new Font("Microsoft YaHei UI", 20f, FontStyle.Regular, GraphicsUnit.Pixel);
            fBtn = new Font("Microsoft YaHei UI", 16f, FontStyle.Regular, GraphicsUnit.Pixel);
            fNotice = new Font("Microsoft YaHei UI", 14f, FontStyle.Regular, GraphicsUnit.Pixel);
            fCheck = new Font("Microsoft YaHei UI", 15f, FontStyle.Regular, GraphicsUnit.Pixel);
            fSmall = new Font("Microsoft YaHei UI", 12f, FontStyle.Bold, GraphicsUnit.Pixel);
        }

        void DisposeFonts()
        {
            Font[] all = new Font[] { fHeart, fTitle, fSub, fSection, fLabel, fDesc, fBox, fBtn, fNotice, fCheck, fSmall };
            for (int i = 0; i < all.Length; i++)
            {
                if (all[i] != null) { try { all[i].Dispose(); } catch { } }
            }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            DisposeFonts();
            base.OnFormClosed(e);
            if (onClosed != null) { try { onClosed(savedFlag); } catch { } }
        }

        // ---------- 行为 ----------

        void SetNotice(string msg, Color c)
        {
            notice = msg;
            noticeColor = c;
            Invalidate();
        }

        bool ParseIntField(int idx, string name, int min, int max, out int value, ref int badIndex, ref string err)
        {
            value = 0;
            int v;
            if (!int.TryParse(boxes[idx].Text.Trim(), out v) || v < min || v > max)
            {
                badIndex = idx;
                err = string.Format("「{0}」请填写 {1} – {2} 的整数", name, min, max);
                return false;
            }
            value = v;
            return true;
        }

        bool ParseOptionalTime(int idx, string name, out string normalized, ref int badIndex, ref string err)
        {
            normalized = "";
            string t = boxes[idx].Text.Trim().Replace('：', ':');
            if (t.Length == 0) return true;
            Match m = Regex.Match(t, "^([01]?\\d|2[0-3]):([0-5]\\d)$");
            if (!m.Success)
            {
                badIndex = idx;
                err = string.Format("「{0}」请按 24 小时制填写 HH:mm，留空表示不启用", name);
                return false;
            }
            normalized = m.Groups[1].Value.PadLeft(2, '0') + ":" + m.Groups[2].Value;
            return true;
        }

        bool ApplyConfigFromForm()
        {
            int bad = -1;
            string err = "";
            string t = boxes[0].Text.Trim().Replace('：', ':');
            Match m = Regex.Match(t, "^([01]?\\d|2[0-3]):([0-5]\\d)$");
            if (!m.Success)
            {
                SetNotice("「每日提醒时间」请按 24 小时制填写，例如 23:45", Color.FromArgb(252, 165, 165));
                boxes[0].Focus();
                boxes[0].SelectAll();
                return false;
            }
            string time = m.Groups[1].Value.PadLeft(2, '0') + ":" + m.Groups[2].Value;
            int idle, restComplete, brk, maxHold;
            if (!ParseIntField(1, "连续无操作判定", 1, 240, out idle, ref bad, ref err) ||
                !ParseIntField(2, "判定真的睡着", 5, 720, out restComplete, ref bad, ref err) ||
                !ParseIntField(3, "临时休息时长", 1, 120, out brk, ref bad, ref err) ||
                !ParseIntField(4, "最多持续提醒", 10, 720, out maxHold, ref bad, ref err))
            {
                SetNotice(err, Color.FromArgb(252, 165, 165));
                if (bad >= 0) { boxes[bad].Focus(); boxes[bad].SelectAll(); }
                return false;
            }
            string trayStart, trayExit;
            if (!ParseOptionalTime(5, "托盘定时启动", out trayStart, ref bad, ref err) ||
                !ParseOptionalTime(6, "托盘定时退出", out trayExit, ref bad, ref err))
            {
                SetNotice(err, Color.FromArgb(252, 165, 165));
                if (bad >= 0) { boxes[bad].Focus(); boxes[bad].SelectAll(); }
                return false;
            }
            if (trayStart.Length > 0 && trayExit.Length > 0 && trayStart == trayExit)
            {
                SetNotice("「托盘定时启动」与「托盘定时退出」不能是同一时间", Color.FromArgb(252, 165, 165));
                boxes[6].Focus();
                boxes[6].SelectAll();
                return false;
            }

            boxes[0].Text = time;
            boxes[1].Text = idle.ToString();
            boxes[2].Text = restComplete.ToString();
            boxes[3].Text = brk.ToString();
            boxes[4].Text = maxHold.ToString();
            boxes[5].Text = trayStart;
            boxes[6].Text = trayExit;

            Settings n = new Settings();
            n.TriggerTime = time;
            n.IdleRequiredMinutes = idle;
            n.RestCompleteMinutes = restComplete;
            n.BreakMinutes = brk;
            n.MaxHoldMinutes = maxHold;
            n.TrayStartTime = trayStart;
            n.TrayExitTime = trayExit;
            try { n.Save(configPath); }
            catch (Exception ex)
            {
                SetNotice("保存配置失败：" + ex.Message, Color.FromArgb(252, 165, 165));
                return false;
            }
            cfg = n;
            notice = "";

            string tmsg;
            bool trayOk;
            if (n.TrayStartTime.Length == 0) trayOk = TaskOps.RemoveTrayStartTask(out tmsg);
            else trayOk = TaskOps.RegisterTrayStartTask(exePath, n.TrayStartTime, out tmsg);
            trayTaskExists = TaskOps.TaskExists(TaskOps.TrayStartTaskName);
            if (!trayOk)
            {
                SetNotice("配置已写入，但托盘定时启动任务更新失败：" + tmsg, Color.FromArgb(252, 165, 165));
                return false;
            }

            try
            {
                if (TaskOps.GetAutoStart(exePath) != autoStart) TaskOps.SetAutoStart(exePath, autoStart);
            }
            catch (Exception ex)
            {
                SetNotice("配置已写入，但开机自启动设置失败：" + ex.Message, Color.FromArgb(252, 165, 165));
                return false;
            }
            return true;
        }

        void TrySaveAndClose()
        {
            if (!ApplyConfigFromForm()) return;
            if (TaskOps.TaskExists())
            {
                string msg;
                if (!TaskOps.RegisterTask(exePath, cfg.TriggerTime, out msg))
                {
                    taskExists = TaskOps.TaskExists();
                    SetNotice("配置已保存，但更新计划任务失败：" + msg, Color.FromArgb(252, 165, 165));
                    return;
                }
            }
            savedFlag = true;
            Close();
        }

        void OnTaskClick()
        {
            if (!ApplyConfigFromForm()) return;
            string msg;
            if (TaskOps.RegisterTask(exePath, cfg.TriggerTime, out msg))
            {
                taskExists = TaskOps.TaskExists();
                SetNotice("计划任务已更新：每天 " + cfg.TriggerTime + " 自动弹出强制休息提醒。", Color.FromArgb(134, 239, 172));
            }
            else
            {
                taskExists = TaskOps.TaskExists();
                SetNotice("注册计划任务失败：" + msg, Color.FromArgb(252, 165, 165));
            }
        }

        void OnRemoveClick()
        {
            string msg;
            if (TaskOps.RemoveTask(out msg)) SetNotice("计划任务已移除。", Color.FromArgb(134, 239, 172));
            else SetNotice("移除计划任务失败：" + msg, Color.FromArgb(252, 165, 165));
            taskExists = TaskOps.TaskExists();
            Invalidate();
        }

        void StartGuardNow()
        {
            try { Process.Start(new ProcessStartInfo(exePath, "--guard --force")); }
            catch (Exception ex) { SetNotice("无法启动强制休息：" + ex.Message, Color.FromArgb(252, 165, 165)); }
        }

        void OpenLogs()
        {
            try { Process.Start("explorer.exe", "\"" + rootDir + "\""); }
            catch (Exception ex) { SetNotice("无法打开日志目录：" + ex.Message, Color.FromArgb(252, 165, 165)); }
        }

        int DefaultVal(int i)
        {
            switch (i)
            {
                case 1: return cfg.IdleRequiredMinutes;
                case 2: return cfg.RestCompleteMinutes;
                case 3: return cfg.BreakMinutes;
                default: return cfg.MaxHoldMinutes;
            }
        }

        void Step(int i, int delta)
        {
            int min, max;
            switch (i)
            {
                case 1: min = 1; max = 240; break;
                case 2: min = 5; max = 720; break;
                case 3: min = 1; max = 120; break;
                default: min = 10; max = 720; break;
            }
            int v;
            if (!int.TryParse(boxes[i].Text.Trim(), out v)) v = DefaultVal(i);
            v = Math.Max(min, Math.Min(max, v + delta));
            boxes[i].Text = v.ToString();
            notice = "";
            Invalidate();
        }

        // ---------- 鼠标 / 键盘 ----------

        string HitTest(Point p)
        {
            if (rClose.Contains(p)) return "close";
            if (rSave.Contains(p)) return "save";
            if (rCancel.Contains(p)) return "cancel";
            if (rRest.Contains(p)) return "rest";
            if (rLogs.Contains(p)) return "logs";
            if (rTask.Contains(p)) return "task";
            if (taskExists && rRemove.Contains(p)) return "remove";
            if (rCheckBox.Contains(p)) return "check";
            for (int i = 1; i < 5; i++)
            {
                if (rMinus[i].Contains(p)) return "minus" + i;
                if (rPlus[i].Contains(p)) return "plus" + i;
            }
            return "";
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left && e.Y < 122 && !rClose.Contains(e.Location))
            {
                ReleaseCapture();
                SendMessage(Handle, 0x00A1, new IntPtr(2), IntPtr.Zero);
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            string hov = HitTest(e.Location);
            if (hov != hover)
            {
                hover = hov;
                Cursor = hov.Length > 0 ? Cursors.Hand : Cursors.Default;
                Invalidate();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hover.Length > 0) { hover = ""; Invalidate(); }
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (e.Button != MouseButtons.Left) return;
            string hov = HitTest(e.Location);
            if (hov == "") return;
            if (hov == "close" || hov == "cancel") { Close(); return; }
            if (hov == "save") { TrySaveAndClose(); return; }
            if (hov == "task") { OnTaskClick(); return; }
            if (hov == "remove") { OnRemoveClick(); return; }
            if (hov == "check") { autoStart = !autoStart; notice = ""; Invalidate(); return; }
            if (hov == "rest") { StartGuardNow(); return; }
            if (hov == "logs") { OpenLogs(); return; }
            if (hov.StartsWith("minus")) { Step(hov[5] - '0', -1); return; }
            if (hov.StartsWith("plus")) { Step(hov[4] - '0', 1); return; }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape)
            {
                Close();
                e.Handled = true;
                e.SuppressKeyPress = true;
                return;
            }
            if (e.KeyCode == Keys.Enter)
            {
                TrySaveAndClose();
                e.Handled = true;
                e.SuppressKeyPress = true;
                return;
            }
            base.OnKeyDown(e);
        }

        // ---------- 绘制 ----------

        void DrawCard(Graphics g, float x, float y, float w, float h, string title)
        {
            RectangleF r = new RectangleF(x, y, w, h);
            using (GraphicsPath p = Ui.RoundRect(r, 20f))
            {
                using (SolidBrush fill = new SolidBrush(Color.FromArgb(20, 255, 255, 255))) g.FillPath(fill, p);
                using (Pen pen = new Pen(Color.FromArgb(42, 150, 170, 240), 1.1f)) g.DrawPath(pen, p);
            }
            Ui.DrawText(g, title, fSection, BrRose, x + 24f, y + 12f, 300f, 26f, StringAlignment.Near, StringAlignment.Center);
        }

        void DrawField(Graphics g, RectangleF r, bool focused)
        {
            using (GraphicsPath p = Ui.RoundRect(r, 10f))
            {
                using (SolidBrush fill = new SolidBrush(Color.FromArgb(27, 36, 72))) g.FillPath(fill, p);
                using (Pen pen = new Pen(focused ? Color.FromArgb(250, 204, 21) : Color.FromArgb(61, 76, 126), focused ? 1.5f : 1.1f)) g.DrawPath(pen, p);
            }
        }

        void DrawStepper(Graphics g, RectangleF r, string symbol, bool hov)
        {
            using (GraphicsPath p = Ui.RoundRect(r, 10f))
            {
                using (SolidBrush fill = new SolidBrush(hov ? Color.FromArgb(45, 57, 104) : Color.FromArgb(27, 36, 72))) g.FillPath(fill, p);
                using (Pen pen = new Pen(hov ? Color.FromArgb(180, 196, 250) : Color.FromArgb(61, 76, 126), 1.1f)) g.DrawPath(pen, p);
            }
            Ui.DrawText(g, symbol, fLabel, hov ? BrWhite : BrText, r.X, r.Y - 1f, r.Width, r.Height, StringAlignment.Center, StringAlignment.Center);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            int w = ClientSize.Width, h = ClientSize.Height;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            using (LinearGradientBrush bg = new LinearGradientBrush(new RectangleF(-1, -1, w + 2, h + 2), Color.FromArgb(6, 9, 24), Color.FromArgb(24, 16, 52), 55f))
                g.FillRectangle(bg, 0, 0, w, h);
            using (Pen bp = new Pen(Color.FromArgb(64, 130, 150, 220), 1f))
                g.DrawRectangle(bp, 0, 0, w - 1, h - 1);

            // 头部
            g.DrawString("♥", fHeart, BrRose, 34f, 24f);
            Ui.DrawText(g, "REST GUARD", fSmall, BrHeader, 64f, 28f, 240f, 24f, StringAlignment.Near, StringAlignment.Center);
            Ui.DrawText(g, "休息守护 · 设置", fTitle, BrWhite, 36f, 48f, 460f, 46f, StringAlignment.Near, StringAlignment.Center);
            Ui.DrawText(g, "把夜晚还给睡眠，把清醒留给明天。", fSub, BrMuted, 36f, 96f, 500f, 22f, StringAlignment.Near, StringAlignment.Center);

            rClose = new RectangleF(w - 64f, 22f, 38f, 38f);
            if (hover == "close")
            {
                using (GraphicsPath cp = Ui.RoundRect(rClose, 10f))
                using (SolidBrush sb = new SolidBrush(Color.FromArgb(30, 255, 255, 255)))
                    g.FillPath(sb, cp);
            }
            float cx = rClose.X + 19f, cy = rClose.Y + 19f;
            using (Pen xp = new Pen(hover == "close" ? Color.FromArgb(245, 248, 255) : Color.FromArgb(140, 162, 208), 1.8f))
            {
                xp.StartCap = LineCap.Round;
                xp.EndCap = LineCap.Round;
                g.DrawLine(xp, cx - 5.5f, cy - 5.5f, cx + 5.5f, cy + 5.5f);
                g.DrawLine(xp, cx + 5.5f, cy - 5.5f, cx - 5.5f, cy + 5.5f);
            }

            // 卡片
            DrawCard(g, 32f, 124f, 736f, 402f, "日常节奏");
            DrawCard(g, 32f, 538f, 736f, 156f, "系统集成");

            for (int i = 0; i < 7; i++)
            {
                float y = RowY(i);
                Ui.DrawText(g, RowLabels[i], fLabel, BrWhite, 56f, y - 3f, 500f, 24f, StringAlignment.Near, StringAlignment.Center);
                Ui.DrawText(g, RowDescs[i], fDesc, BrDim, 56f, y + 21f, 500f, 20f, StringAlignment.Near, StringAlignment.Center);
                DrawField(g, FieldRect(i), boxes[i].Focused);
                if (i >= 1 && i <= 4)
                {
                    rMinus[i] = new RectangleF(566f, y + 3f, 32f, 36f);
                    rPlus[i] = new RectangleF(724f, y + 3f, 32f, 36f);
                    DrawStepper(g, rMinus[i], "-", hover == "minus" + i);
                    DrawStepper(g, rPlus[i], "+", hover == "plus" + i);
                }
                else
                {
                    rMinus[i] = RectangleF.Empty;
                    rPlus[i] = RectangleF.Empty;
                }
            }

            // 系统集成
            Ui.DrawText(g, "每日计划任务", fLabel, BrWhite, 56f, 576f, 380f, 24f, StringAlignment.Near, StringAlignment.Center);
            string status;
            if (taskExists)
            {
                DateTime next = TaskOps.NextTrigger(cfg.TriggerTime);
                string when = next.Date == DateTime.Today ? "今天 " + cfg.TriggerTime : "明天 " + cfg.TriggerTime;
                status = "已注册 · 每天 " + cfg.TriggerTime + " 触发 · 下次 " + when;
            }
            else
            {
                status = "未注册 — 到点不会自动弹出提醒";
            }
            Ui.DrawText(g, status, fDesc, taskExists ? BrGreen : BrRed, 56f, 600f, 440f, 20f, StringAlignment.Near, StringAlignment.Center);

            rTask = new RectangleF(506f, 582f, 128f, 36f);
            rRemove = new RectangleF(642f, 582f, 114f, 36f);
            Ui.DrawButton(g, rTask, taskExists ? "更新任务" : "安装任务", fBtn, false, false, hover == "task", 1f);
            Ui.DrawButton(g, rRemove, "移除任务", fBtn, false, !taskExists, hover == "remove" && taskExists, 1f);

            rCheckBox = new RectangleF(48f, 628f, 520f, 40f);
            RectangleF cb = new RectangleF(56f, 640f, 20f, 20f);
            using (GraphicsPath cp = Ui.RoundRect(cb, 5f))
            {
                using (SolidBrush sb = new SolidBrush(Color.FromArgb(27, 36, 72))) g.FillPath(sb, cp);
                using (Pen pen = new Pen(autoStart ? Color.FromArgb(250, 204, 21) : Color.FromArgb(74, 92, 148), 1.6f)) g.DrawPath(pen, cp);
            }
            if (autoStart)
            {
                using (Pen p = new Pen(Color.FromArgb(250, 204, 21), 2.4f))
                {
                    p.StartCap = LineCap.Round;
                    p.EndCap = LineCap.Round;
                    p.LineJoin = LineJoin.Round;
                    g.DrawLines(p, new PointF[]
                    {
                        new PointF(cb.X + 4.5f, cb.Y + 10.5f),
                        new PointF(cb.X + 8.5f, cb.Y + 14.5f),
                        new PointF(cb.X + 15.5f, cb.Y + 6.5f)
                    });
                }
            }
            Ui.DrawText(g, "登录 Windows 后自动在托盘运行", fCheck, hover == "check" ? BrWhite : BrBody, 86f, 634f, 460f, 30f, StringAlignment.Near, StringAlignment.Center);

            // 托盘定时启停摘要
            string sched;
            bool schedWarn = false;
            if (cfg.TrayStartTime.Length == 0 && cfg.TrayExitTime.Length == 0)
            {
                sched = "托盘定时启停：未启用（可在上方填写「托盘定时启动 / 退出」时间）";
            }
            else
            {
                string parts = "";
                if (cfg.TrayStartTime.Length > 0)
                {
                    parts = "每天 " + cfg.TrayStartTime + " 自动启动";
                    if (!trayTaskExists) schedWarn = true;
                }
                if (cfg.TrayExitTime.Length > 0)
                {
                    if (parts.Length > 0) parts += " · ";
                    parts += "每天 " + cfg.TrayExitTime + " 自动退出";
                }
                sched = "托盘定时启停：" + parts + (cfg.TrayStartTime.Length > 0 ? (trayTaskExists ? " · 启动任务已注册" : " · 启动任务未注册") : "");
            }
            Ui.DrawText(g, sched, fDesc, schedWarn ? BrRed : BrDim, 56f, 664f, 690f, 20f, StringAlignment.Near, StringAlignment.Center);

            if (notice.Length > 0)
            {
                using (SolidBrush nb = new SolidBrush(noticeColor))
                    Ui.DrawText(g, notice, fNotice, nb, 36f, 706f, 730f, 24f, StringAlignment.Near, StringAlignment.Center);
            }

            rRest = new RectangleF(36f, 740f, 146f, 44f);
            rLogs = new RectangleF(190f, 740f, 136f, 44f);
            rCancel = new RectangleF(508f, 740f, 88f, 44f);
            rSave = new RectangleF(608f, 740f, 156f, 44f);
            Ui.DrawButton(g, rRest, "立即强制休息", fBtn, false, false, hover == "rest", 1f);
            Ui.DrawButton(g, rLogs, "打开日志目录", fBtn, false, false, hover == "logs", 1f);
            Ui.DrawButton(g, rCancel, "取消", fBtn, false, false, hover == "cancel", 1f);
            Ui.DrawButton(g, rSave, "保存并应用", fBtn, true, false, hover == "save", 1f);
        }
    }

    // ===================== 托盘常驻 =====================

    internal sealed class TrayAppContext : ApplicationContext
    {
        readonly string exePath;
        readonly string rootDir;
        readonly string configPath;
        readonly NotifyIcon icon;
        readonly ContextMenuStrip menu;
        readonly ToolStripMenuItem miHeader;
        readonly ToolStripMenuItem miNext;
        readonly ToolStripMenuItem miSettings;
        readonly ToolStripMenuItem miRest;
        readonly ToolStripMenuItem miLogs;
        readonly ToolStripMenuItem miExit;
        readonly System.Windows.Forms.Timer timer;
        readonly EventWaitHandle showSettingsEvent;
        readonly EventWaitHandle quitEvent;
        SettingsForm settingsForm;
        bool exiting;
        DateTime lastTick = DateTime.Now;
        string lastMinuteKey = "";
        string exitHhmm = "";

        public TrayAppContext(string exePath, string rootDir, string configPath, bool openSettings)
        {
            this.exePath = exePath;
            this.rootDir = rootDir;
            this.configPath = configPath;

            showSettingsEvent = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\RestGuard.ShowSettings");
            quitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\RestGuard.QuitTray");

            menu = new ContextMenuStrip();
            miHeader = new ToolStripMenuItem("Rest Guard");
            miHeader.Enabled = false;
            miNext = new ToolStripMenuItem("");
            miNext.Enabled = false;
            miSettings = new ToolStripMenuItem("打开设置…");
            miSettings.Font = new Font(miSettings.Font, FontStyle.Bold);
            miRest = new ToolStripMenuItem("立即强制休息");
            miLogs = new ToolStripMenuItem("打开日志目录");
            miExit = new ToolStripMenuItem("退出托盘");
            miSettings.Click += delegate { ShowSettings(); };
            miRest.Click += delegate { StartGuardNow(); };
            miLogs.Click += delegate { OpenFolder(); };
            miExit.Click += delegate { ExitApp(); };
            menu.Items.Add(miHeader);
            menu.Items.Add(miNext);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(miSettings);
            menu.Items.Add(miRest);
            menu.Items.Add(miLogs);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(miExit);
            menu.Opening += delegate { RefreshMenu(); };

            icon = new NotifyIcon();
            try { icon.Icon = Icon.ExtractAssociatedIcon(exePath); }
            catch { }
            if (icon.Icon == null) icon.Icon = SystemIcons.Application;
            icon.Text = "Rest Guard";
            icon.ContextMenuStrip = menu;
            icon.Visible = true;
            icon.DoubleClick += delegate { ShowSettings(); };

            RefreshMenu();

            timer = new System.Windows.Forms.Timer();
            timer.Interval = 600;
            timer.Tick += OnTimerTick;
            timer.Start();

            if (openSettings) ShowSettings();
        }

        void OnTimerTick(object sender, EventArgs e)
        {
            try
            {
                if (showSettingsEvent.WaitOne(0)) ShowSettings();
                if (quitEvent.WaitOne(0)) { ExitApp(); return; }
                DateTime now = DateTime.Now;
                string minuteKey = now.ToString("yyyyMMddHHmm");
                if (minuteKey != lastMinuteKey)
                {
                    lastMinuteKey = minuteKey;
                    exitHhmm = Settings.Load(configPath).TrayExitTime;
                }
                if (exitHhmm.Length > 0 && ShouldExitNow(lastTick, now, exitHhmm))
                {
                    ExitApp();
                    return;
                }
                lastTick = now;
            }
            catch { }
        }

        static bool ShouldExitNow(DateTime last, DateTime now, string hhmm)
        {
            DateTime t;
            if (!DateTime.TryParseExact(hhmm, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out t)) return false;
            DateTime cand = now.Date.AddHours(t.Hour).AddMinutes(t.Minute);
            if (cand > now) cand = cand.AddDays(-1);
            return last < cand && now >= cand;
        }

        void RefreshMenu()
        {
            Settings cfg = Settings.Load(configPath);
            bool task = TaskOps.TaskExists();
            miHeader.Text = "Rest Guard · " + (task ? "每天 " + cfg.TriggerTime + " 强制休息" : "计划任务未安装");
            if (task)
            {
                DateTime next = TaskOps.NextTrigger(cfg.TriggerTime);
                string when = next.Date == DateTime.Today ? "今天 " + cfg.TriggerTime : "明天 " + cfg.TriggerTime;
                miNext.Text = "下次提醒：" + when;
            }
            else
            {
                miNext.Text = "到点不会自动提醒，请到「打开设置」里安装任务";
            }
            bool running = TaskOps.GuardRunning();
            miRest.Enabled = !running;
            miRest.Text = running ? "正在强制休息中…" : "立即强制休息";
            string tip = "Rest Guard · " + (task ? "每天 " + cfg.TriggerTime + " 强制休息" : "计划任务未安装");
            if (tip.Length > 60) tip = tip.Substring(0, 60);
            try { icon.Text = tip; }
            catch { }
        }

        void ShowSettings()
        {
            if (exiting) return;
            if (settingsForm != null && !settingsForm.IsDisposed)
            {
                settingsForm.Activate();
                return;
            }
            settingsForm = new SettingsForm(configPath, exePath, rootDir, OnSettingsClosed);
            settingsForm.Show();
            settingsForm.Activate();
        }

        void OnSettingsClosed(bool saved)
        {
            settingsForm = null;
            if (exiting) return;
            RefreshMenu();
            if (saved)
            {
                try { icon.ShowBalloonTip(2500, "Rest Guard", "设置已保存并应用。", ToolTipIcon.Info); }
                catch { }
            }
        }

        void StartGuardNow()
        {
            if (TaskOps.GuardRunning()) return;
            try { Process.Start(new ProcessStartInfo(exePath, "--guard --force")); }
            catch { }
        }

        void OpenFolder()
        {
            try { Process.Start("explorer.exe", "\"" + rootDir + "\""); }
            catch { }
        }

        void ExitApp()
        {
            exiting = true;
            timer.Stop();
            if (settingsForm != null && !settingsForm.IsDisposed)
            {
                try { settingsForm.Close(); }
                catch { }
            }
            try { icon.Visible = false; icon.Dispose(); }
            catch { }
            try { menu.Dispose(); }
            catch { }
            ExitThread();
        }
    }

    // ===================== 入口 =====================

    internal static class Program
    {
        static string errorPath;

        [STAThread]
        static void Main(string[] args)
        {
            string mode = "tray";
            bool force = false;
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i].ToLowerInvariant();
                if (a == "--guard") mode = "guard";
                else if (a == "--force") force = true;
                else if (a == "--settings") mode = "settings";
                else if (a == "--install") mode = "install";
                else if (a == "--uninstall") mode = "uninstall";
            }

            int code;
            if (mode == "guard") code = RunGuard(force);
            else if (mode == "install") code = Install();
            else if (mode == "uninstall") code = Uninstall();
            else code = RunTray(mode == "settings");
            Environment.ExitCode = code;
        }

        static void ResolvePaths(out string binDir, out string rootDir)
        {
            binDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\', '/');
            rootDir = Path.GetDirectoryName(binDir);
            if (string.IsNullOrEmpty(rootDir)) rootDir = binDir;
        }

        // 以每日提醒时间作为“夜晚会话”的分界：凌晨（早于提醒时间）仍归属前一天的会话，
        // 避免已完成的会话在凌晨被计划任务重试误判为“新的一天”而重复触发或阻塞当晚触发
        static string SessionDateFor(DateTime now, string triggerTime)
        {
            DateTime t;
            if (!DateTime.TryParseExact(triggerTime, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out t))
                return now.ToString("yyyy-MM-dd");
            if (now.TimeOfDay < t.TimeOfDay) return now.AddDays(-1).ToString("yyyy-MM-dd");
            return now.ToString("yyyy-MM-dd");
        }

        static int RunGuard(bool force)
        {
            bool created;
            using (Mutex mutex = new Mutex(true, "Local\\RestGuard.Guard", out created))
            {
                if (!created) return 0;
                try
                {
                    Application.EnableVisualStyles();
                    Application.SetCompatibleTextRenderingDefault(false);
                    Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                    Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e) { WriteError("GuardThreadException", e.Exception); };

                    string binDir, rootDir;
                    ResolvePaths(out binDir, out rootDir);
                    errorPath = Path.Combine(rootDir, "rest-guard-error.log");

                    Settings cfg = Settings.Load(Path.Combine(rootDir, "config.json"));
                    string sessionPath = Path.Combine(rootDir, "session.json");
                    DateTime now = DateTime.Now;
                    string today = SessionDateFor(now, cfg.TriggerTime);
                    Session session = Session.Load(sessionPath);
                    bool resume = false;
                    if (!force && session != null)
                    {
                        if (session.Date == today && (session.Ended || session.RestConfirmed)) return 0;
                        if (!session.Ended && !session.RestConfirmed && session.StartedAt <= now && (now - session.StartedAt).TotalHours < 10) resume = true;
                    }
                    if (!resume)
                    {
                        session = new Session();
                        session.Date = today;
                        session.StartedAt = now;
                    }
                    else
                    {
                        session.Relaunches++;
                    }
                    session.Save(sessionPath);

                    string dayDir = Path.Combine(rootDir, session.Date);
                    Directory.CreateDirectory(dayDir);
                    GuardLog log = new GuardLog(Path.Combine(dayDir, "rest-guard.log"));
                    if (resume)
                    {
                        log.Write("RESUMED", string.Format("pid={0} relaunches={1} reason=guard_process_restarted", Process.GetCurrentProcess().Id, session.Relaunches));
                    }
                    else
                    {
                        log.Write("START", string.Format("pid={0} trigger={1} forced={2} idleRequired={3}m restComplete={4}m break={5}m maxHold={6}m",
                            Process.GetCurrentProcess().Id, cfg.TriggerTime, force, cfg.IdleRequiredMinutes, cfg.RestCompleteMinutes, cfg.BreakMinutes, cfg.MaxHoldMinutes));
                    }

                    GuardForm form = new GuardForm(cfg, session, sessionPath, log);
                    Application.Run(form);
                    log.Write("EXIT", "reason=" + form.ExitReason);
                    return 0;
                }
                catch (Exception ex)
                {
                    WriteError("GuardFatal", ex);
                    return 1;
                }
                finally
                {
                    try { mutex.ReleaseMutex(); }
                    catch { }
                }
            }
        }

        static int RunTray(bool openSettings)
        {
            bool created;
            using (Mutex m = new Mutex(true, "Local\\RestGuard.Tray", out created))
            {
                if (!created)
                {
                    if (openSettings)
                    {
                        try
                        {
                            using (EventWaitHandle ev = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\RestGuard.ShowSettings"))
                                ev.Set();
                        }
                        catch { }
                    }
                    return 0;
                }
                try
                {
                    Application.EnableVisualStyles();
                    Application.SetCompatibleTextRenderingDefault(false);
                    Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                    Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e) { WriteError("TrayThreadException", e.Exception); };
                    string binDir, rootDir;
                    ResolvePaths(out binDir, out rootDir);
                    errorPath = Path.Combine(rootDir, "rest-guard-error.log");
                    TrayAppContext ctx = new TrayAppContext(Application.ExecutablePath, rootDir, Path.Combine(rootDir, "config.json"), openSettings);
                    Application.Run(ctx);
                    return 0;
                }
                catch (Exception ex)
                {
                    WriteError("TrayFatal", ex);
                    return 1;
                }
                finally
                {
                    try { m.ReleaseMutex(); }
                    catch { }
                }
            }
        }

        static int Install()
        {
            string binDir, rootDir;
            ResolvePaths(out binDir, out rootDir);
            string exe = Application.ExecutablePath;
            Settings cfg = Settings.Load(Path.Combine(rootDir, "config.json"));
            string msg;
            if (!TaskOps.RegisterTask(exe, cfg.TriggerTime, out msg))
            {
                WriteError("InstallTask", new Exception(msg));
                return 1;
            }
            if (cfg.TrayStartTime.Length > 0)
            {
                if (!TaskOps.RegisterTrayStartTask(exe, cfg.TrayStartTime, out msg))
                {
                    WriteError("InstallTrayTask", new Exception(msg));
                    return 3;
                }
            }
            else
            {
                TaskOps.RemoveTrayStartTask(out msg);
            }
            try { TaskOps.SetAutoStart(exe, true); }
            catch (Exception ex)
            {
                WriteError("InstallAutoStart", ex);
                return 2;
            }
            return 0;
        }

        static int Uninstall()
        {
            string msg;
            bool ok = TaskOps.RemoveTask(out msg);
            string msg2;
            if (!TaskOps.RemoveTrayStartTask(out msg2)) ok = false;
            try { TaskOps.SetAutoStart(Application.ExecutablePath, false); }
            catch (Exception ex)
            {
                WriteError("UninstallAutoStart", ex);
                ok = false;
            }
            try
            {
                using (EventWaitHandle ev = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\RestGuard.QuitTray"))
                    ev.Set();
            }
            catch { }
            return ok ? 0 : 1;
        }

        static void WriteError(string tag, Exception ex)
        {
            try
            {
                if (string.IsNullOrEmpty(errorPath))
                {
                    string binDir, rootDir;
                    ResolvePaths(out binDir, out rootDir);
                    errorPath = Path.Combine(rootDir, "rest-guard-error.log");
                }
                File.AppendAllText(errorPath, string.Format("{0:yyyy-MM-dd HH:mm:ss} [{1}] {2}\r\n", DateTime.Now, tag, ex), Encoding.UTF8);
            }
            catch { }
        }
    }
}
