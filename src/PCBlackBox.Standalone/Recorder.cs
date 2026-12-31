using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace PCBlackBox
{
    class HistoryRow
    {
        public DateTime Time;
        public float CpuLoad, CpuTemp, GpuLoad, GpuTemp, Ram, DiskTemp;
    }

    // 검사 중 상태를 디스크에 즉시 기록(Write-Through)한다.
    // - 하트비트: pulse_a/pulse_b 를 번갈아 덮어쓴다. 쓰는 도중 전원이 꺼져도 다른 쪽의 직전 기록이 남는다.
    // - 이력: history_a/history_b 에 2초마다 한 줄씩 추가하고 10분마다 파일을 바꾼다 (항상 최근 10분 이상 보존).
    class Recorder
    {
        public const string Running = "RUNNING";
        public const string Ended = "ENDED";
        private const int HistoryRowsPerFile = 300; // 2초 × 300 = 10분

        private readonly string dir;
        private readonly object ioLock = new object();
        private long seq;
        private int historyFile, historyRows;
        private int tick;
        private Thread thread;
        private volatile bool stop;
        private Func<Dictionary<string, string>> source;
        private Func<HistoryRow> historySource;
        private long lastOkTicks;

        public Recorder(string dir)
        {
            this.dir = dir;
            var last = ReadLast();
            string s;
            if (last != null && last.TryGetValue("SEQ", out s)) long.TryParse(s, out seq);
        }

        // 마지막 성공 기록 후 5초가 지나면 기록이 안 되고 있는 것으로 본다
        public bool Healthy { get { return (DateTime.UtcNow.Ticks - Interlocked.Read(ref lastOkTicks)) < TimeSpan.TicksPerSecond * 5; } }

        private string PulsePath(long n) { return Path.Combine(dir, n % 2 == 0 ? "pulse_a.txt" : "pulse_b.txt"); }
        private string HistoryPath(int n) { return Path.Combine(dir, n % 2 == 0 ? "history_a.csv" : "history_b.csv"); }

        public void Start(Func<Dictionary<string, string>> pulse, Func<HistoryRow> history)
        {
            source = pulse;
            historySource = history;
            stop = false;
            historyFile = 0;
            historyRows = 0;
            tick = 0;
            Interlocked.Exchange(ref lastOkTicks, DateTime.UtcNow.Ticks);
            for (int i = 0; i < 2; i++) try { File.Delete(HistoryPath(i)); } catch { }
            thread = new Thread(Loop);
            thread.IsBackground = true;
            thread.Name = "PCBlackBox.Recorder";
            thread.Priority = ThreadPriority.AboveNormal; // CPU 100% 부하에서도 기록이 밀리지 않도록
            thread.Start();
        }

        public void Stop()
        {
            stop = true;
            if (thread != null) thread.Join(3000);
            thread = null;
        }

        private void Loop()
        {
            while (!stop)
            {
                try
                {
                    WritePulse(source());
                    Interlocked.Exchange(ref lastOkTicks, DateTime.UtcNow.Ticks);
                    if (tick % 4 == 0) AppendHistory(historySource());
                }
                catch { }
                tick++;
                Thread.Sleep(500);
            }
        }

        public void WritePulse(Dictionary<string, string> values)
        {
            lock (ioLock)
            {
                long n = seq + 1;
                var sb = new StringBuilder();
                sb.Append("SEQ=").Append(n).Append('\n');
                foreach (KeyValuePair<string, string> kv in values)
                    sb.Append(kv.Key).Append('=').Append((kv.Value ?? "").Replace('\r', ' ').Replace('\n', ' ')).Append('\n');
                string body = sb.ToString();
                WriteThrough(PulsePath(n), FileMode.Create, body + "SUM=" + Checksum(body) + "\n");
                seq = n;
            }
        }

        private void AppendHistory(HistoryRow r)
        {
            FileMode mode = FileMode.Append;
            if (historyRows >= HistoryRowsPerFile)
            {
                historyFile++;
                historyRows = 0;
                mode = FileMode.Create;
            }
            string line = string.Format(CultureInfo.InvariantCulture, "{0:yyyy-MM-dd HH:mm:ss},{1:F1},{2:F1},{3:F1},{4:F1},{5:F1},{6:F1},E\n",
                r.Time, r.CpuLoad, r.CpuTemp, r.GpuLoad, r.GpuTemp, r.Ram, r.DiskTemp);
            WriteThrough(HistoryPath(historyFile), mode, line);
            historyRows++;
        }

        private static void WriteThrough(string path, FileMode mode, string text)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(text);
            using (var fs = new FileStream(path, mode, FileAccess.Write, FileShare.ReadWrite, 4096, FileOptions.WriteThrough))
            {
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush(true);
            }
        }

        private static string Checksum(string s)
        {
            uint h = 2166136261;
            foreach (byte b in Encoding.UTF8.GetBytes(s)) h = unchecked((h ^ b) * 16777619);
            return h.ToString("X8");
        }

        // 온전한 기록 중 가장 최신 것. 없으면 null.
        public Dictionary<string, string> ReadLast()
        {
            Dictionary<string, string> best = null;
            long bestSeq = -1;
            for (int i = 0; i < 2; i++)
            {
                try
                {
                    string t = File.ReadAllText(PulsePath(i), Encoding.UTF8);
                    int k = t.LastIndexOf("SUM=", StringComparison.Ordinal);
                    if (k < 0 || t.Substring(k + 4).Trim() != Checksum(t.Substring(0, k))) continue;
                    var d = Parse(t.Substring(0, k));
                    long n = long.Parse(d["SEQ"]);
                    if (n > bestSeq) { bestSeq = n; best = d; }
                }
                catch { }
            }
            return best ?? ReadLegacy();
        }

        // 이전 버전(LastPulse.txt + CleanExit.flag)이 남긴 비정상 종료 기록
        private Dictionary<string, string> ReadLegacy()
        {
            try
            {
                string p = Path.Combine(dir, "LastPulse.txt");
                if (!File.Exists(p) || File.Exists(Path.Combine(dir, "CleanExit.flag"))) return null;
                var d = Parse(File.ReadAllText(p, Encoding.UTF8));
                if (!d.ContainsKey("TIME")) return null;
                d["STATE"] = Running;
                return d;
            }
            catch { return null; }
        }

        private static Dictionary<string, string> Parse(string text)
        {
            var d = new Dictionary<string, string>();
            foreach (string l in text.Split('\n'))
            {
                int eq = l.IndexOf('=');
                if (eq > 0) d[l.Substring(0, eq).Trim()] = l.Substring(eq + 1).Trim();
            }
            return d;
        }

        // 마지막 기록 시점부터 거슬러 최근 10분
        public List<HistoryRow> ReadHistory()
        {
            var rows = new List<HistoryRow>();
            for (int i = 0; i < 2; i++)
            {
                try
                {
                    foreach (string l in File.ReadAllLines(HistoryPath(i)))
                    {
                        string[] c = l.Split(',');
                        DateTime t;
                        if (c.Length != 8 || c[7] != "E") continue; // 쓰다 만 줄은 버린다
                        if (!DateTime.TryParseExact(c[0], "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out t)) continue;
                        rows.Add(new HistoryRow { Time = t, CpuLoad = F(c[1]), CpuTemp = F(c[2]), GpuLoad = F(c[3]), GpuTemp = F(c[4]), Ram = F(c[5]), DiskTemp = F(c[6]) });
                    }
                }
                catch { }
            }
            rows.Sort(delegate(HistoryRow a, HistoryRow b) { return a.Time.CompareTo(b.Time); });
            if (rows.Count > 0)
            {
                DateTime from = rows[rows.Count - 1].Time.AddMinutes(-10);
                rows.RemoveAll(delegate(HistoryRow r) { return r.Time < from; });
            }
            return rows;
        }

        private static float F(string s)
        {
            float v;
            return float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : float.NaN;
        }
    }
}
