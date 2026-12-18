using System.Text.Json;

namespace Vcns.VirtualCom.Bridge.Updates;

/// <summary>A published release, as GitHub's API describes it.</summary>
/// <param name="Version">From the tag: v1.0.3 is 1.0.3.</param>
internal sealed record ReleaseInfo(Version Version, string Tag, Uri Page, IReadOnlyList<ReleaseAsset> Assets)
{
    public ReleaseAsset? Find(string name) => Assets.FirstOrDefault(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Reads GitHub's description of a release. Null if it isn't one to offer: a draft, a pre-release, or a tag that
    /// isn't a version.
    /// </summary>
    public static ReleaseInfo? Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object
            || IsTrue(root, "draft") || IsTrue(root, "prerelease")
            || Text(root, "tag_name") is not { } tag || ParseVersion(tag) is not { } version
            || Text(root, "html_url") is not { } page || !Uri.TryCreate(page, UriKind.Absolute, out var pageUri))
            return null;

        var assets = new List<ReleaseAsset>();
        if (root.TryGetProperty("assets", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in list.EnumerateArray())
            {
                if (Text(asset, "name") is { } name
                    && Text(asset, "browser_download_url") is { } url && Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
                    && asset.TryGetProperty("size", out var size) && size.TryGetInt64(out var bytes))
                    assets.Add(new ReleaseAsset(name, uri, bytes));
            }
        }
        return new ReleaseInfo(version, tag, pageUri, assets);
    }

    /// <summary>"v1.0.3" or "1.0.3" as 1.0.3; null for anything else.</summary>
    public static Version? ParseVersion(string tag)
    {
        var text = tag.StartsWith('v') || tag.StartsWith('V') ? tag[1..] : tag;
        return Version.TryParse(text, out var version) && version.Build >= 0 && version.Revision < 0 ? version : null;
    }

    /// <summary>A program's version as releases number it: 1.0.2.28 (build 28) is release 1.0.2.</summary>
    public static Version ReleaseOf(Version version) => new(version.Major, version.Minor, Math.Max(version.Build, 0));

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool IsTrue(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
}

/// <summary>A file attached to a release.</summary>
internal sealed record ReleaseAsset(string Name, Uri Url, long Size);
