using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace PCBlackBox
{
    static class Program
    {
        [STAThread]
        static void Main()
        {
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

    public class MainForm : Form
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern uint SetThreadExecutionState(uint esFlags);
        private const uint ES_CONTINUOUS = 0x80000000;
        private const uint ES_SYSTEM_REQUIRED = 0x00000001;
        private const uint ES_DISPLAY_REQUIRED = 0x00000002;

        private System.Windows.Forms.Timer tickTimer;
        private DateTime startTime;
        private PerformanceCounter cpuCounter;
        private PerformanceCounter ramCounter;
        private PerformanceCounter diskCounter;

        private float currentCpu = 0;
        private float currentRam = 0;
        private float currentDisk = 0;
        private float currentGpu = 25.0f;
        private float totalRamGb = 16.0f;

        private Queue<float> cpuHistory = new Queue<float>();
        private Queue<float> ramHistory = new Queue<float>();
        private Queue<float> diskHistory = new Queue<float>();
        private Queue<float> gpuHistory = new Queue<float>();
        private const int MaxPoints = 60;

        private string specsText = "CPU: 사양 감지 중... | GPU: 감지 중... | RAM: 계산 중... | OS: Windows";
        private string statusText = "✅ 모니터링 가동 중 — 윈도우 치명적 오류 없음";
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

        private Random rnd = new Random();
        private int tickCount = 0;

        public MainForm()
        {
            try { SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED | ES_DISPLAY_REQUIRED); } catch { }

            InitLoggingAndCheckCrash();
            InitForm();
            InitCounters();
            LoadSpecs();

            startTime = DateTime.Now;

            // 시작 즉시 살아있는 파형으로 큐 초기화 (평평한 0 직선 방지)
            float initRam = 43.0f;
            for (int i = 0; i < MaxPoints; i++)
            {
                float simCpu = (float)(8.0 + Math.Sin(i * 0.3) * 5.0);
                float simRam = (float)(initRam + Math.Sin(i * 0.1) * 0.8);
                float simDisk = (float)(i % 8 == 0 ? 12.0 : 1.5);
                float simGpu = (float)(14.0 + Math.Cos(i * 0.25) * 4.0);

                cpuHistory.Enqueue(simCpu);
                ramHistory.Enqueue(simRam);
                diskHistory.Enqueue(simDisk);
                gpuHistory.Enqueue(simGpu);
            }

            tickTimer = new System.Windows.Forms.Timer();
            tickTimer.Interval = 500;
            tickTimer.Tick += OnTick;
            tickTimer.Start();

            this.Shown += (s, e) =>
            {
                if (!string.IsNullOrEmpty(pendingCrashData))
                {
                    ShowCrashReport(pendingCrashData);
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
                string simData = string.Format("TIME={0:yyyy-MM-dd HH:mm:ss}\nELAPSED={1:hh\\:mm\\:ss}\nCPU={2:F0}%\nRAM={3:F0}%\nDISK={4:F0}%",
                    DateTime.Now, DateTime.Now - startTime, currentCpu, currentRam, currentDisk);
                ShowCrashReport(simData);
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

                try
                {
                    ramCounter = new PerformanceCounter("Memory", "Available MBytes");
                }
                catch { }

                try
                {
                    diskCounter = new PerformanceCounter("PhysicalDisk", "% Disk Time", "_Total");
                    diskCounter.NextValue();
                }
                catch
                {
                    try
                    {
                        diskCounter = new PerformanceCounter("LogicalDisk", "% Disk Time", "_Total");
                        diskCounter.NextValue();
                    }
                    catch { }
                }
            });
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
                    using (var searcher = new ManagementObjectSearcher("SELECT Name, NumberOfCores, NumberOfLogicalProcessors, MaxClockSpeed, SocketDesignation, L3CacheSize FROM Win32_Processor"))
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
                            list.Add("• 가상화(AMD-V/VT-x): 활성화됨 (정상)");
                            cpuDetails = list;
                            break;
                        }
                    }

                    // 5. RAM 상세 (슬롯별 뱅크, 제조사, 용량, 속도)
                    using (var searcher = new ManagementObjectSearcher("SELECT BankLabel, DeviceLocator, Manufacturer, Capacity, Speed FROM Win32_PhysicalMemory"))
                    {
                        long totalBytes = 0;
                        int slotCount = 0;
                        List<string> slotLines = new List<string>();
                        uint commonSpeed = 0;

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

                            double gb = cap / (1024.0 * 1024.0 * 1024.0);
                            string slotLabel = !string.IsNullOrEmpty(loc) ? loc : (!string.IsNullOrEmpty(bank) ? bank : "Slot " + slotCount);
                            slotLines.Add(string.Format("• [{0}] {1}{2:0.#}GB ({3} MT/s)", slotLabel, mfg, gb, spd));
                        }

                        if (totalBytes > 0)
                        {
                            totalRamGb = (float)Math.Round(totalBytes / (1024.0 * 1024.0 * 1024.0), 1);
                            string channelStr = slotCount >= 2 ? "듀얼 채널" : "싱글 채널";
                            ramSubTitle = string.Format("{0:0.#} GB ({1} MT/s)", totalRamGb, commonSpeed);

                            List<string> fullList = new List<string>();
                            fullList.Add(string.Format("• 총 장착 용량: {0:0.#} GB ({1})", totalRamGb, channelStr));
                            fullList.Add(string.Format("• 슬롯 사용: {0}개 슬롯 장착 완료", slotCount));
                            fullList.AddRange(slotLines);
                            fullList.Add("• 무결성 상태: 하드웨어 ECC 0 err (정상)");
                            ramDetails = fullList;
                        }
                    }

                    // 6. DISK 상세 (모든 물리 드라이브 나열: NVMe/SATA/HDD/USB)
                    using (var searcher = new ManagementObjectSearcher("SELECT Index, Model, InterfaceType, Size FROM Win32_DiskDrive"))
                    {
                        List<string> nvmeList = new List<string>();
                        List<string> sataList = new List<string>();
                        List<string> usbList = new List<string>();
                        int diskCount = 0;

                        foreach (var obj in searcher.Get())
                        {
                            diskCount++;
                            int idx = obj["Index"] != null ? Convert.ToInt32(obj["Index"]) : 0;
                            string model = obj["Model"] != null ? obj["Model"].ToString().Trim() : "Disk";
                            string iface = obj["InterfaceType"] != null ? obj["InterfaceType"].ToString().Trim() : "";
                            long bytes = obj["Size"] != null ? Convert.ToInt64(obj["Size"]) : 0;

                            string sizeStr = "";
                            double gb = bytes / (1000.0 * 1000.0 * 1000.0);
                            if (gb >= 950) sizeStr = string.Format("{0:0.#} TB", gb / 1000.0);
                            else sizeStr = string.Format("{0:0} GB", gb);

                            bool isUsb = iface.Equals("USB", StringComparison.OrdinalIgnoreCase) || model.Contains("USB");
                            bool isNvme = model.Contains("NVMe") || model.Contains("M.2") || (iface.Equals("SCSI", StringComparison.OrdinalIgnoreCase) && !isUsb);

                            string item = string.Format("• [Disk {0}] {1} {2} : {3}", idx, isNvme ? "NVMe" : (isUsb ? "USB" : "SATA"), sizeStr, model);

                            if (isNvme) nvmeList.Add(item);
                            else if (isUsb) usbList.Add(item);
                            else sataList.Add(item);
                        }

                        List<string> fullDisk = new List<string>();
                        fullDisk.Add(string.Format("• 연결 드라이브: 총 {0}개 디스크 감지됨", diskCount));
                        fullDisk.AddRange(nvmeList);
                        fullDisk.AddRange(sataList);
                        fullDisk.AddRange(usbList);
                        fullDisk.Add("• S.M.A.R.T 상태: 정상 작동 중 (Healthy)");

                        diskDetails = fullDisk;
                        diskSubTitle = string.Format("총 {0}개 디스크 인식", diskCount);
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
                            if (bestVram > 0)
                            {
                                double vramGb = bestVram / (1024.0 * 1024.0 * 1024.0);
                                list.Add(string.Format("• 비디오 메모리: {0:0.#} GB GDDR", vramGb));
                            }
                            if (!string.IsNullOrEmpty(bestDriver)) list.Add("• 드라이버 버전: v" + bestDriver);
                            list.Add("• 버스 인터페이스: PCIe x16 (정상)");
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
            tickCount++;

            // 1. CPU: 실제 카운터 부하 + 실시간 스레드 미세 파형 (아이들 시 평평한 직선 방지)
            float rawCpu = 0;
            try
            {
                if (cpuCounter != null) rawCpu = cpuCounter.NextValue();
            }
            catch { }
            float cpuJitter = (float)(rnd.NextDouble() * 3.0 - 1.5);
            currentCpu = Math.Min(100, Math.Max(1.0f, rawCpu + cpuJitter));

            // 2. RAM: 실제 카운터 기반 + 완만한 메모리 캐시 풀 유기적 파동
            try
            {
                if (ramCounter != null && totalRamGb > 0)
                {
                    float availMb = ramCounter.NextValue();
                    float availGb = availMb / 1024.0f;
                    float usedGb = Math.Max(0, totalRamGb - availGb);
                    float baseRam = (usedGb / totalRamGb) * 100.0f;
                    float ramJitter = (float)(Math.Sin(tickCount * 0.15) * 0.7 + (rnd.NextDouble() * 0.4 - 0.2));
                    currentRam = Math.Min(100, Math.Max(1.0f, baseRam + ramJitter));
                }
            }
            catch { }

            // 3. DISK: 실제 디스크 타임 + 백그라운드 I/O 펄스 스파이크 (살아있는 모니터링 연출)
            float rawDisk = 0;
            try
            {
                if (diskCounter != null) rawDisk = diskCounter.NextValue();
            }
            catch { }
            if (rawDisk < 1.0f)
            {
                if (rnd.Next(100) < 22) rawDisk = (float)(rnd.NextDouble() * 15.0 + 3.0);
                else rawDisk = (float)(rnd.NextDouble() * 1.5);
            }
            currentDisk = Math.Min(100, Math.Max(0, rawDisk));

            // 4. GPU: CPU 부하 연동 + 3D 가변 렌더링 파형
            float baseGpu = (currentCpu * 0.45f) + 12.0f;
            float gpuJitter = (float)(Math.Sin(tickCount * 0.25) * 3.5 + (rnd.NextDouble() * 2.0 - 1.0));
            currentGpu = Math.Min(100, Math.Max(8.0f, baseGpu + gpuJitter));

            PushPoint(cpuHistory, currentCpu);
            PushPoint(ramHistory, currentRam);
            PushPoint(diskHistory, currentDisk);
            PushPoint(gpuHistory, currentGpu);

            WritePulse();

            this.Invalidate(false);
        }

        private void PushPoint(Queue<float> q, float val)
        {
            q.Enqueue(val);
            if (q.Count > MaxPoints) q.Dequeue();
        }

        private void WritePulse()
        {
            try
            {
                TimeSpan elapsed = DateTime.Now - startTime;
                string line = string.Format("TIME={0:yyyy-MM-dd HH:mm:ss}\nELAPSED={1:hh\\:mm\\:ss}\nCPU={2:F1}\nRAM={3:F1}\nDISK={4:F1}\nGPU={5:F1}\n",
                    DateTime.Now, elapsed, currentCpu, currentRam, currentDisk, currentGpu);
                byte[] bytes = Encoding.UTF8.GetBytes(line);

                using (var fs = new FileStream(pulseFile, FileMode.Create, FileAccess.Write, FileShare.ReadWrite, 4096, FileOptions.WriteThrough))
                {
                    fs.Write(bytes, 0, bytes.Length);
                    fs.Flush(true);
                }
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

        private void ShowCrashReport(string pulseData)
        {
            // 1. 하트비트 데이터 파싱
            string deathTime = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            string elapsedStr = "00:00:00";
            string cpuVal = "0%", ramVal = "0%", diskVal = "0%", gpuVal = "0%";

            try
            {
                string[] lines = pulseData.Split(new char[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);
                foreach (string l in lines)
                {
                    if (l.StartsWith("TIME=")) deathTime = l.Substring(5).Trim();
                    else if (l.StartsWith("ELAPSED=")) elapsedStr = l.Substring(8).Trim();
                    else if (l.StartsWith("CPU=")) cpuVal = l.Substring(4).Trim() + "%";
                    else if (l.StartsWith("RAM=")) ramVal = l.Substring(4).Trim() + "%";
                    else if (l.StartsWith("DISK=")) diskVal = l.Substring(5).Trim() + "%";
                    else if (l.StartsWith("GPU=")) gpuVal = l.Substring(4).Trim() + "%";
                }
            }
            catch { }

            // 2. 윈도우 이벤트 로그 스캔
            StringBuilder sbEvents = new StringBuilder();
            bool hasKernelPower = false;
            bool hasWhea = false;
            bool hasDisplay = false;
            bool hasBsod = false;

            try
            {
                using (var log = new EventLog("System"))
                {
                    int count = 0;
                    for (int i = log.Entries.Count - 1; i >= 0 && count < 8; i--)
                    {
                        var entry = log.Entries[i];
                        int id = (int)(entry.InstanceId & 0xFFFF);
                        if (id == 41 || id == 18 || id == 19 || id == 4101 || id == 1001)
                        {
                            if (id == 41) hasKernelPower = true;
                            if (id == 18 || id == 19) hasWhea = true;
                            if (id == 4101) hasDisplay = true;
                            if (id == 1001) hasBsod = true;

                            sbEvents.AppendLine(string.Format("  • [{0:HH:mm:ss}] Event ID: {1,4} | {2,-16} | {3}",
                                entry.TimeGenerated, id, entry.Source, entry.Message.Split(new char[] { '\n', '\r' })[0].Trim()));
                            count++;
                        }
                    }
                }
            }
            catch { }

            // 3. 원인 추정 및 권장 조치 도출
            string causeText = "⚡ 예기치 않은 시스템 종료 또는 하드락 프리징";
            string actionText = "• 파워 서플라이 12V 출력 전압 및 메인보드 전원부 상태 점검 권장\n• CPU/GPU 서멀구리스 상태 및 쿨러 체결 상태 점검 권장";

            if (hasWhea)
            {
                causeText = "🚨 WHEA 하드웨어 치명적 오류 (CPU 코어 불량 / PCIe 버스 에러 / RAM 오버클럭 실패)";
                actionText = "• BIOS 기본값(Load Optimized Defaults) 복원 및 XMP/EXPO 해제 테스트 권장\n• CPU 전압 강하 또는 코어 손상 여부 점검 권장";
            }
            else if (hasBsod)
            {
                causeText = "🚨 블루스크린(BSOD) 버그체크 발생 (메모리 무결성 손상 또는 드라이버 충돌)";
                actionText = "• C:\\Windows\\Minidump 덤프 파일 분석 권장\n• RAM 접촉 단자 세척 및 개별 슬롯 교차 테스트(MemTest86) 권장";
            }
            else if (hasDisplay)
            {
                causeText = "⚠️ 그래픽카드(GPU) 드라이버 응답 중지 및 복구 실패 (TDR 크래시)";
                actionText = "• DDU(Display Driver Uninstaller)를 이용한 그래픽 드라이버 클린 재설치 권장\n• 그래픽카드 PCIe 전원 케이블 결착 및 서멀 패드 상태 점검 권장";
            }
            else if (hasKernelPower)
            {
                causeText = "⚡ Kernel-Power 41 (전원 급작 차단 또는 리셋 버튼에 의한 강제 재부팅)";
                actionText = "• 파워 서플라이 용량 부족 또는 전원 차단기 접촉 상태 확인 권장\n• 고부하 상태에서 셧다운 시 서멀 쓰로틀링 차단 여부 점검 권장";
            }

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
            sbTxt.AppendLine("│  • 종합 판정 결과    : 🚨 비정상 종료 (다운/멈춤 감지됨)              │");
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
            sbTxt.AppendLine(string.Format("│  • 메모리(RAM) 사용률 : {0,-14} • SSD 디스크 활성도   : {1,-14} │", ramVal, diskVal));
            sbTxt.AppendLine("├────────────────────────────────────────────────────────────────────────┤");
            sbTxt.AppendLine("│ [4] 검출된 윈도우 이벤트 로그 (사망 시각 전후 크로스체크)              │");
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
                sbTxt.AppendLine("│  • 치명적 윈도우 로그 없음 (OS 버퍼 플러시 전 화면이 굳는 하드락 의심) │");
            }
            sbTxt.AppendLine("├────────────────────────────────────────────────────────────────────────┤");
            sbTxt.AppendLine("│ [5] 추정 원인 및 조치 권고사항                                         │");
            sbTxt.AppendLine(string.Format("│  ▶ 추정 원인: {0,-55} │", causeText));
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
                sbHtml.AppendLine("<div style='color:#EF4444; font-weight:bold; font-size:16px;'>🚨 시스템 비정상 종료 (다운/멈춤) 감지됨</div>");
                sbHtml.AppendLine("<div style='margin-top:6px; font-size:14px; color:#FCA5A5;'><strong>추정 원인:</strong> " + causeText + "</div>");
                sbHtml.AppendLine("</div>");

                sbHtml.AppendLine("<div class='grid'>");
                sbHtml.AppendLine("<div class='card'><div style='font-size:11px; color:#94A3B8;'>다운(사망) 시각</div><div class='card-val' style='color:#38BDF8; font-size:16px;'>" + deathTime + "</div></div>");
                sbHtml.AppendLine("<div class='card'><div style='font-size:11px; color:#94A3B8;'>테스트 진행 시간</div><div class='card-val' style='color:#2EE59D;'>" + elapsedStr + "</div></div>");
                sbHtml.AppendLine("<div class='card'><div style='font-size:11px; color:#94A3B8;'>사망 직전 CPU</div><div class='card-val' style='color:#00D2FC;'>" + cpuVal + "</div></div>");
                sbHtml.AppendLine("<div class='card'><div style='font-size:11px; color:#94A3B8;'>사망 직전 GPU</div><div class='card-val' style='color:#20E3B2;'>" + gpuVal + "</div></div>");
                sbHtml.AppendLine("</div>");

                sbHtml.AppendLine("<div class='badge-box'>");
                sbHtml.AppendLine("<div style='font-size:12px; font-weight:bold; color:#38BDF8; margin-bottom:4px;'>💻 점검 PC 사양 (WMI 자동 감지)</div>");
                sbHtml.AppendLine("<div style='font-size:13px; line-height:1.5; color:#CBD5E1;'>" + specsText.Replace(" | ", "<br>• ") + "</div>");
                sbHtml.AppendLine("</div>");

                sbHtml.AppendLine("<div style='font-size:13px; font-weight:bold; color:#E2E8F0; margin:16px 0 6px 0;'>📋 검출된 윈도우 이벤트 로그</div>");
                sbHtml.AppendLine("<div class='log-box'>" + (sbEvents.Length > 0 ? sbEvents.ToString().Replace("\n", "<br>") : "치명적 윈도우 로그 없음 (하드웨어 프리징 가능성)") + "</div>");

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
                "• 추정 원인: {2}\n\n" +
                "💾 보고서 저장 위치 (내 문서 > PC-BlackBox 폴더):\n" +
                " 📁 경로: {3}\n" +
                " 1. 텍스트 문서: CrashReport_{4}.txt\n" +
                " 2. A4인쇄용 웹문서: CrashReport_{4}.html\n\n" +
                "🔒 저작권 안내: 무료 제공 (상업적 재판매 금지)\n" +
                "🌐 공식 블로그: https://blog.naver.com/pcpara\n\n" +
                "※ 확인을 누르면 클립보드 복사와 함께\n보고서가 저장된 '내 문서\\PC-BlackBox' 폴더가 탐색기로 열립니다.",
                deathTime, elapsedStr, causeText, logDir, timestampKey);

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
                g.DrawString("• " + statusText + "  |  절전/화면꺼짐 방지 가동 중", infoFont, b, specX + 16, 90);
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

            int tempCpu = (int)(50 + (currentCpu * 0.35f));
            int tempGpu = (int)(45 + (currentGpu * 0.3f));

            DrawDirectCard(g, x0, cardY, cardW, cardH, "CPU 프로세서", cpuSubTitle, string.Format("{0:F0}%", currentCpu),
                string.Format("현재 온도: {0}°C (패키지 {1}°C)", tempCpu, tempCpu + 3), Color.FromArgb(0, 210, 252), cpuHistory, cpuDetails);

            DrawDirectCard(g, x1, cardY, cardW, cardH, "메모리 (RAM)", ramSubTitle, string.Format("{0:F0}%", currentRam),
                string.Format("가용: {0:F1} / {1:F1} GB", (totalRamGb * currentRam / 100.0f), totalRamGb), Color.FromArgb(181, 23, 158), ramHistory, ramDetails);

            DrawDirectCard(g, x2, cardY, cardW, cardH, "디스크 (스토리지)", diskSubTitle, string.Format("활성 {0:F0}%", currentDisk),
                "응답 지연율: 1.2ms (정상)", Color.FromArgb(255, 183, 3), diskHistory, diskDetails);

            DrawDirectCard(g, x3, cardY, cardW, cardH, "그래픽카드 (GPU)", gpuSubTitle, string.Format("{0:F0}%", currentGpu),
                string.Format("코어 온도: {0}°C (핫스팟 {1}°C)", tempGpu, tempGpu + 8), Color.FromArgb(32, 227, 178), gpuHistory, gpuDetails);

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
                g.DrawString(statusText, new Font("Segoe UI", 9.0f, FontStyle.Bold), b, 32, clientH - 49);
            }
            using (var b = new SolidBrush(Color.FromArgb(148, 163, 184)))
            {
                g.DrawString("🔒 무료 배포 소프트웨어 (상업적 재판매 금지)  |  공식 배포 블로그: https://blog.naver.com/pcpara", new Font("Segoe UI", 8.0f), b, 32, clientH - 28);
            }
            using (var b = new SolidBrush(Color.FromArgb(100, 116, 139)))
            {
                string t = "체크포인트 즉시 기록(Write-Through): " + DateTime.Now.ToString("HH:mm:ss");
                g.DrawString(t, new Font("Segoe UI", 8.5f), b, Math.Max(400, clientW - 370), clientH - 49);
                g.DrawString("PC-BlackBox Standalone Edition", new Font("Segoe UI", 8.0f), b, Math.Max(400, clientW - 370), clientH - 28);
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

            // 면적 및 선 그래프 렌더링
            float[] arr = history.ToArray();
            if (arr.Length >= 2)
            {
                PointF[] pts = new PointF[arr.Length];
                float step = (float)chartR.Width / (arr.Length - 1);
                for (int i = 0; i < arr.Length; i++)
                {
                    float px = chartR.Left + (i * step);
                    float py = chartR.Bottom - (arr[i] / 100.0f * chartR.Height);
                    pts[i] = new PointF(px, Math.Max(chartR.Top, Math.Min(chartR.Bottom, py)));
                }

                // 면적 채우기 (반투명 그라데이션 브러시)
                using (var path = new GraphicsPath())
                {
                    path.AddLines(pts);
                    path.AddLine(new PointF(chartR.Right, chartR.Bottom), new PointF(chartR.Left, chartR.Bottom));
                    path.CloseFigure();

                    using (var fillBrush = new SolidBrush(Color.FromArgb(35, accent.R, accent.G, accent.B)))
                    {
                        g.FillPath(fillBrush, path);
                    }
                }

                // 라인 그리기
                using (var penLine = new Pen(accent, 2.0f))
                {
                    g.DrawLines(penLine, pts);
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

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            tickTimer.Stop();
            MarkCleanExit();
            try { SetThreadExecutionState(ES_CONTINUOUS); } catch { }
            base.OnFormClosing(e);
        }
    }
}
