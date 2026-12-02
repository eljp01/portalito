using System.Globalization;
using System.Text.Json.Nodes;
using Jellyfin.Plugin.Portalito.Catalog;

namespace Jellyfin.Plugin.Portalito.Live;

/// <summary>
/// The channel's "TV en vivo" folders -- the portal's live categories (countries like Colombia, themes like Deportes) --
/// as the channel lists them, shared by the channel and the "En vivo" home-screen libraries so both read the same names.
/// </summary>
public static class LiveFolders
{
    /// <summary>What the portal's all-channels category is shown as (the portal names it "ChannelList", measured 2026-09-25).</summary>
    public const string AllChannelsName = "Todos los canales";

    /// <summary>
    /// The folders of a live-categories answer (<c>recommendList</c>), in the portal's order, with "Todos los canales"
    /// first when the portal doesn't list its all-channels category.
    /// </summary>
    public static IReadOnlyList<(long Id, string Name)> Parse(JsonObject payload, long allChannelsColumnId)
    {
        var listed = PortalJson.Objects(payload["recommendList"])
            .Select(c => (Id: long.TryParse(PortalJson.Str(c["columnId"]), NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : (long?)null, Name: PortalJson.NonBlank(c["name"])))
            .Where(c => c.Id is not null && c.Name is not null)
            .Select(c => (Id: c.Id!.Value, Name: c.Id == allChannelsColumnId ? AllChannelsName : c.Name!))
            .ToList();
        if (listed.Count > 0 && !listed.Any(c => c.Id == allChannelsColumnId))
        {
            listed.Insert(0, (allChannelsColumnId, AllChannelsName));
        }

        return listed;
    }

    /// <summary>The folders, from the portal (throws <see cref="Portal.PortalException"/> when it can't answer).</summary>
    public static async Task<IReadOnlyList<(long Id, string Name)>> ListAsync(PortalitoServices services, CancellationToken cancellationToken)
        => Parse((await services.Portal.LiveCategoriesAsync(cancellationToken).ConfigureAwait(false)).Require(), services.Portal.AllChannelsColumnId);

    /// <summary>
    /// The category id of the folder called <paramref name="name"/>, compared as a slug (any case, accents optional:
    /// "mexico" finds "México"); null when there's none.
    /// </summary>
    public static long? Find(IReadOnlyList<(long Id, string Name)> folders, string name, long allChannelsColumnId)
    {
        var wanted = Recent.RecentLibraries.Slug(name);
        foreach (var folder in folders)
        {
            if (Recent.RecentLibraries.Slug(folder.Name) == wanted)
            {
                return folder.Id;
            }
        }

        return wanted == Recent.RecentLibraries.Slug(AllChannelsName) ? allChannelsColumnId : null;
    }
}
