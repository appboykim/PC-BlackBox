using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace PCBlackBox
{
    // 화면 없이 확인할 수 있는 핵심 로직 시험. tests\run.ps1 로 실행한다.
    static class Tests
    {
        static int failed;
        static void Is(string name, bool ok, string info)
        {
            Console.WriteLine((ok ? "PASS  " : "FAIL  ") + name + (info.Length > 0 ? "  [" + info + "]" : ""));
            if (!ok) failed++;
        }

        static Dictionary<string, string> P(string t) { var d = new Dictionary<string, string>(); d["STATE"] = "RUNNING"; d["TIME"] = t; return d; }
        static LogEvent E(DateTime t, int id, string prov, int level) { return new LogEvent { Time = t, Id = id, Provider = prov, Level = level }; }

        static int Main(string[] args)
        {
            string dir = Path.Combine(Path.GetTempPath(), "pcbb-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                bool all = args.Length == 0;
                if (all || args[0] == "logic")
                {
                    Is("25시간 30분 표시", MainForm.Clock(TimeSpan.FromHours(25.5)) == "25:30:00", MainForm.Clock(TimeSpan.FromHours(25.5)));
                    RecorderTests(dir);
                    CrashTests();
                }
                if (all || args[0] == "load") LoadTests();
            }
            finally { Directory.Delete(dir, true); }
            Console.WriteLine(failed == 0 ? "모두 통과" : failed + "개 실패");
            return failed;
        }

        static void RecorderTests(string dir)
        {
            var r = new Recorder(dir);
            r.WritePulse(P("A"));
            r.WritePulse(P("B"));
            Is("최신 기록 읽기", r.ReadLast()["TIME"] == "B", "");
            string newest = File.ReadAllText(Path.Combine(dir, "pulse_a.txt")).Contains("TIME=B") ? "pulse_a.txt" : "pulse_b.txt";
            string full = File.ReadAllText(Path.Combine(dir, newest));
            File.WriteAllText(Path.Combine(dir, newest), "");
            Is("쓰는 중 꺼짐(빈 파일)이면 직전 기록 사용", r.ReadLast()["TIME"] == "A", "");
            File.WriteAllText(Path.Combine(dir, newest), full.Substring(0, full.Length / 2));
            Is("쓰는 중 꺼짐(잘린 파일)이면 직전 기록 사용", r.ReadLast()["TIME"] == "A", "");
            var again = new Recorder(dir);
            again.WritePulse(P("C"));
            Is("재시작 후 새 기록이 최신", again.ReadLast()["TIME"] == "C", "");

            var t0 = new DateTime(2026, 1, 1, 0, 0, 0);
            using (var a = new StreamWriter(Path.Combine(dir, "history_a.csv")))
                for (int i = 0; i < 300; i++) a.Write(t0.AddSeconds(i * 2).ToString("yyyy-MM-dd HH:mm:ss") + ",1,NaN,3,4,5,6,E\n");
            using (var b = new StreamWriter(Path.Combine(dir, "history_b.csv")))
            {
                for (int i = 300; i < 400; i++) b.Write(t0.AddSeconds(i * 2).ToString("yyyy-MM-dd HH:mm:ss") + ",1,2,3,4,5,6,E\n");
                b.Write("2026-01-01 00:13:2");
            }
            List<HistoryRow> h = r.ReadHistory();
            Is("이력은 마지막 10분, 잘린 줄 제외", h.Count == 301 && (h[300].Time - h[0].Time).TotalMinutes == 10, h.Count + "줄");
        }

        static void CrashTests()
        {
            var death = new DateTime(2026, 1, 1, 2, 0, 0);
            var boot = death.AddMinutes(30);
            var later = death.AddDays(3);
            const string kp = "Microsoft-Windows-Kernel-Power", whea = "Microsoft-Windows-WHEA-Logger";

            var a = CrashAnalysis.Evaluate(death, new List<LogEvent> { E(boot, 6005, "EventLog", 4), E(boot.AddSeconds(5), 41, kp, 1), E(later, 18, whea, 1), E(later, 1001, "BugCheck", 2) }, later, null);
            Is("며칠 뒤 오류는 원인에서 제외", a.PcWentDown && a.Cause.Contains("Kernel-Power 41/6008") && a.EventLines.Count == 1, a.Cause);
            a = CrashAnalysis.Evaluate(death, new List<LogEvent> { E(boot, 6005, "EventLog", 4), E(boot.AddSeconds(5), 41, kp, 1), E(boot.AddSeconds(9), 18, whea, 1) }, boot, null);
            Is("부팅 직후 WHEA 는 원인에 포함", a.Cause.StartsWith("WHEA 치명"), "");
            a = CrashAnalysis.Evaluate(death, new List<LogEvent> { E(death.AddMinutes(5), 6006, "EventLog", 4), E(boot, 6005, "EventLog", 4) }, boot, null);
            Is("프로그램만 종료 후 정상 재부팅은 다운 아님", !a.PcWentDown, a.Headline);
            a = CrashAnalysis.Evaluate(death, new List<LogEvent>(), death.AddDays(-1), null);
            Is("재부팅 없으면 다운 아님", !a.PcWentDown && !a.BootTime.HasValue, a.Headline);
            a = CrashAnalysis.Run(DateTime.Now.AddMinutes(-1), null);
            Is("실제 이벤트 로그 조회", !string.Join("", a.EventLines.ToArray()).Contains("조회 실패"), a.Headline);
        }

        static void LoadTests()
        {
            IntPtr b = LoadEngine.AllocBlockForTest();
            LoadEngine.FillBlock(b, 7);
            Is("RAM 정상 블록 오류 0", LoadEngine.CheckBlock(b, 7) == 0, "");
            Marshal.WriteByte(b, 12345, (byte)(Marshal.ReadByte(b, 12345) ^ 4));
            Is("RAM 1비트 오류 검출", LoadEngine.CheckBlock(b, 7) == 1, "");

            float before = MemoryStatus.Read().UsedPercent;
            var cpu = new System.Diagnostics.PerformanceCounter("Processor", "% Processor Time", "_Total");
            var gpu = new GpuEngineSampler();
            var load = new LoadEngine(new GpuEngineSampler().Sample);
            foreach (LoadLevel l in new[] { LoadLevel.Low, LoadLevel.Medium, LoadLevel.High })
            {
                load.ResetCounters();
                load.Start(l);
                Thread.Sleep(l == LoadLevel.Low ? 4000 : 11000);
                cpu.NextValue(); gpu.Sample();
                Thread.Sleep(4000);
                float c = cpu.NextValue(), g = gpu.Sample(), m = MemoryStatus.Read().UsedPercent;
                var sw = System.Diagnostics.Stopwatch.StartNew();
                load.Stop();
                Is("부하 " + LoadEngine.Names[(int)l], load.CpuErrors == 0 && load.RamErrors == 0 && load.GpuErrors == 0,
                    string.Format("CPU {0:F0}% RAM {1:F0}% GPU {2:F0}% 검사 {3}MB, {4}, 중지 {5}ms", c, m, g, load.RamTestedMb, load.GpuStatus, sw.ElapsedMilliseconds));
            }
            Thread.Sleep(500);
            Is("중지 후 메모리 반환", load.RamHeldMb == 0, string.Format("{0:F0}% → {1:F0}%", before, MemoryStatus.Read().UsedPercent));
        }
    }
}
