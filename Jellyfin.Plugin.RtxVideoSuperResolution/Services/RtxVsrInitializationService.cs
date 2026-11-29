using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Jellyfin.Plugin.RtxVideoSuperResolution.Configuration;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Configuration;

namespace Jellyfin.Plugin.RtxVideoSuperResolution.Services
{
    public class RtxVsrInitializationService : IHostedService
    {
        private readonly ILogger<RtxVsrInitializationService> _logger;
        private readonly IRtxVsrDetector _detector;
        private readonly IRtxVsrFilterProvider _filterProvider;
        private readonly PluginConfiguration _pluginConfig;
        private readonly IServerConfigurationManager _serverConfigManager;

        public RtxVsrInitializationService(
            ILogger<RtxVsrInitializationService> logger,
            IRtxVsrDetector detector,
            IRtxVsrFilterProvider filterProvider,
            IOptions<PluginConfiguration> pluginConfig,
            IServerConfigurationManager serverConfigManager)
        {
            _logger = logger;
            _detector = detector;
            _filterProvider = filterProvider;
            _pluginConfig = pluginConfig.Value;
            _serverConfigManager = serverConfigManager;
        }

        public async Task StartAsync(CancellationToken cancellationToken)
        {
            if (!_pluginConfig.EnableRtxVideoSuperResolution)
            {
                _logger.LogInformation("RTX VSR is disabled in plugin configuration");
                return;
            }

            if (!_pluginConfig.AutoDetectGpu)
            {
                _logger.LogInformation("Auto GPU detection disabled, deploying filter anyway");
                _filterProvider.DeployFilter();
                UpdateEncodingOptions(true);
                return;
            }

            _logger.LogInformation("Detecting compatible RTX GPU for VSR...");
            var gpuInfo = _detector.DetectCompatibleGpu();

            if (gpuInfo != null && gpuInfo.IsCompatible)
            {
                _logger.LogInformation("Compatible RTX GPU found: {Name} (Driver: {Driver}, CC: {CC})",
                    gpuInfo.Name, gpuInfo.DriverVersion, gpuInfo.ComputeCapability);

                _filterProvider.DeployFilter();
                UpdateEncodingOptions(true);
            }
            else
            {
                var reason = gpuInfo?.IncompatibilityReason ?? "No RTX GPU detected";
                _logger.LogWarning("No compatible RTX GPU found: {Reason}. VSR will be disabled.", reason);
                UpdateEncodingOptions(false);
            }

            await Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken)
        {
            return Task.CompletedTask;
        }

        private void UpdateEncodingOptions(bool enable)
        {
            try
            {
                var encodingOptions = _serverConfigManager.GetConfiguration<EncodingOptions>("Encoding");
                encodingOptions.EnableRtxVideoSuperResolution = enable && _pluginConfig.EnableRtxVideoSuperResolution;
                encodingOptions.RtxVideoSuperResolutionQuality = (int)_pluginConfig.Quality;
                _serverConfigManager.SaveConfiguration("Encoding", encodingOptions);

                _logger.LogInformation("Updated encoding options: EnableRtxVideoSuperResolution={Enabled}, Quality={Quality}",
                    encodingOptions.EnableRtxVideoSuperResolution, encodingOptions.RtxVideoSuperResolutionQuality);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to update encoding options");
            }
        }
    }
}