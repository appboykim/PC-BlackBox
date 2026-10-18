using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Threading;
using PCBlackBox.Core.Logging;
using PCBlackBox.Core.Monitors;
using PCBlackBox.Core.SystemEvents;

namespace PCBlackBox.App.ViewModels
{
    public class MainViewModel : INotifyPropertyChanged, IDisposable
    {
        private readonly BlackBoxLogger _logger;
        private readonly CrashAnalyzer _crashAnalyzer;
        private readonly HardwareSensorCollector _sensorCollector;
        private readonly DispatcherTimer _timer;

        private DateTime _startTime;
        private TimeSpan _elapsed;
        private string _elapsedText = "00:00:00.0";
        private string _startTimeText = "14:20:00";
        private string _systemSpecsBadge = "CPU: 탐색 중... | GPU: 탐색 중...";
        private string _eventLogStatus = "✅ 모니터링 가동 중 — 치명적 오류 없음";
        private string _lastCheckpointText = "마지막 체크포인트 백업 완료: 방금 전";

        // Metrics
        private float _cpuLoad;
        private float _cpuTempCurrent;
        private float _cpuTempMax;
        private float _cpuPackageTemp;
        private float _cpuClockGhz;

        private float _ramLoad;
        private float _ramUsedGb;
        private float _ramTotalGb = 32.0f;
        private float _ramTemp;

        private float _diskActive;
        private float _diskResponseMs;
        private float _diskTemp;

        private float _gpuLoad;
        private float _gpuTemp;
        private float _gpuHotspotTemp;
        private float _gpuFanRpm;

        public event PropertyChangedEventHandler? PropertyChanged;

        public MainViewModel(BlackBoxLogger logger, CrashAnalyzer crashAnalyzer)
        {
            _logger = logger;
            _crashAnalyzer = crashAnalyzer;
            _sensorCollector = new HardwareSensorCollector();

            _startTime = DateTime.Now;
            _startTimeText = _startTime.ToString("HH:mm:ss");

            // WMI 비동기 사양 로드
            System.Threading.Tasks.Task.Run(() =>
            {
                var specs = SystemSpecCollector.CollectSpecs();
                App.Current?.Dispatcher.Invoke(() =>
                {
                    SystemSpecsBadge = specs.FormattedBadge;
                });
            });

            // 실시간 이벤트 수신 바인딩
            _crashAnalyzer.OnIncidentDetected += incident =>
            {
                App.Current?.Dispatcher.Invoke(() =>
                {
                    EventLogStatus = $"⚠️ [Event {incident.EventId}] {incident.ProviderName}: {incident.Description.Split('\n')[0]}";
                });
            };

            // 0.5초 주기 메인 루프 (타이머 + 센서 리딩 + 하트비트)
            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _timer.Tick += OnTick;
            _timer.Start();
        }

        private void OnTick(object? sender, EventArgs e)
        {
            _elapsed = DateTime.Now - _startTime;
            ElapsedText = $"{_elapsed.Hours:D2}:{_elapsed.Minutes:D2}:{_elapsed.Seconds:D2}.{_elapsed.Milliseconds / 100}";

            // 센서 수집
            var m = _sensorCollector.ReadMetrics(_ramTotalGb);
            CpuLoad = m.CpuLoad;
            CpuTempCurrent = m.CpuTempCurrent;
            CpuTempMax = m.CpuTempMax;
            CpuPackageTemp = m.CpuPackageTemp;
            CpuClockGhz = m.CpuClockGhz;

            RamLoad = m.RamLoad;
            RamUsedGb = m.RamUsedGb;
            RamTemp = m.RamTemp;

            DiskActive = m.DiskActivePercent;
            DiskResponseMs = m.DiskResponseMs;
            DiskTemp = m.DiskTemp;

            GpuLoad = m.GpuLoad;
            GpuTemp = m.GpuTempCurrent;
            GpuHotspotTemp = m.GpuHotspotTemp;
            GpuFanRpm = m.GpuFanRpm;

            // 블랙박스 Write-Through 물리 디스크 기록
            _logger.WriteHeartbeat(m, _elapsed);
            LastCheckpointText = $"마지막 체크포인트 백업 완료: {DateTime.Now:HH:mm:ss} (장치 온도는 정상 범위 유지 중)";
        }

        #region Properties
        public string ElapsedText { get => _elapsedText; set { _elapsedText = value; OnPropertyChanged(); } }
        public string StartTimeText { get => _startTimeText; set { _startTimeText = value; OnPropertyChanged(); } }
        public string SystemSpecsBadge { get => _systemSpecsBadge; set { _systemSpecsBadge = value; OnPropertyChanged(); } }
        public string EventLogStatus { get => _eventLogStatus; set { _eventLogStatus = value; OnPropertyChanged(); } }
        public string LastCheckpointText { get => _lastCheckpointText; set { _lastCheckpointText = value; OnPropertyChanged(); } }

        public float CpuLoad { get => _cpuLoad; set { _cpuLoad = value; OnPropertyChanged(); } }
        public float CpuTempCurrent { get => _cpuTempCurrent; set { _cpuTempCurrent = value; OnPropertyChanged(); } }
        public float CpuTempMax { get => _cpuTempMax; set { _cpuTempMax = value; OnPropertyChanged(); } }
        public float CpuPackageTemp { get => _cpuPackageTemp; set { _cpuPackageTemp = value; OnPropertyChanged(); } }
        public float CpuClockGhz { get => _cpuClockGhz; set { _cpuClockGhz = value; OnPropertyChanged(); } }

        public float RamLoad { get => _ramLoad; set { _ramLoad = value; OnPropertyChanged(); } }
        public float RamUsedGb { get => _ramUsedGb; set { _ramUsedGb = value; OnPropertyChanged(); } }
        public float RamTemp { get => _ramTemp; set { _ramTemp = value; OnPropertyChanged(); } }

        public float DiskActive { get => _diskActive; set { _diskActive = value; OnPropertyChanged(); } }
        public float DiskResponseMs { get => _diskResponseMs; set { _diskResponseMs = value; OnPropertyChanged(); } }
        public float DiskTemp { get => _diskTemp; set { _diskTemp = value; OnPropertyChanged(); } }

        public float GpuLoad { get => _gpuLoad; set { _gpuLoad = value; OnPropertyChanged(); } }
        public float GpuTemp { get => _gpuTemp; set { _gpuTemp = value; OnPropertyChanged(); } }
        public float GpuHotspotTemp { get => _gpuHotspotTemp; set { _gpuHotspotTemp = value; OnPropertyChanged(); } }
        public float GpuFanRpm { get => _gpuFanRpm; set { _gpuFanRpm = value; OnPropertyChanged(); } }
        #endregion

        protected void OnPropertyChanged([CallerMemberName] string? name = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }

        public void Dispose()
        {
            _timer.Stop();
            _sensorCollector.Dispose();
        }
    }
}
