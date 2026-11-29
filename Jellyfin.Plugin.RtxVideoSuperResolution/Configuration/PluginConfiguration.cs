#pragma warning disable CS1591

using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.RtxVideoSuperResolution.Configuration
{
    public class PluginConfiguration : BasePluginConfiguration
    {
        public bool EnableRtxVideoSuperResolution { get; set; }

/// <summary>
/// Whether to show the VSR toggle icon in the web player UI.
/// </summary>
public bool ShowWebPlayerIcon { get; set; } = true; = false;

        public RtxVsrQuality Quality { get; set; } = RtxVsrQuality.Medium;

        public bool AutoDetectGpu { get; set; } = true;

        public string? CustomNvidiaSmiPath { get; set; }

        /// <summary>
        /// Optional explicit path to the ffmpeg binary Jellyfin uses. When empty,
        /// the plugin probes next to the server executable and in an "ffmpeg" subdirectory.
        /// </summary>
        public string? FfmpegPath { get; set; }
    }

    public enum RtxVsrQuality
    {
        VeryLow = 0,  // Bicubic
        Low = 1,
        Medium = 2,
        High = 3,
    }
}