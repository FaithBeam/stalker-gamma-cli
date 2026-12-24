using System.Text.RegularExpressions;

namespace Stalker.Gamma.ModList;

/// <summary>
/// Adds the file name and MD5 from ModDB to GAMMA's modpack_maker_list.txt. The lines are separated
/// by tabs: download link, instructions, author, name, addon page, file name, MD5.
/// </summary>
/// <param name="fetch">Gets a page's HTML, null when it doesn't exist</param>
public sealed partial class ModListBuilder(Func<string, CancellationToken, Task<string?>> fetch)
{
    // many lines are for the same addon
    private readonly Dictionary<string, AddonPage> _pagesById = [];

    /// <summary>
    /// The list's lines with the metadata added. Lines that aren't from ModDB stay as they are.
    /// </summary>
    /// <param name="onlyIds">Only return the lines with these download ids</param>
    /// <exception cref="ModListException">When any line's metadata can't be found</exception>
    public async Task<List<string>> BuildAsync(
        string list,
        IReadOnlySet<string>? onlyIds = null,
        CancellationToken ct = default
    )
    {
        var result = new List<string>();
        var problems = new List<string>();
        foreach (var line in list.TrimEnd('\r', '\n').Split('\n').Select(l => l.TrimEnd('\r')))
        {
            var id = DownloadId(line);
            if (onlyIds is not null && (id is null || !onlyIds.Contains(id)))
            {
                continue;
            }
            try
            {
                result.Add(id is null ? line : await AddMetadataAsync(line, id, ct));
            }
            catch (PageFormatException e)
            {
                problems.Add($"{e.Message}, for {line}");
            }
        }
        return problems.Count == 0
            ? result
            : throw new ModListException(
                $"{problems.Count} lines are incomplete\n{string.Join('\n', problems)}"
            );
    }

    /// <returns>The id in a line's ModDB download link, null when it isn't from ModDB</returns>
    public static string? DownloadId(string line) =>
        StartLinkRegex().Match(line) is { Success: true } match ? match.Groups[1].Value : null;

    private async Task<string> AddMetadataAsync(string line, string id, CancellationToken ct)
    {
        var columns = line.Split('\t');
        if (columns.Length < 4)
        {
            throw new PageFormatException("The line has too few columns");
        }
        // Cloudflare challenges ModDB's addresses that end with a slash
        var pageUrl = columns.ElementAtOrDefault(4)?.Trim().TrimEnd('/') ?? "";
        if (!_pagesById.TryGetValue(id, out var page))
        {
            page = await GetPageAsync(id, pageUrl, ct);
            _pagesById.Add(id, page);
        }
        return string.Join(
            '\t',
            columns[0].Trim(),
            columns[1].TrimEnd(),
            columns[2],
            columns[3],
            Address(pageUrl, page),
            page.Filename,
            page.Md5
        );
    }

    /// <summary>
    /// The address to show for the addon. Some lines download a placeholder from ModDB for an addon
    /// that's on GitHub, so their address stays. ModDB has its addons under two addresses, of which
    /// this uses the one with the mod.
    /// </summary>
    private static string Address(string listed, AddonPage page) =>
        listed.Length > 0 && !IsModDb(listed)
            ? listed
            : page.Url.Replace(
                $"{ModDb}addons/",
                $"{ModDb}mods/stalker-anomaly/addons/",
                StringComparison.Ordinal
            );

    private static bool IsModDb(string url) => url.StartsWith(ModDb, StringComparison.Ordinal);

    private const string ModDb = "https://www.moddb.com/";

    private async Task<AddonPage> GetPageAsync(string id, string pageUrl, CancellationToken ct)
    {
        if (IsModDb(pageUrl) && await fetch(pageUrl, ct) is { } listedPage)
        {
            var page = AddonPage.Parse(listedPage);
            if (page.DownloadId == id)
            {
                return page;
            }
        }

        // The list has another addon's page, one that's gone, or none. The download is what's installed, so use the
        // page of that instead.
        var startPage = await FetchExistingAsync($"{ModDb}addons/start/{id}", ct);
        var ownPage = AddonPage.Parse(
            await FetchExistingAsync(AddonPage.ParseCanonicalUrl(startPage), ct)
        );
        return ownPage.DownloadId == id
            ? ownPage
            : throw new PageFormatException(
                $"{ownPage.Url} is for the download {ownPage.DownloadId} instead of {id}"
            );
    }

    private async Task<string> FetchExistingAsync(string url, CancellationToken ct) =>
        await fetch(url, ct) ?? throw new PageFormatException($"{url} doesn't exist");

    [GeneratedRegex(@"^\s*https://www\.moddb\.com/addons/start/(\d+)")]
    private static partial Regex StartLinkRegex();
}

public class ModListException(string msg, Exception? inner = null) : Exception(msg, inner);
