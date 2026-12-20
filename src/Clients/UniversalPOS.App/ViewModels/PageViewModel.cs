using CommunityToolkit.Mvvm.ComponentModel;
using UniversalPOS.App.Services.Ui;

namespace UniversalPOS.App.ViewModels;

/// <summary>Busy flag, error/info messages and a command helper shared by the screens.</summary>
public abstract partial class PageViewModel(CommandRunner runner) : ObservableObject
{
    /// <summary>After this long a running command shows "This is taking longer than usual".</summary>
    public static readonly TimeSpan SlowAfter = TimeSpan.FromSeconds(5);

    protected CommandRunner Runner { get; } = runner;

    /// <summary>Toasts for results and dialogs for decisions (one look on every screen).</summary>
    protected INotifier Notify => Runner.Notifier;

    /// <summary>True when the running command has passed <see cref="SlowAfter"/>; the app frame then says so.</summary>
    [ObservableProperty]
    public partial bool IsSlow { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? ErrorMessage { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasInfo))]
    public partial string? InfoMessage { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotBusy))]
    public partial bool IsBusy { get; set; }

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    public bool HasInfo => !string.IsNullOrEmpty(InfoMessage);

    public bool IsNotBusy => !IsBusy;

    /// <summary>Runs a command with the busy flag set. Returns true on success; on failure shows the message.</summary>
    protected async Task<bool> RunAsync(Func<IServiceProvider, Guid?, Task> command)
    {
        if (IsBusy)
        {
            return false;
        }

        ErrorMessage = null;
        InfoMessage = null;
        using var slow = BeginBusy();
        ErrorMessage = await Runner.RunAsync(command);
        return ErrorMessage is null;
    }

    /// <summary>Runs a command that returns a value. Returns default on failure and shows the message.</summary>
    protected async Task<T?> RunAsync<T>(Func<IServiceProvider, Guid?, Task<T>> command)
    {
        if (IsBusy)
        {
            return default;
        }

        ErrorMessage = null;
        InfoMessage = null;
        using var slow = BeginBusy();
        var (value, error) = await Runner.RunAsync(command);
        ErrorMessage = error;
        return value;
    }

    /// <summary>
    /// The barcode button: opens the camera scanner where the device has one. Hardware scanners (USB, Bluetooth, the
    /// built-in scan key) keep typing into the scan box as before, so they need no button. Camera problems (no
    /// permission, no camera) show as a warning toast; the screen and the scan box keep working.
    /// </summary>
    protected async Task<string?> ScanWithCameraAsync(UniversalPOS.App.Services.ICameraScanner camera, string title)
    {
        ArgumentNullException.ThrowIfNull(camera);
        if (!camera.IsSupported)
        {
            Notify.Show(NoticeKind.Info, "This device scans with a barcode scanner. Scan the item, or type the code in the box and press Enter.",
                "No camera scanner here");
            return null;
        }

        var (code, error) = await Runner.RunAsync((_, _) => camera.ScanAsync(title));
        if (error is not null)
        {
            Notify.Show(NoticeKind.Warning, error, "Camera not available");
            return null;
        }

        return string.IsNullOrWhiteSpace(code) ? null : code.Trim();
    }

    /// <summary>Sets the busy flag until disposed, and <see cref="IsSlow"/> once the work passes <see cref="SlowAfter"/>.</summary>
    protected IDisposable BeginBusy() => new BusyScope(this);

    private sealed class BusyScope : IDisposable
    {
        private readonly PageViewModel _owner;
        private readonly CancellationTokenSource _done = new();

        public BusyScope(PageViewModel owner)
        {
            _owner = owner;
            owner.IsBusy = true;
            owner.IsSlow = false;
            _ = WatchAsync(SynchronizationContext.Current);
        }

        public void Dispose()
        {
            _done.Cancel();
            _done.Dispose();
            _owner.IsSlow = false;
            _owner.IsBusy = false;
        }

        private async Task WatchAsync(SynchronizationContext? context)
        {
            try
            {
                await Task.Delay(SlowAfter, _done.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (context is null)
            {
                _owner.IsSlow = _owner.IsBusy;
            }
            else
            {
                context.Post(_ => _owner.IsSlow = _owner.IsBusy, null);
            }
        }
    }
}

/// <summary>A row with a check box (stores of a user, roles of a user, permissions of a role).</summary>
public sealed partial class SelectableItem(Guid id, string key, string title, string? detail, bool isSelected, bool isEnabled = true)
    : ObservableObject
{
    public Guid Id { get; } = id;

    public string Key { get; } = key;

    public string Title { get; } = title;

    public string? Detail { get; } = detail;

    public bool HasDetail => !string.IsNullOrEmpty(Detail);

    public bool IsEnabled { get; } = isEnabled;

    [ObservableProperty]
    public partial bool IsSelected { get; set; } = isSelected;
}
