using CommunityToolkit.Mvvm.ComponentModel;
using UniversalPOS.App.Services.Ui;

namespace UniversalPOS.App.ViewModels;

/// <summary>Busy flag, error/info messages and a command helper shared by the screens.</summary>
public abstract partial class PageViewModel(CommandRunner runner) : ObservableObject
{
    protected CommandRunner Runner { get; } = runner;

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
        IsBusy = true;
        try
        {
            ErrorMessage = await Runner.RunAsync(command);
            return ErrorMessage is null;
        }
        finally
        {
            IsBusy = false;
        }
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
        IsBusy = true;
        try
        {
            var (value, error) = await Runner.RunAsync(command);
            ErrorMessage = error;
            return value;
        }
        finally
        {
            IsBusy = false;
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
