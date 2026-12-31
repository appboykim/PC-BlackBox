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
}
