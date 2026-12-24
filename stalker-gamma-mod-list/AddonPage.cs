using System.Text.RegularExpressions;
using HtmlAgilityPack;

namespace Stalker.Gamma.ModList;

/// <param name="Url">The page's own address, which the list can have a different one for</param>
/// <param name="DownloadId">The id in the page's download link</param>
public sealed partial record AddonPage(string Url, string DownloadId, string Filename, string Md5)
{
    /// <exception cref="PageFormatException">When something is missing from the page</exception>
    public static AddonPage Parse(string html)
    {
        var doc = new HtmlDocument();
        doc.LoadHtml(html);
        var url = Attribute(doc, "//meta[@property='og:url']", "content");
        var downloadId = doc
            .DocumentNode.SelectNodes("//a[@href]")
            ?.Select(a => StartLinkRegex().Match(a.GetAttributeValue("href", "")))
            .FirstOrDefault(m => m.Success)
            ?.Groups[1]
            .Value;
        var md5 = Value(doc, "MD5 Hash").ToLowerInvariant();
        if (!Md5Regex().IsMatch(md5))
        {
            throw new PageFormatException($"\"{md5}\" isn't an MD5");
        }
        return new AddonPage(
            url,
            downloadId ?? throw new PageFormatException("The page has no download link"),
            Value(doc, "Filename"),
            md5
        );
    }

    /// <summary>The addon's page, from the page its download link in the list opens</summary>
    /// <exception cref="PageFormatException">When the page doesn't say</exception>
    public static string ParseCanonicalUrl(string html)
    {
        var doc = new HtmlDocument();
        doc.LoadHtml(html);
        return Attribute(doc, "//link[@rel='canonical']", "href");
    }

    private static string Value(HtmlDocument doc, string title)
    {
        var row = doc
            .DocumentNode.SelectNodes("//div[contains(@class, 'tablemenu')]//h5")
            ?.FirstOrDefault(h => h.InnerText.Trim() == title);
        var value = HtmlEntity
            .DeEntitize(row?.SelectSingleNode("following-sibling::span")?.InnerText ?? "")
            .Trim();
        // it goes in a line of tab separated values
        return value.Length > 0 && value.IndexOfAny(['\t', '\r', '\n']) < 0
            ? value
            : throw new PageFormatException($"The page has no {title}");
    }

    private static string Attribute(HtmlDocument doc, string xpath, string name)
    {
        var value = HtmlEntity.DeEntitize(
            doc.DocumentNode.SelectSingleNode(xpath)?.GetAttributeValue(name, "") ?? ""
        );
        return Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Host == "www.moddb.com"
            ? value
            : throw new PageFormatException($"The page has no address in {xpath}");
    }

    [GeneratedRegex(@"^(?:https://www\.moddb\.com)?/(?:addons|downloads)/start/(\d+)")]
    private static partial Regex StartLinkRegex();

    [GeneratedRegex("^[0-9a-f]{32}$")]
    private static partial Regex Md5Regex();
}

public class PageFormatException(string msg) : Exception(msg);
