using System;

namespace Jellyfin.Plugin.RtxVideoSuperResolution.Services
{
    public interface IRtxVsrDetector
    {
        RtxGpuInfo? DetectCompatibleGpu();
    }

    public class RtxGpuInfo
    {
        public string Name { get; set; } = string.Empty;
        public string DriverVersion { get; set; } = string.Empty;
        public string ComputeCapability { get; set; } = string.Empty;
        public bool IsCompatible { get; set; }
        public string? IncompatibilityReason { get; set; }
    }
}