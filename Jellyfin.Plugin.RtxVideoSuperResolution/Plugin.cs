#nullable disable
#pragma warning disable CS1591

using System;
using System.Collections.Generic;
using System.Reflection;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;
using Jellyfin.Plugin.RtxVideoSuperResolution.Configuration;
using Jellyfin.Plugin.RtxVideoSuperResolution.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.RtxVideoSuperResolution
{
    public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages, IHasEmbeddedImage
    {
        public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
            : base(applicationPaths, xmlSerializer)
        {
            Instance = this;
        }

        public static Plugin Instance { get; private set; }

        public override Guid Id => new Guid("a1b2c3d4-e5f6-7890-abcd-ef1234567890");

        public override string Name => "NVIDIA RTX Video Super Resolution";

        public override string Description => "Enables NVIDIA RTX Video Super Resolution (VSR) for hardware-accelerated transcoding. Requires RTX 20-series or newer GPU with driver 550.50+.";

        public override string ConfigurationFileName => "Jellyfin.Plugin.RtxVideoSuperResolution.xml";

        public string ImageResourceName => GetType().Namespace + ".Resources.jellyfin-plugin-rtx-vsr.svg";

        public IEnumerable<PluginPageInfo> GetPages()
        {
            yield return new PluginPageInfo
            {
                Name = Name,
                EmbeddedResourcePath = GetType().Namespace + ".Configuration.config.html"
            };
        }
    }

    /// <summary>
    /// Registers plugin services with dependency injection.
    /// This runs automatically when the plugin loads.
    /// </summary>
    public class PluginServiceRegistrator : IPluginServiceRegistrator
    {
        public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
        {
            serviceCollection.AddSingleton<IRtxVsrDetector, RtxVsrDetector>();
            serviceCollection.AddSingleton<IRtxVsrFilterProvider, RtxVsrFilterProvider>();
            serviceCollection.AddHostedService<RtxVsrInitializationService>();

            // Register API controller
            serviceCollection.AddControllers()
                .AddApplicationPart(typeof(RtxVsrController).Assembly);
        }
    }
}