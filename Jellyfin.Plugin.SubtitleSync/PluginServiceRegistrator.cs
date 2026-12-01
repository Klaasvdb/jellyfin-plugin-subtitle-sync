using Jellyfin.Plugin.SubtitleSync.Bazarr;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.SubtitleSync;

/// <summary>
/// Registers the plugin services.
/// </summary>
public class PluginServiceRegistrator : IPluginServiceRegistrator
{
    /// <inheritdoc />
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddSingleton<BazarrClient>();
        serviceCollection.AddSingleton<SubtitleSyncService>();
        serviceCollection.AddHostedService<Web.TransformationRegistration>();
    }
}
