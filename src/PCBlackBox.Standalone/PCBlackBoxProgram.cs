using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;

namespace PCBlackBox
{
    static class Program
    {
        public static bool IsAdmin;
        public static string DataDir;
        // 시험용 인자: --data-dir=<폴더> --goal-seconds=<초> --autostart
        public static int GoalSeconds;
        public static bool AutoStart;

        private const string MutexName = "Local\\PCBlackBox.SingleInstance";

        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr h, int cmd);

        [STAThread]
        static void Main(string[] args)
        {
            try { IsAdmin = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator); } catch { }
            foreach (string a in args)
            {
                if (a.StartsWith("--data-dir=")) DataDir = a.Substring(11);
                else if (a.StartsWith("--goal-seconds=")) int.TryParse(a.Substring(15), out GoalSeconds);
                else if (a == "--autostart") AutoStart = true;
            }
            if (DataDir == null) DataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "PC-BlackBox");

            // 중복 실행 차단: 두 개가 같은 기록 파일을 쓰면 다운 감지가 틀어진다
            if (AlreadyRunning()) { ShowExisting(); return; }

            // CPU/디스크 온도는 관리자 권한이 필요하므로 UAC 를 요청한다. 거부하면 일반 권한으로 계속한다.
            if (!IsAdmin && Array.IndexOf(args, "--no-elevate") < 0)
            {
                try
                {
                    string pass = "--no-elevate";
                    foreach (string a in args) pass += " \"" + a + "\"";
                    Process.Start(new ProcessStartInfo(Application.ExecutablePath, pass) { UseShellExecute = true, Verb = "runas" });
                    return;
                }
                catch { }
            }

            bool created;
            using (var mutex = new Mutex(true, MutexName, out created))
            {
                if (!created) { ShowExisting(); return; }
                EmbeddedLibs.Install();
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e) { LogException(e.Exception); };
                AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e) { LogException(e.ExceptionObject as Exception); };
                try
                {
                    Directory.CreateDirectory(DataDir);
                    Application.Run(new MainForm());
                }
                catch (Exception ex)
                {
                    LogException(ex);
                    MessageBox.Show("프로그램을 실행하지 못했습니다.\n" + ex.Message, "PC-BlackBox", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
                GC.KeepAlive(mutex);
            }
        }

        private static bool AlreadyRunning()
        {
            try { using (Mutex.OpenExisting(MutexName)) return true; }
            catch (UnauthorizedAccessException) { return true; } // 관리자 권한으로 실행 중인 경우
            catch { return false; }
        }

        private static void ShowExisting()
        {
            int self = Process.GetCurrentProcess().Id;
            foreach (Process p in Process.GetProcessesByName(Process.GetCurrentProcess().ProcessName))
            {
                if (p.Id == self || p.MainWindowHandle == IntPtr.Zero) continue;
                ShowWindow(p.MainWindowHandle, 9);
                SetForegroundWindow(p.MainWindowHandle);
                return;
            }
        }

        public static void LogException(Exception ex)
        {
            if (ex == null) return;
            try { File.AppendAllText(Path.Combine(DataDir, "ErrorLog.txt"), "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] " + ex + "\n\n"); } catch { }
        }
    }
}
