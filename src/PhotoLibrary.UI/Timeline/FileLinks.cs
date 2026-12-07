using PhotoLibrary.Contracts.Assets;
using PhotoLibrary.Contracts.Trash;

namespace PhotoLibrary.UI.Timeline;

/// <summary>
/// Makes the file links of the server (<c>/api/v1/files/...</c>) work where the page runs.
/// <list type="bullet">
/// <item>Web app: the page comes from the server, so a short link works as it is. Links stay short.</item>
/// <item>Phone app: the page is at <c>https://0.0.0.1/</c>, so a short link would go to the app itself. The
/// address of the chosen server is put in front: <c>http://192.168.1.20:5080/api/v1/files/...</c>.</item>
/// </list>
/// The address is read again for every answer, so a changed address of the same server is used at once.
/// A link that already names another host is never used: it is dropped, so no picture is asked from a place the
/// person did not choose. The part after the path (<c>?u=&amp;v=&amp;exp=&amp;sig=</c>) is kept letter for letter: the
/// server's signature covers it.
/// </summary>
/// <param name="serverAddress">The chosen server's address, or null (web app) to keep the links short.</param>
public sealed class FileLinks(Func<Uri?> serverAddress)
{
    /// <summary>The web app: links stay short.</summary>
    public static FileLinks Relative { get; } = new(() => null);

    /// <summary>The summary with every link made ready for this page.</summary>
    public AssetSummary Complete(AssetSummary asset) =>
        asset with { Urls = new AssetUrls(Complete(asset.Urls.Small), Complete(asset.Urls.Preview), Complete(asset.Urls.Original) ?? "") };

    public AssetPageResponse Complete(AssetPageResponse page) =>
        page with { Items = [.. page.Items.Select(Complete)] };

    public TrashPageResponse Complete(TrashPageResponse page) =>
        page with { Items = [.. page.Items.Select(item => item with { Asset = Complete(item.Asset) })] };

    /// <summary>One link made ready, or null when there is no link or it must not be used.</summary>
    public string? Complete(string? link)
    {
        // Only "/path" links are ours. "//host/path" (same scheme, other host), "http://host/path" and "/\host" are not.
        if (string.IsNullOrEmpty(link) || link[0] != '/' || (link.Length > 1 && link[1] is '/' or '\\'))
        {
            return null;
        }

        var address = serverAddress();
        if (address is null)
        {
            return link;
        }

        // Plain text, not Uri: a Uri would write the query again in its own way, and the signature would not fit.
        var full = address.GetLeftPart(UriPartial.Authority) + link;
        return Uri.TryCreate(full, UriKind.Absolute, out var parsed)
            && parsed.GetLeftPart(UriPartial.Authority) == address.GetLeftPart(UriPartial.Authority)
                ? full
                : null;
    }
}
