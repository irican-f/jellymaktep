using Jellyfin.Data.Events.Users;
using JellyMaktep.Friends;
using JellyMaktep.JellyBot;
using JellyMaktep.Moonbase;
using JellyMaktep.Notifications;
using JellyMaktep.Prefs;
using JellyMaktep.Reviews;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Events;
using MediaBrowser.Controller.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;
using Microsoft.Extensions.DependencyInjection;

namespace JellyMaktep;

/// <summary>JellyMaktep: personal reviews and the notification bus for Cine Maktep (later friends and settings sync).</summary>
public class Plugin : BasePlugin<BasePluginConfiguration>, IHasWebPages
{
    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
    }

    public override string Name => "JellyMaktep";

    public override string Description => "Cine Maktep: personal reviews, friends, per-user preferences, library lookup, and one notification feed per user (server messages, JellyBot, new titles, friends).";

    public override Guid Id => Guid.Parse("5b0f3c7e-2a4d-4e19-9c61-8d3e7f1a2b45");

    /// <summary>The dashboard page: server messages, JellyBot's address.</summary>
    public IEnumerable<PluginPageInfo> GetPages() =>
        [new PluginPageInfo { Name = Name, EmbeddedResourcePath = GetType().Namespace + ".Configuration.configPage.html" }];
}

/// <summary>Registers the stores as singletons so their file locks are shared by every request.</summary>
public class ServiceRegistrator : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        // Outside the plugin's own folder, which Jellyfin replaces on update.
        serviceCollection.AddSingleton(sp => new ReviewStore(Path.Combine(
            sp.GetRequiredService<IApplicationPaths>().PluginConfigurationsPath, "JellyMaktep", "reviews")));
        serviceCollection.AddSingleton(sp => new NotificationStore(Path.Combine(
            sp.GetRequiredService<IApplicationPaths>().PluginConfigurationsPath, "JellyMaktep", "notifications")));
        serviceCollection.AddSingleton(sp => new PrefsStore(Path.Combine(
            sp.GetRequiredService<IApplicationPaths>().PluginConfigurationsPath, "JellyMaktep", "prefs")));
        serviceCollection.AddSingleton(sp => new FriendStore(Path.Combine(
            sp.GetRequiredService<IApplicationPaths>().PluginConfigurationsPath, "JellyMaktep", "friends")));
        serviceCollection.AddSingleton(sp => new JellyBotStore(Path.Combine(
            sp.GetRequiredService<IApplicationPaths>().PluginConfigurationsPath, "JellyMaktep", "jellybot.json")));
        serviceCollection.AddSingleton<NotificationCenter>();
        serviceCollection.AddHostedService<NewMediaNotifier>();
        serviceCollection.AddSingleton<MoonbaseRatingSources>();
        serviceCollection.AddScoped<IEventConsumer<UserCreatedEventArgs>, MoonbaseNewUser>();
    }
}
