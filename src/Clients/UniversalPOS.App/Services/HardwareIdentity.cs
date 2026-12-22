using System.Security.Cryptography;
using System.Text;
using UniversalPOS.Application.Abstractions.Devices;

namespace UniversalPOS.App.Services;

/// <summary>
/// The machine's own id, hashed, so one device can't take the free trial twice (docs/SPRINT-11.md §4). Android: the app's
/// ANDROID_ID (survives a reinstall). Windows: MachineGuid. The id itself never leaves the device.
/// </summary>
public sealed class HardwareIdentity : IHardwareIdentity
{
    public string? Hash { get; } = Read() is { Length: > 0 } id
        ? Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("upos-hardware-v1\n" + id)))
        : null;

    private static string? Read()
    {
#if ANDROID
        return global::Android.Provider.Settings.Secure.GetString(global::Android.App.Application.Context.ContentResolver, global::Android.Provider.Settings.Secure.AndroidId);
#elif WINDOWS
        try
        {
            using var key = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryView.Registry64)
                .OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
            return key?.GetValue("MachineGuid") as string;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
#else
        return null;
#endif
    }
}
