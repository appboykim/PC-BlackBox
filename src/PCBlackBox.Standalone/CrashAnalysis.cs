using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Text.RegularExpressions;

namespace PCBlackBox
{
    class LogEvent
    {
        public DateTime Time;
        public string Provider = "", Message = "";
        public int Id, Level;
        public string BugcheckCode;
        public bool PowerButton;
    }

    // 마지막 기록 이후의 시스템 이벤트로 다운 여부와 원인을 추정한다. 근거가 없으면 판단 불가로 둔다.
    class CrashAnalysis
    {
        public bool PcWentDown;          // PC 자체가 비정상 종료됨
        public DateTime? BootTime;       // 다운 후 첫 부팅
        public string Headline = "", Cause = "", Reboot = "";
        public List<string> Actions = new List<string>();
        public List<string> EventLines = new List<string>();

        public static CrashAnalysis Run(DateTime death, DateTime? testStart)
        {
            DateTime from = death.AddMinutes(-5);
            if (testStart.HasValue && testStart.Value > from) from = testStart.Value;
            string error = null;
            List<LogEvent> events;
            try { events = Read(from); }
            catch (Exception ex) { events = new List<LogEvent>(); error = ex.Message; }
            // 부팅 이벤트를 찾지 못하면 현재 부팅 시각으로 재부팅 여부를 보완한다
            DateTime currentBoot = DateTime.Now - TimeSpan.FromMilliseconds(GetTickCount64());
            return Evaluate(death, events, currentBoot, error);
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        private static extern ulong GetTickCount64();

        private static List<LogEvent> Read(DateTime from)
        {
            var list = new List<LogEvent>();
            string xpath = string.Format(
                "*[System[TimeCreated[@SystemTime>='{0}'] and (EventID=41 or EventID=6005 or EventID=6006 or EventID=6008 or EventID=1001 or EventID=4101 or EventID=12 or Provider[@Name='Microsoft-Windows-WHEA-Logger'])]]",
                from.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture));
            using (var reader = new EventLogReader(new EventLogQuery("System", PathType.LogName, xpath)))
            {
                for (EventRecord r = reader.ReadEvent(); r != null; r = reader.ReadEvent())
                {
                    using (r)
                    {
                        if (!r.TimeCreated.HasValue) continue;
                        var e = new LogEvent { Time = r.TimeCreated.Value, Provider = r.ProviderName ?? "", Id = r.Id, Level = r.Level.HasValue ? r.Level.Value : 4 };
                        if (Tag(e) == null && !IsBoot(e) && !IsCleanStop(e)) continue;
                        if (e.Id == 41)
                        {
                            long code;
                            if (long.TryParse(Field(r, "BugcheckCode") ?? "", out code) && code != 0) e.BugcheckCode = string.Format("0x{0:X8}", code);
                            string pb = Field(r, "PowerButtonTimestamp");
                            e.PowerButton = !string.IsNullOrEmpty(pb) && pb != "0";
                        }
                        try { e.Message = (r.FormatDescription() ?? "").Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries)[0].Trim(); } catch { }
                        list.Add(e);
                    }
                }
            }
            return list;
        }

        private static string Field(EventRecord r, string name)
        {
            try
            {
                Match m = Regex.Match(r.ToXml(), "<Data Name=['\"]" + name + "['\"]>([^<]*)</Data>");
                return m.Success ? m.Groups[1].Value.Trim() : null;
            }
            catch { return null; }
        }

        private static bool IsBoot(LogEvent e) { return (e.Id == 6005 && e.Provider == "EventLog") || (e.Id == 12 && e.Provider == "Microsoft-Windows-Kernel-General"); }
        private static bool IsCleanStop(LogEvent e) { return e.Id == 6006 && e.Provider == "EventLog"; }

        private static string Tag(LogEvent e)
        {
            if (e.Id == 41 && e.Provider == "Microsoft-Windows-Kernel-Power") return "Kernel-Power 41";
            if (e.Id == 6008 && e.Provider == "EventLog") return "예기치 않은 종료 6008";
            if (e.Id == 1001 && (e.Provider == "Microsoft-Windows-WER-SystemErrorReporting" || e.Provider == "BugCheck")) return "BugCheck 1001";
            if (e.Id == 4101 && e.Provider == "Display") return "GPU TDR 4101";
            if (e.Provider == "Microsoft-Windows-WHEA-Logger") return (e.Level <= 2 ? "WHEA 치명 " : "WHEA 정정 ") + e.Id;
            return null;
        }

