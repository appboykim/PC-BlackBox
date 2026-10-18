using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.Linq;

namespace PCBlackBox.Core.SystemEvents
{
    public class SystemIncident
    {
        public DateTime TimeCreated { get; set; }
        public int EventId { get; set; }
        public string ProviderName { get; set; } = "";
        public string LevelDisplayName { get; set; } = "";
        public string Description { get; set; } = "";
        public bool IsHardwareFatal => EventId == 41 || EventId == 18 || EventId == 1001 || EventId == 4101;
    }

    public class CrashAnalysisReport
    {
        public bool DetectedAbnormalShutdown { get; set; }
        public DateTime? LastHeartbeatTime { get; set; }
        public TimeSpan? TotalElapsedBeforeDeath { get; set; }
        public float LastCpuTemp { get; set; }
        public float LastCpuLoad { get; set; }
        public float LastGpuTemp { get; set; }
        public string SuspectedCause { get; set; } = "정상 종료 또는 미확인";
        public List<SystemIncident> MatchedEvents { get; set; } = new();
    }

    public class CrashAnalyzer : IDisposable
    {
        private EventLogWatcher? _systemWatcher;
        public event Action<SystemIncident>? OnIncidentDetected;

        public CrashAnalyzer()
        {
            StartRealtimeWatcher();
        }

        private void StartRealtimeWatcher()
        {
            try
            {
                // 중요 하드웨어/크래시 Event ID 실시간 쿼리
                string queryString = "*[System[(EventID=41 or EventID=18 or EventID=19 or EventID=4101 or EventID=1001 or EventID=129)]]";
                var query = new EventLogQuery("System", PathType.LogName, queryString);
                _systemWatcher = new EventLogWatcher(query);
                _systemWatcher.EventRecordWritten += (sender, e) =>
                {
                    if (e.EventRecord != null)
                    {
                        var incident = ParseRecord(e.EventRecord);
                        OnIncidentDetected?.Invoke(incident);
                    }
                };
                _systemWatcher.Enabled = true;
            }
            catch { }
        }

        private SystemIncident ParseRecord(EventRecord r)
        {
            string desc = "";
            try { desc = r.FormatDescription() ?? ""; } catch { }

            return new SystemIncident
            {
                TimeCreated = r.TimeCreated ?? DateTime.Now,
                EventId = r.Id,
                ProviderName = r.ProviderName ?? "Unknown",
                LevelDisplayName = r.LevelDisplayName ?? "Warning",
                Description = desc
            };
        }

        /// <summary>
        /// 재부팅 후 사망 시점(마지막 하트비트)을 기준으로 윈도우 이벤트 로그를 역추적하여 원인 브리핑 생성
        /// </summary>
        public CrashAnalysisReport AnalyzePostRebootCrash(DateTime lastHeartbeat, TimeSpan elapsed, float cpuTemp, float cpuLoad, float gpuTemp)
        {
            var report = new CrashAnalysisReport
            {
                DetectedAbnormalShutdown = true,
                LastHeartbeatTime = lastHeartbeat,
                TotalElapsedBeforeDeath = elapsed,
                LastCpuTemp = cpuTemp,
                LastCpuLoad = cpuLoad,
                LastGpuTemp = gpuTemp
            };

            // 마지막 기록 5분 전부터 재부팅 직후까지의 시스템 이벤트 스캔
            DateTime searchStart = lastHeartbeat.AddMinutes(-5);
            string queryStr = $"*[System[TimeCreated[@SystemTime >= '{searchStart.ToUniversalTime():s}Z']]]";

            try
            {
                var query = new EventLogQuery("System", PathType.LogName, queryStr);
                using var reader = new EventLogReader(query);
                for (var r = reader.ReadEvent(); r != null; r = reader.ReadEvent())
                {
                    using (r)
                    {
                        int id = r.Id;
                        if (id == 41 || id == 18 || id == 19 || id == 4101 || id == 1001 || id == 7 || id == 129 || id == 153)
                        {
                            report.MatchedEvents.Add(ParseRecord(r));
                        }
                    }
                }
            }
            catch { }

            // 원인 자동 판별
            if (report.MatchedEvents.Any(e => e.EventId == 18 || e.EventId == 19))
            {
                report.SuspectedCause = "🚨 WHEA 하드웨어 치명적 오류 (CPU 코어 불량, 메인보드 PCIe 버스 에러 또는 RAM 오버클럭 실패)";
            }
            else if (report.MatchedEvents.Any(e => e.EventId == 1001))
            {
                report.SuspectedCause = "🚨 블루스크린(BSOD) 버그체크 덤프 발생 (드라이버 충돌 또는 메모리 무결성 손상)";
            }
            else if (report.MatchedEvents.Any(e => e.EventId == 4101))
            {
                report.SuspectedCause = "⚠️ 그래픽카드 드라이버(GPU) 응답 중지 및 복구 실패 후 화면 멈춤";
            }
            else if (cpuTemp >= 88.0f || gpuTemp >= 85.0f)
            {
                report.SuspectedCause = $"🔥 하드웨어 과열로 인한 쓰로틀링/열 차단 셧다운 (CPU {cpuTemp:F0}°C / GPU {gpuTemp:F0}°C)";
            }
            else if (report.MatchedEvents.Any(e => e.EventId == 41))
            {
                report.SuspectedCause = "⚡ Kernel-Power 41: 예기치 않은 전원 차단 (파워 서플라이 불량, 순간 정전, 전원부 보호 차단 또는 강제 리셋)";
            }
            else
            {
                report.SuspectedCause = "❄️ OS 하드락(Hard Freeze): 화면이 굳은 채 OS가 정지하여 윈도우 로그 기록조차 실패함 (직전 하트비트 시각에 멈춤)";
            }

            return report;
        }

        public void Dispose()
        {
            try
            {
                if (_systemWatcher != null)
                {
                    _systemWatcher.Enabled = false;
                    _systemWatcher.Dispose();
                }
            }
            catch { }
        }
    }
}
