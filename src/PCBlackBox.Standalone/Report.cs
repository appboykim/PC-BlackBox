using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;

namespace PCBlackBox
{
    class Report
    {
        public string Verdict = "", Summary = "";
        public bool Good;
        public string Shop = "", Customer = "", Ticket = "";
        public List<KeyValuePair<string, string>> Info = new List<KeyValuePair<string, string>>();
        public List<KeyValuePair<string, string>> Values = new List<KeyValuePair<string, string>>();
        public List<string> Notes = new List<string>();
        public List<string> Events = new List<string>();
        public List<HistoryRow> History = new List<HistoryRow>();
        public List<KeyValuePair<string, List<string>>> Specs = new List<KeyValuePair<string, List<string>>>();

        public static void Add(List<KeyValuePair<string, string>> l, string k, string v) { l.Add(new KeyValuePair<string, string>(k, v)); }

        // 저장한 HTML 경로를 돌려준다. 실패하면 예외.
        public string Save(string dir)
        {
            string name = "Report_" + DateTime.Now.ToString("yyyyMMdd_HHmmss");
            string html = Path.Combine(dir, name + ".html");
            File.WriteAllText(html, BuildHtml(), Encoding.UTF8);
            File.WriteAllText(Path.Combine(dir, name + ".txt"), BuildText(), Encoding.UTF8);
            return html;
        }

        // 카톡/문자용. 글꼴마다 한글 폭이 달라 표 테두리 없이 쓴다.
        internal string BuildText()
        {
            var sb = new StringBuilder();
            sb.AppendLine("[PC 안정성 검사 결과] " + Verdict);
            sb.AppendLine(Summary);
            if (Shop.Length > 0) sb.AppendLine("매장: " + Shop);
            if (Customer.Length > 0) sb.AppendLine("고객: " + Customer);
            if (Ticket.Length > 0) sb.AppendLine("접수번호: " + Ticket);
            Block(sb, "검사 정보"); foreach (var p in Info) sb.AppendLine("- " + p.Key + ": " + p.Value);
            Block(sb, "측정값"); foreach (var p in Values) sb.AppendLine("- " + p.Key + ": " + p.Value);
            if (Notes.Count > 0) { Block(sb, "확인 사항"); foreach (string n in Notes) sb.AppendLine("- " + n); }
            if (Events.Count > 0) { Block(sb, "Windows 이벤트"); foreach (string n in Events) sb.AppendLine("- " + n); }
            if (History.Count > 0)
            {
                Block(sb, "마지막 10분 (1분 간격)");
                foreach (HistoryRow r in Minutes())
                    sb.AppendLine(string.Format("- {0:HH:mm:ss}  CPU {1} {2}, GPU {3} {4}, RAM {5}", r.Time, N(r.CpuLoad, "%"), N(r.CpuTemp, "°C"), N(r.GpuLoad, "%"), N(r.GpuTemp, "°C"), N(r.Ram, "%")));
            }
            Block(sb, "PC 사양");
            foreach (var s in Specs) foreach (string l in s.Value) if (l.Length > 0) sb.AppendLine("- " + s.Key + " " + l);
            sb.AppendLine();
            sb.AppendLine("PC-BlackBox (무료) https://blog.naver.com/pcpara");
            return sb.ToString();
        }

        private static void Block(StringBuilder sb, string t) { sb.AppendLine(); sb.AppendLine("■ " + t); }
        private static string N(float v, string unit) { return SystemMonitor.Na(v, "F0", unit); }

        // 끝에서부터 1분 간격, 마지막 줄은 반드시 포함
        private List<HistoryRow> Minutes()
        {
            var r = new List<HistoryRow>();
            for (int i = History.Count - 1; i >= 0; i--)
                if (r.Count == 0 || (r[0].Time - History[i].Time).TotalSeconds >= 60) r.Insert(0, History[i]);
            return r;
        }

        private static string H(string s) { return WebUtility.HtmlEncode(s); }

        private static void Table(StringBuilder sb, string title, List<KeyValuePair<string, string>> rows)
        {
            sb.Append("<h2>").Append(H(title)).Append("</h2><table>");
            foreach (var p in rows) sb.Append("<tr><th>").Append(H(p.Key)).Append("</th><td>").Append(H(p.Value)).Append("</td></tr>");
            sb.Append("</table>");
        }

        private static void Bullets(StringBuilder sb, string title, List<string> rows)
        {
            if (rows.Count == 0) return;
            sb.Append("<h2>").Append(H(title)).Append("</h2><ul>");
            foreach (string s in rows) sb.Append("<li>").Append(H(s)).Append("</li>");
            sb.Append("</ul>");
        }