        internal static CrashAnalysis Evaluate(DateTime death, List<LogEvent> events, DateTime currentBoot, string error)
        {
            var a = new CrashAnalysis();
            events.Sort(delegate(LogEvent x, LogEvent y) { return x.Time.CompareTo(y.Time); });

            foreach (LogEvent e in events)
                if (e.Time > death && IsBoot(e)) { a.BootTime = e.Time; break; }
            if (!a.BootTime.HasValue && currentBoot > death) a.BootTime = currentBoot;

            // 다운 후 첫 부팅 10분 뒤까지만 본다. 그 뒤의 오류는 이번 다운과 무관하다.
            DateTime until = a.BootTime.HasValue ? a.BootTime.Value.AddMinutes(10) : DateTime.MaxValue;
            bool cleanStop = false, kp41 = false, button = false, unexpected = false, tdr = false, fatal = false, corrected = false;
            string bugcheck = null;
            foreach (LogEvent e in events)
            {
                if (e.Time > until) break;
                if (IsCleanStop(e) && e.Time >= death && a.BootTime.HasValue && e.Time <= a.BootTime.Value) cleanStop = true;
                string tag = Tag(e);
                if (tag == null) continue;
                if (e.Id == 41 && tag.StartsWith("Kernel")) { kp41 = true; button |= e.PowerButton; if (e.BugcheckCode != null) bugcheck = e.BugcheckCode; }
                else if (tag.StartsWith("BugCheck")) { if (bugcheck == null) bugcheck = "(코드는 이벤트 내용 참조)"; }
                else if (tag.StartsWith("예기치")) unexpected = true;
                else if (tag.StartsWith("GPU")) tdr = true;
                else if (tag.StartsWith("WHEA 치명")) fatal = true;
                else corrected = true;
                if (a.EventLines.Count < 12) a.EventLines.Add(string.Format("{0:MM-dd HH:mm:ss}  {1}  {2}", e.Time, tag, e.Message));
            }
            if (error != null) a.EventLines.Add("이벤트 로그 조회 실패: " + error);

            bool rebooted = a.BootTime.HasValue;
            a.PcWentDown = rebooted && (!cleanStop || kp41 || unexpected || bugcheck != null);
            a.Reboot = !rebooted ? "아니오" : string.Format("예 (부팅 {0:yyyy-MM-dd HH:mm:ss})", a.BootTime.Value);
            a.Headline = a.PcWentDown ? "검사 중 PC 다운" : "검사 프로그램만 중단됨";

            if (!rebooted)
            {
                a.Cause = "PC는 재부팅되지 않았고 검사 프로그램만 종료됨 (작업 관리자 종료 등). PC 다운으로 볼 근거 없음";
                a.Actions.Add("검사를 다시 진행");
            }
            else if (!a.PcWentDown)
            {
                a.Cause = "검사 프로그램이 중단된 뒤 Windows가 정상 절차로 종료됨. PC 다운으로 볼 근거 없음";
                a.Actions.Add("검사를 다시 진행");
            }
            else if (fatal)
            {
                a.Cause = "WHEA 치명적 하드웨어 오류 기록. 오류 구성요소(CPU/메모리/PCIe)는 이벤트 내용 참조";
                a.Actions.Add("BIOS 기본값 복원, XMP/EXPO·오버클럭 해제 후 재검사");
                a.Actions.Add("이벤트에 표시된 구성요소 교차 점검");
            }
            else if (bugcheck != null)
            {
                a.Cause = "블루스크린(BSOD) 버그체크 " + bugcheck + ". 원인 모듈은 덤프 분석 필요";
                a.Actions.Add("C:\\Windows\\Minidump 덤프 분석 (WinDbg !analyze)");
                a.Actions.Add("MemTest86 메모리 검사, 최근 설치 드라이버 확인");
            }
            else if (kp41 && button)
            {
                a.Cause = "전원 버튼 강제 종료 기록 (Kernel-Power 41). 화면이 멈춘 뒤 전원 버튼으로 껐을 가능성";
                a.Actions.Add("같은 부하 단계로 재검사해 재현 확인");
                a.Actions.Add("메모리와 그래픽카드 교차 점검");
            }
            else if (kp41 || unexpected)
            {
                a.Cause = "정상 종료 절차 없이 꺼짐 (Kernel-Power 41/6008). 전원 차단·리셋·하드락은 로그만으로 구분 불가";
                a.Actions.Add("파워 서플라이 용량, 케이블, 콘센트 확인");
                a.Actions.Add("같은 부하 단계로 재검사해 재현 확인");
            }
            else if (tdr)
            {
                a.Cause = "GPU 드라이버 응답 중지(TDR 4101) 기록. 다운과의 직접 인과는 미확인";
                a.Actions.Add("그래픽 드라이버 재설치, 보조전원 케이블 확인");
            }
            else
            {
                a.Cause = "재부팅은 확인되나 관련 이벤트 기록 없음. 원인 판단 불가";
                a.Actions.Add("같은 조건으로 재검사");
            }
            if (corrected && !fatal && a.PcWentDown) a.Actions.Add("WHEA 정정 오류도 기록됨. 반복되면 해당 부품 점검");
            return a;
        }
    }
}
