using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;

namespace PCBlackBox
{
    // 사용률·온도·하드웨어 이벤트를 백그라운드에서 읽는다. 못 읽은 값은 NaN (화면/보고서에서 N/A).
    class SystemMonitor
    {
        public volatile float CpuLoad = float.NaN, RamLoad = float.NaN, DiskLoad = float.NaN, DiskMs = float.NaN, GpuLoad = float.NaN;
        public volatile float CpuTemp = float.NaN, GpuTemp = float.NaN, GpuHot = float.NaN, DiskTemp = float.NaN;
        public volatile float CpuTempMax = float.NaN, GpuTempMax = float.NaN, GpuHotMax = float.NaN, DiskTempMax = float.NaN;
        public volatile bool LhmActive, PawnIo, WatcherOk;
        private int wheaFatal, wheaCorrected, tdr;
        private readonly string logDir;
        private EventLogWatcher watcher;

        public int WheaFatal { get { return Thread.VolatileRead(ref wheaFatal); } }
        public int WheaCorrected { get { return Thread.VolatileRead(ref wheaCorrected); } }
        public int Tdr { get { return Thread.VolatileRead(ref tdr); } }

        public SystemMonitor(string logDir) { this.logDir = logDir; }

        public void Start()
        {
            Launch("Counters", CounterLoop);
            Launch("Sensors", SensorLoop);
            StartWatcher();
        }

        public void ResetSession()
        {
            Interlocked.Exchange(ref wheaFatal, 0);
            Interlocked.Exchange(ref wheaCorrected, 0);
            Interlocked.Exchange(ref tdr, 0);
            CpuTempMax = CpuTemp; GpuTempMax = GpuTemp; GpuHotMax = GpuHot; DiskTempMax = DiskTemp;
        }

        private static void Launch(string name, ThreadStart body)
        {
            var t = new Thread(body);
            t.IsBackground = true;
            t.Name = "PCBlackBox." + name;
            t.Priority = ThreadPriority.AboveNormal; // 부하 중에도 과열 감시가 밀리지 않도록
            t.Start();
        }

        public static string Na(float v, string format, string suffix)
        {
            return float.IsNaN(v) ? "N/A" : v.ToString(format, CultureInfo.InvariantCulture) + suffix;
        }

        private static float MaxOf(float max, float v)
        {
            if (float.IsNaN(v)) return max;
            return float.IsNaN(max) || v > max ? v : max;
        }

        public string CpuTempReason()
        {
            if (!Program.IsAdmin) return "관리자 권한 필요";
            if (!PawnIo) return "PawnIO 필요";
            return "센서 미지원";
        }

        public string SensorMode()
        {
            string priv = Program.IsAdmin ? "관리자" : "일반 권한";
            if (!LhmActive) return priv + ", Windows 기본 API";
            return priv + ", LibreHardwareMonitor" + (Program.IsAdmin && PawnIo ? " + PawnIO" : "");
        }

        private void CounterLoop()
        {
            PerformanceCounter cpu = null;
            var idle = new List<PerformanceCounter>();
            var latency = new List<PerformanceCounter>();
            try { cpu = new PerformanceCounter("Processor", "% Processor Time", "_Total"); cpu.NextValue(); } catch { }
            try
            {
                foreach (string inst in new PerformanceCounterCategory("PhysicalDisk").GetInstanceNames())
                {
                    if (inst == "_Total") continue;
                    try
                    {
                        var i = new PerformanceCounter("PhysicalDisk", "% Idle Time", inst);
                        var l = new PerformanceCounter("PhysicalDisk", "Avg. Disk sec/Transfer", inst);
                        i.NextValue(); l.NextValue();
                        idle.Add(i); latency.Add(l);
                    }
                    catch { }
                }
            }
            catch { }

            while (true)
            {
                Thread.Sleep(500);
                try { CpuLoad = cpu != null ? Math.Min(100f, Math.Max(0f, cpu.NextValue())) : float.NaN; } catch { CpuLoad = float.NaN; }
                try { MemoryStatus m = MemoryStatus.Read(); RamLoad = m != null ? m.UsedPercent : float.NaN; } catch { RamLoad = float.NaN; }

                // 가장 바쁜 물리 디스크의 활성 시간 / 가장 느린 디스크의 평균 응답 시간
                float active = float.NaN, ms = float.NaN;
                for (int i = 0; i < idle.Count; i++)
                {
                    try
                    {
                        active = MaxOf(active, Math.Min(100f, Math.Max(0f, 100f - idle[i].NextValue())));
                        ms = MaxOf(ms, latency[i].NextValue() * 1000f);
                    }
                    catch { } // 분리된 USB 디스크 등
                }
                DiskLoad = active;
                DiskMs = ms;
            }
        }