        internal string BuildHtml()
        {
            var sb = new StringBuilder();
            sb.Append("<!DOCTYPE html><html lang='ko'><head><meta charset='UTF-8'><title>PC 안정성 검사 결과</title><style>")
              .Append("@page{size:A4;margin:14mm}body{font-family:'Malgun Gothic',sans-serif;color:#1c2128;max-width:760px;margin:24px auto;padding:0 16px;font-size:13px;line-height:1.55}")
              .Append("h1{font-size:20px;margin:0}h2{font-size:14px;margin:20px 0 6px}.top{display:flex;justify-content:space-between;align-items:flex-start;gap:16px}")
              .Append(".verdict{border:2px solid;border-radius:6px;padding:12px 16px;margin:16px 0}.verdict b{font-size:22px;display:block}.good{color:#157347}.bad{color:#b42318}.verdict span{color:#1c2128}")
              .Append("table{border-collapse:collapse;width:100%}th,td{border-bottom:1px solid #d5dae0;padding:5px 8px;text-align:left;vertical-align:top}th{width:150px;font-weight:400;color:#57606a}")
              .Append("ul{margin:0;padding-left:18px}svg{width:100%;height:auto}footer{margin-top:24px;color:#57606a;font-size:11px}button{padding:8px 14px}@media print{button{display:none}body{margin:0;padding:0}}")
              .Append("</style></head><body><div class='top'><div><h1>PC 안정성 검사 결과</h1>");
            if (Shop.Length > 0) sb.Append("<div>").Append(H(Shop)).Append("</div>");
            sb.Append("</div><button onclick='window.print()'>인쇄 / PDF 저장</button></div>");
            sb.Append("<div class='verdict ").Append(Good ? "good" : "bad").Append("'><b>").Append(H(Verdict)).Append("</b><span>").Append(H(Summary)).Append("</span></div>");

            var info = new List<KeyValuePair<string, string>>();
            if (Customer.Length > 0) Add(info, "고객", Customer);
            if (Ticket.Length > 0) Add(info, "접수번호", Ticket);
            info.AddRange(Info);
            Table(sb, "검사 정보", info);
            Bullets(sb, "확인 사항", Notes);
            Table(sb, "측정값", Values);
            if (History.Count > 1) sb.Append("<h2>마지막 10분</h2>").Append(Chart());
            Bullets(sb, "Windows 이벤트", Events);
            var specs = new List<KeyValuePair<string, string>>();
            foreach (var s in Specs) Add(specs, s.Key, string.Join(" / ", s.Value.FindAll(delegate(string x) { return x.Length > 0; }).ToArray()));
            Table(sb, "PC 사양", specs);
            sb.Append("<footer>PC-BlackBox, 무료 프로그램 (상업적 재판매 금지). https://blog.naver.com/pcpara</footer></body></html>");
            return sb.ToString();
        }

        private string Chart()
        {
            var sb = new StringBuilder("<svg viewBox='0 0 760 210' font-size='11' font-family='Malgun Gothic'>");
            DateTime t0 = History[0].Time;
            double span = Math.Max(1, (History[History.Count - 1].Time - t0).TotalSeconds);
            foreach (int y in new[] { 0, 50, 100 })
                sb.AppendFormat("<line x1='34' x2='750' y1='{0}' y2='{0}' stroke='#d5dae0'/><text x='28' y='{1}' text-anchor='end' fill='#57606a'>{2}</text>", 170 - y * 1.5, 174 - y * 1.5, y);
            Line(sb, t0, span, "#2563eb", "", delegate(HistoryRow r) { return r.CpuLoad; });
            Line(sb, t0, span, "#b42318", "", delegate(HistoryRow r) { return r.CpuTemp; });
            Line(sb, t0, span, "#2563eb", "5 3", delegate(HistoryRow r) { return r.GpuLoad; });
            Line(sb, t0, span, "#b42318", "5 3", delegate(HistoryRow r) { return r.GpuTemp; });
            sb.AppendFormat("<text x='34' y='186' fill='#57606a'>{0:HH:mm:ss}</text><text x='750' y='186' text-anchor='end' fill='#57606a'>{1:HH:mm:ss}</text>", t0, History[History.Count - 1].Time);
            sb.Append("<text x='34' y='204' fill='#1c2128'>파랑: 사용률(%), 빨강: 온도(°C). 실선 CPU, 점선 GPU</text></svg>");
            return sb.ToString();
        }

        private void Line(StringBuilder sb, DateTime t0, double span, string color, string dash, Func<HistoryRow, float> pick)
        {
            var pts = new StringBuilder();
            foreach (HistoryRow r in History)
            {
                float v = pick(r);
                if (float.IsNaN(v)) continue;
                pts.AppendFormat(CultureInfo.InvariantCulture, "{0:F1},{1:F1} ", 34 + (r.Time - t0).TotalSeconds / span * 716, 170 - Math.Min(100f, v) * 1.5);
            }
            if (pts.Length > 0) sb.AppendFormat("<polyline points='{0}' fill='none' stroke='{1}' stroke-width='1.5' stroke-dasharray='{2}'/>", pts, color, dash);
        }
    }
}
