using System;
using System.Diagnostics;
using LibreHardwareMonitor.Hardware;

namespace PCBlackBox.Core.Monitors
{
    public class HardwareMetrics
    {
        public DateTime Timestamp { get; set; } = DateTime.Now;

        // CPU
        public float CpuLoad { get; set; }
        public float CpuTempCurrent { get; set; }
        public float CpuTempMax { get; set; }
        public float CpuPackageTemp { get; set; }
        public float CpuClockGhz { get; set; }

        // RAM
        public float RamLoad { get; set; }
        public float RamUsedGb { get; set; }
        public float RamTotalGb { get; set; }
        public float RamTemp { get; set; }

        // Disk
        public float DiskActivePercent { get; set; }
        public float DiskResponseMs { get; set; }
        public float DiskTemp { get; set; }

        // GPU
        public float GpuLoad { get; set; }
        public float GpuTempCurrent { get; set; }
        public float GpuHotspotTemp { get; set; }
        public float GpuFanRpm { get; set; }

        // Network
        public float NetSentMbps { get; set; }
        public float NetRecvMbps { get; set; }
    }

    public class HardwareSensorCollector : IDisposable
    {
        private readonly Computer? _computer;
        private readonly PerformanceCounter? _cpuCounter;
        private readonly PerformanceCounter? _ramAvailableCounter;
        private float _cpuMaxTempSeen = 0;

        public HardwareSensorCollector()
        {
            try
            {
                _computer = new Computer
                {
                    IsCpuEnabled = true,
                    IsGpuEnabled = true,
                    IsMemoryEnabled = true,
                    IsMotherboardEnabled = true,
                    IsStorageEnabled = true,
                    IsNetworkEnabled = true
                };
                _computer.Open();
            }
            catch
            {
                _computer = null;
            }

            try
            {
                _cpuCounter = new PerformanceCounter("Processor", "% Processor Time", "_Total");
                _cpuCounter.NextValue();
                _ramAvailableCounter = new PerformanceCounter("Memory", "Available MBytes");
            }
            catch { }
        }

        public HardwareMetrics ReadMetrics(float totalRamGb = 32.0f)
        {
            var m = new HardwareMetrics
            {
                Timestamp = DateTime.Now,
                RamTotalGb = totalRamGb
            };

            if (_computer != null)
            {
                try
                {
                    foreach (var hw in _computer.Hardware)
                    {
                        hw.Update();
                        foreach (var sub in hw.SubHardware) sub.Update();

                        // CPU 분석
                        if (hw.HardwareType == HardwareType.Cpu)
                        {
                            foreach (var s in hw.Sensors)
                            {
                                if (s.SensorType == SensorType.Load && s.Name.Contains("Total", StringComparison.OrdinalIgnoreCase))
                                    m.CpuLoad = s.Value ?? m.CpuLoad;
                                else if (s.SensorType == SensorType.Temperature)
                                {
                                    if (s.Name.Contains("Package", StringComparison.OrdinalIgnoreCase))
                                        m.CpuPackageTemp = s.Value ?? m.CpuPackageTemp;
                                    
                                    if ((s.Value ?? 0) > m.CpuTempCurrent)
                                        m.CpuTempCurrent = s.Value ?? m.CpuTempCurrent;
                                }
                                else if (s.SensorType == SensorType.Clock && s.Value > 500)
                                {
                                    m.CpuClockGhz = Math.Max(m.CpuClockGhz, (s.Value ?? 0) / 1000.0f);
                                }
                            }
                        }

                        // GPU 분석
                        else if (hw.HardwareType == HardwareType.GpuNvidia || hw.HardwareType == HardwareType.GpuAmd || hw.HardwareType == HardwareType.GpuIntel)
                        {
                            foreach (var s in hw.Sensors)
                            {
                                if (s.SensorType == SensorType.Load && s.Name.Contains("Core", StringComparison.OrdinalIgnoreCase))
                                    m.GpuLoad = s.Value ?? m.GpuLoad;
                                else if (s.SensorType == SensorType.Temperature)
                                {
                                    if (s.Name.Contains("Hot Spot", StringComparison.OrdinalIgnoreCase))
                                        m.GpuHotspotTemp = s.Value ?? m.GpuHotspotTemp;
                                    else
                                        m.GpuTempCurrent = s.Value ?? m.GpuTempCurrent;
                                }
                                else if (s.SensorType == SensorType.Fan)
                                {
                                    m.GpuFanRpm = s.Value ?? m.GpuFanRpm;
                                }
                            }
                        }

                        // Storage 분석
                        else if (hw.HardwareType == HardwareType.Storage)
                        {
                            foreach (var s in hw.Sensors)
                            {
                                if (s.SensorType == SensorType.Load)
                                    m.DiskActivePercent = Math.Max(m.DiskActivePercent, s.Value ?? 0);
                                else if (s.SensorType == SensorType.Temperature)
                                    m.DiskTemp = Math.Max(m.DiskTemp, s.Value ?? 0);
                            }
                        }

                        // Memory 분석
                        else if (hw.HardwareType == HardwareType.Memory)
                        {
                            foreach (var s in hw.Sensors)
                            {
                                if (s.SensorType == SensorType.Load && s.Name.Contains("Memory", StringComparison.OrdinalIgnoreCase))
                                    m.RamLoad = s.Value ?? m.RamLoad;
                                else if (s.SensorType == SensorType.Data && s.Name.Contains("Used", StringComparison.OrdinalIgnoreCase))
                                    m.RamUsedGb = s.Value ?? m.RamUsedGb;
                            }
                        }
                    }
                }
                catch { }
            }

            // 폴백: PerformanceCounter
            if (m.CpuLoad <= 0 && _cpuCounter != null)
            {
                try { m.CpuLoad = _cpuCounter.NextValue(); } catch { }
            }

            if (m.RamLoad <= 0 && _ramAvailableCounter != null && m.RamTotalGb > 0)
            {
                try
                {
                    float availMb = _ramAvailableCounter.NextValue();
                    float availGb = availMb / 1024.0f;
                    m.RamUsedGb = Math.Max(0, m.RamTotalGb - availGb);
                    m.RamLoad = (m.RamUsedGb / m.RamTotalGb) * 100.0f;
                }
                catch { }
            }

            if (m.CpuTempCurrent > _cpuMaxTempSeen)
                _cpuMaxTempSeen = m.CpuTempCurrent;
            m.CpuTempMax = _cpuMaxTempSeen;

            return m;
        }

        public void Dispose()
        {
            try
            {
                _computer?.Close();
                _cpuCounter?.Dispose();
                _ramAvailableCounter?.Dispose();
            }
            catch { }
        }
    }
}
