using System;
using System.Linq;
using System.Management;

namespace PCBlackBox.Core.Monitors
{
    public class SystemSpecs
    {
        public string CpuModel { get; set; } = "Unknown CPU";
        public string GpuModel { get; set; } = "Unknown GPU";
        public string RamInfo { get; set; } = "Unknown RAM";
        public string StorageInfo { get; set; } = "Unknown Storage";
        public string OsVersion { get; set; } = "Windows";
        public string FormattedBadge => $"CPU: {CpuModel} | GPU: {GpuModel} | RAM: {RamInfo} | SSD: {StorageInfo} | OS: {OsVersion}";
    }

    public static class SystemSpecCollector
    {
        public static SystemSpecs CollectSpecs()
        {
            var specs = new SystemSpecs();

            try
            {
                // CPU 모델명
                using var cpuSearcher = new ManagementObjectSearcher("SELECT Name FROM Win32_Processor");
                foreach (var obj in cpuSearcher.Get())
                {
                    specs.CpuModel = obj["Name"]?.ToString()?.Trim() ?? specs.CpuModel;
                    break;
                }
            }
            catch { /* Fallback 유지 */ }

            try
            {
                // GPU 모델명
                using var gpuSearcher = new ManagementObjectSearcher("SELECT Name, AdapterRAM FROM Win32_VideoController");
                foreach (var obj in gpuSearcher.Get())
                {
                    string? name = obj["Name"]?.ToString();
                    // 내장/가상 디스플레이 필터링
                    if (!string.IsNullOrEmpty(name) && !name.Contains("Basic Display", StringComparison.OrdinalIgnoreCase))
                    {
                        specs.GpuModel = name.Trim();
                        break;
                    }
                }
            }
            catch { /* Fallback 유지 */ }

            try
            {
                // RAM 용량 및 속도
                using var memSearcher = new ManagementObjectSearcher("SELECT Capacity, Speed, MemoryType FROM Win32_PhysicalMemory");
                long totalBytes = 0;
                uint speed = 0;
                foreach (var obj in memSearcher.Get())
                {
                    if (obj["Capacity"] != null && long.TryParse(obj["Capacity"].ToString(), out long cap))
                        totalBytes += cap;
                    if (obj["Speed"] != null && uint.TryParse(obj["Speed"].ToString(), out uint sp) && sp > speed)
                        speed = sp;
                }
                double totalGb = Math.Round(totalBytes / (1024.0 * 1024.0 * 1024.0), 1);
                specs.RamInfo = $"{totalGb:0.#} GB" + (speed > 0 ? $" ({speed}MHz)" : "");
            }
            catch { /* Fallback 유지 */ }

            try
            {
                // SSD/HDD 주요 디스크 모델명
                using var diskSearcher = new ManagementObjectSearcher("SELECT Model, Size FROM Win32_DiskDrive");
                foreach (var obj in diskSearcher.Get())
                {
                    string? model = obj["Model"]?.ToString();
                    if (!string.IsNullOrEmpty(model))
                    {
                        if (obj["Size"] != null && long.TryParse(obj["Size"].ToString(), out long sizeBytes))
                        {
                            long gb = sizeBytes / (1000 * 1000 * 1000);
                            specs.StorageInfo = $"{model.Trim()} ({gb}GB)";
                        }
                        else
                        {
                            specs.StorageInfo = model.Trim();
                        }
                        break;
                    }
                }
            }
            catch { /* Fallback 유지 */ }

            try
            {
                // OS 버전
                using var osSearcher = new ManagementObjectSearcher("SELECT Caption, Version FROM Win32_OperatingSystem");
                foreach (var obj in osSearcher.Get())
                {
                    string? caption = obj["Caption"]?.ToString();
                    specs.OsVersion = caption?.Replace("Microsoft ", "").Trim() ?? specs.OsVersion;
                    break;
                }
            }
            catch { /* Fallback 유지 */ }

            return specs;
        }
    }
}
