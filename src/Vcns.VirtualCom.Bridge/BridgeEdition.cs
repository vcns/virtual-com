namespace Vcns.VirtualCom.Bridge;

/// <summary>
/// The names, folders, defaults and wording that distinguish one branded build of the bridge from another, such as
/// NovaStar Proxy. Behaviour is the same in every edition.
/// </summary>
public sealed record BridgeEdition
{
    /// <summary>Shown in the tray, window titles and dialogs.</summary>
    public required string ProductName { get; init; }

    /// <summary>
    /// Folder under %APPDATA% (configuration) and %LOCALAPPDATA% (logs). Also names the single-instance lock, so two
    /// editions can run side by side. Changing it leaves existing users' settings behind.
    /// </summary>
    public required string DataFolderName { get; init; }

    /// <summary>Log files are named <c>&lt;prefix&gt;-YYYYMMDD.log</c>.</summary>
    public required string LogFilePrefix { get; init; }

    /// <summary>The application that opens the COM port, as written mid-sentence, e.g. "NovaLCT".</summary>
    public string SerialApplication { get; init; } = "your serial application";

    /// <summary>What sits at the TCP end of a profile, e.g. "controller".</summary>
    public string DeviceNoun { get; init; } = "device";

    /// <summary>Filled in for new profiles. Null leaves Target Port blank.</summary>
    public int? DefaultTargetPort { get; init; }

    /// <summary>Makes and models offered when typing in the Device column, alongside ones already used.</summary>
    public IReadOnlyList<string> DeviceSuggestions { get; init; } = [];

    /// <summary>A typical other client that may hold the device's only session, e.g. "Network Monitoring (polling) ". Null for none.</summary>
    public string? OtherClientExample { get; init; }

    /// <summary>Shown before each connection unless the user turns it off. Null for none.</summary>
    public ConnectReminder? ConnectReminder { get; init; }

    /// <summary>
    /// Server mode suggests this plus the COM number as each shared port's TCP port: with 4000, COM3 is shared on
    /// 4003, the numbering serial device servers commonly use.
    /// </summary>
    public int ServerPortBase { get; init; } = 4000;

    /// <summary>The edition's own paragraph at the top of the About tab: what it was made for. Null for none.</summary>
    public string? AboutText { get; init; }

    /// <summary>Links on the About tab, such as the documentation and source code.</summary>
    public IReadOnlyList<EditionLink> Links { get; init; } =
    [
        new("VCNS Virtual COM Bridge documentation", "https://vcns.github.io/virtual-com/bridge.html"),
        new("Source code and issues", "https://github.com/vcns/virtual-com"),
    ];

    /// <summary>Where newer releases are published, and how to recognise the edition's installer. Null: no update checks.</summary>
    public UpdateSource? Updates { get; init; }

    public static BridgeEdition Generic { get; } = new()
    {
        ProductName = "VCNS Virtual COM Bridge",
        DataFolderName = "VcnsVirtualComBridge",
        LogFilePrefix = "vcom-bridge",
        // installer\vcom.iss: the AppId, and the output file name.
        Updates = new UpdateSource("vcns/virtual-com", "vcom-setup-", "{66E9601D-73D1-478B-AC6E-1163C4E86CF9}_is1"),
    };

    internal string SerialApplicationAtStart => char.ToUpperInvariant(SerialApplication[0]) + SerialApplication[1..];

    /// <summary>Completes "Another client… holds the session": ", such as Network Monitoring (polling)," or nothing.</summary>
    internal string OtherClientClause => OtherClientExample is null ? "" : $", such as {OtherClientExample},";
}

/// <summary>A link shown on the About tab.</summary>
public sealed record EditionLink(string Text, string Url);

/// <summary>Where an edition's releases are published, and how its installer is named and registered.</summary>
/// <param name="Repository">The GitHub repository, "owner/name", whose latest release is checked.</param>
/// <param name="SetupPrefix">The installer's file name: this, the version, then ".exe", e.g. vcom-setup-1.0.3.exe.</param>
/// <param name="UninstallKey">
/// The installer's key under HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall, whose InstallLocation says
/// where it installed the program. Only that copy installs updates; others link to the release.
/// </param>
public sealed record UpdateSource(string Repository, string SetupPrefix, string UninstallKey);

/// <summary>
/// A reminder shown before a connection starts, and a follow-up after it ends. In <see cref="Text"/>, "{endpoint}" and
/// "{port}" are replaced with the profile's target and COM port.
/// </summary>
/// <param name="OptionLabel">The Settings check box that turns the reminder on or off.</param>
/// <param name="AfterDisconnect">Appended to the notification when a connection ends.</param>
public sealed record ConnectReminder(string OptionLabel, string Heading, string Text, string AfterDisconnect)
{
    internal string Format(string endpoint, string port) => Text.Replace("{endpoint}", endpoint).Replace("{port}", port);
}
