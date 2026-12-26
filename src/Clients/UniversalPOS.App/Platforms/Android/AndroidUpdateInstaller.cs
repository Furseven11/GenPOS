using Android.Content;
using UniversalPOS.App.Services;
using UniversalPOS.App.Services.Updates;

namespace UniversalPOS.App.Platforms;

/// <summary>
/// Hands the verified APK to Android's package installer, which asks the user to confirm. Android also checks that the
/// APK is signed with the same key as the installed app, so only our own releases can update it.
/// </summary>
public sealed class AndroidUpdateInstaller : IUpdateInstaller
{
    private const string ApkMime = "application/vnd.android.package-archive";

    public async Task<(bool Started, string? Message)> InstallAsync(string path)
    {
        var context = Android.App.Application.Context;
        if (OperatingSystem.IsAndroidVersionAtLeast(26) && context.PackageManager?.CanRequestPackageInstalls() == false)
        {
            // First update on this device: the user allows "Install unknown apps" for TindahanMate POS once.
            var settings = new Intent(Android.Provider.Settings.ActionManageUnknownAppSources,
                Android.Net.Uri.Parse("package:" + context.PackageName));
            settings.AddFlags(ActivityFlags.NewTask);
            context.StartActivity(settings);
            return (false, $"Turn on \"Allow from this source\" for {AppEdition.ProductName}, come back, and tap Install update again. " +
                           "This is needed only once.");
        }

        await Launcher.Default.OpenAsync(new OpenFileRequest($"Install {AppEdition.ProductName} update", new ReadOnlyFile(path, ApkMime)));
        return (true, null);
    }
}
