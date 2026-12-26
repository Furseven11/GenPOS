namespace UniversalPOS.App.Services;

/// <summary>
/// Which app this build is: the live app, or the Beta app that is installed next to it (docs/BETA.md, built with
/// <c>-p:Beta=true</c>). Every name that Windows shares between apps is here, so the two never meet each other's data.
/// The live names must never change: installed apps find their data, key and backups by them.
/// </summary>
public static class AppEdition
{
#if BETA
    public static bool IsBeta => true;
    public const string ProductName = "TindahanMate Beta";
    public const string WindowsInstanceName = @"Local\com.universalpos.app.beta";
    public const string WindowsDeviceKeyName = "UniversalPOS.Beta.DeviceIdentity.v1";
    public const string WindowsBackupFolderName = "TindahanMate Beta Backups";
    public const string CrashLogFolderName = "UniversalPOS.Beta";

    /// <summary>The port a till answers kiosks on (docs/SPRINT-19.md). Both apps can be tills on one PC.</summary>
    public const string SelfOrderPort = "5191";
#else
    public static bool IsBeta => false;
    public const string ProductName = "TindahanMate POS";
    public const string WindowsInstanceName = @"Local\com.universalpos.app";
    public const string WindowsDeviceKeyName = "UniversalPOS.DeviceIdentity.v1";
    public const string WindowsBackupFolderName = "TindahanMate Backups";
    public const string CrashLogFolderName = "UniversalPOS";
    public const string SelfOrderPort = "5190";
#endif
}
