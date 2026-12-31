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
    // WMI/레지스트리로 읽는 PC 사양. 백그라운드에서 한 번 읽고 Loaded 를 알린다.
    class SystemSpecs
    {
        private float totalRamGb = float.NaN;
        private string mbInfo = "", biosInfo = "", osInfo = "";
        private List<string> cpuDetails = new List<string>();
        private List<string> ramDetails = new List<string>();
        private List<string> diskDetails = new List<string>();
        private List<string> gpuDetails = new List<string>();
        private string cpuSubTitle = "", ramSubTitle = "", diskSubTitle = "", gpuSubTitle = "";
        private int diskWarnings = 0;
        private volatile bool isLoaded = false;

        public event Action Loaded;
        public bool IsLoaded { get { return isLoaded; } }
        public bool DiskWarning { get { return diskWarnings > 0; } }

        private static string First(List<string> lines, string prefix)
        {
            foreach (string l in lines) if (l.StartsWith(prefix)) return l.Substring(prefix.Length).Trim();
            return "";
        }

        private static string OrUnknown(string s) { return string.IsNullOrEmpty(s) ? "확인 불가" : s; }

        // ---- 화면용 한 줄 요약 ----
        public string CpuShort
        {
            get
            {
                string n = First(cpuDetails, "• 제품명:");
                n = Regex.Replace(n, @"\((R|TM|C)\)|\bCPU\b|\bProcessor\b|with Radeon.*$|@.*$|\d+-Core", "", RegexOptions.IgnoreCase);
                n = Regex.Replace(n, @"^\s*(AMD|Intel)\s+", "", RegexOptions.IgnoreCase);
                Match m = Regex.Match(cpuSubTitle, @"\(.*\)");
                return OrUnknown((Regex.Replace(n, @"\s+", " ").Trim() + " " + m.Value).Trim());
            }
        }
        public string GpuShort
        {
            get
            {
                string n = Regex.Replace(gpuSubTitle, @"^NVIDIA\s+|\((R|TM)\)", "", RegexOptions.IgnoreCase).Trim();
                Match m = Regex.Match(First(gpuDetails, "• 전용 비디오 메모리:"), @"^[\d.]+ GB");
                return OrUnknown((n + " " + m.Value.Replace(" ", "")).Trim());
            }
        }
        public string RamShort
        {
            get
            {
                if (float.IsNaN(totalRamGb)) return "확인 불가";
                var mods = new List<string>();
                foreach (string l in ramDetails)
                {
                    Match m = Regex.Match(l, @"([\d.]+GB) \(정격");
                    if (m.Success) mods.Add(m.Groups[1].Value);
                }
                bool same = mods.Count > 0 && mods.TrueForAll(delegate(string x) { return x == mods[0]; });
                string layout = mods.Count == 0 ? "" : same ? " (" + mods[0] + " x " + mods.Count + ")" : " (" + string.Join("+", mods.ToArray()) + ")";
                Match sp = Regex.Match(ramSubTitle, @"\((\d+) MT/s\)");
                return string.Format("{0:0.#}GB{1} {2}", totalRamGb, layout, sp.Groups[1].Value).Trim();
            }
        }
        public string DiskShort
        {
            get
            {
                var disks = diskDetails.FindAll(delegate(string x) { return x.StartsWith("• [Disk"); });
                if (disks.Count == 0) return "확인 불가";
                Match m = Regex.Match(disks[0], @"\] (.+?) · ");
                string s = m.Groups[1].Value;
                if (disks.Count > 1) s += " 외 " + (disks.Count - 1) + "개";
                return s + (diskWarnings > 0 ? ", 경고 " + diskWarnings + "개" : "");
            }
        }
        public string BoardShort { get { return OrUnknown(Regex.Replace(mbInfo.Replace("메인보드:", ""), @"Micro-Star International Co\., Ltd\.?|\bCOMPUTER INC\.|Technology Co\., Ltd\.?", "", RegexOptions.IgnoreCase).Trim()); } }
        public string OsShort { get { return OrUnknown(osInfo.Replace("OS:", "").Trim()); } }

        // ---- 보고서용 전체 제원 ----
        public List<KeyValuePair<string, List<string>>> Sections()
        {
            var r = new List<KeyValuePair<string, List<string>>>();
            r.Add(new KeyValuePair<string, List<string>>("플랫폼", new List<string> { mbInfo, biosInfo, osInfo }));
            r.Add(new KeyValuePair<string, List<string>>("CPU", Strip(cpuDetails)));
            r.Add(new KeyValuePair<string, List<string>>("RAM", Strip(ramDetails)));
            r.Add(new KeyValuePair<string, List<string>>("디스크", Strip(diskDetails)));
            r.Add(new KeyValuePair<string, List<string>>("GPU", Strip(gpuDetails)));
            return r;
        }

        private static List<string> Strip(List<string> src)
        {
            var o = new List<string>();
            foreach (string s in src) o.Add(s.TrimStart('•', '※', ' '));
            return o;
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

        public void LoadAsync()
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
                        diskWarnings = warnCount;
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

                }
                catch { }
                isLoaded = true;
                Action h = Loaded;
                if (h != null) h();
            });
        }
    }
}
