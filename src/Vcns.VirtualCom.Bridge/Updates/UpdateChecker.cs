using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace Vcns.VirtualCom.Bridge.Updates;

/// <summary>A problem with an update, worded for the user.</summary>
internal sealed class UpdateException(string message) : Exception(message);

/// <summary>
/// An installer that has been downloaded and checked. It's held open, so nothing can change it before it runs;
/// dispose of this once the installer has finished.
/// </summary>
internal sealed class VerifiedInstaller(string path, FileStream hold) : IDisposable
{
    public string Path { get; } = path;

    public void Dispose() => hold.Dispose();
}

/// <summary>Finds newer releases on GitHub, and downloads and checks their installer.</summary>
internal sealed class UpdateChecker(HttpClient http, UpdateSource source)
{
    public const string ChecksumsName = "SHA256SUMS.txt";

    private const long MaxChecksumsSize = 64 * 1024;
    private const long MaxInstallerSize = 512L * 1024 * 1024;

    /// <summary>The latest release, if it's newer than <paramref name="current"/>; otherwise null.</summary>
    public async Task<ReleaseInfo?> FindNewerAsync(Version current, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{source.Repository}/releases/latest");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        using var response = await http.SendAsync(request, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null; // Nothing has been published yet.
        if (!response.IsSuccessStatusCode)
            throw new UpdateException($"GitHub answered {(int)response.StatusCode} ({response.ReasonPhrase}).");
        var release = ReleaseInfo.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return release is not null && release.Version > ReleaseInfo.ReleaseOf(current) ? release : null;
    }

    public string SetupName(ReleaseInfo release) => $"{source.SetupPrefix}{release.Version.ToString(3)}.exe";

    /// <summary>
    /// Downloads the release's installer into <paramref name="directory"/>, then checks it against the release's
    /// checksums and that its signature is intact, trusted, and made with the certificate whose thumbprint is
    /// <paramref name="signerThumbprint"/>: normally the one that signed this program.
    /// </summary>
    /// <exception cref="UpdateException">The release lacks a file, or the installer failed a check.</exception>
    /// <exception cref="HttpRequestException">Downloading failed.</exception>
    public async Task<VerifiedInstaller> DownloadAsync(ReleaseInfo release, string directory, string signerThumbprint, CancellationToken cancellationToken)
    {
        var setupName = SetupName(release);
        var setup = release.Find(setupName) ?? throw new UpdateException($"Release {release.Tag} has no installer ({setupName}).");
        var sums = release.Find(ChecksumsName) ?? throw new UpdateException($"Release {release.Tag} has no {ChecksumsName}.");
        if (sums.Size > MaxChecksumsSize || setup.Size > MaxInstallerSize)
            throw new UpdateException($"Release {release.Tag}'s files are larger than expected.");

        var expected = Checksums.Find(await Download(sums), setup.Name)
            ?? throw new UpdateException($"{ChecksumsName} in release {release.Tag} doesn't list {setup.Name}.");

        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, setup.Name);
        using (var response = await http.GetAsync(setup.Url, HttpCompletionOption.ResponseHeadersRead, cancellationToken))
        {
            if (!response.IsSuccessStatusCode)
                throw new UpdateException($"Downloading {setup.Name} failed: GitHub answered {(int)response.StatusCode} ({response.ReasonPhrase}).");
            await using var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
            await using var body = await response.Content.ReadAsStreamAsync(cancellationToken);
            await CopyAtMostAsync(body, file, MaxInstallerSize, cancellationToken);
        }

        var hold = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            var actual = Convert.ToHexStringLower(await SHA256.HashDataAsync(hold, cancellationToken));
            if (actual != expected)
                throw new UpdateException($"{setup.Name} doesn't match its checksum in {ChecksumsName}, so it may be damaged or altered. It wasn't run.");
            if (Signatures.Problem(path, signerThumbprint) is { } problem)
                throw new UpdateException($"{setup.Name} wasn't run. {problem}");
            return new VerifiedInstaller(path, hold);
        }
        catch
        {
            hold.Dispose();
            throw;
        }

        async Task<string> Download(ReleaseAsset asset)
        {
            using var response = await http.GetAsync(asset.Url, cancellationToken);
            if (!response.IsSuccessStatusCode)
                throw new UpdateException($"Downloading {asset.Name} failed: GitHub answered {(int)response.StatusCode} ({response.ReasonPhrase}).");
            return await response.Content.ReadAsStringAsync(cancellationToken);
        }
    }

    private static async Task CopyAtMostAsync(Stream from, Stream to, long limit, CancellationToken cancellationToken)
    {
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = await from.ReadAsync(buffer, cancellationToken)) > 0)
        {
            total += read;
            if (total > limit)
                throw new UpdateException("The installer is larger than expected.");
            await to.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }
    }
}
