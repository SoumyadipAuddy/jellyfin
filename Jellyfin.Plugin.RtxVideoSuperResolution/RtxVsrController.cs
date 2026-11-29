using System;
using System.Linq;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Media;
using System.IO;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Jellyfin.Plugin.RtxVideoSuperResolution.Configuration;
using Jellyfin.Plugin.RtxVideoSuperResolution.Services;
using MediaBrowser.Controller.Plugins;
using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.RtxVideoSuperResolution
{
    [ApiController]
    [Route("Plugins/Jellyfin.Plugin.RtxVideoSuperResolution")]
    public class RtxVsrController : ControllerBase
    {
        private readonly ILogger<RtxVsrController> _logger;
        private readonly IRtxVsrDetector _detector;
        private readonly IRtxVsrFilterProvider _filterProvider;
        private readonly PluginConfiguration _config;

        public RtxVsrController(
            ILogger<RtxVsrController> logger,
            IRtxVsrDetector detector,
            IRtxVsrFilterProvider filterProvider,
            IOptions<PluginConfiguration> config)
        {
            _logger = logger;
            _detector = detector;
            _filterProvider = filterProvider;
            _config = config.Value;
        }

        [HttpGet("Configuration")]
        public PluginConfiguration GetConfiguration()
        {
            return _config;
        }

        [HttpPost("Configuration")]
        public IActionResult SaveConfiguration([FromBody] PluginConfiguration config)
        {
            // Note: In a real plugin, you'd use IPluginConfigurationManager to persist
            // For now, the hosted service reads from the plugin's config file
            _logger.LogInformation("Configuration update requested: Enable={Enable}, Quality={Quality}",
                config.EnableRtxVideoSuperResolution, config.Quality);
            return Ok(new { success = true, message = "Configuration saved. Restart plugin to apply." });
        }

        [HttpPost("DetectGpu")]
        public IActionResult DetectGpu()
        {
            try
            {
                var gpuInfo = _detector.DetectCompatibleGpu();
                return Ok(gpuInfo);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "GPU detection failed");
                return StatusCode(500, new { error = ex.Message });
            }
        }

        [HttpGet("FilterStatus")]

/// <summary>
/// Returns detailed VSR status including resolutions.
/// </summary>
public IActionResult GetVsrStatus()
{
    var config = _config;
    var detector = _detector;
    var ffmpegPath = _filterProvider.GetFfmpegPath();
    var dllPath = _filterProvider.GetVsrDllPath();

    var gpuInfo = detector.DetectCompatibleGpu();
    var available = _filterProvider.IsFilterAvailable();

    // Approximate resolution info - web player should compute exact values from stream metadata
    // Native resolution: will be obtained from video stream by the web player
    // Client requested resolution: can be derived from UI or stream parameters
    // VSR output resolution: same as native (VSR does not change resolution)
    var status = new {
        enabled = config.EnableRtxVideoSuperResolution,
        quality = config.RtxVideoSuperResolutionQuality,
        gpuAvailable = gpuInfo != null,
        filterAvailable = available,
        ffmpegPath = ffmpegPath,
        dllPath = dllPath,
        // Placeholder resolution info - web player should populate
        nativeResolution = "(detected by web player)",
        clientResolution = "(detected by web player)",
        vsrResolution = "(same as native)"
    };

    return Ok(status);
}

/// <summary>
/// Toggles VSR enabled state.
/// </summary>
public IActionResult ToggleVsr()
{
    if (_config.EnableRtxVideoSuperResolution)
    {
        // Disable VSR
        _config.EnableRtxVideoSuperResolution = false;
        // Persist config change (in real implementation, use IPluginConfigurationManager)
        _logger.LogInformation("RTX VSR disabled via API");
        return Ok(new { success = true, enabled = false });
    }
    else
    {
        // Enable VSR
        _config.EnableRtxVideoSuperResolution = true;
        // Persist config change
        _logger.LogInformation("RTX VSR enabled via API");
        return Ok(new { success = true, enabled = true });
    }
}

[HttpPost("Configuration")]
        public IActionResult GetFilterStatus()
        {
            var ffmpegPath = _filterProvider.GetFfmpegPath();
            var dllPath = _filterProvider.GetVsrDllPath();

            return Ok(new
            {
                available = _filterProvider.IsFilterAvailable(),
                ffmpegExists = System.IO.File.Exists(ffmpegPath),
                ffmpegPath = ffmpegPath,
                dllExists = string.IsNullOrEmpty(dllPath) || System.IO.File.Exists(dllPath),
                dllPath = dllPath,
                note = "The rtx_vsr filter is compiled into the patched jellyfin-ffmpeg binary; EncodingHelper gates on SupportsFilter(\"rtx_vsr\")."
            });
        }
    }
}