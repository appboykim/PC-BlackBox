using System;
using System.Collections.Concurrent;
using System.IO;
using System.Text;
using System.Text.Json;
using PCBlackBox.Core.Monitors;

namespace PCBlackBox.Core.Logging
{
    public class HeartbeatRecord
    {
        public DateTime Timestamp { get; set; } = DateTime.Now;
        public TimeSpan Elapsed { get; set; }
        public float CpuLoad { get; set; }
        public float CpuTemp { get; set; }
        public float RamLoad { get; set; }
        public float DiskActive { get; set; }
        public float DiskResponseMs { get; set; }
        public float GpuLoad { get; set; }
        public float GpuTemp { get; set; }
        public string? Note { get; set; }
    }

    public class BlackBoxLogger : IDisposable
    {
        private readonly string _logDir;
        private readonly string _pulseFile;
        private readonly string _cleanExitFlagFile;
        private readonly string _ringBufferFile;
        private readonly ConcurrentQueue<HeartbeatRecord> _recentRecords = new();
        private const int MaxRingSize = 600; // 최근 600초 (10분) 유지

        public BlackBoxLogger(string? basePath = null)
        {
            _logDir = basePath ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "BlackBoxLogs");
            Directory.CreateDirectory(_logDir);

            _pulseFile = Path.Combine(_logDir, "LastPulse.json");
            _cleanExitFlagFile = Path.Combine(_logDir, "CleanExit.flag");
            _ringBufferFile = Path.Combine(_logDir, "RecentRingBuffer.log");

            // 시작 시 이전 CleanExit 플래그 삭제 (비정상 종료 감지 트리거)
            if (File.Exists(_cleanExitFlagFile))
            {
                try { File.Delete(_cleanExitFlagFile); } catch { }
            }
        }

        /// <summary>
        /// 비정상 종료 여부 검사 (이전 실행 시 정상 종료 플래그가 없었고 LastPulse가 남아있던 경우)
        /// </summary>
        public bool DetectPreviousCrash(out HeartbeatRecord? lastPulse)
        {
            lastPulse = null;
            if (!File.Exists(_pulseFile))
                return false;

            // 만약 CleanExit.flag 가 남아있다면 정상 종료였던 것
            if (File.Exists(_cleanExitFlagFile))
                return false;

            try
            {
                string json = File.ReadAllText(_pulseFile);
                lastPulse = JsonSerializer.Deserialize<HeartbeatRecord>(json);
                return lastPulse != null;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Write-Through 모드로 윈도우 캐시를 우회하여 디스크에 즉시 물리적 기록
        /// </summary>
        public void WriteHeartbeat(HardwareMetrics m, TimeSpan elapsed, string? note = null)
        {
            var record = new HeartbeatRecord
            {
                Timestamp = m.Timestamp,
                Elapsed = elapsed,
                CpuLoad = m.CpuLoad,
                CpuTemp = m.CpuTempCurrent,
                RamLoad = m.RamLoad,
                DiskActive = m.DiskActivePercent,
                DiskResponseMs = m.DiskResponseMs,
                GpuLoad = m.GpuLoad,
                GpuTemp = m.GpuTempCurrent,
                Note = note
            };

            _recentRecords.Enqueue(record);
            while (_recentRecords.Count > MaxRingSize)
            {
                _recentRecords.TryDequeue(out _);
            }

            try
            {
                // 1. LastPulse.json 에 원자적 Write-Through 기록
                string json = JsonSerializer.Serialize(record, new JsonSerializerOptions { WriteIndented = true });
                byte[] bytes = Encoding.UTF8.GetBytes(json);

                using (var fs = new FileStream(_pulseFile, FileMode.Create, FileAccess.Write, FileShare.ReadWrite, 4096, FileOptions.WriteThrough))
                {
                    fs.Write(bytes, 0, bytes.Length);
                    fs.Flush(true); // OS 캐시 및 드라이브 버퍼 강제 Flush
                }

                // 2. 링버퍼 파일에 1줄 추가 (CSV 경량 포맷)
                string line = $"{record.Timestamp:yyyy-MM-dd HH:mm:ss},{elapsed.TotalSeconds:F0},{record.CpuLoad:F1},{record.CpuTemp:F1},{record.RamLoad:F1},{record.DiskActive:F1},{record.GpuLoad:F1},{record.GpuTemp:F1}\n";
                byte[] lineBytes = Encoding.UTF8.GetBytes(line);
                using (var rfs = new FileStream(_ringBufferFile, FileMode.Append, FileAccess.Write, FileShare.ReadWrite, 1024, FileOptions.WriteThrough))
                {
                    rfs.Write(lineBytes, 0, lineBytes.Length);
                    rfs.Flush(true);
                }
            }
            catch
            {
                // I/O 예외 시 앱 중단 방지
            }
        }

        /// <summary>
        /// 사용자가 정상적으로 앱을 종료할 때 호출
        /// </summary>
        public void MarkCleanExit()
        {
            try
            {
                File.WriteAllText(_cleanExitFlagFile, $"CleanExit at {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            }
            catch { }
        }

        public void Dispose()
        {
            // 종료 시 처리
        }
    }
}
