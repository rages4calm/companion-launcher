using System.Text.Json;
using System.Text.RegularExpressions;

namespace Companion.Launcher.Updates;

/// <summary>Reads a GitHub releases document and picks the release to offer.</summary>
public static class UpdateFeed
{
    private static readonly Regex Hex64 = new("^[0-9a-fA-F]{64}$", RegexOptions.CultureInvariant);

    /// <summary>
    /// The highest-precedence non-draft release that carries <paramref name="platform"/>'s package.
    /// Pre-releases (GitHub's flag or a version suffix) count only when the source opts in.
    /// Tags that are not semantic versions are ignored.
    /// </summary>
    public static UpdateRelease? PickLatest(string feedJson, UpdateSource source, string platform) => PickLatest(feedJson, source, platform, out _);

    /// <summary>As <see cref="PickLatest(string, UpdateSource, string)"/>; <paramref name="published"/> counts the non-draft releases of any platform.</summary>
    public static UpdateRelease? PickLatest(string feedJson, UpdateSource source, string platform, out int published)
    {
        published = 0;
        JsonDocument document;
        try { document = JsonDocument.Parse(feedJson, new JsonDocumentOptions { MaxDepth = 32 }); }
        catch (JsonException error) { throw new UpdateException(Tr("The release list could not be read. Try again later."), error); }
        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Array) throw new UpdateException(Tr("The release list had an unexpected shape."));
            UpdateRelease? best = null;
            foreach (var release in document.RootElement.EnumerateArray())
            {
                if (release.ValueKind != JsonValueKind.Object || Bool(release, "draft")) continue;
                published++;
                var tag = Text(release, "tag_name");
                if (!SemanticVersion.TryParse(tag, out var version)) continue;
                var prerelease = Bool(release, "prerelease") || version.IsPrerelease;
                if (prerelease && !source.IncludePrereleases) continue;
                if (best is not null && !(version > best.Version)) continue;
                var expected = source.AssetNameFor(platform, version);
                if (expected is null) continue;
                UpdateAsset? package = null, checksum = null;
                if (release.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
                    foreach (var asset in assets.EnumerateArray())
                    {
                        if (asset.ValueKind != JsonValueKind.Object) continue;
                        var name = Text(asset, "name");
                        if (!Uri.TryCreate(Text(asset, "browser_download_url"), UriKind.Absolute, out var url)) continue;
                        var size = asset.TryGetProperty("size", out var sizeValue) && sizeValue.TryGetInt64(out var bytes) && bytes >= 0 ? bytes : 0;
                        var digest = Text(asset, "digest");
                        var sha = digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) && Hex64.IsMatch(digest[7..]) ? digest[7..].ToLowerInvariant() : null;
                        if (string.Equals(name, expected, StringComparison.Ordinal)) package = new(name, url, size, sha);
                        else if (string.Equals(name, expected + ".sha256", StringComparison.Ordinal)) checksum = new(name, url, size, sha);
                    }
                if (package is null) continue;
                Uri.TryCreate(Text(release, "html_url"), UriKind.Absolute, out var page);
                var title = Text(release, "name");
                best = new(version, tag, title.Length == 0 ? tag : title, PlainText(Text(release, "body")), package, checksum, page, prerelease);
            }
            return best;
        }
    }

    /// <summary>Reads <c>&lt;hex&gt;  name</c> / <c>&lt;hex&gt; *name</c> (sha256sum) or a bare hash.</summary>
    public static string ParseChecksumFile(string text, string assetName)
    {
        foreach (var line in text.Split('\n').Select(value => value.Trim()).Where(value => value.Length > 0))
        {
            var match = Regex.Match(line, @"^([0-9a-fA-F]{64})(?:\s+\*?(.+))?$", RegexOptions.CultureInvariant);
            if (match.Success && (!match.Groups[2].Success || match.Groups[2].Value.Trim() == assetName))
                return match.Groups[1].Value.ToLowerInvariant();
        }
        throw new UpdateException(Tr("The release's .sha256 file could not be read, so the download cannot be verified. Nothing was installed."));
    }

    /// <summary>Release notes are Markdown; show them as readable plain text.</summary>
    public static string PlainText(string markdown)
    {
        var text = (markdown ?? "").Replace("\r\n", "\n");
        if (text.Length > 64 * 1024) text = text[..(64 * 1024)] + "\n…";
        text = Regex.Replace(text, @"!\[([^\]]*)\]\([^)]*\)", "$1");
        text = Regex.Replace(text, @"\[([^\]]+)\]\(([^)\s]+)\)", "$1");
        text = Regex.Replace(text, @"(?m)^#{1,6}[ \t]+", "");
        text = Regex.Replace(text, @"(\*\*|__)(.+?)\1", "$2");
        text = Regex.Replace(text, @"(?m)^([ \t]*)[*+][ \t]+", "$1- ");
        text = text.Replace("`", "");
        text = Regex.Replace(text, @"<[^>\n]+>", "");
        text = Regex.Replace(text, @"\n{3,}", "\n\n");
        return text.Trim();
    }

    private static string Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    private static bool Bool(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
}
