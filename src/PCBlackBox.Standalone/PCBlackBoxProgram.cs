using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Management;
using System.Net;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace PCBlackBox
{
    static class Program
    {
        public static bool IsAdmin;

        [STAThread]
        static void Main(string[] args)
        {
            try { IsAdmin = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator); } catch { }

            // CPU/디스크 S.M.A.R.T 센서는 관리자 권한이 필요하므로 UAC 로 재실행을 요청한다.
            // 사용자가 거부하면 일반 권한으로 계속 실행하고, 읽지 못하는 값은 N/A 로 표기한다.
            if (!IsAdmin && Array.IndexOf(args, "--no-elevate") < 0)
            {
                try
                {
                    Process.Start(new ProcessStartInfo(Application.ExecutablePath, "--no-elevate") { UseShellExecute = true, Verb = "runas" });
                    return;
                }
                catch { }
            }

            EmbeddedLibs.Install();

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            Application.ThreadException += (s, e) =>
            {
                LogException(e.Exception);
            };
            AppDomain.CurrentDomain.UnhandledException += (s, e) =>
            {
                LogException(e.ExceptionObject as Exception);
            };

            try
            {
                Application.Run(new MainForm());
            }
            catch (Exception ex)
            {
                LogException(ex);
                MessageBox.Show("프로그램 실행 중 오류가 발생했습니다:\n" + ex.Message, "PC-BlackBox 오류", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private static void LogException(Exception ex)
        {
            if (ex == null) return;
            try
            {
                string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ErrorLog.txt");
                File.AppendAllText(path, "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] " + ex.ToString() + "\n\n");
            }
            catch { }
        }
    }

    // LibreHardwareMonitorLib 와 의존 DLL 은 EXE 에 gzip 리소스(lib.[arch.]이름.dll.gz)로 내장되어 단일 파일로 배포된다.
    static class EmbeddedLibs
    {
        private static readonly Dictionary<string, Assembly> loaded = new Dictionary<string, Assembly>(StringComparer.OrdinalIgnoreCase);

        public static void Install()
        {
            AppDomain.CurrentDomain.AssemblyResolve += OnResolve;
        }

        private static Assembly OnResolve(object sender, ResolveEventArgs e)
        {
            string name = new AssemblyName(e.Name).Name;
            lock (loaded)
            {
                Assembly a;
                if (loaded.TryGetValue(name, out a)) return a;

                string procArch = (Environment.GetEnvironmentVariable("PROCESSOR_ARCHITECTURE") ?? "").ToUpperInvariant();
                string arch = procArch == "ARM64" ? "arm64" : (Environment.Is64BitProcess ? "x64" : "x86");
                Assembly self = typeof(EmbeddedLibs).Assembly;
                Stream st = self.GetManifestResourceStream("lib." + arch + "." + name + ".dll.gz") ?? self.GetManifestResourceStream("lib." + name + ".dll.gz");
                if (st == null) return null;

                using (st)
                using (var gz = new GZipStream(st, CompressionMode.Decompress))
                using (var ms = new MemoryStream())
                {
                    gz.CopyTo(ms);
                    a = Assembly.Load(ms.ToArray());
                }
                loaded[name] = a;
                return a;
            }
        }
    }

    class DiskSmart
    {
        public float Temp = float.NaN;
        public float Life = float.NaN;  // 남은 수명 %
    }

    class LhmSnapshot
    {
        public float CpuTemp = float.NaN, CpuPower = float.NaN;
        public float GpuTemp = float.NaN, GpuHotSpot = float.NaN, GpuMemJunction = float.NaN, GpuFanRpm = float.NaN, GpuPower = float.NaN;
        public Dictionary<string, DiskSmart> Disks = new Dictionary<string, DiskSmart>(StringComparer.OrdinalIgnoreCase);
    }

    // LibreHardwareMonitor 센서 읽기. LHM 타입은 이 클래스 안에서만 참조한다 (DLL 로드 실패 시 나머지 기능 보호).
    // PawnIO 드라이버가 없으면 LHM 은 CPU 온도 0°C, 전압 고정값 같은 무의미한 값을 돌려주므로 CPU 센서를 아예 켜지 않는다.
    class LhmSensors : IDisposable
    {
        private readonly LibreHardwareMonitor.Hardware.Computer computer;

        public LhmSensors(bool enableCpu)
        {
            computer = new LibreHardwareMonitor.Hardware.Computer
            {
                IsCpuEnabled = enableCpu,
                IsGpuEnabled = true,
                IsStorageEnabled = true
            };
            computer.Open();
        }

        public static bool IsPawnIoInstalled()
        {
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\PawnIO"))
                    return k != null;
            }
            catch { return false; }
        }

        private static float Valid(float? v, float lo, float hi)
        {
            return v.HasValue && v.Value > lo && v.Value < hi ? v.Value : float.NaN;
        }

        private static float FindSensor(LibreHardwareMonitor.Hardware.IHardware hw, LibreHardwareMonitor.Hardware.SensorType type, string name, float lo, float hi)
        {
            foreach (var s in hw.Sensors)
                if (s.SensorType == type && string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase))
                    return Valid(s.Value, lo, hi);
            return float.NaN;
        }

        public LhmSnapshot Read()
        {
            var snap = new LhmSnapshot();
            LibreHardwareMonitor.Hardware.IHardware integratedGpu = null;
            bool discreteGpuSeen = false;

            foreach (var hw in computer.Hardware)
            {
                hw.Update();
                switch (hw.HardwareType)
                {
                    case LibreHardwareMonitor.Hardware.HardwareType.Cpu:
                        if (!float.IsNaN(snap.CpuTemp)) break;
                        snap.CpuTemp = FindSensor(hw, LibreHardwareMonitor.Hardware.SensorType.Temperature, "Core (Tctl/Tdie)", 0, 150); // AMD
                        if (float.IsNaN(snap.CpuTemp)) snap.CpuTemp = FindSensor(hw, LibreHardwareMonitor.Hardware.SensorType.Temperature, "CPU Package", 0, 150); // Intel
                        if (float.IsNaN(snap.CpuTemp)) snap.CpuTemp = FindSensor(hw, LibreHardwareMonitor.Hardware.SensorType.Temperature, "Core (Tctl)", 0, 150);
                        snap.CpuPower = FindSensor(hw, LibreHardwareMonitor.Hardware.SensorType.Power, "Package", 0, 1000);
                        if (float.IsNaN(snap.CpuPower)) snap.CpuPower = FindSensor(hw, LibreHardwareMonitor.Hardware.SensorType.Power, "CPU Package", 0, 1000);
                        break;

                    case LibreHardwareMonitor.Hardware.HardwareType.GpuNvidia:
                    case LibreHardwareMonitor.Hardware.HardwareType.GpuAmd:
                        if (discreteGpuSeen) break;
                        discreteGpuSeen = true;
                        ReadGpu(hw, snap);
                        break;

                    case LibreHardwareMonitor.Hardware.HardwareType.GpuIntel:
                        integratedGpu = hw;
                        break;

                    case LibreHardwareMonitor.Hardware.HardwareType.Storage:
                        var d = new DiskSmart();
                        d.Temp = FindSensor(hw, LibreHardwareMonitor.Hardware.SensorType.Temperature, "Composite Temperature", 0, 150);
                        if (float.IsNaN(d.Temp)) d.Temp = FindSensor(hw, LibreHardwareMonitor.Hardware.SensorType.Temperature, "Temperature", 0, 150);
                        d.Life = FindSensor(hw, LibreHardwareMonitor.Hardware.SensorType.Level, "Life", -1, 101);
                        snap.Disks[hw.Name.Trim()] = d;
                        break;
                }
            }

            if (!discreteGpuSeen && integratedGpu != null) ReadGpu(integratedGpu, snap);
            return snap;
        }

        private static void ReadGpu(LibreHardwareMonitor.Hardware.IHardware hw, LhmSnapshot snap)
        {
            snap.GpuTemp = FindSensor(hw, LibreHardwareMonitor.Hardware.SensorType.Temperature, "GPU Core", 0, 150);
            snap.GpuHotSpot = FindSensor(hw, LibreHardwareMonitor.Hardware.SensorType.Temperature, "GPU Hot Spot", 0, 150);
            snap.GpuMemJunction = FindSensor(hw, LibreHardwareMonitor.Hardware.SensorType.Temperature, "GPU Memory Junction", 0, 150);
            snap.GpuPower = FindSensor(hw, LibreHardwareMonitor.Hardware.SensorType.Power, "GPU Package", 0, 1500);
            if (float.IsNaN(snap.GpuPower)) snap.GpuPower = FindSensor(hw, LibreHardwareMonitor.Hardware.SensorType.Power, "GPU Power", 0, 1500);
            foreach (var s in hw.Sensors)
            {
                // 0 RPM 은 팬 정지(Zero-RPM 모드)인 실제 값이므로 유효값으로 취급
                if (s.SensorType == LibreHardwareMonitor.Hardware.SensorType.Fan && s.Value.HasValue && s.Value.Value >= 0 && s.Value.Value < 20000)
                    if (float.IsNaN(snap.GpuFanRpm) || s.Value.Value > snap.GpuFanRpm) snap.GpuFanRpm = s.Value.Value;
            }
        }

        public void Dispose()
        {
            try { computer.Close(); } catch { }
        }
    }

    // GPU 사용률: 작업 관리자와 동일한 \GPU Engine(*)\Utilization Percentage 카운터.
    // 프로세스별 인스턴스를 엔진(luid/phys/eng)별로 합산한 뒤 가장 바쁜 엔진 값을 사용한다.
    class GpuEngineSampler
    {
        private PerformanceCounterCategory cat;
        private Dictionary<string, CounterSample> prev = new Dictionary<string, CounterSample>();

        public GpuEngineSampler()
        {
            try { if (PerformanceCounterCategory.Exists("GPU Engine")) cat = new PerformanceCounterCategory("GPU Engine"); } catch { }
        }

        public float Sample()
        {
            if (cat == null) return float.NaN;
            InstanceDataCollection util = null;
            InstanceDataCollectionCollection all = cat.ReadCategory();
            foreach (InstanceDataCollection c in all.Values)
            {
                if (string.Equals(c.CounterName, "Utilization Percentage", StringComparison.OrdinalIgnoreCase)) { util = c; break; }
            }
            if (util == null)
            {
                // 카운터 이름이 현지화된 OS 대비: 이 카테고리에서 Timer100Ns 형식은 Utilization Percentage 뿐
                foreach (InstanceDataCollection c in all.Values)
                {
                    foreach (InstanceData d in c.Values)
                    {
                        if (d.Sample.CounterType == PerformanceCounterType.Timer100Ns) util = c;
                        break;
                    }
                    if (util != null) break;
                }
            }
            if (util == null) return float.NaN;

            bool first = prev.Count == 0;
            var cur = new Dictionary<string, CounterSample>();
            var perEngine = new Dictionary<string, float>();
            foreach (InstanceData d in util.Values)
            {
                cur[d.InstanceName] = d.Sample;
                CounterSample p;
                if (!prev.TryGetValue(d.InstanceName, out p)) continue;
                float v = CounterSample.Calculate(p, d.Sample);
                int k = d.InstanceName.IndexOf("luid_", StringComparison.OrdinalIgnoreCase);
                string key = k >= 0 ? d.InstanceName.Substring(k) : d.InstanceName;
                float sum;
                perEngine.TryGetValue(key, out sum);
                perEngine[key] = sum + v;
            }
            prev = cur;
            if (first) return float.NaN;

            float max = 0;
            foreach (float v in perEngine.Values) if (v > max) max = v;
            return Math.Min(100f, max);
        }
    }

    // GPU 온도: 작업 관리자가 사용하는 D3DKMT 어댑터 성능 데이터 (WDDM 2.4+ 드라이버, 관리자 권한 불필요).
    // 핫스팟/메모리 온도는 이 API로 제공되지 않는다.
    static class D3dkmtGpu
    {
        [StructLayout(LayoutKind.Sequential)] struct LUID { public uint Low; public int High; }
        [StructLayout(LayoutKind.Sequential)] struct ADAPTERINFO { public uint hAdapter; public LUID AdapterLuid; public uint NumOfSources; public int bPrecisePresentRegionsPreferred; }
        [StructLayout(LayoutKind.Sequential)] struct ENUMADAPTERS2 { public uint NumAdapters; public IntPtr pAdapters; }
        [StructLayout(LayoutKind.Sequential)] struct QUERYADAPTERINFO { public uint hAdapter; public int Type; public IntPtr pPrivateDriverData; public uint PrivateDriverDataSize; }
        [StructLayout(LayoutKind.Sequential)]
        struct ADAPTER_PERFDATA
        {
            public uint PhysicalAdapterIndex;
            public ulong MemoryFrequency, MaxMemoryFrequency, MaxMemoryFrequencyOC, MemoryBandwidth, PCIEBandwidth;
            public uint FanRPM, Power, Temperature; // Temperature: 0.1°C 단위
            public byte PowerStateOverride;
        }
        [StructLayout(LayoutKind.Sequential)] struct CLOSEADAPTER { public uint hAdapter; }

        [DllImport("gdi32.dll")] static extern int D3DKMTEnumAdapters2(ref ENUMADAPTERS2 e);
        [DllImport("gdi32.dll")] static extern int D3DKMTQueryAdapterInfo(ref QUERYADAPTERINFO q);
        [DllImport("gdi32.dll")] static extern int D3DKMTCloseAdapter(ref CLOSEADAPTER c);
        const int KMTQAITYPE_ADAPTERPERFDATA = 62;

        public static float ReadMaxTemperatureC()
        {
            var e = new ENUMADAPTERS2();
            if (D3DKMTEnumAdapters2(ref e) != 0 || e.NumAdapters == 0) return float.NaN;
            int infoSize = Marshal.SizeOf(typeof(ADAPTERINFO));
            int perfSize = Marshal.SizeOf(typeof(ADAPTER_PERFDATA));
            e.pAdapters = Marshal.AllocHGlobal(infoSize * (int)e.NumAdapters);
            IntPtr perfBuf = Marshal.AllocHGlobal(perfSize);
            float best = float.NaN;
            try
            {
                if (D3DKMTEnumAdapters2(ref e) != 0) return float.NaN;
                for (int i = 0; i < e.NumAdapters; i++)
                {
                    var a = (ADAPTERINFO)Marshal.PtrToStructure(new IntPtr(e.pAdapters.ToInt64() + i * infoSize), typeof(ADAPTERINFO));
                    Marshal.StructureToPtr(new ADAPTER_PERFDATA(), perfBuf, false);
                    var q = new QUERYADAPTERINFO { hAdapter = a.hAdapter, Type = KMTQAITYPE_ADAPTERPERFDATA, pPrivateDriverData = perfBuf, PrivateDriverDataSize = (uint)perfSize };
                    if (D3DKMTQueryAdapterInfo(ref q) == 0)
                    {
                        var p = (ADAPTER_PERFDATA)Marshal.PtrToStructure(perfBuf, typeof(ADAPTER_PERFDATA));
                        if (p.Temperature > 0)
                        {
                            float t = p.Temperature / 10.0f;
                            if (float.IsNaN(best) || t > best) best = t;
                        }
                    }
                    var c = new CLOSEADAPTER { hAdapter = a.hAdapter };
                    D3DKMTCloseAdapter(ref c);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(perfBuf);
                Marshal.FreeHGlobal(e.pAdapters);
            }
            return best;
        }
    }

    public class MainForm : Form
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern uint SetThreadExecutionState(uint esFlags);
        private const uint ES_CONTINUOUS = 0x80000000;
        private const uint ES_SYSTEM_REQUIRED = 0x00000001;
        private const uint ES_DISPLAY_REQUIRED = 0x00000002;

        [StructLayout(LayoutKind.Sequential)]
        private struct MEMORYSTATUSEX
        {
            public uint dwLength;
            public uint dwMemoryLoad;
            public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
        }
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);
        [DllImport("kernel32.dll")]
        private static extern ulong GetTickCount64();

        private System.Windows.Forms.Timer tickTimer;
        private DateTime startTime;
        private PerformanceCounter cpuCounter;
        private List<PerformanceCounter> diskIdleCounters = new List<PerformanceCounter>();
        private List<PerformanceCounter> diskLatencyCounters = new List<PerformanceCounter>();

        // 측정하지 못한 값은 float.NaN 으로 두고 화면/보고서에 N/A 로 표기한다 (가상값·난수 보정 금지)
        private float currentCpu = float.NaN;
        private float currentRam = float.NaN;
        private float currentDisk = float.NaN;
        private float currentDiskMs = float.NaN;
        private float ramUsedGb = float.NaN;
        private float ramUsableGb = float.NaN;
        private float totalRamGb = float.NaN;   // WMI 장착 용량 (사양 표시용)
        private volatile float currentGpu = float.NaN; // 센서 스레드에서 갱신
        private volatile float gpuTempC = float.NaN;
        private volatile float acpiTempC = float.NaN;  // ACPI 열 영역(메인보드) — CPU 다이 온도가 아님

        // LibreHardwareMonitor 실측 센서 (센서 스레드에서 갱신)
        private volatile bool lhmActive = false;
        private volatile bool pawnIoInstalled = false;
        private volatile float cpuTempC = float.NaN, cpuPowerW = float.NaN;
        private volatile float gpuHotC = float.NaN, gpuMemJuncC = float.NaN, gpuFanRpm = float.NaN, gpuPowerW = float.NaN;
        private volatile float diskTempMaxNow = float.NaN;
        private volatile Dictionary<string, DiskSmart> diskSmart = new Dictionary<string, DiskSmart>();
        // 세션 최고값 (에이징 테스트 판정용)
        private volatile float cpuTempMax = float.NaN, gpuTempMax = float.NaN, gpuHotMax = float.NaN, diskTempMax = float.NaN;

        private Queue<float> cpuHistory = new Queue<float>();
        private Queue<float> ramHistory = new Queue<float>();
        private Queue<float> diskHistory = new Queue<float>();
        private Queue<float> gpuHistory = new Queue<float>();
        private const int MaxPoints = 120; // 500ms × 120 = 60초

        // 세션 중 실시간 이벤트 로그 감시 결과
        private EventLogWatcher sessionWatcher;
        private bool sessionWatcherOk = false;
        private int sessionWheaFatal = 0;
        private int sessionWheaCorrected = 0;
        private int sessionTdr = 0;
        private DateTime lastPulseWrite = DateTime.MinValue;

        private string specsText = "CPU: 사양 감지 중... | GPU: 감지 중... | RAM: 계산 중... | OS: Windows";
        private string logDir;
        private string pulseFile;
        private string cleanExitFlagFile;
        private string pendingCrashData = null;

        // 시스템 메인보드 및 OS 정보 (상단 헤더 표시용)
        private string mbInfo = "메인보드: 감지 중...";
        private string biosInfo = "BIOS: 감지 중...";
        private string osInfo = "OS: Microsoft Windows";

        // 각 부품별 하단 표시 상세 제원 리스트
        private List<string> cpuDetails = new List<string>();
        private List<string> ramDetails = new List<string>();
        private List<string> diskDetails = new List<string>();
        private List<string> gpuDetails = new List<string>();

        private string cpuSubTitle = "";
        private string ramSubTitle = "";
        private string diskSubTitle = "";
        private string gpuSubTitle = "";

        // 버튼 컨트롤
        private Button btnBlog;
        private Button btnTopmost;
        private Button btnFolder;
        private Button btnCrashSim;
        private Button btnExit;

        public MainForm()
        {
            try { SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED | ES_DISPLAY_REQUIRED); } catch { }

            InitLoggingAndCheckCrash();
            InitForm();
            InitCounters();
            LoadSpecs();
            StartSensorThread();
            StartSessionEventWatcher();

            startTime = DateTime.Now;

            // 그래프는 빈 상태에서 실측값만으로 채운다 (아이들 상태의 평평한 직선이 정상)
            tickTimer = new System.Windows.Forms.Timer();
            tickTimer.Interval = 500;
            tickTimer.Tick += OnTick;
            tickTimer.Start();

            this.Shown += (s, e) =>
            {
                if (!string.IsNullOrEmpty(pendingCrashData))
                {
                    ShowCrashReport(pendingCrashData, false);
                    pendingCrashData = null;
                }
            };
        }

        private void InitLoggingAndCheckCrash()
        {
            try
            {
                // 사용자 [내 문서\PC-BlackBox] 경로를 공식 보고서 저장소로 지정
                string docPath = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                logDir = Path.Combine(docPath, "PC-BlackBox");
                if (!Directory.Exists(logDir)) Directory.CreateDirectory(logDir);

                pulseFile = Path.Combine(logDir, "LastPulse.txt");
                cleanExitFlagFile = Path.Combine(logDir, "CleanExit.flag");

                // 레거시 폴더(실행 파일 위치 BlackBoxLogs)에 있던 파일 마이그레이션 호환
                string legacyDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "BlackBoxLogs");
                string legacyPulse = Path.Combine(legacyDir, "LastPulse.txt");
                string legacyFlag = Path.Combine(legacyDir, "CleanExit.flag");
                if (File.Exists(legacyPulse) && !File.Exists(legacyFlag) && !File.Exists(pulseFile))
                {
                    try { File.Copy(legacyPulse, pulseFile, true); } catch { }
                }

                // 이전 비정상 종료 감지
                if (File.Exists(pulseFile) && !File.Exists(cleanExitFlagFile))
                {
                    try
                    {
                        pendingCrashData = File.ReadAllText(pulseFile);
                    }
                    catch { }
                }

                // 이번 세션 시작 시 CleanExit 플래그 삭제
                if (File.Exists(cleanExitFlagFile))
                {
                    try { File.Delete(cleanExitFlagFile); } catch { }
                }
            }
            catch { }
        }

        private void InitForm()
        {
            this.SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            this.UpdateStyles();

            this.Text = "PC-BlackBox (PC 블랙박스 & 하드웨어 관제 대시보드)";
            this.Size = new Size(1400, 820);
            this.MinimumSize = new Size(1100, 700);
            this.StartPosition = FormStartPosition.CenterScreen;
            this.BackColor = Color.FromArgb(11, 14, 23);
            this.ForeColor = Color.White;
            this.DoubleBuffered = true;
            this.Font = new Font("Segoe UI", 9.5f, FontStyle.Regular);

            // 상단 우측 컨트롤 버튼들 (Anchor를 걸어 창 크기 변경 시 자동 이동)
            btnBlog = new Button();
            btnBlog.Text = "🌐 공식 블로그";
            btnBlog.Size = new Size(110, 36);
            btnBlog.Location = new Point(this.ClientSize.Width - 600, 48);
            btnBlog.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            btnBlog.FlatStyle = FlatStyle.Flat;
            btnBlog.FlatAppearance.BorderColor = Color.FromArgb(56, 189, 248);
            btnBlog.BackColor = Color.FromArgb(15, 23, 42);
            btnBlog.ForeColor = Color.FromArgb(56, 189, 248);
            btnBlog.Cursor = Cursors.Hand;
            btnBlog.Font = new Font("Segoe UI", 9.0f, FontStyle.Bold);
            btnBlog.Click += (s, e) =>
            {
                try { Process.Start("https://blog.naver.com/pcpara"); } catch { }
            };
            this.Controls.Add(btnBlog);

            btnTopmost = new Button();
            btnTopmost.Text = "화면 고정";
            btnTopmost.Size = new Size(95, 36);
            btnTopmost.Location = new Point(this.ClientSize.Width - 480, 48);
            btnTopmost.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            btnTopmost.FlatStyle = FlatStyle.Flat;
            btnTopmost.FlatAppearance.BorderColor = Color.FromArgb(51, 65, 85);
            btnTopmost.BackColor = Color.FromArgb(30, 41, 59);
            btnTopmost.ForeColor = Color.FromArgb(203, 213, 225);
            btnTopmost.Cursor = Cursors.Hand;
            btnTopmost.Click += (s, e) =>
            {
                this.TopMost = !this.TopMost;
                btnTopmost.Text = this.TopMost ? "고정 됨 (ON)" : "화면 고정";
                btnTopmost.ForeColor = this.TopMost ? Color.FromArgb(46, 229, 157) : Color.FromArgb(203, 213, 225);
            };
            this.Controls.Add(btnTopmost);

            btnFolder = new Button();
            btnFolder.Text = "📂 보고서 폴더";
            btnFolder.Size = new Size(115, 36);
            btnFolder.Location = new Point(this.ClientSize.Width - 375, 48);
            btnFolder.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            btnFolder.FlatStyle = FlatStyle.Flat;
            btnFolder.FlatAppearance.BorderColor = Color.FromArgb(51, 65, 85);
            btnFolder.BackColor = Color.FromArgb(30, 41, 59);
            btnFolder.ForeColor = Color.FromArgb(203, 213, 225);
            btnFolder.Cursor = Cursors.Hand;
            btnFolder.Font = new Font("Segoe UI", 9.0f, FontStyle.Bold);
            btnFolder.Click += (s, e) =>
            {
                try
                {
                    if (!Directory.Exists(logDir)) Directory.CreateDirectory(logDir);
                    Process.Start("explorer.exe", logDir);
                }
                catch { }
            };
            this.Controls.Add(btnFolder);

            btnCrashSim = new Button();
            btnCrashSim.Text = "🚨 크래시 시험";
            btnCrashSim.Size = new Size(110, 36);
            btnCrashSim.Location = new Point(this.ClientSize.Width - 250, 48);
            btnCrashSim.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            btnCrashSim.FlatStyle = FlatStyle.Flat;
            btnCrashSim.FlatAppearance.BorderColor = Color.FromArgb(185, 28, 28);
            btnCrashSim.BackColor = Color.FromArgb(30, 41, 59);
            btnCrashSim.ForeColor = Color.FromArgb(248, 113, 113);
            btnCrashSim.Cursor = Cursors.Hand;
            btnCrashSim.Click += (s, e) =>
            {
                ShowCrashReport(BuildPulseText(), true);
            };
            this.Controls.Add(btnCrashSim);

            btnExit = new Button();
            btnExit.Text = "마감 및 종료";
            btnExit.Size = new Size(110, 36);
            btnExit.Location = new Point(this.ClientSize.Width - 130, 48);
            btnExit.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            btnExit.FlatStyle = FlatStyle.Flat;
            btnExit.FlatAppearance.BorderColor = Color.FromArgb(239, 68, 68);
            btnExit.BackColor = Color.FromArgb(220, 38, 38);
            btnExit.ForeColor = Color.White;
            btnExit.Font = new Font("Segoe UI", 9.5f, FontStyle.Bold);
            btnExit.Cursor = Cursors.Hand;
            btnExit.Click += (s, e) =>
            {
                if (MessageBox.Show("정상적으로 테스트를 마감하고 종료하시겠습니까?", "PC-BlackBox 종료", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                {
                    MarkCleanExit();
                    this.Close();
                }
            };
            this.Controls.Add(btnExit);

            // 창 크기 변경 시 재그리기
            this.Resize += (s, e) => { this.Invalidate(); };
        }

        private void InitCounters()
        {
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    cpuCounter = new PerformanceCounter("Processor", "% Processor Time", "_Total");
                    cpuCounter.NextValue();
                }
                catch { }

                // 물리 디스크별 활성 시간(100 - % Idle Time, 작업 관리자 기준)과 평균 응답 시간 카운터
                try
                {
                    var idleList = new List<PerformanceCounter>();
                    var latList = new List<PerformanceCounter>();
                    foreach (string inst in new PerformanceCounterCategory("PhysicalDisk").GetInstanceNames())
                    {
                        if (inst == "_Total") continue;
                        try
                        {
                            var idle = new PerformanceCounter("PhysicalDisk", "% Idle Time", inst);
                            var lat = new PerformanceCounter("PhysicalDisk", "Avg. Disk sec/Transfer", inst);
                            idle.NextValue();
                            lat.NextValue();
                            idleList.Add(idle);
                            latList.Add(lat);
                        }
                        catch { }
                    }
                    diskIdleCounters = idleList;
                    diskLatencyCounters = latList;
                }
                catch { }
            });
        }

        private void StartSensorThread()
        {
            var t = new Thread(SensorLoop);
            t.IsBackground = true;
            t.Name = "PCBlackBox.Sensors";
            t.Start();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static object CreateLhm(bool enableCpu)
        {
            return new LhmSensors(enableCpu);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static LhmSnapshot ReadLhm(object lhm)
        {
            return ((LhmSensors)lhm).Read();
        }

        private static float MaxOf(float max, float v)
        {
            if (float.IsNaN(v)) return max;
            return float.IsNaN(max) || v > max ? v : max;
        }

        private void SensorLoop()
        {
            var gpuEngine = new GpuEngineSampler();
            bool acpiSupported = true;

            object lhm = null;
            pawnIoInstalled = LhmSensors.IsPawnIoInstalled();
            try
            {
                // CPU 센서는 관리자 권한 + PawnIO 드라이버가 모두 있을 때만 켠다
                lhm = CreateLhm(Program.IsAdmin && pawnIoInstalled);
                lhmActive = true;
            }
            catch (Exception ex)
            {
                lhm = null;
                try { File.AppendAllText(Path.Combine(logDir, "SensorError.txt"), DateTime.Now + " LHM 초기화 실패: " + ex + "\n"); } catch { }
            }
            bool lhmGpuTempOk = false;
            for (int n = 0; ; n++)
            {
                try { currentGpu = gpuEngine.Sample(); } catch { currentGpu = float.NaN; }

                if (lhm != null && n % 2 == 0)
                {
                    try
                    {
                        LhmSnapshot s = ReadLhm(lhm);
                        cpuTempC = s.CpuTemp;
                        cpuPowerW = s.CpuPower;
                        gpuHotC = s.GpuHotSpot;
                        gpuMemJuncC = s.GpuMemJunction;
                        gpuFanRpm = s.GpuFanRpm;
                        gpuPowerW = s.GpuPower;
                        lhmGpuTempOk = !float.IsNaN(s.GpuTemp);
                        if (lhmGpuTempOk) gpuTempC = s.GpuTemp;
                        float dmax = float.NaN;
                        foreach (DiskSmart d in s.Disks.Values) dmax = MaxOf(dmax, d.Temp);
                        diskTempMaxNow = dmax;
                        diskSmart = s.Disks;

                        cpuTempMax = MaxOf(cpuTempMax, s.CpuTemp);
                        gpuHotMax = MaxOf(gpuHotMax, s.GpuHotSpot);
                        diskTempMax = MaxOf(diskTempMax, dmax);
                    }
                    catch
                    {
                        cpuTempC = cpuPowerW = gpuHotC = gpuMemJuncC = gpuFanRpm = gpuPowerW = diskTempMaxNow = float.NaN;
                        lhmGpuTempOk = false;
                    }
                }

                // LHM 에서 GPU 코어 온도를 얻지 못한 경우에만 D3DKMT 로 읽는다
                if (!lhmGpuTempOk && n % 4 == 0)
                {
                    try { gpuTempC = D3dkmtGpu.ReadMaxTemperatureC(); } catch { gpuTempC = float.NaN; }
                }
                gpuTempMax = MaxOf(gpuTempMax, gpuTempC);

                if (acpiSupported && n % 10 == 0)
                {
                    float t = ReadAcpiThermalC();
                    if (float.IsNaN(t) && n == 0) acpiSupported = false; // 메인보드가 ACPI 열 영역을 노출하지 않음
                    acpiTempC = t;
                }

                Thread.Sleep(500);
            }
        }

        // ACPI 열 영역 온도 (메인보드 펌웨어가 노출하는 경우에만). CPU 다이/패키지 온도와는 다른 값이다.
        private static float ReadAcpiThermalC()
        {
            float best = float.NaN;
            try
            {
                using (var s = new ManagementObjectSearcher("SELECT HighPrecisionTemperature FROM Win32_PerfFormattedData_Counters_ThermalZoneInformation"))
                {
                    foreach (var o in s.Get())
                    {
                        if (o["HighPrecisionTemperature"] == null) continue;
                        float c = Convert.ToSingle(o["HighPrecisionTemperature"]) / 10.0f - 273.15f; // 0.1K 단위
                        if (c > 0 && c < 150 && (float.IsNaN(best) || c > best)) best = c;
                    }
                }
            }
            catch { }
            if (!float.IsNaN(best)) return best;

            try
            {
                using (var s = new ManagementObjectSearcher(@"root\wmi", "SELECT CurrentTemperature FROM MSAcpi_ThermalZoneTemperature"))
                {
                    foreach (var o in s.Get())
                    {
                        if (o["CurrentTemperature"] == null) continue;
                        float c = Convert.ToSingle(o["CurrentTemperature"]) / 10.0f - 273.15f;
                        if (c > 0 && c < 150 && (float.IsNaN(best) || c > best)) best = c;
                    }
                }
            }
            catch { }
            return best;
        }

        // 세션 중 WHEA 하드웨어 오류 / GPU TDR(4101) 을 이벤트 로그에서 실시간 감시
        private void StartSessionEventWatcher()
        {
            try
            {
                var q = new EventLogQuery("System", PathType.LogName,
                    "*[System[Provider[@Name='Microsoft-Windows-WHEA-Logger'] or (Provider[@Name='Display'] and EventID=4101)]]");
                sessionWatcher = new EventLogWatcher(q);
                sessionWatcher.EventRecordWritten += (s, e) =>
                {
                    if (e.EventRecord == null) return;
                    using (e.EventRecord)
                    {
                        if (e.EventRecord.Id == 4101) Interlocked.Increment(ref sessionTdr);
                        else if (e.EventRecord.Level.HasValue && e.EventRecord.Level.Value <= 2) Interlocked.Increment(ref sessionWheaFatal);
                        else Interlocked.Increment(ref sessionWheaCorrected);
                    }
                };
                sessionWatcher.Enabled = true;
                sessionWatcherOk = true;
            }
            catch { sessionWatcherOk = false; }
        }

        private string GetSessionStatusText()
        {
            if (!sessionWatcherOk) return "⚠️ 이벤트 로그 감시 불가 — 하드웨어 오류 발생 여부를 확인할 수 없음";
            if (sessionWheaFatal == 0 && sessionWheaCorrected == 0 && sessionTdr == 0)
                return "✅ 세션 중 WHEA 하드웨어 오류 / GPU 드라이버 TDR 기록 없음 (이벤트 로그 실시간 감시)";
            return string.Format("🚨 세션 중 감지: WHEA 치명 {0}건 · WHEA 정정 {1}건 · GPU TDR {2}건", sessionWheaFatal, sessionWheaCorrected, sessionTdr);
        }

        private string GetSensorModeText()
        {
            string priv = Program.IsAdmin ? "관리자" : "일반 권한";
            if (!lhmActive) return "센서: " + priv + " · Windows 기본 API";
            if (!Program.IsAdmin) return "센서: 일반 권한 · LHM (CPU 온도·디스크 S.M.A.R.T 불가)";
            if (!pawnIoInstalled) return "센서: 관리자 · LHM (PawnIO 미설치 → CPU 온도 불가)";
            return "센서: 관리자 · LHM + PawnIO";
        }

        private string GetCpuTempText()
        {
            float t = cpuTempC, p = cpuPowerW, a = acpiTempC;
            if (!float.IsNaN(t))
                return string.Format("온도: {0:F1}°C (최고 {1:F1}°C){2}", t, cpuTempMax, float.IsNaN(p) ? "" : string.Format(" · {0:F0}W", p));
            if (!float.IsNaN(a))
                return string.Format("ACPI 열 영역: {0:F1}°C (CPU 다이 온도 아님)", a);
            if (!Program.IsAdmin) return "CPU 온도: N/A (관리자 권한 필요)";
            if (!pawnIoInstalled) return "CPU 온도: N/A (PawnIO 드라이버 미설치)";
            return "CPU 온도: N/A (이 CPU 센서 미지원)";
        }

        private string GetGpuTempText()
        {
            float t = gpuTempC, h = gpuHotC;
            if (float.IsNaN(t) && float.IsNaN(h)) return "GPU 온도: N/A (드라이버 미지원)";
            if (float.IsNaN(h)) return string.Format("코어 {0:F1}°C (최고 {1:F1}°C) · 핫스팟 N/A", t, gpuTempMax);
            return string.Format("코어 {0}°C · 핫스팟 {1:F1}°C (최고 {2:F1}°C)", Na(t, "F0", ""), h, gpuHotMax);
        }

        private List<string> GetGpuDetailsLive()
        {
            float fan = gpuFanRpm, pw = gpuPowerW, mj = gpuMemJuncC;
            if (float.IsNaN(fan) && float.IsNaN(pw) && float.IsNaN(mj)) return gpuDetails;
            var list = new List<string>(gpuDetails);
            if (!float.IsNaN(pw)) list.Add(string.Format("• 소비 전력: {0:F0} W (실측)", pw));
            if (!float.IsNaN(fan)) list.Add(string.Format("• 팬 속도: {0:F0} RPM{1}", fan, fan == 0 ? " (정지 — 저부하 Zero-RPM 또는 팬 이상)" : ""));
            if (!float.IsNaN(mj)) list.Add(string.Format("• 메모리 접합부 온도: {0:F0}°C", mj));
            return list;
        }

        // 정적 디스크 목록에 LHM S.M.A.R.T 실측(온도/남은 수명)을 덧붙인다
        private List<string> GetDiskDetailsLive()
        {
            var smart = diskSmart;
            if (smart == null || smart.Count == 0) return diskDetails;
            var list = new List<string>(diskDetails.Count);
            foreach (string line in diskDetails)
            {
                string outLine = line;
                foreach (KeyValuePair<string, DiskSmart> kv in smart)
                {
                    string tail = " : " + kv.Key;
                    if (!line.EndsWith(tail, StringComparison.OrdinalIgnoreCase)) continue;
                    string extra = "";
                    if (!float.IsNaN(kv.Value.Temp)) extra += string.Format(" · {0:F0}°C", kv.Value.Temp);
                    if (!float.IsNaN(kv.Value.Life)) extra += string.Format(" · 수명 {0:F0}%", kv.Value.Life);
                    outLine = line.Substring(0, line.Length - tail.Length) + extra + tail;
                    break;
                }
                list.Add(outLine);
            }
            return list;
        }

        private static string Na(float v, string format, string suffix)
        {
            return float.IsNaN(v) ? "N/A" : v.ToString(format, CultureInfo.InvariantCulture) + suffix;
        }

        private static string ReadGpuRegistryVram(string gpuName)
        {
            // Win32_VideoController.AdapterRAM 은 32비트라 4GB 에서 잘리므로 드라이버 레지스트리 값을 우선 사용
            try
            {
                using (var cls = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}"))
                {
                    if (cls == null) return null;
                    foreach (string sub in cls.GetSubKeyNames())
                    {
                        try
                        {
                            using (var k = cls.OpenSubKey(sub))
                            {
                                if (k == null) continue;
                                object desc = k.GetValue("DriverDesc");
                                if (desc == null || !string.Equals(desc.ToString().Trim(), gpuName, StringComparison.OrdinalIgnoreCase)) continue;
                                long bytes = 0;
                                object q = k.GetValue("HardwareInformation.qwMemorySize");
                                if (q is long) bytes = (long)q;
                                else if (q is byte[] && ((byte[])q).Length >= 8) bytes = BitConverter.ToInt64((byte[])q, 0);
                                if (bytes <= 0)
                                {
                                    object d = k.GetValue("HardwareInformation.MemorySize");
                                    if (d is int) bytes = (uint)(int)d;
                                    else if (d is byte[] && ((byte[])d).Length >= 4) bytes = BitConverter.ToUInt32((byte[])d, 0);
                                }
                                if (bytes > 0) return string.Format("{0:0.#} GB", bytes / (1024.0 * 1024.0 * 1024.0));
                            }
                        }
                        catch { }
                    }
                }
            }
            catch { }
            return null;
        }

        private void LoadSpecs()
        {
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    // 1. 메인보드
                    using (var searcher = new ManagementObjectSearcher("SELECT Manufacturer, Product FROM Win32_BaseBoard"))
                    {
                        foreach (var obj in searcher.Get())
                        {
                            string m = obj["Manufacturer"] != null ? obj["Manufacturer"].ToString().Trim() : "";
                            string p = obj["Product"] != null ? obj["Product"].ToString().Trim() : "";
                            mbInfo = string.Format("메인보드: {0} {1}", m, p).Trim();
                            break;
                        }
                    }

                    // 2. BIOS
                    using (var searcher = new ManagementObjectSearcher("SELECT SMBIOSBIOSVersion FROM Win32_BIOS"))
                    {
                        foreach (var obj in searcher.Get())
                        {
                            string v = obj["SMBIOSBIOSVersion"] != null ? obj["SMBIOSBIOSVersion"].ToString().Trim() : "";
                            biosInfo = string.Format("BIOS: {0}", v).Trim();
                            break;
                        }
                    }

                    // 3. OS
                    using (var searcher = new ManagementObjectSearcher("SELECT Caption, OSArchitecture FROM Win32_OperatingSystem"))
                    {
                        foreach (var obj in searcher.Get())
                        {
                            string cap = obj["Caption"] != null ? obj["Caption"].ToString().Replace("Microsoft ", "").Trim() : "Windows";
                            string arch = obj["OSArchitecture"] != null ? obj["OSArchitecture"].ToString().Trim() : "";
                            osInfo = string.Format("OS: {0} ({1})", cap, arch).Trim();
                            break;
                        }
                    }

                    // 4. CPU 상세 (제품명, 코어/스레드, 클럭, 소켓, L3 캐시)
                    bool hypervisorPresent = false;
                    try
                    {
                        using (var searcher = new ManagementObjectSearcher("SELECT HypervisorPresent FROM Win32_ComputerSystem"))
                            foreach (var obj in searcher.Get()) { hypervisorPresent = obj["HypervisorPresent"] is bool && (bool)obj["HypervisorPresent"]; break; }
                    }
                    catch { }

                    using (var searcher = new ManagementObjectSearcher("SELECT Name, NumberOfCores, NumberOfLogicalProcessors, MaxClockSpeed, SocketDesignation, L3CacheSize, VirtualizationFirmwareEnabled FROM Win32_Processor"))
                    {
                        foreach (var obj in searcher.Get())
                        {
                            string name = obj["Name"] != null ? obj["Name"].ToString().Trim() : "CPU";
                            int cores = obj["NumberOfCores"] != null ? Convert.ToInt32(obj["NumberOfCores"]) : 0;
                            int threads = obj["NumberOfLogicalProcessors"] != null ? Convert.ToInt32(obj["NumberOfLogicalProcessors"]) : 0;
                            int clockMhz = obj["MaxClockSpeed"] != null ? Convert.ToInt32(obj["MaxClockSpeed"]) : 0;
                            string socket = obj["SocketDesignation"] != null ? obj["SocketDesignation"].ToString().Trim() : "";
                            int l3Kb = obj["L3CacheSize"] != null ? Convert.ToInt32(obj["L3CacheSize"]) : 0;

                            cpuSubTitle = string.Format("{0:0.0} GHz ({1}C/{2}T)", clockMhz / 1000.0f, cores, threads);

                            List<string> list = new List<string>();
                            list.Add("• 제품명: " + name);
                            list.Add(string.Format("• 코어 구성: {0} 코어 / {1} 스레드", cores, threads));
                            list.Add(string.Format("• 기본 클럭: {0:0.00} GHz (부스트 가변)", clockMhz / 1000.0f));
                            if (!string.IsNullOrEmpty(socket)) list.Add("• 소켓 규격: " + socket);
                            if (l3Kb > 0) list.Add(string.Format("• L3 캐시: {0} MB ({1:N0} KB)", l3Kb / 1024, l3Kb));
                            // 하이퍼바이저(Hyper-V/VBS)가 실행 중이면 VirtualizationFirmwareEnabled 는 false 로 보고된다
                            object virt = obj["VirtualizationFirmwareEnabled"];
                            if (hypervisorPresent) list.Add("• 가상화(VT-x/AMD-V): 사용 중 (하이퍼바이저 실행 중)");
                            else if (virt is bool) list.Add("• 가상화(VT-x/AMD-V): BIOS " + ((bool)virt ? "활성화" : "비활성화"));
                            else list.Add("• 가상화(VT-x/AMD-V): 확인 불가");
                            cpuDetails = list;
                            break;
                        }
                    }

                    // 5. RAM 상세 (슬롯별 뱅크, 제조사, 용량, 속도)
                    string eccLine = "• ECC 지원: 확인 불가";
                    try
                    {
                        using (var searcher = new ManagementObjectSearcher("SELECT MemoryErrorCorrection FROM Win32_PhysicalMemoryArray WHERE Use = 3"))
                        {
                            foreach (var obj in searcher.Get())
                            {
                                if (obj["MemoryErrorCorrection"] == null) continue;
                                switch (Convert.ToInt32(obj["MemoryErrorCorrection"]))
                                {
                                    case 3: eccLine = "• ECC 지원: 미지원 (Non-ECC 메모리 — 오류 자체 검출 불가)"; break;
                                    case 4: eccLine = "• ECC 지원: 패리티"; break;
                                    case 5: eccLine = "• ECC 지원: Single-bit ECC"; break;
                                    case 6: eccLine = "• ECC 지원: Multi-bit ECC"; break;
                                    case 7: eccLine = "• ECC 지원: CRC"; break;
                                }
                                break;
                            }
                        }
                    }
                    catch { }

                    using (var searcher = new ManagementObjectSearcher("SELECT BankLabel, DeviceLocator, Manufacturer, Capacity, Speed, ConfiguredClockSpeed FROM Win32_PhysicalMemory"))
                    {
                        long totalBytes = 0;
                        int slotCount = 0;
                        List<string> slotLines = new List<string>();
                        uint commonSpeed = 0;
                        uint configuredSpeed = 0;

                        foreach (var obj in searcher.Get())
                        {
                            long cap = obj["Capacity"] != null ? Convert.ToInt64(obj["Capacity"]) : 0;
                            totalBytes += cap;
                            slotCount++;

                            string bank = obj["BankLabel"] != null ? obj["BankLabel"].ToString().Trim() : "";
                            string loc = obj["DeviceLocator"] != null ? obj["DeviceLocator"].ToString().Trim() : "";
                            string mfg = obj["Manufacturer"] != null ? obj["Manufacturer"].ToString().Trim() : "";
                            if (mfg == "Unknown" || string.IsNullOrEmpty(mfg)) mfg = "";
                            else mfg = mfg + " ";

                            uint spd = obj["Speed"] != null ? Convert.ToUInt32(obj["Speed"]) : 0;
                            if (spd > 0) commonSpeed = spd;
                            uint cfg = obj["ConfiguredClockSpeed"] != null ? Convert.ToUInt32(obj["ConfiguredClockSpeed"]) : 0;
                            if (cfg > 0) configuredSpeed = cfg;

                            double gb = cap / (1024.0 * 1024.0 * 1024.0);
                            string slotLabel = !string.IsNullOrEmpty(loc) ? loc : (!string.IsNullOrEmpty(bank) ? bank : "Slot " + slotCount);
                            slotLines.Add(string.Format("• [{0}] {1}{2:0.#}GB (정격 {3} / 동작 {4} MT/s)", slotLabel, mfg, gb, spd, cfg));
                        }

                        if (totalBytes > 0)
                        {
                            totalRamGb = (float)Math.Round(totalBytes / (1024.0 * 1024.0 * 1024.0), 1);
                            ramSubTitle = string.Format("{0:0.#} GB ({1} MT/s)", totalRamGb, configuredSpeed > 0 ? configuredSpeed : commonSpeed);

                            // 채널 구성은 모듈 수만으로 알 수 없으므로(같은 채널 2장 장착 가능) 표시하지 않는다
                            List<string> fullList = new List<string>();
                            fullList.Add(string.Format("• 총 장착 용량: {0:0.#} GB ({1}개 모듈)", totalRamGb, slotCount));
                            fullList.AddRange(slotLines);
                            fullList.Add(eccLine);
                            ramDetails = fullList;
                        }
                    }

                    // 6. DISK 상세 (모든 물리 드라이브 나열: NVMe/SATA/HDD/USB)
                    // 6-a. Windows 저장소 관리자: 실제 버스 종류 / 미디어 종류 / 건강 상태 (관리자 권한 불필요)
                    var storageInfo = new Dictionary<string, ushort[]>(); // DeviceId → {BusType, MediaType, HealthStatus}
                    try
                    {
                        var scope = new ManagementScope(@"\\.\root\Microsoft\Windows\Storage");
                        using (var searcher = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT DeviceId, BusType, MediaType, HealthStatus FROM MSFT_PhysicalDisk")))
                        {
                            foreach (var obj in searcher.Get())
                            {
                                if (obj["DeviceId"] == null) continue;
                                storageInfo[obj["DeviceId"].ToString()] = new ushort[]
                                {
                                    obj["BusType"] != null ? Convert.ToUInt16(obj["BusType"]) : (ushort)0,
                                    obj["MediaType"] != null ? Convert.ToUInt16(obj["MediaType"]) : (ushort)0,
                                    obj["HealthStatus"] != null ? Convert.ToUInt16(obj["HealthStatus"]) : (ushort)5
                                };
                            }
                        }
                    }
                    catch { }

                    // 6-b. 드라이브 펌웨어의 S.M.A.R.T 고장 예측 플래그 (root\wmi, 관리자 권한 필요)
                    var smartPredict = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase); // PNPDeviceID → PredictFailure
                    bool smartAccessDenied = false;
                    bool smartQueried = false;
                    try
                    {
                        using (var searcher = new ManagementObjectSearcher(@"root\wmi", "SELECT InstanceName, PredictFailure FROM MSStorageDriver_FailurePredictStatus"))
                        {
                            foreach (var obj in searcher.Get())
                            {
                                if (obj["InstanceName"] == null) continue;
                                string inst = Regex.Replace(obj["InstanceName"].ToString(), @"_\d+$", "");
                                smartPredict[inst] = obj["PredictFailure"] is bool && (bool)obj["PredictFailure"];
                            }
                        }
                        smartQueried = true;
                    }
                    catch (ManagementException mex) { smartAccessDenied = mex.ErrorCode == ManagementStatus.AccessDenied; }
                    catch (UnauthorizedAccessException) { smartAccessDenied = true; }
                    catch { }

                    using (var searcher = new ManagementObjectSearcher("SELECT Index, Model, InterfaceType, Size, Status, PNPDeviceID FROM Win32_DiskDrive"))
                    {
                        List<string> nvmeList = new List<string>();
                        List<string> sataList = new List<string>();
                        List<string> usbList = new List<string>();
                        int diskCount = 0;
                        int warnCount = 0;
                        int smartChecked = 0;

                        foreach (var obj in searcher.Get())
                        {
                            diskCount++;
                            int idx = obj["Index"] != null ? Convert.ToInt32(obj["Index"]) : 0;
                            string model = obj["Model"] != null ? obj["Model"].ToString().Trim() : "Disk";
                            string iface = obj["InterfaceType"] != null ? obj["InterfaceType"].ToString().Trim() : "";
                            long bytes = obj["Size"] != null ? Convert.ToInt64(obj["Size"]) : 0;
                            string wmiStatus = obj["Status"] != null ? obj["Status"].ToString().Trim() : "";
                            string pnp = obj["PNPDeviceID"] != null ? obj["PNPDeviceID"].ToString().Trim() : "";

                            string sizeStr = "";
                            double gb = bytes / (1000.0 * 1000.0 * 1000.0);
                            if (gb >= 950) sizeStr = string.Format("{0:0.#} TB", gb / 1000.0);
                            else sizeStr = string.Format("{0:0} GB", gb);

                            string bus;
                            string health;
                            bool warn = false;
                            ushort[] si;
                            if (storageInfo.TryGetValue(idx.ToString(), out si))
                            {
                                string media = si[1] == 3 ? " HDD" : (si[1] == 4 ? " SSD" : "");
                                switch (si[0])
                                {
                                    case 17: bus = "NVMe" + media; break;
                                    case 11: bus = "SATA" + media; break;
                                    case 7: bus = "USB"; break;
                                    case 8: bus = "RAID"; break;
                                    case 10: bus = "SAS" + media; break;
                                    case 12: bus = "SD"; break;
                                    default: bus = (iface.Length > 0 ? iface : "기타") + media; break;
                                }
                                switch (si[2])
                                {
                                    case 0: health = "정상"; break;
                                    case 1: health = "경고"; warn = true; break;
                                    case 2: health = "불량"; warn = true; break;
                                    default: health = "상태 미확인"; break;
                                }
                            }
                            else
                            {
                                bus = iface.Length > 0 ? iface : "기타";
                                if (wmiStatus.Equals("OK", StringComparison.OrdinalIgnoreCase)) health = "정상(WMI)";
                                else if (wmiStatus.Length > 0) { health = "경고(" + wmiStatus + ")"; warn = true; }
                                else health = "상태 미확인";
                            }

                            bool predict;
                            if (smartQueried && smartPredict.TryGetValue(pnp, out predict))
                            {
                                smartChecked++;
                                if (predict) { health += " · SMART 고장 예측!"; warn = true; }
                            }
                            if (warn) warnCount++;

                            string item = string.Format("• [Disk {0}] {1} {2} · {3} : {4}", idx, bus, sizeStr, health, model);

                            if (bus.StartsWith("NVMe")) nvmeList.Add(item);
                            else if (bus == "USB") usbList.Add(item);
                            else sataList.Add(item);
                        }

                        List<string> fullDisk = new List<string>();
                        fullDisk.Add(string.Format("• 연결 드라이브: 총 {0}개 디스크 감지됨", diskCount));
                        if (smartQueried)
                            fullDisk.Add(string.Format("• S.M.A.R.T 고장 예측: {0}개 드라이브 조회 (나머지는 미지원)", smartChecked));
                        else
                            fullDisk.Add(smartAccessDenied ? "• S.M.A.R.T 고장 예측: 관리자 권한으로 실행 시 조회 가능" : "• S.M.A.R.T 고장 예측: 조회 불가");
                        fullDisk.AddRange(nvmeList);
                        fullDisk.AddRange(sataList);
                        fullDisk.AddRange(usbList);
                        fullDisk.Add("※ 상태 = Windows 판정 · 온도/수명 = S.M.A.R.T (관리자 모드)");

                        diskDetails = fullDisk;
                        diskSubTitle = warnCount > 0
                            ? string.Format("{0}개 디스크 · ⚠ 경고 {1}개", diskCount, warnCount)
                            : string.Format("총 {0}개 디스크 인식", diskCount);
                    }

                    // 7. GPU 상세 (외장 그래픽 우선 및 VRAM, 드라이버)
                    using (var searcher = new ManagementObjectSearcher("SELECT Name, AdapterCompatibility, DriverVersion, AdapterRAM FROM Win32_VideoController"))
                    {
                        string bestName = "";
                        string bestMfg = "";
                        string bestDriver = "";
                        long bestVram = 0;

                        foreach (var obj in searcher.Get())
                        {
                            if (obj["Name"] != null)
                            {
                                string n = obj["Name"].ToString().Trim();
                                if (n.Contains("Basic") || n.Contains("Virtual")) continue;

                                long vram = obj["AdapterRAM"] != null ? Convert.ToInt64(obj["AdapterRAM"]) : 0;
                                string drv = obj["DriverVersion"] != null ? obj["DriverVersion"].ToString().Trim() : "";
                                string mfg = obj["AdapterCompatibility"] != null ? obj["AdapterCompatibility"].ToString().Trim() : "";

                                if (n.Contains("GeForce") || n.Contains("RTX") || n.Contains("GTX") || n.Contains("Radeon RX"))
                                {
                                    bestName = n; bestMfg = mfg; bestDriver = drv; bestVram = vram;
                                    break;
                                }
                                if (string.IsNullOrEmpty(bestName))
                                {
                                    bestName = n; bestMfg = mfg; bestDriver = drv; bestVram = vram;
                                }
                            }
                        }

                        if (!string.IsNullOrEmpty(bestName))
                        {
                            gpuSubTitle = bestName;
                            List<string> list = new List<string>();
                            list.Add("• 그래픽 칩셋: " + bestName);
                            if (!string.IsNullOrEmpty(bestMfg)) list.Add("• 칩셋 제조사: " + bestMfg);
                            string vramStr = ReadGpuRegistryVram(bestName);
                            if (vramStr == null && bestVram > 0)
                                vramStr = string.Format("{0:0.#} GB (WMI, 4GB 초과 시 부정확)", bestVram / (1024.0 * 1024.0 * 1024.0));
                            if (vramStr != null) list.Add("• 전용 비디오 메모리: " + vramStr);
                            if (!string.IsNullOrEmpty(bestDriver)) list.Add("• 드라이버 버전: v" + bestDriver);
                            gpuDetails = list;
                        }
                    }

                    // 종합 사양 텍스트 갱신 (보고서 저장용)
                    specsText = string.Format("{0} | {1} | {2} | {3} | {4}",
                        cpuDetails.Count > 0 ? cpuDetails[0].Replace("• ", "") : "CPU",
                        gpuDetails.Count > 0 ? gpuDetails[0].Replace("• ", "") : "GPU",
                        ramSubTitle,
                        diskSubTitle,
                        osInfo);

                    this.Invalidate(false);
                }
                catch { }
            });
        }

        private void OnTick(object sender, EventArgs e)
        {
            // 1. CPU: \Processor(_Total)\% Processor Time 실측값 그대로
            try { currentCpu = cpuCounter != null ? Math.Min(100f, Math.Max(0f, cpuCounter.NextValue())) : float.NaN; }
            catch { currentCpu = float.NaN; }

            // 2. RAM: GlobalMemoryStatusEx (OS가 사용 가능한 물리 메모리 기준)
            try
            {
                var ms = new MEMORYSTATUSEX();
                ms.dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX));
                if (GlobalMemoryStatusEx(ref ms) && ms.ullTotalPhys > 0)
                {
                    ramUsableGb = (float)(ms.ullTotalPhys / (1024.0 * 1024.0 * 1024.0));
                    ramUsedGb = (float)((ms.ullTotalPhys - ms.ullAvailPhys) / (1024.0 * 1024.0 * 1024.0));
                    currentRam = (float)((ms.ullTotalPhys - ms.ullAvailPhys) * 100.0 / ms.ullTotalPhys);
                }
                else currentRam = float.NaN;
            }
            catch { currentRam = float.NaN; }

            // 3. DISK: 가장 바쁜 물리 디스크의 활성 시간 / 가장 느린 디스크의 평균 응답 시간
            float maxActive = float.NaN, maxLatMs = float.NaN;
            var idleList = diskIdleCounters;
            var latList = diskLatencyCounters;
            for (int i = 0; i < idleList.Count; i++)
            {
                try
                {
                    float active = Math.Min(100f, Math.Max(0f, 100f - idleList[i].NextValue()));
                    float latMs = latList[i].NextValue() * 1000f;
                    if (float.IsNaN(maxActive) || active > maxActive) maxActive = active;
                    if (float.IsNaN(maxLatMs) || latMs > maxLatMs) maxLatMs = latMs;
                }
                catch { } // 분리된 USB 디스크 등
            }
            currentDisk = maxActive;
            currentDiskMs = maxLatMs;

            // 4. GPU: 센서 스레드가 GPU Engine 카운터에서 읽은 값 (없으면 N/A)
            float gpu = currentGpu;

            PushPoint(cpuHistory, currentCpu);
            PushPoint(ramHistory, currentRam);
            PushPoint(diskHistory, currentDisk);
            PushPoint(gpuHistory, gpu);

            WritePulse();

            this.Invalidate(false);
        }

        private void PushPoint(Queue<float> q, float val)
        {
            q.Enqueue(val);
            if (q.Count > MaxPoints) q.Dequeue();
        }

        private string BuildPulseText()
        {
            TimeSpan elapsed = DateTime.Now - startTime;
            return string.Format("TIME={0:yyyy-MM-dd HH:mm:ss}\nELAPSED={1:hh\\:mm\\:ss}\nCPU={2}\nRAM={3}\nDISK={4}\nDISKMS={5}\nGPU={6}\nGPUTEMP={7}\nACPITEMP={8}\n" +
                "CPUTEMP={9}\nCPUTEMPMAX={10}\nGPUHOT={11}\nGPUHOTMAX={12}\nGPUTEMPMAX={13}\nDISKTEMP={14}\nDISKTEMPMAX={15}\nSENSOR={16}\n",
                DateTime.Now, elapsed,
                Na(currentCpu, "F1", ""), Na(currentRam, "F1", ""), Na(currentDisk, "F1", ""), Na(currentDiskMs, "F1", ""),
                Na(currentGpu, "F1", ""), Na(gpuTempC, "F1", ""), Na(acpiTempC, "F1", ""),
                Na(cpuTempC, "F1", ""), Na(cpuTempMax, "F1", ""), Na(gpuHotC, "F1", ""), Na(gpuHotMax, "F1", ""), Na(gpuTempMax, "F1", ""),
                Na(diskTempMaxNow, "F0", ""), Na(diskTempMax, "F0", ""), GetSensorModeText());
        }

        private void WritePulse()
        {
            try
            {
                byte[] bytes = Encoding.UTF8.GetBytes(BuildPulseText());

                using (var fs = new FileStream(pulseFile, FileMode.Create, FileAccess.Write, FileShare.ReadWrite, 4096, FileOptions.WriteThrough))
                {
                    fs.Write(bytes, 0, bytes.Length);
                    fs.Flush(true);
                }
                lastPulseWrite = DateTime.Now;
            }
            catch { }
        }

        private void MarkCleanExit()
        {
            try
            {
                File.WriteAllText(cleanExitFlagFile, "CleanExit at " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            }
            catch { }
        }

        private static string GetEventDataField(EventRecord r, string name)
        {
            try
            {
                Match m = Regex.Match(r.ToXml(), "<Data Name=['\"]" + name + "['\"]>([^<]*)</Data>");
                return m.Success ? m.Groups[1].Value.Trim() : null;
            }
            catch { return null; }
        }

        private void ShowCrashReport(string pulseData, bool isSimulation)
        {
            // 1. 하트비트 데이터 파싱 (값이 없거나 N/A 면 N/A 유지)
            string deathTime = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            string elapsedStr = "00:00:00";
            string cpuVal = "N/A", ramVal = "N/A", diskVal = "N/A", diskMsVal = "N/A", gpuVal = "N/A", gpuTempVal = "N/A", acpiTempVal = "N/A";
            string cpuTempVal = "N/A", cpuTempMaxVal = "N/A", gpuHotVal = "N/A", gpuHotMaxVal = "N/A", gpuTempMaxVal = "N/A", diskTempVal = "N/A", diskTempMaxVal = "N/A";
            string sensorMode = "기록 없음 (이전 버전)";
            float lastCpuT = float.NaN, lastGpuHot = float.NaN, lastGpuT = float.NaN, lastDiskT = float.NaN;

            try
            {
                string[] lines = pulseData.Split(new char[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);
                foreach (string l in lines)
                {
                    int eq = l.IndexOf('=');
                    if (eq <= 0) continue;
                    string key = l.Substring(0, eq).Trim();
                    string v = l.Substring(eq + 1).Trim().TrimEnd('%');
                    bool num = v.Length > 0 && v != "N/A" && v != "NaN";
                    if (key == "TIME") deathTime = v;
                    else if (key == "ELAPSED") elapsedStr = v;
                    else if (key == "CPU" && num) cpuVal = v + "%";
                    else if (key == "RAM" && num) ramVal = v + "%";
                    else if (key == "DISK" && num) diskVal = v + "%";
                    else if (key == "DISKMS" && num) diskMsVal = v + " ms";
                    else if (key == "GPU" && num) gpuVal = v + "%";
                    else if (key == "GPUTEMP" && num) gpuTempVal = v + "°C";
                    else if (key == "ACPITEMP" && num) acpiTempVal = v + "°C";
                    else if (key == "CPUTEMP" && num) cpuTempVal = v + "°C";
                    else if (key == "CPUTEMPMAX" && num) cpuTempMaxVal = v + "°C";
                    else if (key == "GPUHOT" && num) gpuHotVal = v + "°C";
                    else if (key == "GPUHOTMAX" && num) gpuHotMaxVal = v + "°C";
                    else if (key == "GPUTEMPMAX" && num) gpuTempMaxVal = v + "°C";
                    else if (key == "DISKTEMP" && num) diskTempVal = v + "°C";
                    else if (key == "DISKTEMPMAX" && num) diskTempMaxVal = v + "°C";
                    else if (key == "SENSOR") sensorMode = v;

                    float f;
                    if (num && float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out f))
                    {
                        if (key == "CPUTEMP") lastCpuT = f;
                        else if (key == "GPUHOT") lastGpuHot = f;
                        else if (key == "GPUTEMP") lastGpuT = f;
                        else if (key == "DISKTEMP") lastDiskT = f;
                    }
                }
            }
            catch { }

            // 2. 재부팅 여부 판정: 부팅 시각이 마지막 하트비트보다 이후여야 PC 자체가 다운된 것
            DateTime bootTime = DateTime.Now - TimeSpan.FromMilliseconds(GetTickCount64());
            DateTime deathDt;
            bool hasDeathDt = DateTime.TryParseExact(deathTime, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out deathDt);
            bool rebooted = hasDeathDt && bootTime > deathDt;

            // 3. 마지막 하트비트 5분 전 ~ 현재 구간의 이벤트만, 발생 공급자(Provider)까지 확인하여 수집
            DateTime searchFrom = (hasDeathDt ? deathDt : bootTime).AddMinutes(-5);
            StringBuilder sbEvents = new StringBuilder();
            bool kp41 = false, kp41PowerButton = false, unexpected6008 = false, tdr = false, wheaFatal = false, wheaCorrected = false;
            string bugcheckCode = null;
            int evCount = 0;

            try
            {
                string xpath = string.Format(
                    "*[System[TimeCreated[@SystemTime>='{0}'] and (EventID=41 or EventID=6008 or EventID=1001 or EventID=4101 or EventID=17 or EventID=18 or EventID=19 or EventID=20 or EventID=47)]]",
                    searchFrom.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture));
                using (var reader = new EventLogReader(new EventLogQuery("System", PathType.LogName, xpath)))
                {
                    for (EventRecord r = reader.ReadEvent(); r != null; r = reader.ReadEvent())
                    {
                        using (r)
                        {
                            string prov = r.ProviderName ?? "";
                            int id = r.Id;
                            string tag = null;

                            if (id == 41 && prov == "Microsoft-Windows-Kernel-Power")
                            {
                                kp41 = true;
                                string bc = GetEventDataField(r, "BugcheckCode");
                                long bcVal;
                                if (bc != null && long.TryParse(bc, out bcVal) && bcVal != 0) bugcheckCode = string.Format("0x{0:X8}", bcVal);
                                string pb = GetEventDataField(r, "PowerButtonTimestamp");
                                if (pb != null && pb != "0") kp41PowerButton = true;
                                tag = "Kernel-Power 41";
                            }
                            else if (id == 6008 && prov == "EventLog") { unexpected6008 = true; tag = "예기치 않은 종료 6008"; }
                            else if (id == 1001 && (prov == "Microsoft-Windows-WER-SystemErrorReporting" || prov == "BugCheck"))
                            {
                                if (bugcheckCode == null) bugcheckCode = "(코드는 이벤트 내용 참조)";
                                tag = "BugCheck 1001";
                            }
                            else if (id == 4101 && prov == "Display") { tdr = true; tag = "GPU TDR 4101"; }
                            else if (prov == "Microsoft-Windows-WHEA-Logger")
                            {
                                bool fatal = r.Level.HasValue && r.Level.Value <= 2;
                                if (fatal) wheaFatal = true; else wheaCorrected = true;
                                tag = (fatal ? "WHEA 치명 " : "WHEA 정정 ") + id;
                            }

                            if (tag != null && evCount < 12)
                            {
                                string msg = "";
                                try { msg = (r.FormatDescription() ?? "").Split(new char[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries)[0].Trim(); } catch { }
                                sbEvents.AppendLine(string.Format("  • [{0:MM-dd HH:mm:ss}] {1} | {2}", r.TimeCreated, tag, msg));
                                evCount++;
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                sbEvents.AppendLine("  • 이벤트 로그 조회 실패: " + ex.Message);
            }

            // 4. 원인 추정 — 이벤트 로그 근거가 있는 경우에만 원인을 특정하고, 없으면 판단 불가로 표기
            string causeText;
            string actionText;

            if (!rebooted && hasDeathDt && !isSimulation)
            {
                causeText = "ℹ️ PC는 재부팅되지 않음 — PC-BlackBox 프로그램만 비정상 종료됨 (작업 관리자 종료 등). PC 다운으로 볼 근거 없음";
                actionText = "• 테스트 종료 시 [마감 및 종료] 버튼 사용\n• 아래 이벤트가 있다면 별도로 확인";
            }
            else if (wheaFatal)
            {
                causeText = "🚨 WHEA 치명적 하드웨어 오류 기록 — 오류 구성요소(CPU/메모리/PCIe)는 이벤트 내용 참조";
                actionText = "• BIOS 기본값(Load Optimized Defaults) 복원 및 XMP/EXPO·오버클럭 해제 후 재시험\n• 이벤트에 표시된 구성요소(프로세서 코어/메모리/PCIe 장치) 교차 점검";
            }
            else if (bugcheckCode != null)
            {
                causeText = "🚨 블루스크린(BSOD) 버그체크 " + bugcheckCode + " — 원인 드라이버/모듈은 덤프 분석 필요";
                actionText = "• C:\\Windows\\Minidump 덤프 파일 분석(WinDbg !analyze) 권장\n• 메모리 교차 테스트(MemTest86) 및 최근 설치 드라이버 확인";
            }
            else if (kp41 && kp41PowerButton)
            {
                causeText = "⚡ Kernel-Power 41 + 전원 버튼 강제 종료 기록 — 멈춤(프리징) 후 사용자가 전원 버튼으로 끈 경우일 가능성";
                actionText = "• 멈춤 당시 화면 상태 확인 (화면 정지/검은 화면)\n• 동일 부하로 재현 시험 및 온도 확인 가능한 도구로 병행 점검";
            }
            else if (kp41 || unexpected6008)
            {
                causeText = "⚡ 정상 종료 절차 없이 재시작됨 (Kernel-Power 41/6008) — 전원 차단·리셋 버튼·하드락 후 리셋은 로그만으로 구분 불가";
                actionText = "• 파워 서플라이 용량/케이블 및 전원 콘센트 상태 확인\n• 동일 부하로 재현 시험하여 다운 시점의 조건 확인";
            }
            else if (tdr)
            {
                causeText = "⚠️ GPU 드라이버 응답 중지(TDR 4101) 기록 — 다운과의 직접 인과는 미확인";
                actionText = "• DDU 로 그래픽 드라이버 클린 재설치 권장\n• 그래픽카드 보조전원 케이블 결착 상태 점검";
            }
            else if (isSimulation)
            {
                causeText = "🧪 시험 모드 — 최근 5분간 관련 이벤트 기록 없음";
                actionText = "• 보고서 서식 확인용 시험 출력입니다";
            }
            else
            {
                causeText = "❓ 재부팅은 확인되나 관련 이벤트 기록 없음 — 원인 판단 불가";
                actionText = "• 이벤트 뷰어(시스템 로그)에서 해당 시각 전후 직접 확인\n• 동일 조건 재현 시험 권장";
            }
            if (wheaCorrected && !wheaFatal)
                actionText += "\n• 참고: WHEA 정정(복구된) 하드웨어 오류가 기록됨 — 반복되면 해당 부품 점검";

            // 마지막 하트비트의 실측 온도가 일반적인 한계에 근접했으면 근거와 함께 참고 사항으로만 덧붙인다
            // (온도만으로 원인을 단정하지 않음. 기준: CPU 90°C, GPU 핫스팟 100°C, GPU 코어 87°C, 디스크 70°C)
            var hot = new List<string>();
            if (!float.IsNaN(lastCpuT) && lastCpuT >= 90f) hot.Add(string.Format("CPU {0:F0}°C", lastCpuT));
            if (!float.IsNaN(lastGpuHot) && lastGpuHot >= 100f) hot.Add(string.Format("GPU 핫스팟 {0:F0}°C", lastGpuHot));
            else if (!float.IsNaN(lastGpuT) && lastGpuT >= 87f) hot.Add(string.Format("GPU 코어 {0:F0}°C", lastGpuT));
            if (!float.IsNaN(lastDiskT) && lastDiskT >= 70f) hot.Add(string.Format("디스크 {0:F0}°C", lastDiskT));
            if (hot.Count > 0)
                actionText += "\n• 참고: 다운 직전 고온 기록 (" + string.Join(", ", hot.ToArray()) + ") — 쿨링/서멀 상태 점검 권장";
            if (isSimulation) causeText = "[시험] " + causeText;
            string rebootLine = isSimulation ? "시험 모드 (실제 다운 아님)"
                : (!hasDeathDt ? "판정 불가 (하트비트 시각 없음)"
                : (rebooted ? string.Format("예 (부팅 {0:yyyy-MM-dd HH:mm:ss})", bootTime) : "아니오 (프로그램만 종료됨)"));

            // 4. 잘 정돈된 공식 텍스트 점검 리포트 (.txt) 포맷팅
            StringBuilder sbTxt = new StringBuilder();
            sbTxt.AppendLine("┌────────────────────────────────────────────────────────────────────────┐");
            sbTxt.AppendLine("│          📦 PC-BlackBox 사후 크래시 및 하드웨어 정밀 점검 결과서       │");
            sbTxt.AppendLine("│                 (컴퓨터 매장 벤치 에이징 & 크래시 분석 리포트)         │");
            sbTxt.AppendLine("├────────────────────────────────────────────────────────────────────────┤");
            sbTxt.AppendLine("│ [1] 기본 점검 정보                                                     │");
            sbTxt.AppendLine(string.Format("│  • 점검 보고서 생성  : {0,-46} │", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")));
            sbTxt.AppendLine(string.Format("│  • 마지막 생존(다운) : {0,-46} │", deathTime));
            sbTxt.AppendLine(string.Format("│  • 테스트 진행 시간  : {0,-46} │", elapsedStr));
            sbTxt.AppendLine(string.Format("│  • PC 재부팅 여부    : {0,-46} │", rebootLine));
            sbTxt.AppendLine("├────────────────────────────────────────────────────────────────────────┤");
            sbTxt.AppendLine("│ [2] 테스트 PC 시스템 사양 (WMI 자동 감지)                              │");
            string[] specParts = specsText.Split(new string[] { " | " }, StringSplitOptions.None);
            foreach (string sp in specParts)
            {
                sbTxt.AppendLine(string.Format("│  • {0,-67} │", sp.Trim()));
            }
            sbTxt.AppendLine("├────────────────────────────────────────────────────────────────────────┤");
            sbTxt.AppendLine("│ [3] 다운 직전 하드웨어 최종 상태 (Write-Through 물리 기록)             │");
            sbTxt.AppendLine(string.Format("│  • CPU 프로세서 부하 : {0,-14}  • 그래픽카드(GPU) 부하 : {1,-14} │", cpuVal, gpuVal));
            sbTxt.AppendLine(string.Format("│  • 메모리(RAM) 사용률 : {0,-14} • 디스크 활성(최대)   : {1,-14} │", ramVal, diskVal));
            sbTxt.AppendLine(string.Format("│  • 디스크 응답 시간   : {0,-14} • 디스크 최고 온도    : {1,-14} │", diskMsVal, diskTempVal));
            sbTxt.AppendLine(string.Format("│  • CPU 온도          : {0,-14} • CPU 세션 최고       : {1,-14} │", cpuTempVal, cpuTempMaxVal));
            sbTxt.AppendLine(string.Format("│  • GPU 코어 온도      : {0,-14} • GPU 세션 최고       : {1,-14} │", gpuTempVal, gpuTempMaxVal));
            sbTxt.AppendLine(string.Format("│  • GPU 핫스팟        : {0,-14} • 핫스팟 세션 최고    : {1,-14} │", gpuHotVal, gpuHotMaxVal));
            sbTxt.AppendLine(string.Format("│  • 디스크 세션 최고   : {0,-14} • ACPI 열 영역        : {1,-14} │", diskTempMaxVal, acpiTempVal));
            sbTxt.AppendLine(string.Format("│  • 센서 모드: {0,-57} │", sensorMode));
            sbTxt.AppendLine("├────────────────────────────────────────────────────────────────────────┤");
            sbTxt.AppendLine("│ [4] 검출된 윈도우 이벤트 로그 (마지막 하트비트 5분 전 ~ 현재)          │");
            if (sbEvents.Length > 0)
            {
                string[] evLines = sbEvents.ToString().Split(new char[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);
                foreach (string el in evLines)
                {
                    sbTxt.AppendLine(string.Format("│ {0,-70} │", el));
                }
            }
            else
            {
                sbTxt.AppendLine("│  • 해당 구간에 관련 이벤트 기록 없음                                   │");
            }
            sbTxt.AppendLine("├────────────────────────────────────────────────────────────────────────┤");
            sbTxt.AppendLine("│ [5] 추정 원인 및 조치 권고사항                                         │");
            sbTxt.AppendLine(string.Format("│  ▶ 추정 원인: {0,-55} │", causeText));
            sbTxt.AppendLine("│  ※ 이벤트 로그 기반 추정이며 확정 진단이 아닙니다.                     │");
            sbTxt.AppendLine("│  ▶ 권장 조치:                                                         │");
            string[] actLines = actionText.Split(new char[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string al in actLines)
            {
                sbTxt.AppendLine(string.Format("│    {0,-67} │", al.Trim()));
            }
            sbTxt.AppendLine("├────────────────────────────────────────────────────────────────────────┤");
            sbTxt.AppendLine("│ [6] 저작권 및 배포 라이선스 안내                                      │");
            sbTxt.AppendLine("│  • 본 프로그램은 누구나 무료로 다운로드하여 사용할 수 있습니다.        │");
            sbTxt.AppendLine("│  • 상업적 목적의 재판매, 유료 패키지화 또는 무단 재배포는 금지됩니다.  │");
            sbTxt.AppendLine("│  • 공식 배포 및 지원 블로그 : https://blog.naver.com/pcpara           │");
            sbTxt.AppendLine("└────────────────────────────────────────────────────────────────────────┘");

            string reportTxtContent = sbTxt.ToString();
            string timestampKey = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            string txtFilePath = Path.Combine(logDir, string.Format("CrashReport_{0}.txt", timestampKey));
            string htmlFilePath = Path.Combine(logDir, string.Format("CrashReport_{0}.html", timestampKey));

            // 5. 텍스트 파일 저장
            try { File.WriteAllText(txtFilePath, reportTxtContent, Encoding.UTF8); } catch { }

            // 6. A4 인쇄 대응 프리미엄 공식 진단서 HTML 파일 저장
            try
            {
                StringBuilder sbHtml = new StringBuilder();
                sbHtml.AppendLine("<!DOCTYPE html><html lang='ko'><head><meta charset='UTF-8'><title>PC-BlackBox 점검 결과서</title>");
                sbHtml.AppendLine("<style>");
                sbHtml.AppendLine("@page { size: A4 portrait; margin: 15mm; }");
                sbHtml.AppendLine("body { font-family: 'Segoe UI', 'Malgun Gothic', sans-serif; background: #0B0E17; color: #FFF; padding: 24px; max-width: 800px; margin: 0 auto; }");
                sbHtml.AppendLine(".sheet { background: #151B2A; border: 1px solid #1F293F; border-radius: 12px; padding: 28px; box-shadow: 0 10px 30px rgba(0,0,0,0.5); }");
                sbHtml.AppendLine(".header { border-bottom: 2px solid #2EE59D; padding-bottom: 16px; margin-bottom: 20px; display: flex; justify-content: space-between; align-items: flex-end; }");
                sbHtml.AppendLine(".title { font-size: 24px; font-weight: 800; color: #2EE59D; }");
                sbHtml.AppendLine(".badge-box { background: #0B0E17; border: 1px solid #334155; padding: 12px; border-radius: 8px; margin-bottom: 16px; }");
                sbHtml.AppendLine(".grid { display: grid; grid-template-columns: repeat(4, 1fr); gap: 12px; margin-bottom: 16px; }");
                sbHtml.AppendLine(".card { background: #0B0E17; border: 1px solid #1E293B; border-radius: 8px; padding: 14px; text-align: center; }");
                sbHtml.AppendLine(".card-val { font-size: 24px; font-weight: 800; margin-top: 6px; }");
                sbHtml.AppendLine(".alert-box { background: rgba(220, 38, 38, 0.15); border: 1.5px solid #EF4444; border-radius: 8px; padding: 16px; margin-bottom: 16px; }");
                sbHtml.AppendLine(".log-box { background: #080D1A; border: 1px solid #1E293B; border-radius: 8px; padding: 14px; font-family: monospace; font-size: 12px; line-height: 1.6; color: #E2E8F0; }");
                sbHtml.AppendLine(".btn-print { background: #2EE59D; color: #000; border: none; padding: 8px 16px; border-radius: 6px; font-weight: bold; cursor: pointer; float: right; }");
                sbHtml.AppendLine("@media print { body { background: #FFF; color: #000; padding: 0; } .sheet { border: 1px solid #000; background: #FFF; box-shadow: none; color: #000; } .title { color: #000; } .card, .badge-box, .log-box { background: #F8FAFC; color: #000; border: 1px solid #CBD5E1; } .btn-print { display: none; } }");
                sbHtml.AppendLine("</style></head><body>");
                sbHtml.AppendLine("<div class='sheet'>");
                sbHtml.AppendLine("<button class='btn-print' onclick='window.print()'>🖨️ 인쇄 / PDF 저장</button>");
                sbHtml.AppendLine("<div class='header'><div><div class='title'>📦 PC-BlackBox 하드웨어 점검 보고서</div><div style='color:#94A3B8; font-size:12px; margin-top:4px;'>컴퓨터 매장 벤치 에이징 & 크래시 분석 리포트</div></div><div style='color:#94A3B8; font-size:12px;'>발행일: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm") + "</div></div>");
                
                sbHtml.AppendLine("<div class='alert-box'>");
                sbHtml.AppendLine("<div style='color:#EF4444; font-weight:bold; font-size:16px;'>" + (isSimulation ? "🧪 시험 모드 보고서" : "🚨 이전 세션 비정상 종료 감지") + " — PC 재부팅: " + WebUtility.HtmlEncode(rebootLine) + "</div>");
                sbHtml.AppendLine("<div style='margin-top:6px; font-size:14px; color:#FCA5A5;'><strong>추정 원인:</strong> " + WebUtility.HtmlEncode(causeText) + "</div>");
                sbHtml.AppendLine("<div style='margin-top:4px; font-size:11px; color:#94A3B8;'>※ 이벤트 로그 기반 추정이며 확정 진단이 아닙니다.</div>");
                sbHtml.AppendLine("</div>");

                sbHtml.AppendLine("<div class='grid'>");
                sbHtml.AppendLine("<div class='card'><div style='font-size:11px; color:#94A3B8;'>다운(사망) 시각</div><div class='card-val' style='color:#38BDF8; font-size:16px;'>" + deathTime + "</div></div>");
                sbHtml.AppendLine("<div class='card'><div style='font-size:11px; color:#94A3B8;'>테스트 진행 시간</div><div class='card-val' style='color:#2EE59D;'>" + elapsedStr + "</div></div>");
                sbHtml.AppendLine("<div class='card'><div style='font-size:11px; color:#94A3B8;'>사망 직전 CPU</div><div class='card-val' style='color:#00D2FC;'>" + cpuVal + "</div></div>");
                sbHtml.AppendLine("<div class='card'><div style='font-size:11px; color:#94A3B8;'>사망 직전 GPU</div><div class='card-val' style='color:#20E3B2;'>" + gpuVal + "</div></div>");
                sbHtml.AppendLine("</div>");
                sbHtml.AppendLine("<div class='badge-box' style='font-size:13px; color:#CBD5E1; line-height:1.6;'>RAM " + ramVal + " · 디스크 활성(최대) " + diskVal + " · 디스크 응답 " + diskMsVal
                    + " · 디스크 온도 " + diskTempVal + " (세션 최고 " + diskTempMaxVal + ")"
                    + "<br>CPU 온도 " + cpuTempVal + " (세션 최고 " + cpuTempMaxVal + ") · ACPI 열 영역 " + acpiTempVal
                    + "<br>GPU 코어 " + gpuTempVal + " (세션 최고 " + gpuTempMaxVal + ") · 핫스팟 " + gpuHotVal + " (세션 최고 " + gpuHotMaxVal + ")"
                    + "<br><span style='font-size:11px; color:#94A3B8;'>" + WebUtility.HtmlEncode(sensorMode) + "</span></div>");

                sbHtml.AppendLine("<div class='badge-box'>");
                sbHtml.AppendLine("<div style='font-size:12px; font-weight:bold; color:#38BDF8; margin-bottom:4px;'>💻 점검 PC 사양 (WMI 자동 감지)</div>");
                sbHtml.AppendLine("<div style='font-size:13px; line-height:1.5; color:#CBD5E1;'>" + specsText.Replace(" | ", "<br>• ") + "</div>");
                sbHtml.AppendLine("</div>");

                sbHtml.AppendLine("<div style='font-size:13px; font-weight:bold; color:#E2E8F0; margin:16px 0 6px 0;'>📋 검출된 윈도우 이벤트 로그</div>");
                sbHtml.AppendLine("<div class='log-box'>" + (sbEvents.Length > 0 ? WebUtility.HtmlEncode(sbEvents.ToString()).Replace("\n", "<br>") : "해당 구간(마지막 하트비트 5분 전 ~ 현재)에 관련 이벤트 기록 없음") + "</div>");

                sbHtml.AppendLine("<div style='margin-top:16px; font-size:13px; color:#94A3B8;'>");
                sbHtml.AppendLine("<strong>권장 조치 사항:</strong><br>" + actionText.Replace("\n", "<br>"));
                sbHtml.AppendLine("</div>");

                sbHtml.AppendLine("<div style='margin-top:24px; padding-top:14px; border-top:1px dashed #334155; font-size:12px; color:#94A3B8; display:flex; justify-content:space-between; align-items:center;'>");
                sbHtml.AppendLine("<div>🔒 <strong>저작권 안내:</strong> 본 프로그램은 무료로 제공되며, 상업적 재판매는 절대 금지됩니다.</div>");
                sbHtml.AppendLine("<div>🌐 <strong>공식 블로그:</strong> <a href='https://blog.naver.com/pcpara' target='_blank' style='color:#38BDF8; text-decoration:none;'>https://blog.naver.com/pcpara</a></div>");
                sbHtml.AppendLine("</div>");

                sbHtml.AppendLine("</div></body></html>");

                File.WriteAllText(htmlFilePath, sbHtml.ToString(), Encoding.UTF8);
            }
            catch { }

            // 7. 클립보드에 깔끔한 정돈 텍스트 자동 복사
            try { Clipboard.SetText(reportTxtContent); } catch { }

            // 8. 팝업 안내 및 내 문서 폴더 열기
            string summaryMsg = string.Format(
                "🚨 [PC-BlackBox 정밀 진단 보고서 생성 완료]\n\n" +
                "• 다운 시각: {0}\n" +
                "• 진행 시간: {1}\n" +
                "• PC 재부팅: {5}\n" +
                "• 추정 원인: {2}\n" +
                "  (이벤트 로그 기반 추정 — 확정 진단 아님)\n\n" +
                "💾 보고서 저장 위치 (내 문서 > PC-BlackBox 폴더):\n" +
                " 📁 경로: {3}\n" +
                " 1. 텍스트 문서: CrashReport_{4}.txt\n" +
                " 2. A4인쇄용 웹문서: CrashReport_{4}.html\n\n" +
                "🔒 저작권 안내: 무료 제공 (상업적 재판매 금지)\n" +
                "🌐 공식 블로그: https://blog.naver.com/pcpara\n\n" +
                "※ 확인을 누르면 클립보드 복사와 함께\n보고서가 저장된 '내 문서\\PC-BlackBox' 폴더가 탐색기로 열립니다.",
                deathTime, elapsedStr, causeText, logDir, timestampKey, rebootLine);

            MessageBox.Show(summaryMsg, "📦 PC-BlackBox 사후 정밀 진단 보고서", MessageBoxButtons.OK, MessageBoxIcon.Information);

            try
            {
                Process.Start("explorer.exe", logDir);
            }
            catch { }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            int clientW = this.ClientSize.Width;
            int clientH = this.ClientSize.Height;

            // ================= 1. 상단 헤더 박스 =================
            Rectangle headerRect = new Rectangle(16, 12, clientW - 32, 130);
            using (var b = new SolidBrush(Color.FromArgb(17, 22, 37)))
            {
                g.FillRectangle(b, headerRect);
            }
            using (var p = new Pen(Color.FromArgb(31, 41, 63), 1))
            {
                g.DrawRectangle(p, headerRect);
            }

            // 1-A. 좌측: 대형 타이머 독립 카드 (너비 410px 고정 박스로 흔들림 완벽 차단)
            Rectangle timerBox = new Rectangle(28, 20, 410, 114);
            using (var b = new SolidBrush(Color.FromArgb(11, 14, 23)))
            {
                g.FillRectangle(b, timerBox);
            }
            using (var p = new Pen(Color.FromArgb(30, 41, 59), 1))
            {
                g.DrawRectangle(p, timerBox);
            }

            // 상태 점 & 가동 라벨
            using (var b = new SolidBrush(Color.FromArgb(46, 229, 157)))
            {
                g.FillEllipse(b, 42, 32, 9, 9);
                g.DrawString("실시간 모니터링 가동 중", new Font("Segoe UI", 9.0f, FontStyle.Bold), b, 56, 28);
            }
            using (var b = new SolidBrush(Color.FromArgb(100, 116, 139)))
            {
                g.DrawString(" | 시작: " + startTime.ToString("HH:mm:ss"), new Font("Segoe UI", 9.0f), b, 205, 28);
            }

            // 진행 시간 텍스트 & 대형 고정폭 시계
            TimeSpan el = DateTime.Now - startTime;
            string timeHms = string.Format("{0:D2}:{1:D2}:{2:D2}", el.Hours, el.Minutes, el.Seconds);
            string timeMs = string.Format(".{0}", el.Milliseconds / 100);

            using (var b = new SolidBrush(Color.FromArgb(148, 163, 184)))
            {
                g.DrawString("진행 시간", new Font("Segoe UI", 10.5f, FontStyle.Bold), b, 42, 66);
            }

            // 시:분:초 (34pt 초대형)
            using (var b = new SolidBrush(Color.FromArgb(46, 229, 157)))
            {
                g.DrawString(timeHms, new Font("Bahnschrift", 34, FontStyle.Bold), b, 112, 48);
            }
            // 밀리초 (.0) - 메인 시계 뒤에 작게 고정 배치하여 자릿수 흔들림 원천 방지
            using (var b = new SolidBrush(Color.FromArgb(52, 211, 153)))
            {
                g.DrawString(timeMs, new Font("Bahnschrift", 16, FontStyle.Bold), b, 342, 64);
            }

            // 1-B. 중앙: 시스템 메인보드 및 플랫폼 정보 카드
            int specX = timerBox.Right + 24;
            int specRight = clientW - 615;
            int specW = Math.Max(260, specRight - specX);
            Rectangle specBox = new Rectangle(specX, 20, specW, 114);

            using (var b = new SolidBrush(Color.FromArgb(11, 14, 23)))
            {
                g.FillRectangle(b, specBox);
            }
            using (var p = new Pen(Color.FromArgb(30, 41, 59), 1))
            {
                g.DrawRectangle(p, specBox);
            }
            using (var b = new SolidBrush(Color.FromArgb(56, 189, 248)))
            {
                g.DrawString("💻 시스템 메인보드 & 플랫폼 (WMI)", new Font("Segoe UI", 9.5f, FontStyle.Bold), b, specX + 16, 26);
            }
            using (var b = new SolidBrush(Color.FromArgb(226, 232, 240)))
            {
                Font infoFont = new Font("Segoe UI", 9.0f, FontStyle.Regular);
                g.DrawString("• " + mbInfo + "  |  " + biosInfo, infoFont, b, specX + 16, 48);
                g.DrawString("• " + osInfo, infoFont, b, specX + 16, 68);
            }
            using (var b = new SolidBrush(Color.FromArgb(52, 211, 153)))
            {
                Font infoFont = new Font("Segoe UI", 8.5f, FontStyle.Bold);
                g.DrawString("• " + GetSessionStatusText() + "  |  절전/화면꺼짐 방지 가동 중", infoFont, b, specX + 16, 90);
            }

            // ================= 2. 중앙 4개 카드 그리드 =================
            int cardY = 154;
            int cardH = Math.Max(300, clientH - cardY - 65);
            int totalGap = 16 * 5;
            int cardW = Math.Max(180, (clientW - totalGap) / 4);

            int x0 = 16;
            int x1 = x0 + cardW + 16;
            int x2 = x1 + cardW + 16;
            int x3 = x2 + cardW + 16;

            float gpuNow = currentGpu, diskT = diskTempMaxNow;

            DrawDirectCard(g, x0, cardY, cardW, cardH, "CPU 프로세서", cpuSubTitle, Na(currentCpu, "F0", "%"),
                GetCpuTempText(), Color.FromArgb(0, 210, 252), cpuHistory, cpuDetails);

            DrawDirectCard(g, x1, cardY, cardW, cardH, "메모리 (RAM)", ramSubTitle, Na(currentRam, "F0", "%"),
                float.IsNaN(ramUsedGb) ? "사용량: N/A" : string.Format("사용: {0:F1} / {1:F1} GB (가용 {2:F1} GB)", ramUsedGb, ramUsableGb, ramUsableGb - ramUsedGb),
                Color.FromArgb(181, 23, 158), ramHistory, ramDetails);

            DrawDirectCard(g, x2, cardY, cardW, cardH, "디스크 (스토리지)", diskSubTitle, float.IsNaN(currentDisk) ? "N/A" : "활성 " + Na(currentDisk, "F0", "%"),
                float.IsNaN(diskT)
                    ? "평균 응답 시간: " + Na(currentDiskMs, "F1", " ms") + " (가장 느린 디스크)"
                    : string.Format("응답 {0} · 최고 온도 {1:F0}°C (세션 {2:F0}°C)", Na(currentDiskMs, "F1", " ms"), diskT, diskTempMax),
                Color.FromArgb(255, 183, 3), diskHistory, GetDiskDetailsLive());

            DrawDirectCard(g, x3, cardY, cardW, cardH, "그래픽카드 (GPU)", gpuSubTitle, Na(gpuNow, "F0", "%"),
                GetGpuTempText(), Color.FromArgb(32, 227, 178), gpuHistory, GetGpuDetailsLive());

            // ================= 3. 하단 상태 바 =================
            Rectangle footRect = new Rectangle(16, clientH - 54, clientW - 32, 44);
            using (var b = new SolidBrush(Color.FromArgb(17, 22, 37)))
            {
                g.FillRectangle(b, footRect);
            }
            using (var p = new Pen(Color.FromArgb(31, 41, 63), 1))
            {
                g.DrawRectangle(p, footRect);
            }
            using (var b = new SolidBrush(Color.FromArgb(52, 211, 153)))
            {
                g.DrawString(GetSessionStatusText(), new Font("Segoe UI", 9.0f, FontStyle.Bold), b, 32, clientH - 49);
            }
            using (var b = new SolidBrush(Color.FromArgb(148, 163, 184)))
            {
                g.DrawString("🔒 무료 배포 소프트웨어 (상업적 재판매 금지)  |  공식 배포 블로그: https://blog.naver.com/pcpara", new Font("Segoe UI", 8.0f), b, 32, clientH - 28);
            }
            using (var b = new SolidBrush(Color.FromArgb(100, 116, 139)))
            {
                string t = lastPulseWrite == DateTime.MinValue
                    ? "체크포인트 기록(Write-Through): 대기/실패"
                    : "체크포인트 마지막 기록(Write-Through): " + lastPulseWrite.ToString("HH:mm:ss");
                g.DrawString(t, new Font("Segoe UI", 8.5f), b, Math.Max(400, clientW - 370), clientH - 49);
                g.DrawString(GetSensorModeText(), new Font("Segoe UI", 8.0f), b, Math.Max(400, clientW - 370), clientH - 28);
            }
        }

        private void DrawDirectCard(Graphics g, int x, int y, int w, int h, string title, string subHeader, string valStr, string subText, Color accent, Queue<float> history, List<string> details)
        {
            Rectangle r = new Rectangle(x, y, w, h);
            using (var b = new SolidBrush(Color.FromArgb(21, 27, 42)))
            {
                g.FillRectangle(b, r);
            }
            using (var p = new Pen(Color.FromArgb(31, 41, 63), 1))
            {
                g.DrawRectangle(p, r);
            }
            using (var p = new Pen(accent, 3))
            {
                g.DrawLine(p, r.Left, r.Top, r.Right, r.Top);
            }

            // 타이틀 (좌측)
            using (var b = new SolidBrush(Color.FromArgb(148, 163, 184)))
            {
                g.DrawString(title, new Font("Segoe UI", 10.5f, FontStyle.Bold), b, r.Left + 14, r.Top + 12);
            }

            // 서브 헤더 (우측 상단 뱃지)
            if (!string.IsNullOrEmpty(subHeader))
            {
                using (var b = new SolidBrush(accent))
                {
                    SizeF subSize = g.MeasureString(subHeader, new Font("Segoe UI", 8.2f, FontStyle.Bold));
                    float subX = Math.Max(r.Left + 110, r.Right - subSize.Width - 14);
                    RectangleF subRect = new RectangleF(subX, r.Top + 13, r.Right - subX - 12, 18);
                    StringFormat sfSub = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
                    g.DrawString(subHeader, new Font("Segoe UI", 8.2f, FontStyle.Bold), b, subRect, sfSub);
                }
            }

            // 메인 수치
            using (var b = new SolidBrush(accent))
            {
                g.DrawString(valStr, new Font("Segoe UI", 26, FontStyle.Bold), b, r.Left + 12, r.Top + 34);
            }

            // 내부 차트 영역 (높이 105px 고정)
            int chartMargin = 12;
            int chartTop = r.Top + 82;
            int chartH = 105;
            Rectangle chartR = new Rectangle(r.Left + chartMargin, chartTop, r.Width - (chartMargin * 2), chartH);

            using (var b = new SolidBrush(Color.FromArgb(10, 15, 29)))
            {
                g.FillRectangle(b, chartR);
            }
            using (var penGrid = new Pen(Color.FromArgb(30, 41, 59), 1))
            {
                g.DrawRectangle(penGrid, chartR);
                g.DrawLine(penGrid, chartR.Left, chartR.Top + chartR.Height / 2, chartR.Right, chartR.Top + chartR.Height / 2);
            }

            // 면적 및 선 그래프 렌더링: 실측 샘플만 오른쪽부터 채워 나가며, N/A 구간은 선을 끊는다
            float[] arr = history.ToArray();
            float step = (float)chartR.Width / (MaxPoints - 1);
            int offset = MaxPoints - arr.Length;
            bool anyValid = false;
            List<PointF> run = new List<PointF>();
            for (int i = 0; i <= arr.Length; i++)
            {
                if (i < arr.Length && !float.IsNaN(arr[i]))
                {
                    anyValid = true;
                    float px = chartR.Left + ((offset + i) * step);
                    float py = chartR.Bottom - (arr[i] / 100.0f * chartR.Height);
                    run.Add(new PointF(px, Math.Max(chartR.Top, Math.Min(chartR.Bottom, py))));
                }
                else
                {
                    DrawChartRun(g, run, chartR, accent);
                    run.Clear();
                }
            }
            if (!anyValid && arr.Length > 0)
            {
                using (var b = new SolidBrush(Color.FromArgb(100, 116, 139)))
                using (var sfc = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    g.DrawString("측정 불가 (N/A)", new Font("Segoe UI", 9.0f, FontStyle.Bold), b, chartR, sfc);
                }
            }

            // 카드 하단 실시간 센서 텍스트
            int sensorY = chartR.Bottom + 8;
            using (var b = new SolidBrush(Color.FromArgb(203, 213, 225)))
            {
                g.DrawString(subText, new Font("Segoe UI", 8.5f, FontStyle.Bold), b, r.Left + 14, sensorY);
            }
            using (var b = new SolidBrush(Color.FromArgb(100, 116, 139)))
            {
                g.DrawString("60초 롤링 실시간 모니터링", new Font("Segoe UI", 7.5f), b, r.Left + 14, sensorY + 16);
            }

            // 하단 하드웨어 상세 제원 박스
            int specBoxTop = sensorY + 36;
            int specBoxH = Math.Max(120, r.Bottom - specBoxTop - 12);
            Rectangle specBox = new Rectangle(r.Left + 10, specBoxTop, r.Width - 20, specBoxH);

            using (var b = new SolidBrush(Color.FromArgb(12, 17, 30)))
            {
                g.FillRectangle(b, specBox);
            }
            using (var p = new Pen(Color.FromArgb(30, 41, 59), 1))
            {
                g.DrawRectangle(p, specBox);
            }

            // 제원 박스 헤더
            using (var b = new SolidBrush(accent))
            {
                g.DrawString("⚙️ 하드웨어 정밀 제원", new Font("Segoe UI", 8.5f, FontStyle.Bold), b, specBox.Left + 10, specBox.Top + 8);
            }
            using (var p = new Pen(Color.FromArgb(25, 35, 52), 1))
            {
                g.DrawLine(p, specBox.Left + 8, specBox.Top + 26, specBox.Right - 8, specBox.Top + 26);
            }

            // 제원 라인 렌더링
            int lineY = specBox.Top + 32;
            using (var b = new SolidBrush(Color.FromArgb(226, 232, 240)))
            using (var bMuted = new SolidBrush(Color.FromArgb(148, 163, 184)))
            {
                Font lineFont = new Font("Segoe UI", 8.2f, FontStyle.Regular);
                StringFormat sf = new StringFormat
                {
                    Trimming = StringTrimming.EllipsisCharacter,
                    FormatFlags = StringFormatFlags.NoWrap
                };

                if (details != null && details.Count > 0)
                {
                    for (int i = 0; i < details.Count && lineY + 16 < specBox.Bottom; i++)
                    {
                        RectangleF textRect = new RectangleF(specBox.Left + 10, lineY, specBox.Width - 16, 17);
                        g.DrawString(details[i], lineFont, b, textRect, sf);
                        lineY += 19;
                    }
                }
                else
                {
                    g.DrawString("• WMI 제원 감지 중...", lineFont, bMuted, specBox.Left + 10, lineY);
                }
            }
        }

        private static void DrawChartRun(Graphics g, List<PointF> run, Rectangle chartR, Color accent)
        {
            if (run.Count < 2) return;
            PointF[] pts = run.ToArray();
            using (var path = new GraphicsPath())
            {
                path.AddLines(pts);
                path.AddLine(new PointF(pts[pts.Length - 1].X, chartR.Bottom), new PointF(pts[0].X, chartR.Bottom));
                path.CloseFigure();
                using (var fillBrush = new SolidBrush(Color.FromArgb(35, accent.R, accent.G, accent.B)))
                {
                    g.FillPath(fillBrush, path);
                }
            }
            using (var penLine = new Pen(accent, 2.0f))
            {
                g.DrawLines(penLine, pts);
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            tickTimer.Stop();
            try { if (sessionWatcher != null) { sessionWatcher.Enabled = false; sessionWatcher.Dispose(); } } catch { }
            MarkCleanExit();
            try { SetThreadExecutionState(ES_CONTINUOUS); } catch { }
            base.OnFormClosing(e);
        }
    }
}
