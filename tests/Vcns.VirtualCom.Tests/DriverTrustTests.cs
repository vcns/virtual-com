// SPDX-License-Identifier: MS-PL
// Copyright (c) 2026 VCNS Tech Ltd
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Vcns.VirtualCom.Tests;

public sealed class DriverTrustTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("vcom-driver-trust-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void Message_names_the_signer_and_says_how_to_trust_it()
    {
        using var key = ECDsa.Create();
        using var signer = new CertificateRequest("CN=VCNS Virtual COM (CI test signing)", key, HashAlgorithmName.SHA256)
            .CreateSelfSigned(DateTimeOffset.Now, DateTimeOffset.Now.AddYears(1));

        var message = DriverTrust.UntrustedRootMessage(@"C:\package\vcnsvcom.inf", signer);

        Assert.Contains(@"C:\package\vcnsvcom.inf", message);
        Assert.Contains("\"VCNS Virtual COM (CI test signing)\"", message);
        Assert.Contains(signer.Thumbprint, message);
        Assert.Contains("Trusted Root Certification Authorities", message);
        Assert.Contains("Trusted Publishers", message);
        Assert.Contains(DriverTrust.GuideUrl, message);
        Assert.EndsWith("(0x800B0109)", message);
    }

    [Fact]
    public void Message_without_a_signer_still_says_how_to_trust_it()
    {
        var message = DriverTrust.UntrustedRootMessage("vcnsvcom.inf", signer: null);

        Assert.Contains("doesn't trust the certificate the driver is signed with.", message);
        Assert.Contains("Trusted Root Certification Authorities", message);
        Assert.Contains(DriverTrust.GuideUrl, message);
    }

    [Fact]
    public void Reads_the_signer_of_the_catalog_the_INF_names()
    {
        // Every Windows installation has Microsoft-signed catalogs in CatRoot. Installed drivers' catalogs (oemNN.cat)
        // are there too, signed by anyone, so pick one of Windows' own.
        var systemCatalog = new DirectoryInfo(Path.Combine(Environment.SystemDirectory, "CatRoot", "{F750E6C3-38EE-11D1-85E5-00C04FC295EE}"))
            .EnumerateFiles("Microsoft-Windows-*.cat")
            .OrderBy(f => f.Length)
            .First();
        systemCatalog.CopyTo(Path.Combine(_directory, "test.cat"));
        var inf = WriteInf("""
            ; CatalogFile = commented-out.cat
            [Version]
            Signature = "$WINDOWS NT$"
            CatalogFile.NTamd64 = test.cat ; 64-bit catalog
            """);

        using var signer = DriverTrust.ReadSigner(inf);

        Assert.NotNull(signer);
        Assert.Contains("Microsoft", signer.Subject);
    }

    [Fact]
    public void No_signer_when_the_INF_names_no_catalog()
    {
        var inf = WriteInf("""
            [Version]
            Signature = "$WINDOWS NT$"
            """);

        Assert.Null(DriverTrust.ReadSigner(inf));
    }

    [Fact]
    public void No_signer_when_the_catalog_is_missing()
    {
        var inf = WriteInf("""
            [Version]
            CatalogFile = missing.cat
            """);

        Assert.Null(DriverTrust.ReadSigner(inf));
    }

    [Fact]
    public void No_signer_when_the_catalog_is_not_signed()
    {
        File.WriteAllText(Path.Combine(_directory, "unsigned.cat"), "not a catalog");
        var inf = WriteInf("""
            [Version]
            CatalogFile = unsigned.cat
            """);

        Assert.Null(DriverTrust.ReadSigner(inf));
    }

    [Fact]
    public void No_signer_when_the_INF_is_missing() =>
        Assert.Null(DriverTrust.ReadSigner(Path.Combine(_directory, "missing.inf")));

    private string WriteInf(string text)
    {
        var path = Path.Combine(_directory, "test.inf");
        File.WriteAllText(path, text);
        return path;
    }
}
