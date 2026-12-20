using System.Security;
using Microsoft.Win32;

namespace Vcns.VirtualCom.Bridge.Updates;

/// <summary>Where the edition's installer put the program. Only that copy installs updates.</summary>
internal static class Installation
{
    /// <summary>The folder the installer recorded, or null if the edition isn't installed.</summary>
    public static string? InstalledFolder(UpdateSource source)
    {
        try
        {
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = machine.OpenSubKey($@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{source.UninstallKey}");
            return key?.GetValue("InstallLocation") is string { Length: > 0 } folder ? folder : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            return null;
        }
    }

    /// <summary>True if <paramref name="program"/> is in <paramref name="folder"/> itself, not a subfolder.</summary>
    public static bool IsIn(string program, string? folder) =>
        folder is not null
        && string.Equals(Path.GetDirectoryName(Path.GetFullPath(program)), Path.GetFullPath(folder).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
}
