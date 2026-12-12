using DevicePlatform = UniversalPOS.Domain.Devices.DevicePlatform;
using MauiDevicePlatform = Microsoft.Maui.Devices.DevicePlatform;

namespace UniversalPOS.App.Services.Ui;

/// <summary>Shell navigation and alerts, always on the UI thread.</summary>
public sealed class ShellNavigator : INavigator
{
    public Task GoToAsync(string route, IDictionary<string, object>? parameters = null) =>
        MainThread.InvokeOnMainThreadAsync(() => parameters is null
            ? Shell.Current.GoToAsync(route)
            : Shell.Current.GoToAsync(route, parameters));

    public Task BackAsync() => MainThread.InvokeOnMainThreadAsync(() => Shell.Current.GoToAsync(".."));

    public Task<bool> ConfirmAsync(string title, string message, string accept = "Yes", string cancel = "No") =>
        MainThread.InvokeOnMainThreadAsync(() => Shell.Current.DisplayAlertAsync(title, message, accept, cancel));

    public Task AlertAsync(string title, string message) =>
        MainThread.InvokeOnMainThreadAsync(() => Shell.Current.DisplayAlertAsync(title, message, "OK"));
}

public sealed class MainThreadDispatcher : IUiDispatcher
{
    public void Post(Action action) => MainThread.BeginInvokeOnMainThread(action);
}

public sealed class MauiAppEnvironment : IAppEnvironment
{
    public string DeviceName => DeviceInfo.Current.Name is { Length: > 0 } name ? name : DeviceInfo.Current.Model;

    public DevicePlatform Platform => DeviceInfo.Current.Platform == MauiDevicePlatform.WinUI
        ? DevicePlatform.Windows
        : DevicePlatform.Android;

    public string AppVersion => AppInfo.Current.VersionString;
}
