using System;
using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Jellyfin.Plugin.RtxVideoSuperResolution.Configuration;

namespace Jellyfin.Plugin.RtxVideoSuperResolution.Services
{
    public class RtxVsrDetector : IRtxVsrDetector
    {
        private readonly ILogger<RtxVsrDetector> _logger;
        private readonly PluginConfiguration _config;
        private RtxGpuInfo? _cachedResult;

        public RtxVsrDetector(ILogger<RtxVsrDetector> logger, PluginConfiguration config)
        {
            _logger = logger;
            _config = config;
        }

        public RtxGpuInfo? DetectCompatibleGpu()
        {
            if (_cachedResult != null)
            {
                return _cachedResult;
            }

            try
            {
                var nvidiaSmiPath = _config.CustomNvidiaSmiPath ?? "nvidia-smi";
                var output = RunNvidiaSmi(nvidiaSmiPath);

                if (string.IsNullOrWhiteSpace(output))
                {
                    _logger.LogWarning("nvidia-smi returned no output");
                    return null;
                }

                _logger.LogDebug("nvidia-smi output: {Output}", output);

                var gpuInfo = ParseNvidiaSmiOutput(output);
                _cachedResult = gpuInfo;
                return gpuInfo;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to detect NVIDIA GPU");
                return null;
            }
        }

        private string RunNvidiaSmi(string nvidiaSmiPath)
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = nvidiaSmiPath,
                Arguments = "--query-gpu=name,driver_version,compute_cap --format=csv,noheader",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = System.Text.Encoding.UTF8,
                StandardErrorEncoding = System.Text.Encoding.UTF8
            };

            using var process = Process.Start(startInfo);
            if (process == null)
            {
                throw new InvalidOperationException("Failed to start nvidia-smi process");
            }

            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();

            if (process.ExitCode != 0)
            {
                var error = process.StandardError.ReadToEnd();
                _logger.LogWarning("nvidia-smi exited with code {Code}: {Error}", process.ExitCode, error);
            }

            return output;
        }

        private RtxGpuInfo ParseNvidiaSmiOutput(string output)
        {
            var lines = output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            var bestGpu = new RtxGpuInfo { IsCompatible = false };

            foreach (var line in lines)
            {
                var parts = line.Split(',');
                if (parts.Length < 3) continue;

                var name = parts[0].Trim();
                var driverVersion = parts[1].Trim();
                var computeCap = parts[2].Trim();

                var gpuInfo = new RtxGpuInfo
                {
                    Name = name,
                    DriverVersion = driverVersion,
                    ComputeCapability = computeCap
                };

                // Check if RTX GPU (RTX 20/30/40 series)
                if (IsRtxGpu(name))
                {
                    gpuInfo.IsCompatible = true;

                    // Check compute capability >= 7.5 (Turing)
                    if (Version.TryParse(computeCap, out var cc) && cc < new Version(7, 5))
                    {
                        gpuInfo.IsCompatible = false;
                        gpuInfo.IncompatibilityReason = $"Compute capability {computeCap} < 7.5 (requires Turing/RTX 20-series or newer)";
                    }

                    // Check driver version >= 550.50
                    var driverMajorStr = driverVersion.Split('.')[0];
                    if (int.TryParse(driverMajorStr, out var major) && major < 550)
                    {
                        gpuInfo.IsCompatible = false;
                        gpuInfo.IncompatibilityReason = $"Driver version {driverVersion} < 550.50";
                    }
                    else if (Version.TryParse(driverVersion, out var fullVer) && fullVer < new Version(550, 50))
                    {
                        gpuInfo.IsCompatible = false;
                        gpuInfo.IncompatibilityReason = $"Driver version {driverVersion} < 550.50";
                    }

                    // Return first compatible GPU found
                    if (gpuInfo.IsCompatible)
                    {
                        _logger.LogInformation("Found compatible RTX GPU: {Name}, Driver: {Driver}, CC: {CC}", name, driverVersion, computeCap);
                        return gpuInfo;
                    }
                    else
                    {
                        _logger.LogWarning("Found RTX GPU but incompatible: {Name} - {Reason}", name, gpuInfo.IncompatibilityReason);
                    }
                }
                else
                {
                    _logger.LogDebug("Non-RTX GPU found: {Name}", name);
                }

                // Keep track of best GPU for reporting
                if (!bestGpu.IsCompatible || string.IsNullOrEmpty(bestGpu.Name))
                {
                    bestGpu = gpuInfo;
                }
            }

            if (!bestGpu.IsCompatible && !string.IsNullOrEmpty(bestGpu.Name))
            {
                _logger.LogInformation("Best GPU found (incompatible): {Name}, Driver: {Driver}, CC: {CC}",
                    bestGpu.Name, bestGpu.DriverVersion, bestGpu.ComputeCapability);
            }

            return bestGpu.IsCompatible ? bestGpu : null!;
        }

        private bool IsRtxGpu(string name)
        {
            // Match RTX 20, 30, 40 series (and future series)
            // Also matches "GeForce RTX" and "NVIDIA RTX" and "RTX A" (professional)
            var rtxRegex = new Regex(@"RTX\s*(20|30|40|50|[6-9]\d|A\d+)", RegexOptions.IgnoreCase);
            return rtxRegex.IsMatch(name);
        }
    }
}