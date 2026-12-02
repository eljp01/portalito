using Jellyfin.Plugin.Portalito.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Portalito.Recent;

/// <summary>
/// Applies the home-screen library settings as soon as they're saved, instead of at the next 04:00 sync: a library
/// switched off is removed right away (<see cref="LibraryCleaner"/>), and when one was switched on or changed the sync is
/// queued to fill it (a few minutes per library). Saves that don't touch the libraries do nothing.
/// It also keeps live channels out of "Continue watching" and in "Recently added": a channel of an "En vivo" library
/// has no length, so Jellyfin saves where it was stopped (a resume point) and counts it as played, which hides it from
/// the home row; both are cleared when its playback stops.
/// </summary>
public sealed class RecentTrigger : IHostedService
{
    private readonly ITaskManager _tasks;
    private readonly LibraryCleaner _cleaner;
    private readonly IApplicationPaths _paths;
    private readonly ISessionManager _sessions;
    private readonly IUserDataManager _userData;
    private readonly ILogger<RecentTrigger> _logger;
    private readonly object _sync = new();
    private HashSet<string> _last = new(StringComparer.Ordinal);

    public RecentTrigger(ITaskManager tasks, LibraryCleaner cleaner, IApplicationPaths paths, ISessionManager sessions, IUserDataManager userData, ILogger<RecentTrigger> logger)
    {
        _tasks = tasks;
        _cleaner = cleaner;
        _paths = paths;
        _sessions = sessions;
        _userData = userData;
        _logger = logger;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (Plugin.Instance is { } plugin)
        {
            _last = Signature(plugin.Configuration, _paths.DataPath);
            plugin.ConfigurationChanged += OnConfigurationChanged;
        }

        _sessions.PlaybackStopped += OnPlaybackStopped;
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        if (Plugin.Instance is { } plugin)
        {
            plugin.ConfigurationChanged -= OnConfigurationChanged;
        }

        _sessions.PlaybackStopped -= OnPlaybackStopped;
        return Task.CompletedTask;
    }

    /// <summary>
    /// What the settings ask the libraries to be: one entry per library the user wants, with whether it can be built and
    /// everything that decides its contents (folder, catalog, row). An entry that disappeared is a library to remove (or
    /// one that can't be built any more, which the cleaner leaves alone); a new one, a library to fill.
    /// </summary>
    internal static HashSet<string> Signature(PluginConfiguration config, string dataPath)
        => RecentLibraries.Plan(config, dataPath)
            .Where(p => p.Wanted)
            .Select(p => string.Join('\u001f', p.Active ? "on" : "waiting", p.Key, p.Name, p.Root, p.Catalog, p.Row is { } r ? r.Source + "|" + string.Join(',', r.Params.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Key + "=" + kv.Value)) : string.Empty))
            .ToHashSet(StringComparer.Ordinal);

    /// <summary>What a change of settings calls for: removing libraries, filling some, both or neither.</summary>
    internal static (bool Remove, bool Fill) Changes(IReadOnlySet<string> before, IReadOnlySet<string> after)
        => (before.Any(s => !after.Contains(s)), after.Any(s => !before.Contains(s)));

    private void OnPlaybackStopped(object? sender, PlaybackStopEventArgs e)
    {
        if (Plugin.Instance?.Configuration is not { } config || e.Item is not { } item
            || !Following.FollowPlaybackFilter.IsLive(config, _paths.DataPath, item.Path))
        {
            return;
        }

        foreach (var user in e.Users)
        {
            try
            {
                if (_userData.GetUserData(user, item) is { } data && (data.PlaybackPositionTicks != 0 || data.Played))
                {
                    data.PlaybackPositionTicks = 0;
                    data.Played = false;
                    _userData.SaveUserData(user, item, data, UserDataSaveReason.PlaybackFinished, CancellationToken.None);
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Couldn't clear the play state of the live channel {Channel}", item.Name);
            }
        }
    }

    private void OnConfigurationChanged(object? sender, BasePluginConfiguration e)
    {
        if (e is not PluginConfiguration config)
        {
            return;
        }

        var now = Signature(config, _paths.DataPath);
        (bool Remove, bool Fill) changes;
        lock (_sync)
        {
            changes = Changes(_last, now);
            _last = now;
        }

        if (changes.Remove)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    // The latest saved settings, not the ones of this save: two quick saves (off, then on again)
                    // must not remove a library the second one wants.
                    await _cleaner.RemoveTurnedOffAsync(Plugin.Instance?.Configuration ?? config).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Couldn't remove the libraries switched off; the next sync tries again");
                }
            });
        }

        if (changes.Fill)
        {
            _tasks.QueueScheduledTask<RecentSyncTask>();
        }
    }
}