        // LHM 타입은 DLL 로드 실패 시 나머지 기능을 보호하기 위해 별도 메서드에서만 참조한다
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static object CreateLhm(bool enableCpu) { return new LhmSensors(enableCpu); }
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static LhmSnapshot ReadLhm(object lhm) { return ((LhmSensors)lhm).Read(); }
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool PawnIoInstalled() { return LhmSensors.IsPawnIoInstalled(); }

        private void SensorLoop()
        {
            var engine = new GpuEngineSampler();
            object lhm = null;
            try
            {
                PawnIo = PawnIoInstalled();
                lhm = CreateLhm(Program.IsAdmin && PawnIo);
                LhmActive = true;
            }
            catch (Exception ex)
            {
                try { File.AppendAllText(Path.Combine(logDir, "SensorError.txt"), DateTime.Now + " LHM 초기화 실패: " + ex + "\n"); } catch { }
            }

            bool lhmGpu = false;
            for (int n = 0; ; n++)
            {
                try { GpuLoad = engine.Sample(); } catch { GpuLoad = float.NaN; }
                if (lhm != null && n % 2 == 0)
                {
                    try
                    {
                        LhmSnapshot s = ReadLhm(lhm);
                        CpuTemp = s.CpuTemp;
                        GpuHot = s.GpuHotSpot;
                        lhmGpu = !float.IsNaN(s.GpuTemp);
                        if (lhmGpu) GpuTemp = s.GpuTemp;
                        float d = float.NaN;
                        foreach (DiskSmart x in s.Disks.Values) d = MaxOf(d, x.Temp);
                        DiskTemp = d;
                    }
                    catch { CpuTemp = GpuHot = DiskTemp = float.NaN; lhmGpu = false; }
                }
                if (!lhmGpu && n % 4 == 0)
                {
                    try { GpuTemp = D3dkmtGpu.ReadMaxTemperatureC(); } catch { GpuTemp = float.NaN; }
                }
                CpuTempMax = MaxOf(CpuTempMax, CpuTemp);
                GpuTempMax = MaxOf(GpuTempMax, GpuTemp);
                GpuHotMax = MaxOf(GpuHotMax, GpuHot);
                DiskTempMax = MaxOf(DiskTempMax, DiskTemp);
                Thread.Sleep(500);
            }
        }

        // WHEA 하드웨어 오류 / GPU TDR(4101) 실시간 감시
        private void StartWatcher()
        {
            try
            {
                watcher = new EventLogWatcher(new EventLogQuery("System", PathType.LogName,
                    "*[System[Provider[@Name='Microsoft-Windows-WHEA-Logger'] or (Provider[@Name='Display'] and EventID=4101)]]"));
                watcher.EventRecordWritten += delegate(object s, EventRecordWrittenEventArgs e)
                {
                    if (e.EventRecord == null) return;
                    using (e.EventRecord)
                    {
                        if (e.EventRecord.Id == 4101) Interlocked.Increment(ref tdr);
                        else if (e.EventRecord.Level.HasValue && e.EventRecord.Level.Value <= 2) Interlocked.Increment(ref wheaFatal);
                        else Interlocked.Increment(ref wheaCorrected);
                    }
                };
                watcher.Enabled = true;
                WatcherOk = true;
            }
            catch { WatcherOk = false; }
        }

        public void Dispose()
        {
            try { if (watcher != null) { watcher.Enabled = false; watcher.Dispose(); } } catch { }
        }
    }
}
