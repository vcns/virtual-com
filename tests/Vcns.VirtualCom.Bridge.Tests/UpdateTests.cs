using System.Net;
using System.Security.Cryptography;
using Vcns.VirtualCom.Bridge.Updates;

namespace Vcns.VirtualCom.Bridge.Tests;

public sealed class UpdateTests : IDisposable
{
    private static readonly UpdateSource Source = new("vcns/virtual-com", "vcom-setup-", "{TEST}_is1");
    private const string LatestUrl = "https://api.github.com/repos/vcns/virtual-com/releases/latest";

    // Signed by Microsoft with an embedded signature, on every PC these tests run on.
    private static readonly string SignedFile = Path.Combine(Path.GetDirectoryName(typeof(object).Assembly.Location)!, "coreclr.dll");

    private readonly string _directory = Directory.CreateTempSubdirectory("vcom-update-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void Reads_a_release()
    {
        var release = ReleaseInfo.Parse(ReleaseJson("v1.0.3"));

        Assert.NotNull(release);
        Assert.Equal(new Version(1, 0, 3), release.Version);
        Assert.Equal("v1.0.3", release.Tag);
        Assert.Equal("https://github.com/vcns/virtual-com/releases/tag/v1.0.3", release.Page.AbsoluteUri);
        Assert.Equal(["vcom-setup-1.0.3.exe", "SHA256SUMS.txt"], release.Assets.Select(a => a.Name));
        Assert.Equal(1234, release.Find("VCOM-SETUP-1.0.3.EXE")!.Size);
    }

    [Theory]
    [InlineData("""{"tag_name": "v1.0.3", "html_url": "https://example.com/", "draft": true}""")]
    [InlineData("""{"tag_name": "v1.0.3", "html_url": "https://example.com/", "prerelease": true}""")]
    [InlineData("""{"tag_name": "nightly", "html_url": "https://example.com/"}""")]
    [InlineData("""{"tag_name": "v1.0.3"}""")]
    [InlineData("[]")]
    public void Ignores_what_isnt_a_release_to_offer(string json) => Assert.Null(ReleaseInfo.Parse(json));

    [Fact]
    public void Ignores_assets_not_served_over_HTTPS()
    {
        var release = ReleaseInfo.Parse("""
            {"tag_name": "v1.0.3", "html_url": "https://example.com/",
             "assets": [{"name": "a.exe", "browser_download_url": "http://example.com/a.exe", "size": 1}]}
            """);

        Assert.Empty(release!.Assets);
    }

    [Theory]
    [InlineData("v1.0.3", "1.0.3")]
    [InlineData("V2.10.0", "2.10.0")]
    [InlineData("1.0.3", "1.0.3")]
    [InlineData("v1.0", null)]
    [InlineData("v1.0.3.4", null)]
    [InlineData("latest", null)]
    public void Reads_versions_from_tags(string tag, string? expected) =>
        Assert.Equal(expected is null ? null : Version.Parse(expected), ReleaseInfo.ParseVersion(tag));

    [Fact]
    public void A_build_number_is_the_same_release() =>
        Assert.Equal(new Version(1, 0, 2), ReleaseInfo.ReleaseOf(new Version(1, 0, 2, 28)));

    [Fact]
    public void Finds_a_file_in_SHA256SUMS()
    {
        var a = new string('a', 64);
        var b = new string('B', 64);
        var text = $"{a} *vcom-setup-1.0.3.exe\r\n{b}  vcomctl.exe\nnot a line\n";

        Assert.Equal(a, Checksums.Find(text, "VCOM-SETUP-1.0.3.exe"));
        Assert.Equal(b.ToLowerInvariant(), Checksums.Find(text, "vcomctl.exe"));
        Assert.Null(Checksums.Find(text, "vcombridge.exe"));
    }

    [Theory]
    [InlineData(@"C:\Program Files\VCNS\virtual-com\vcombridge.exe", @"C:\Program Files\VCNS\virtual-com\", true)]
    [InlineData(@"c:\program files\vcns\virtual-com\vcombridge.exe", @"C:\Program Files\VCNS\virtual-com", true)]
    [InlineData(@"C:\Program Files\VCNS\virtual-com\driver\vcombridge.exe", @"C:\Program Files\VCNS\virtual-com\", false)]
    [InlineData(@"C:\temp\vcom\vcombridge.exe", @"C:\Program Files\VCNS\virtual-com\", false)]
    [InlineData(@"C:\temp\vcom\vcombridge.exe", null, false)]
    public void Only_the_installed_copy_installs_updates(string program, string? folder, bool expected) =>
        Assert.Equal(expected, Installation.IsIn(program, folder));

    [Fact]
    public void Accepts_an_intact_trusted_signature_from_the_expected_certificate()
    {
        using var signer = Signatures.SignerOf(SignedFile);

        Assert.NotNull(signer);
        Assert.Equal(0, Signatures.Verify(SignedFile));
        Assert.Null(Signatures.Problem(SignedFile, signer.Thumbprint));
    }

    [Fact]
    public void Rejects_a_signature_from_another_certificate() =>
        Assert.Equal("It's signed with a different certificate from this program.", Signatures.Problem(SignedFile, new string('0', 40)));

    [Fact]
    public void Rejects_an_unsigned_file()
    {
        // This test assembly: a program file nobody signed.
        var file = typeof(UpdateTests).Assembly.Location;

        Assert.Null(Signatures.SignerOf(file));
        Assert.Equal("It isn't signed.", Signatures.Problem(file, new string('0', 40)));
    }

    [Fact]
    public void Rejects_a_signed_file_that_was_changed()
    {
        using var signer = Signatures.SignerOf(SignedFile);
        var file = Path.Combine(_directory, "changed.dll");
        var bytes = File.ReadAllBytes(SignedFile);
        bytes[bytes.Length / 2] ^= 0xFF;
        File.WriteAllBytes(file, bytes);

        Assert.StartsWith("Its signature isn't valid:", Signatures.Problem(file, signer!.Thumbprint));
    }

    [Fact]
    public async Task Finds_a_newer_release()
    {
        var checker = Checker(new() { [LatestUrl] = () => Ok(ReleaseJson("v1.0.3")) });

        Assert.Equal(new Version(1, 0, 3), (await checker.FindNewerAsync(new Version(1, 0, 2, 28), default))!.Version);
        Assert.Null(await checker.FindNewerAsync(new Version(1, 0, 3, 30), default));
        Assert.Null(await checker.FindNewerAsync(new Version(1, 1, 0), default));
    }

    [Fact]
    public async Task No_releases_yet_means_no_update()
    {
        var checker = Checker(new() { [LatestUrl] = () => new HttpResponseMessage(HttpStatusCode.NotFound) });

        Assert.Null(await checker.FindNewerAsync(new Version(1, 0, 2), default));
    }

    [Fact]
    public async Task Says_when_GitHub_fails()
    {
        var checker = Checker(new() { [LatestUrl] = () => new HttpResponseMessage(HttpStatusCode.Forbidden) });

        var error = await Assert.ThrowsAsync<UpdateException>(() => checker.FindNewerAsync(new Version(1, 0, 2), default));
        Assert.StartsWith("GitHub answered 403", error.Message);
    }

    [Fact]
    public async Task Downloads_an_installer_that_passes_every_check_and_holds_it_open()
    {
        using var signer = Signatures.SignerOf(SignedFile);
        var setup = File.ReadAllBytes(SignedFile);
        var (checker, release) = ReleaseServing(setup, Hash(setup));

        using var installer = await checker.DownloadAsync(release, _directory, signer!.Thumbprint, default);

        Assert.Equal(setup, File.ReadAllBytes(installer.Path));
        Assert.Throws<IOException>(() => File.OpenWrite(installer.Path).Dispose());
    }

    [Fact]
    public async Task Refuses_an_installer_that_doesnt_match_its_checksum()
    {
        using var signer = Signatures.SignerOf(SignedFile);
        var (checker, release) = ReleaseServing(File.ReadAllBytes(SignedFile), new string('0', 64));

        var error = await Assert.ThrowsAsync<UpdateException>(() => checker.DownloadAsync(release, _directory, signer!.Thumbprint, default));
        Assert.Contains("doesn't match its checksum", error.Message);
    }

    [Fact]
    public async Task Refuses_an_installer_signed_by_someone_else()
    {
        var setup = File.ReadAllBytes(SignedFile);
        var (checker, release) = ReleaseServing(setup, Hash(setup));

        var error = await Assert.ThrowsAsync<UpdateException>(() => checker.DownloadAsync(release, _directory, new string('0', 40), default));
        Assert.Equal("vcom-setup-1.0.3.exe wasn't run. It's signed with a different certificate from this program.", error.Message);
    }

    [Fact]
    public async Task Refuses_a_release_without_an_installer()
    {
        var release = ReleaseInfo.Parse("""{"tag_name": "v1.0.3", "html_url": "https://example.com/", "assets": []}""")!;

        var error = await Assert.ThrowsAsync<UpdateException>(() => Checker(new()).DownloadAsync(release, _directory, "", default));
        Assert.Equal("Release v1.0.3 has no installer (vcom-setup-1.0.3.exe).", error.Message);
    }

    private (UpdateChecker Checker, ReleaseInfo Release) ReleaseServing(byte[] setup, string hash)
    {
        var release = ReleaseInfo.Parse(ReleaseJson("v1.0.3", setup.Length))!;
        var checker = Checker(new()
        {
            [release.Find("SHA256SUMS.txt")!.Url.AbsoluteUri] = () => Ok($"{hash} *vcom-setup-1.0.3.exe\n"),
            [release.Find("vcom-setup-1.0.3.exe")!.Url.AbsoluteUri] = () => new HttpResponseMessage { Content = new ByteArrayContent(setup) },
        });
        return (checker, release);
    }

    private static UpdateChecker Checker(Dictionary<string, Func<HttpResponseMessage>> responses) =>
        new(new HttpClient(new FakeServer(responses)), Source);

    private static HttpResponseMessage Ok(string text) => new() { Content = new StringContent(text) };

    private static string Hash(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

    private static string ReleaseJson(string tag, long setupSize = 1234) => $$"""
        {
          "tag_name": "{{tag}}",
          "html_url": "https://github.com/vcns/virtual-com/releases/tag/{{tag}}",
          "draft": false,
          "prerelease": false,
          "assets": [
            {"name": "vcom-setup-1.0.3.exe", "browser_download_url": "https://github.com/vcns/virtual-com/releases/download/{{tag}}/vcom-setup-1.0.3.exe", "size": {{setupSize}}},
            {"name": "SHA256SUMS.txt", "browser_download_url": "https://github.com/vcns/virtual-com/releases/download/{{tag}}/SHA256SUMS.txt", "size": 440}
          ]
        }
        """;

    private sealed class FakeServer(Dictionary<string, Func<HttpResponseMessage>> responses) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responses.TryGetValue(request.RequestUri!.AbsoluteUri, out var respond)
                ? respond()
                : new HttpResponseMessage(HttpStatusCode.NotFound));
    }
}
