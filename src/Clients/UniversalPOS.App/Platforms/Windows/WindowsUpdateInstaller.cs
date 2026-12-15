using System.Diagnostics;
using UniversalPOS.App.Services.Updates;

namespace UniversalPOS.App.Platforms;

/// <summary>
/// Runs the downloaded TindahanMate POS setup silently (Inno Setup) and closes the app so its files can be replaced.
/// The setup keeps the install folder and data, and starts the app again when it finishes (build/windows/TindahanMatePOS.iss).
/// </summary>
public sealed class WindowsUpdateInstaller : IUpdateInstaller
{
    public Task<(bool Started, string? Message)> InstallAsync(string path)
    {
        Process.Start(new ProcessStartInfo(path)
        {
            UseShellExecute = true,
            Arguments = "/SILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS",
        });
        Microsoft.Maui.Controls.Application.Current?.Quit();
        return Task.FromResult<(bool, string?)>((true, null));
    }
}
