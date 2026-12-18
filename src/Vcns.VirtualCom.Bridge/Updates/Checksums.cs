namespace Vcns.VirtualCom.Bridge.Updates;

/// <summary>Reads SHA256SUMS.txt, as sha256sum writes it: "&lt;hash&gt; *&lt;file name&gt;" (or two spaces) per line.</summary>
internal static class Checksums
{
    /// <summary>The SHA-256 of <paramref name="fileName"/>, in lower-case hex, or null if it isn't listed.</summary>
    public static string? Find(string text, string fileName)
    {
        foreach (var line in text.Split('\n'))
        {
            var parts = line.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 2 || parts[0].Length != 64 || !parts[0].All(char.IsAsciiHexDigit))
                continue;
            var name = parts[1].Trim().TrimStart('*');
            if (name.Equals(fileName, StringComparison.OrdinalIgnoreCase))
                return parts[0].ToLowerInvariant();
        }
        return null;
    }
}
