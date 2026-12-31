using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace PCBlackBox
{
    enum LoadLevel { WatchOnly = 0, Low = 1, Medium = 2, High = 3 }

    // 단계별 부하 생성. CPU 는 작업/휴식 비율, RAM 은 전체 사용률 목표, GPU 는 작업/휴식 비율이다.
    class LoadEngine
    {
        public static readonly string[] Names = { "감시만", "약", "중", "강" };
        private static readonly int[] CpuDuty = { 0, 30, 60, 100 };
        private static readonly int[] RamTarget = { 0, 30, 50, 80 };
        private static readonly int[] GpuDuty = { 0, 0, 50, 95 };
        private static readonly int[] RamPauseMs = { 0, 150, 50, 0 };

        public static string Describe(LoadLevel l)
        {
            int i = (int)l;
            return i == 0 ? "부하 없이 감시만" : string.Format("CPU {0}% · RAM {1}% · GPU {2}", CpuDuty[i], RamTarget[i], GpuDuty[i] == 0 ? "없음" : GpuDuty[i] + "%");
        }

        private class Run { public volatile bool Stop; public List<Thread> Threads = new List<Thread>(); }
        private Run run;
        private int cpuErrors;
        private long ramErrors, ramTestedMb, ramHeldMb;
        private GpuLoad gpu;
        private readonly Func<float> gpuMeter;

        public LoadEngine(Func<float> gpuMeter) { this.gpuMeter = gpuMeter; }

        public int CpuErrors { get { return Thread.VolatileRead(ref cpuErrors); } }
        public long RamErrors { get { return Interlocked.Read(ref ramErrors); } }
        public long RamTestedMb { get { return Interlocked.Read(ref ramTestedMb); } }
        public long RamHeldMb { get { return Interlocked.Read(ref ramHeldMb); } }
        public int GpuErrors { get { return gpu != null ? gpu.Errors : 0; } }
        public string GpuStatus { get { return gpu != null ? gpu.Status : "사용 안 함"; } }

        public void ResetCounters()
        {
            cpuErrors = 0;
            Interlocked.Exchange(ref ramErrors, 0);
            Interlocked.Exchange(ref ramTestedMb, 0);
            gpu = null;
        }

        public void Start(LoadLevel level)
        {
            Stop();
            int i = (int)level;
            if (i == 0) return;
            var r = new Run();
            ulong[] reference = CpuReference();
            for (int n = 0; n < Environment.ProcessorCount; n++)
            {
                int index = n;
                Launch(r, "CPU" + n, delegate { CpuLoop(r, CpuDuty[i], reference, index); });
            }
            Launch(r, "RAM", delegate { RamLoop(r, RamTarget[i], RamPauseMs[i]); });
            if (GpuDuty[i] > 0)
            {
                if (gpu == null) gpu = new GpuLoad();
                GpuLoad g = gpu;
                Launch(r, "GPU", delegate { g.Loop(GpuDuty[i], gpuMeter, delegate { return r.Stop; }); }, ThreadPriority.AboveNormal); // CPU 는 거의 안 쓰지만 제때 깨어나야 GPU 가 쉬지 않는다
            }
            run = r;
        }

        private static void Launch(Run r, string name, ThreadStart body, ThreadPriority priority = ThreadPriority.Lowest)
        {
            var t = new Thread(body);
            t.IsBackground = true;
            t.Name = "PCBlackBox.Load." + name;
            t.Priority = priority; // 기본은 최하위: 화면과 기록 스레드가 항상 먼저 돌도록
            r.Threads.Add(t);
            t.Start();
        }

        public void Stop()
        {
            Run r = run;
            run = null;
            if (r == null) return;
            r.Stop = true;
            var sw = Stopwatch.StartNew();
            foreach (Thread t in r.Threads) t.Join((int)Math.Max(0, 2000 - sw.ElapsedMilliseconds));
        }

        // ---- CPU: 정수·실수 연산을 반복하고 결과를 기준값과 비교 ----
        internal static ulong CpuKernel(ulong seed)
        {
            unchecked
            {
                ulong x = seed * 0x9E3779B97F4A7C15UL + 1;
                double d = 1.0 + seed, e = 0.5;
                for (int i = 0; i < 20000; i++)
                {
                    x ^= x << 13; x ^= x >> 7; x ^= x << 17;
                    d = Math.Sqrt(d * 1.0000001 + (x & 1023)) + 1.5;
                    e = e * 0.999 + d / (e + 3.0);
                }
                return x ^ (ulong)BitConverter.DoubleToInt64Bits(d) ^ ((ulong)BitConverter.DoubleToInt64Bits(e) << 1);
            }
        }

        private static ulong[] CpuReference()
        {
            var refs = new ulong[16];
            for (int s = 0; s < refs.Length; s++)
            {
                ulong a = CpuKernel((ulong)s), b = CpuKernel((ulong)s);
                refs[s] = a == b ? a : CpuKernel((ulong)s);
            }
            return refs;
        }

        private void CpuLoop(Run r, int duty, ulong[] reference, int index)
        {
            const int periodMs = 200;
            var sw = Stopwatch.StartNew();
            double next = 0;
            int s = index;
            while (!r.Stop)
            {
                double workUntil = next + periodMs * duty / 100.0;
                while (!r.Stop && (duty >= 100 || sw.Elapsed.TotalMilliseconds < workUntil))
                {
                    s = (s + 1) % reference.Length;
                    if (CpuKernel((ulong)s) != reference[s]) Interlocked.Increment(ref cpuErrors);
                }
                next += periodMs;
                double rest = next - sw.Elapsed.TotalMilliseconds;
                if (rest >= 1) Thread.Sleep((int)rest);
                else if (rest < -periodMs) next = sw.Elapsed.TotalMilliseconds; // 크게 밀렸으면 몰아서 따라잡지 않는다
            }
        }

        // ---- RAM: 패턴을 쓰고 전체를 다시 읽어 비교 ----
        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr VirtualAlloc(IntPtr addr, UIntPtr size, uint type, uint protect);
        [DllImport("kernel32.dll")] static extern bool VirtualFree(IntPtr addr, UIntPtr size, uint type);
        private const int BlockMb = 64;
        private const int BlockWords = BlockMb * 1024 * 1024 / 8;

        internal static unsafe void FillBlock(IntPtr block, ulong seed)
        {
            ulong* p = (ulong*)block;
            unchecked { for (int i = 0; i < BlockWords; i++) p[i] = ((ulong)i + seed) * 0x9E3779B97F4A7C15UL; }
        }

        internal static unsafe long CheckBlock(IntPtr block, ulong seed)
        {
            ulong* p = (ulong*)block;
            long bad = 0;
            unchecked { for (int i = 0; i < BlockWords; i++) if (p[i] != ((ulong)i + seed) * 0x9E3779B97F4A7C15UL) bad++; }
            return bad;
        }

        private static ulong Seed(ulong pass, int block)
        {
            ulong s = unchecked((pass / 2 + 1) * 1000003UL + (ulong)block * 7919UL);
            return pass % 2 == 0 ? s : ~s;
        }

        private void RamLoop(Run r, int targetPercent, int pauseMs)
        {
            var blocks = new List<IntPtr>();
            try
            {
                const ulong mb = 1024 * 1024;
                for (ulong pass = 0; !r.Stop; pass++)
                {
                    // 목표 사용률까지, 단 Windows 용 여유 1.5GB 는 남기고 확보
                    while (!r.Stop)
                    {
                        MemoryStatus m = MemoryStatus.Read();
                        if (m == null || m.UsedPercent >= targetPercent || m.AvailBytes < (1536 + BlockMb) * mb) break;
                        if (IntPtr.Size == 4 && blocks.Count >= 16) break;
                        IntPtr b = VirtualAlloc(IntPtr.Zero, (UIntPtr)(BlockMb * mb), 0x3000, 0x04);
                        if (b == IntPtr.Zero) break;
                        FillBlock(b, 0); // 실제 메모리를 차지하게 만든다
                        blocks.Add(b);
                        Interlocked.Exchange(ref ramHeldMb, (long)blocks.Count * BlockMb);
                    }
                    if (blocks.Count == 0) { Thread.Sleep(500); continue; }

                    for (int i = 0; i < blocks.Count && !r.Stop; i++) { FillBlock(blocks[i], Seed(pass, i)); Pause(pauseMs); }
                    for (int i = 0; i < blocks.Count && !r.Stop; i++)
                    {
                        long bad = CheckBlock(blocks[i], Seed(pass, i));
                        if (bad > 0) Interlocked.Add(ref ramErrors, bad);
                        Interlocked.Add(ref ramTestedMb, BlockMb);
                        Pause(pauseMs);
                    }

                    // 다른 프로그램이 메모리를 많이 쓰기 시작하면 양보
                    MemoryStatus now = MemoryStatus.Read();
                    while (now != null && now.AvailBytes < 1024 * mb && blocks.Count > 0)
                    {
                        Free(blocks);
                        now = MemoryStatus.Read();
                    }
                }
            }
            finally
            {
                while (blocks.Count > 0) Free(blocks);
            }
        }

        private void Free(List<IntPtr> blocks)
        {
            VirtualFree(blocks[blocks.Count - 1], UIntPtr.Zero, 0x8000);
            blocks.RemoveAt(blocks.Count - 1);
            Interlocked.Exchange(ref ramHeldMb, (long)blocks.Count * BlockMb);
        }

        private static void Pause(int ms) { if (ms > 0) Thread.Sleep(ms); }

        internal static IntPtr AllocBlockForTest() { return VirtualAlloc(IntPtr.Zero, (UIntPtr)(uint)(BlockMb * 1024 * 1024), 0x3000, 0x04); }
    }

    class MemoryStatus
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct MEMORYSTATUSEX
        {
            public uint dwLength, dwMemoryLoad;
            public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
        }
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);

        public ulong TotalBytes, AvailBytes;
        public float UsedPercent { get { return (float)((TotalBytes - AvailBytes) * 100.0 / TotalBytes); } }

        public static MemoryStatus Read()
        {
            var m = new MEMORYSTATUSEX();
            m.dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX));
            if (!GlobalMemoryStatusEx(ref m) || m.ullTotalPhys == 0) return null;
            return new MemoryStatus { TotalBytes = m.ullTotalPhys, AvailBytes = m.ullAvailPhys };
        }
    }
}
