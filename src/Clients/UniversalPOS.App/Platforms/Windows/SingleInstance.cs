using System.Runtime.InteropServices;
using UniversalPOS.App.Services;

namespace UniversalPOS.App.WinUI;

/// <summary>
/// One running copy per Windows user, also across the installed app and a development build, because both use the same
/// data and the same cloud sign-in. MAUI reads SecureStorage once at start on unpackaged Windows, so a second copy keeps
/// an old sign-in; using it makes the server end the sign-in of both.
/// </summary>
internal static class SingleInstance
{
    private const string Name = AppEdition.WindowsInstanceName;

    /// <summary>Time for a copy that is just closing (update, restore) to finish.</summary>
    private static readonly TimeSpan ClosingTime = TimeSpan.FromSeconds(5);

    /// <summary>Held until the process ends; Windows releases it then, also after a crash.</summary>
    private static Mutex? s_running;

    /// <summary>Returns when this is the only copy; otherwise says so and ends this process.</summary>
    public static void EnsureOrExit()
    {
        s_running = new Mutex(false, Name);
        bool alone;
        try
        {
            alone = s_running.WaitOne(ClosingTime);
        }
        catch (AbandonedMutexException)
        {
            alone = true; // the last copy crashed; this one takes over
        }

        if (!alone)
        {
            const uint informationInFront = 0x40 | 0x10000;
            _ = MessageBox(IntPtr.Zero, AppEdition.ProductName + " is already open. Use the window that is open, or close it first.",
                AppEdition.ProductName, informationInFront);
            Environment.Exit(0);
        }
    }

    [DllImport("user32.dll", EntryPoint = "MessageBoxW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int MessageBox(IntPtr owner, string text, string caption, uint type);
}
