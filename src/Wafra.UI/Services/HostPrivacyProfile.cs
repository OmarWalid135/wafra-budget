namespace Wafra.UI.Services;

/// <summary>Where this host keeps the ledger.</summary>
public enum DataStorageKind
{
    /// <summary>The app's private storage on the device (MAUI: SQLite in AppDataDirectory).</summary>
    AppStorage,
    /// <summary>The browser's storage for this site (Blazor WASM: localStorage).</summary>
    BrowserStorage,
}

/// <summary>How this host delivers reminders.</summary>
public enum ReminderKind
{
    None,
    /// <summary>Scheduled by the operating system on this device (local notifications).</summary>
    Local,
    /// <summary>Browser timers / Notification API while the site is open.</summary>
    Browser,
}

/// <summary>Which device class the "your phone's / computer's own backup" sentence refers to.</summary>
public enum DeviceBackupKind
{
    None,
    Phone,
    Computer,
}

/// <summary>
/// W67: the capabilities the privacy wording depends on, registered by each host (MauiProgram / Wafra.Web Program.cs),
/// so every sentence on the Your privacy screen is chosen by what this build actually does, not guessed from another
/// flag. Default (AddWafraUI) = <see cref="Web"/>.
/// </summary>
/// <param name="Storage">Where the ledger is stored.</param>
/// <param name="Reminders">How reminders are delivered.</param>
/// <param name="Ads">This build shows the Google AdMob banner (Android/iOS).</param>
/// <param name="PushAnnouncements">This build contains Firebase Cloud Messaging (news announcements, WAFRA_FCM).</param>
/// <param name="DeviceBackup">OS backups that can copy app data into the user's own account.</param>
/// <param name="UninstallErases">Uninstalling removes the app's data (true on Android, iOS and packaged Windows).</param>
public sealed record HostPrivacyProfile(
    DataStorageKind Storage,
    ReminderKind Reminders,
    bool Ads,
    bool PushAnnouncements,
    DeviceBackupKind DeviceBackup,
    bool UninstallErases)
{
    /// <summary>Blazor WASM PWA: browser storage, browser reminders, no ads, no push, no OS backup.</summary>
    public static readonly HostPrivacyProfile Web = new(DataStorageKind.BrowserStorage, ReminderKind.Browser, false, false, DeviceBackupKind.None, false);

    /// <summary>Android / iOS app.</summary>
    public static HostPrivacyProfile Phone(bool pushAnnouncements) =>
        new(DataStorageKind.AppStorage, ReminderKind.Local, true, pushAnnouncements, DeviceBackupKind.Phone, true);

    /// <summary>Windows / Mac Catalyst app (not shipped to stores today): no ads, no reminders, no push.</summary>
    public static readonly HostPrivacyProfile Desktop = new(DataStorageKind.AppStorage, ReminderKind.None, false, false, DeviceBackupKind.Computer, false);

    public bool IsWeb => Storage == DataStorageKind.BrowserStorage;
}
