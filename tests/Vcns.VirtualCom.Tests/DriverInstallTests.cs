// SPDX-License-Identifier: MS-PL
// Copyright (c) 2026 VCNS Tech Ltd
using System.Security.Principal;

namespace Vcns.VirtualCom.Tests;

/// <summary>
/// Runs only as administrator, with a port installed (VCOM_TEST_PORT) from the package in out\Release\package, as CI
/// and the build guide's test install do.
/// </summary>
public sealed class DriverInstallFactAttribute : FactAttribute
{
    public DriverInstallFactAttribute()
    {
        if (string.IsNullOrEmpty(PortTests.PortName))
            Skip = "Set VCOM_TEST_PORT to an installed virtual COM port (e.g. COM20).";
        else if (!new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator))
            Skip = "Installing the driver needs an elevated prompt.";
        else if (DriverInstallTests.InstalledPackage is null)
            Skip = @"There's no driver package in out\Release\package.";
    }
}

[Collection("port")] // it can restart the port's driver, so not while port tests run
public sealed class DriverInstallTests
{
    public static string? InstalledPackage
    {
        get
        {
            for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            {
                if (File.Exists(Path.Combine(directory.FullName, "Directory.Build.props")))
                {
                    var inf = Path.Combine(directory.FullName, "out", "Release", "package", "vcnsvcom.inf");
                    return File.Exists(inf) ? inf : null;
                }
            }
            return null;
        }
    }

    // Windows reports "no devices were updated" when the ports already have this driver. The installer, vcomctl and
    // the bridge install the package every time, so that must count as success.
    [DriverInstallFact]
    public void Installing_the_package_a_port_already_has_succeeds()
    {
        VirtualComDevices.InstallDriver(InstalledPackage!);
        VirtualComDevices.InstallDriver(InstalledPackage!);

        Assert.Contains(VirtualComDevices.List(), p => string.Equals(p.PortName, PortTests.PortName, StringComparison.OrdinalIgnoreCase));
    }
}
