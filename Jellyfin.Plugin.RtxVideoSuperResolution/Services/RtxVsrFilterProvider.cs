using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Jellyfin.Plugin.RtxVideoSuperResolution.Configuration;

namespace Jellyfin.Plugin.RtxVideoSuperResolution.Services
{
    /// <summary>
    /// The rtx_vsr filter is compiled into a patched jellyfin-ffmpeg binary (FFmpeg has no
    /// runtime mechanism for loading external filter DLLs). This provider locates that
    /// ffmpeg binary and deploys the NGX runtime DLL (nvngx_vsr.dll) next to it so the
    /// driver-level VSR feature can initialize. Actual filter availability is verified
    /// by the media encoder via SupportsFilter("rtx_vsr").
    /// </summary>
    public class RtxVsrFilterProvider : IRtxVsrFilterProvider
    {
        private readonly ILogger<RtxVsrFilterProvider> _logger;
        private readonly PluginConfiguration _config;
        private readonly string _pluginDirectory;
        private bool _deployed = false;

        public RtxVsrFilterProvider(
            ILogger<RtxVsrFilterProvider> logger,
            IOptions<PluginConfiguration> config)
        {
            _logger = logger;
            _config = config.Value;
            _pluginDirectory = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? string.Empty;
        }

        public bool IsFilterAvailable()
        {
            var ffmpegPath = GetFfmpegPath();
            var vsrDllPath = GetVsrDllPath();
            return !string.IsNullOrEmpty(ffmpegPath)
                && File.Exists(ffmpegPath)
                && File.Exists(vsrDllPath);
        }

        public string GetFfmpegPath()
        {
            if (!string.IsNullOrWhiteSpace(_config.FfmpegPath) && File.Exists(_config.FfmpegPath))
            {
                return _config.FfmpegPath;
            }

            var exeName = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "ffmpeg.exe" : "ffmpeg";

            // Jellyfin Server directory (ffmpeg often deployed next to the server binary)
            var serverDir = Path.GetDirectoryName(Process.GetCurrentProcess().MainModule?.FileName);
            if (!string.IsNullOrEmpty(serverDir))
            {
                var candidate = Path.Combine(serverDir, exeName);
                if (File.Exists(candidate))
                {
                    return candidate;
                }

                // jellyfin-ffmpeg portable layout: <server>/ffmpeg/ffmpeg.exe
                candidate = Path.Combine(serverDir, "ffmpeg", exeName);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }

            // Fall back to PATH lookup
            return exeName;
        }

        public string GetVsrDllPath()
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                return string.Empty; // Linux uses the system-installed NGX runtime
            }

            var ffmpegPath = GetFfmpegPath();
            if (string.IsNullOrEmpty(ffmpegPath) || !File.Exists(ffmpegPath))
            {
                return string.Empty;
            }

            var ffmpegDir = Path.GetDirectoryName(Path.GetFullPath(ffmpegPath));
            return string.IsNullOrEmpty(ffmpegDir)
                ? "nvngx_vsr.dll"
                : Path.Combine(ffmpegDir, "nvngx_vsr.dll");
        }

        public void DeployFilter()
        {
            if (_deployed)
            {
                return;
            }

            try
            {
                var ffmpegPath = GetFfmpegPath();
                if (string.IsNullOrEmpty(ffmpegPath) || !File.Exists(ffmpegPath))
                {
                    _logger.LogWarning("RTX VSR: ffmpeg binary not found. Set FfmpegPath in the plugin configuration.");
                    return;
                }

                _logger.LogInformation("RTX VSR: using ffmpeg binary at {Path}", ffmpegPath);

                if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                {
                    _deployed = true;
                    _logger.LogInformation("RTX VSR: on Linux the NGX runtime is expected to be system-installed");
                    return;
                }

                var bundledVsrDll = Path.Combine(_pluginDirectory, "Native", "nvngx_vsr.dll");
                var targetVsrDll = GetVsrDllPath();

                if (string.IsNullOrEmpty(targetVsrDll))
                {
                    _logger.LogWarning("RTX VSR: could not determine ffmpeg directory for nvngx_vsr.dll deployment");
                    return;
                }

                if (!File.Exists(targetVsrDll))
                {
                    if (!File.Exists(bundledVsrDll))
                    {
                        _logger.LogWarning("RTX VSR: nvngx_vsr.dll not found at {Path}. Copy it from RTX Video SDK bin/Windows/x64/rel/", bundledVsrDll);
                        return;
                    }

                    File.Copy(bundledVsrDll, targetVsrDll, overwrite: true);
                    _logger.LogInformation("RTX VSR: deployed nvngx_vsr.dll to {Path}", targetVsrDll);
                }

                // Add the ffmpeg directory to the DLL search path so nvngx_vsr.dll resolves
                var ffmpegDir = Path.GetDirectoryName(Path.GetFullPath(ffmpegPath));
                if (!string.IsNullOrEmpty(ffmpegDir))
                {
                    SetDllDirectory(ffmpegDir);
                    _logger.LogInformation("Added {Dir} to DLL search path for RTX VSR", ffmpegDir);
                }

                _deployed = true;
                _logger.LogInformation("RTX VSR filter support deployed (filter is compiled into ffmpeg; verify with ffmpeg -filters | findstr rtx_vsr)");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to deploy RTX VSR filter support");
            }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetDllDirectory(string lpPathName);
    }
}
