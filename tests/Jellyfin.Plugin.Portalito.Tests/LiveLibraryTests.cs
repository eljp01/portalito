using System.Text.Json.Nodes;
using Jellyfin.Plugin.Portalito.Live;
using Jellyfin.Plugin.Portalito.Proxy;
using Jellyfin.Plugin.Portalito.Recent;
using Xunit;

namespace Jellyfin.Plugin.Portalito.Tests;

public class LiveLibraryTests
{
    private const long AllChannels = 1;

    private static JsonObject Categories(params (string Id, string Name)[] entries)
        => new() { ["recommendList"] = new JsonArray(entries.Select(e => (JsonNode)new JsonObject { ["columnId"] = e.Id, ["name"] = e.Name }).ToArray()) };

    [Fact]
    public void Folders_are_listed_in_portal_order_with_all_channels_first()
    {
        var folders = LiveFolders.Parse(Categories(("10", "Colombia"), ("11", "Deportes"), ("x", "Broken")), AllChannels);

        Assert.Equal(new[] { LiveFolders.AllChannelsName, "Colombia", "Deportes" }, folders.Select(f => f.Name));
        Assert.Equal(AllChannels, folders[0].Id);
    }

    [Fact]
    public void A_folder_is_found_by_name_in_any_case_and_without_accents()
    {
        var folders = LiveFolders.Parse(Categories(("10", "México"), ("11", "Deportes")), AllChannels);

        Assert.Equal(10, LiveFolders.Find(folders, "mexico", AllChannels));
        Assert.Equal(11, LiveFolders.Find(folders, " DEPORTES ", AllChannels));
        Assert.Equal(AllChannels, LiveFolders.Find(folders, "todos los canales", AllChannels));
        Assert.Null(LiveFolders.Find(folders, "Perú", AllChannels));
    }

    [Fact]
    public void A_channel_writes_a_strm_and_an_nfo_that_orders_and_hides_it()
    {
        var channel = new LiveChannelEntry("abc_123", "Canal Uno HD", "1", null);

        Assert.Equal("Canal Uno HD [portalito-abc_123]", LiveFiles.Stem(channel));
        Assert.Equal("http://srv/tv/abc_123\n", LiveFiles.Strm(channel, code => "http://srv/tv/" + code));
        var nfo = LiveFiles.Nfo(channel, "Colombia", new DateTime(2026, 12, 2, 11, 59, 0));
        Assert.Contains("<title>Canal Uno HD</title>", nfo);
        Assert.Contains("<dateadded>2026-12-02 11:59:00</dateadded>", nfo);
        Assert.Contains("<tag>portalito-siguiendo</tag>", nfo);
    }

    [Fact]
    public void Files_of_channels_no_longer_listed_are_stale_and_the_marker_stays()
    {
        var wanted = new HashSet<string> { "Uno [portalito-a]" };
        var files = new[]
        {
            "Uno [portalito-a].strm", "Uno [portalito-a].nfo", "Uno [portalito-a].jpg", "Uno [portalito-a]-thumb.jpg",
            "Dos [portalito-b].strm", "Dos [portalito-b]-thumb.jpg", "portalito-envivo-colombia.txt",
        };

        Assert.Equal(new[] { "Dos [portalito-b].strm", "Dos [portalito-b]-thumb.jpg" }, LiveFiles.Stale(files, wanted));
    }

    [Fact]
    public void The_permanent_live_url_verifies_and_is_not_interchangeable()
    {
        var signer = new ProxyUrlSigner("secret", "http://srv", TimeProvider.System);
        var url = signer.LivePlayUrl("abc_123");
        var signature = url[(url.IndexOf("s=", StringComparison.Ordinal) + 2)..];

        Assert.StartsWith("http://srv/Portalito/tv/abc_123.m3u8?s=", url);
        Assert.True(signer.VerifyLivePlay("abc_123", signature));
        Assert.False(signer.VerifyLivePlay("other", signature));
        Assert.False(signer.VerifyPlay("abc_123", string.Empty, signature));
    }

    [Fact]
    public void Channel_cards_are_wide_or_square_jpegs_with_or_without_a_logo()
    {
        using var logo = new SkiaSharp.SKBitmap(64, 64);
        using var data = SkiaSharp.SKImage.FromBitmap(logo).Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        foreach (var bytes in new[] { data.ToArray(), null, new byte[] { 1, 2, 3 } })
        {
            using var card = SkiaSharp.SKBitmap.Decode(Collage.CollageRenderer.RenderCard(bytes, "Canal Uno HD"));
            Assert.Equal(1280, card.Width);
            Assert.Equal(720, card.Height);
            using var square = SkiaSharp.SKBitmap.Decode(Collage.CollageRenderer.RenderCard(bytes, "Canal Uno HD", 800, 800));
            Assert.Equal(800, square.Height);
        }
    }
}
