using PhotoLibrary.Contracts.Assets;
using PhotoLibrary.Contracts.Trash;

namespace PhotoLibrary.UI.Timeline;

/// <summary>
/// Checks the file links of the server (<c>/api/v1/files/...</c>) before a page uses them, and keeps them as app-origin
/// links, that is, without a host:
/// <list type="bullet">
/// <item>Web app: the page comes from the server, so a short link goes to the server.</item>
/// <item>Phone app: the page is at <c>https://0.0.0.1/</c>, so the same short link goes to the APP. The app catches it and
/// fetches the file from the chosen server (<see cref="Connect.FileProxy"/>). The server's address is never in the link:
/// Android's WebView would block a plain-http picture in an https page. Because the address is not in the links, a new
/// address of the same server needs no change here.</item>
/// </list>
/// A link that names another host is never used: it is dropped, so no picture is asked from a place the person did not
/// choose. The part after the path (<c>?u=&amp;v=&amp;exp=&amp;sig=</c>) is kept letter for letter: the server's signature
/// covers it.
/// </summary>
public sealed class FileLinks
{
    /// <summary>The one instance: the rule has no settings.</summary>
    public static FileLinks Default { get; } = new();

    /// <summary>The summary with every link checked.</summary>
    public AssetSummary Complete(AssetSummary asset) =>
        asset with { Urls = new AssetUrls(Complete(asset.Urls.Small), Complete(asset.Urls.Preview), Complete(asset.Urls.Original) ?? "") };

    public AssetPageResponse Complete(AssetPageResponse page) =>
        page with { Items = [.. page.Items.Select(Complete)] };

    public TrashPageResponse Complete(TrashPageResponse page) =>
        page with { Items = [.. page.Items.Select(item => item with { Asset = Complete(item.Asset) })] };

    /// <summary>The link as it is when it is ours, or null when there is no link or it must not be used.</summary>
    public string? Complete(string? link)
    {
        // Only "/path" links are ours. "//host/path" (same scheme, other host), "http://host/path" and "/\host" are not.
        if (string.IsNullOrEmpty(link) || link[0] != '/' || (link.Length > 1 && link[1] is '/' or '\\'))
        {
            return null;
        }

        return link;
    }
}
