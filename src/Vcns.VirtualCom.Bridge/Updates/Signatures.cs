using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Vcns.VirtualCom.Bridge.Updates;

/// <summary>Checks a program's Authenticode signature.</summary>
internal static unsafe partial class Signatures
{
    private const int TrustNoSignature = unchecked((int)0x800B0100);
    private const int CertUntrustedRoot = unchecked((int)0x800B0109);

    private const uint WTD_UI_NONE = 2;
    private const uint WTD_REVOKE_NONE = 0;
    private const uint WTD_CHOICE_FILE = 1;
    private const uint WTD_STATEACTION_VERIFY = 1;
    private const uint WTD_STATEACTION_CLOSE = 2;

    private static readonly Guid GenericVerifyV2 = new("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");

    /// <summary>The certificate that signed <paramref name="path"/>, or null if it isn't signed.</summary>
    public static X509Certificate2? SignerOf(string path)
    {
        try
        {
            // X509CertificateLoader, the suggested replacement, loads certificate files but can't read who signed a file.
#pragma warning disable SYSLIB0057
            using var signer = X509Certificate.CreateFromSignedFile(path);
#pragma warning restore SYSLIB0057
            return new X509Certificate2(signer);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    /// <summary>
    /// Null if <paramref name="path"/> has an intact signature that Windows trusts, made with the certificate whose
    /// thumbprint is <paramref name="thumbprint"/>; otherwise what's wrong, as a sentence about "it".
    /// </summary>
    public static string? Problem(string path, string thumbprint)
    {
        var result = Verify(path);
        if (result != 0)
        {
            return result switch
            {
                TrustNoSignature => "It isn't signed.",
                CertUntrustedRoot => "Windows on this PC doesn't trust the certificate it's signed with.",
                _ => $"Its signature isn't valid: {new Win32Exception(result).Message.TrimEnd('.')} (0x{result:X8}).",
            };
        }
        using var signer = SignerOf(path);
        return signer is not null && signer.Thumbprint.Equals(thumbprint, StringComparison.OrdinalIgnoreCase)
            ? null
            : "It's signed with a different certificate from this program.";
    }

    /// <summary>WinVerifyTrust's verdict on the file: 0 if its signature is intact and trusted, otherwise why not.</summary>
    public static int Verify(string path)
    {
        fixed (char* filePath = path)
        {
            var file = new WINTRUST_FILE_INFO { cbStruct = (uint)sizeof(WINTRUST_FILE_INFO), pcwszFilePath = filePath };
            var data = new WINTRUST_DATA
            {
                cbStruct = (uint)sizeof(WINTRUST_DATA),
                dwUIChoice = WTD_UI_NONE,
                fdwRevocationChecks = WTD_REVOKE_NONE,
                dwUnionChoice = WTD_CHOICE_FILE,
                pFile = &file,
                dwStateAction = WTD_STATEACTION_VERIFY,
            };
            var action = GenericVerifyV2;
            var noWindow = new IntPtr(-1);
            var result = WinVerifyTrust(noWindow, ref action, ref data);
            data.dwStateAction = WTD_STATEACTION_CLOSE;
            WinVerifyTrust(noWindow, ref action, ref data);
            return result;
        }
    }

    [LibraryImport("wintrust.dll")]
    private static partial int WinVerifyTrust(IntPtr hwnd, ref Guid action, ref WINTRUST_DATA data);

    [StructLayout(LayoutKind.Sequential)]
    private struct WINTRUST_FILE_INFO
    {
        public uint cbStruct;
        public char* pcwszFilePath;
        public IntPtr hFile;
        public Guid* pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINTRUST_DATA
    {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData;
        public IntPtr pSIPClientData;
        public uint dwUIChoice;
        public uint fdwRevocationChecks;
        public uint dwUnionChoice;
        public WINTRUST_FILE_INFO* pFile;
        public uint dwStateAction;
        public IntPtr hWVTStateData;
        public IntPtr pwszURLReference;
        public uint dwProvFlags;
        public uint dwUIContext;
        public IntPtr pSignatureSettings;
    }
}
