// SPDX-License-Identifier: MS-PL
// Copyright (c) 2026 VCNS Tech Ltd
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Vcns.VirtualCom;

/// <summary>Explains a driver install that failed because Windows doesn't trust the package's signing certificate.</summary>
internal static class DriverTrust
{
    /// <summary>CERT_E_UNTRUSTEDROOT: the package's signature ends in a root certificate this PC doesn't trust.</summary>
    public const int UntrustedRoot = unchecked((int)0x800B0109);

    public const string GuideUrl = "https://vcns.github.io/virtual-com/user-guide.html#test-certificate";

    /// <summary>What went wrong and how to fix it, for an install of <paramref name="infPath"/> that failed with <see cref="UntrustedRoot"/>.</summary>
    public static string UntrustedRootMessage(string infPath, X509Certificate2? signer)
    {
        var certificate = signer is null
            ? "the certificate the driver is signed with"
            : $"the certificate the driver is signed with, \"{signer.GetNameInfo(X509NameType.SimpleName, forIssuer: false)}\" (thumbprint {signer.Thumbprint})";
        return $"Installing the driver package {infPath} failed: Windows on this PC doesn't trust {certificate}. "
               + "An administrator needs to add that certificate to the Local Computer's Trusted Root Certification Authorities "
               + $"and Trusted Publishers stores. See \"Trust the test certificate\" in the user guide: {GuideUrl} (0x{UntrustedRoot:X8})";
    }

    /// <summary>The certificate that signed the catalog <paramref name="infPath"/> names, or null if it can't be read.</summary>
    public static X509Certificate2? ReadSigner(string infPath)
    {
        try
        {
            // CatalogFile, or CatalogFile.NTamd64 and the like, in the INF's [Version] section.
            var catalog = File.ReadLines(infPath)
                .Select(line => line.Split(';', 2)[0].Split('=', 2))
                .Where(parts => parts.Length == 2 && parts[0].Trim().StartsWith("CatalogFile", StringComparison.OrdinalIgnoreCase))
                .Select(parts => parts[1].Trim())
                .FirstOrDefault(name => name.Length > 0);
            if (catalog is null)
                return null;

            var path = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(infPath)) ?? "", catalog);
            // X509CertificateLoader, the suggested replacement, loads certificate files but can't read who signed a file.
#pragma warning disable SYSLIB0057
            using var signer = X509Certificate.CreateFromSignedFile(path);
#pragma warning restore SYSLIB0057
            return new X509Certificate2(signer);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or ArgumentException)
        {
            return null;
        }
    }
}
