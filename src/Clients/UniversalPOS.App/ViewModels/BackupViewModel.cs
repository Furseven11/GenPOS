using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Backup;
using UniversalPOS.Application.Identity;
using Permissions = UniversalPOS.Domain.Identity.Permissions;

namespace UniversalPOS.App.ViewModels;

/// <summary>
/// Backup, restore and move to another device (docs/SPRINT-09.md): save one encrypted file, restore it on another device
/// as the same terminal or as a new one, or import its products into another business. Also reachable from first run.
/// </summary>
public sealed partial class BackupViewModel(
    CommandRunner runner,
    INavigator navigator,
    IFileExchange files,
    ICurrentSession session,
    IBackupArchive archive,
    BackupFolder folder,
    StartupViewModel startup) : PageViewModel(runner), IAsyncDisposable
{
    private IOpenedBackup? _opened;
    private string? _unsavedMoveFile;

    public bool IsSignedIn => session.Current is not null;

    public bool IsFirstRun => !IsSignedIn;

    public bool CanExport => session.Current?.Has(Permissions.BackupExport) == true;

    public bool CanMove => session.Current?.Has(Permissions.BackupRestore) == true;

    public string FolderPath => folder.Path;

    [ObservableProperty]
    public partial string StatusText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMoved))]
    public partial string? MovedText { get; set; }

    public bool IsMoved => MovedText is not null;

    [ObservableProperty]
    public partial string Passphrase { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string PassphraseConfirm { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool AutomaticEnabled { get; set; }

    [ObservableProperty]
    public partial bool HasUnsavedMoveFile { get; set; }

    // Restore / import
    [ObservableProperty]
    public partial string? FileName { get; set; }

    [ObservableProperty]
    public partial string FilePassphrase { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFileInfo))]
    public partial string? FileInfo { get; set; }

    public bool HasFileInfo => FileInfo is not null;

    [ObservableProperty]
    public partial bool HasPickedFile { get; set; }

    [ObservableProperty]
    public partial bool CanRestoreEverything { get; set; }

    [ObservableProperty]
    public partial string? EverythingNote { get; set; }

    [ObservableProperty]
    public partial bool CanCopy { get; set; }

    [ObservableProperty]
    public partial string? CopyNote { get; set; }

    [ObservableProperty]
    public partial bool CanImport { get; set; }

    [ObservableProperty]
    public partial string? ImportNote { get; set; }

    [ObservableProperty]
    public partial bool AsksForLastNumbers { get; set; }

    [ObservableProperty]
    public partial string LastNumber { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string LastZNumber { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool ConfirmOldDeviceRetired { get; set; }

    private PickedFile? _picked;

    public async Task LoadAsync()
    {
        OnPropertyChanged(nameof(IsSignedIn));
        OnPropertyChanged(nameof(IsFirstRun));
        OnPropertyChanged(nameof(CanExport));
        OnPropertyChanged(nameof(CanMove));
        var status = await RunAsync((sp, _) => sp.GetRequiredService<BackupHandler>().GetStatusAsync());
        if (status is null)
        {
            return;
        }

        AutomaticEnabled = status.AutomaticEnabled;
        StatusText = (status.LastBackupAt is { } last ? $"Last backup: {last.ToLocalTime():MMM d, yyyy h:mm tt}." : "No backup made on this device yet.")
                     + (status.AutomaticEnabled
                         ? status.LastAutomaticAt is { } auto
                             ? $" Automatic daily backup is on (last {auto.ToLocalTime():MMM d h:mm tt})."
                             : " Automatic daily backup is on."
                         : " Automatic daily backup is off.");
        MovedText = status.MovedAt is { } moved
            ? $"This device's data was moved to another device on {moved.ToLocalTime():MMM d, yyyy h:mm tt}. It is read-only now: you can view "
              + "and export records, but not sell. To use it again, restore a backup file below."
            : null;
    }

    [RelayCommand]
    private async Task SaveBackupAsync()
    {
        if (!PassphraseOk())
        {
            return;
        }

        var path = await WriteAsync(moveOut: false);
        if (path is not null)
        {
            await OfferCopyAsync(path, "Backup saved");
        }
    }

    [RelayCommand]
    private async Task SaveMoveFileAsync()
    {
        if (!PassphraseOk())
        {
            return;
        }

        if (!await navigator.ConfirmAsync("Move to another device",
                "This saves everything to one file for the new device, and THIS device becomes read-only right away (no more selling), so "
                + "the two devices never use the same numbers. The shift must be closed. Continue?", "Make move file", "Cancel"))
        {
            return;
        }

        var path = await WriteAsync(moveOut: true);
        if (path is null)
        {
            return;
        }

        _unsavedMoveFile = path;
        HasUnsavedMoveFile = true;
        await OfferCopyAsync(path, "Move file ready");
        await LoadAsync();
    }

    [RelayCommand]
    private async Task SaveMoveFileAgainAsync()
    {
        if (_unsavedMoveFile is { } path && File.Exists(path))
        {
            await OfferCopyAsync(path, "Move file");
        }
    }

    [RelayCommand]
    private async Task SaveAutomaticAsync()
    {
        var enabled = AutomaticEnabled;
        var passphrase = string.IsNullOrEmpty(Passphrase) ? null : Passphrase;
        if (enabled && passphrase is not null && !PassphraseOk())
        {
            return;
        }

        if (await RunAsync((sp, approvalId) => sp.GetRequiredService<BackupHandler>().SetAutomaticAsync(enabled, passphrase, approvalId)))
        {
            Passphrase = PassphraseConfirm = string.Empty;
            InfoMessage = enabled
                ? $"Automatic daily backup is on. Files are kept in {folder.Path} (last {BackupFolder.AutomaticCopiesToKeep})."
                : "Automatic daily backup is off.";
            await LoadAsync();
        }
    }

    [RelayCommand]
    private async Task ChooseFileAsync()
    {
        var picked = await RunAsync((_, _) => files.PickFileAsync("Choose a TindahanMate backup file"));
        if (picked is null)
        {
            return;
        }

        await CloseOpenedAsync();
        _picked = picked;
        FileName = picked.FileName;
        HasPickedFile = true;
        FilePassphrase = string.Empty;
        FileInfo = null;
    }

    [RelayCommand]
    private async Task OpenFileAsync()
    {
        if (_picked is not { } picked)
        {
            return;
        }

        await CloseOpenedAsync();
        var passphrase = FilePassphrase;
        var opened = await RunAsync(async (_, _) =>
        {
            await using var stream = await picked.OpenReadAsync();
            return await archive.OpenAsync(stream, passphrase);
        });
        if (opened is null)
        {
            return;
        }

        _opened = opened;
        var options = await RunAsync((sp, _) => sp.GetRequiredService<BackupHandler>().InspectAsync(opened));
        if (options is null)
        {
            return;
        }

        var m = options.Manifest;
        FileInfo = $"{BackupTexts.Kind(m.Kind)} of {m.BusinessName} · store {m.BranchName} · device {m.DeviceName}\n"
                   + $"Saved {m.CreatedAt.ToLocalTime():MMM d, yyyy h:mm tt} · app {m.AppVersion}\n"
                   + $"{m.Products:N0} products · {m.Customers:N0} customers · {m.Sales:N0} sales · {m.Photos:N0} photos · "
                   + $"last receipt no. {m.Series.SalesNumber:0000000000}";
        CanRestoreEverything = options.EverythingBlockedReason is null;
        EverythingNote = options.EverythingBlockedReason
                         ?? "Everything comes back and this device continues as the same terminal (same numbers, sales, stock, utang, users).";
        CanCopy = options.CopyBlockedReason is null;
        CopyNote = options.CopyBlockedReason
                   ?? "Products, prices, photos, customers, suppliers, users and settings. This device becomes a new terminal with its own numbers; "
                   + "no sales, stock quantities or balances come across.";
        CanImport = IsSignedIn && options.ImportBlockedReason is null;
        ImportNote = options.ImportBlockedReason
                     ?? "Adds the file's products (with photos) to this business. Products already here (same barcode, SKU or name) are left as they are.";
        AsksForLastNumbers = options.AsksForLastNumbers;
        LastNumber = m.Series.SalesNumber.ToString(CultureInfo.InvariantCulture);
        LastZNumber = m.Series.ZNumber.ToString(CultureInfo.InvariantCulture);
        ConfirmOldDeviceRetired = false;
    }

    [RelayCommand]
    private async Task RestoreEverythingAsync()
    {
        if (_opened is not { } opened)
        {
            return;
        }

        long? last = null;
        long? lastZ = null;
        if (AsksForLastNumbers)
        {
            if (!long.TryParse(LastNumber, NumberStyles.None, CultureInfo.InvariantCulture, out var n)
                || !long.TryParse(LastZNumber, NumberStyles.None, CultureInfo.InvariantCulture, out var z))
            {
                ErrorMessage = "Enter the last receipt number and the last Z-reading number printed by the old device (digits only).";
                return;
            }

            (last, lastZ) = (n, z);
        }

        var message = IsSignedIn
            ? "This device's current data is replaced by the file (a safety copy is kept on this device). You will be signed out. Continue?"
            : "Restore everything from this file onto this device?";
        if (!await navigator.ConfirmAsync("Restore everything", message, "Restore", "Cancel"))
        {
            return;
        }

        var command = new StageRestoreCommand(RestoreMode.Everything, last, lastZ, ConfirmOldDeviceRetired);
        await StageAndReopenAsync(opened, command);
    }

    [RelayCommand]
    private async Task CopyMasterDataAsync()
    {
        if (_opened is not { } opened
            || !await navigator.ConfirmAsync("Copy to this device",
                "Copy products, customers, suppliers, users and settings from the file and make this device a new terminal?", "Copy", "Cancel"))
        {
            return;
        }

        await StageAndReopenAsync(opened, new StageRestoreCommand(RestoreMode.CopyMasterData));
    }

    [RelayCommand]
    private async Task ImportProductsAsync()
    {
        if (_opened is not { } opened)
        {
            return;
        }

        var result = await RunAsync((sp, approvalId) => sp.GetRequiredService<BackupHandler>().ImportProductsAsync(opened, approvalId));
        await CloseOpenedAsync();
        if (result is null)
        {
            return;
        }

        if (result.Errors.Count > 0)
        {
            ErrorMessage = "Nothing was imported: " + string.Join(" ", result.Errors.Take(5).Select(e => e.Message));
            return;
        }

        var kept = result.AlreadyThere > 0
            ? $" {result.AlreadyThere} were already here and were left as they are"
              + (result.AlreadyThereNames.Count > 0 ? $" ({string.Join(", ", result.AlreadyThereNames.Take(10))}{(result.AlreadyThere > 10 ? ", …" : string.Empty)})." : ".")
            : string.Empty;
        InfoMessage = $"{result.Added} new product(s) added with {result.Photos} photo(s)"
                      + (result.NewUnits > 0 ? $" and {result.NewUnits} new unit(s)" : string.Empty) + "." + kept
                      + " Enter their stock with a stock count or delivery.";
    }

    private async Task StageAndReopenAsync(IOpenedBackup opened, StageRestoreCommand command)
    {
        if (!await RunAsync((sp, _) => sp.GetRequiredService<BackupHandler>().StageRestoreAsync(opened, command)))
        {
            return;
        }

        await CloseOpenedAsync();
        if (IsSignedIn)
        {
            await Runner.RunAsync((sp, _) => sp.GetRequiredService<SignInHandler>().SignOutAsync());
        }

        // Re-open the database: the start-up applies the restore, keeps a safety copy and finishes it.
        IsBusy = true;
        string? route;
        try
        {
            route = await startup.InitializeAsync();
        }
        finally
        {
            IsBusy = false;
        }

        if (route is null)
        {
            ErrorMessage = startup.Status;
            return;
        }

        await navigator.GoToAsync(route);
        if (startup.RestoreMessage is { } done)
        {
            await navigator.AlertAsync("Backup restored", done);
        }
    }

    /// <summary>Keeps a copy in this device's backup folder, then offers to save it elsewhere (USB stick, Downloads, Drive…).</summary>
    private async Task OfferCopyAsync(string path, string title)
    {
        InfoMessage = $"{title}: a copy is in {folder.Path}. Choose where else to save it (USB stick, Downloads, another device).";
        await using var stream = File.OpenRead(path);
        var saved = await RunAsync((_, _) => files.SaveFileAsync(System.IO.Path.GetFileName(path), stream));
        if (saved is not null)
        {
            InfoMessage = $"{title}: saved to {saved} (a copy is also in {folder.Path}). Keep the passphrase: the file can't be opened without it.";
            if (path == _unsavedMoveFile)
            {
                HasUnsavedMoveFile = false;
            }
        }
    }

    private async Task<string?> WriteAsync(bool moveOut)
    {
        var path = System.IO.Path.Combine(folder.Path, BackupFolder.FileName(moveOut ? "move" : "backup", DateTime.Now));
        var temp = path + ".writing";
        var passphrase = Passphrase;
        var ok = await RunAsync(async (sp, approvalId) =>
        {
            await using var file = File.Create(temp);
            await sp.GetRequiredService<BackupHandler>().ExportAsync(file, passphrase, moveOut, approvalId);
        });
        if (!ok)
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }

            return null;
        }

        File.Move(temp, path, overwrite: true);
        Passphrase = PassphraseConfirm = string.Empty;
        return path;
    }

    private bool PassphraseOk()
    {
        ErrorMessage = null;
        if (Passphrase.Length < BackupHandler.MinPassphraseLength)
        {
            ErrorMessage = $"Enter a passphrase of at least {BackupHandler.MinPassphraseLength} characters, and write it down.";
            return false;
        }

        if (Passphrase != PassphraseConfirm)
        {
            ErrorMessage = "The two passphrases are not the same.";
            return false;
        }

        return true;
    }

    private async Task CloseOpenedAsync()
    {
        if (_opened is { } opened)
        {
            _opened = null;
            await opened.DisposeAsync();
        }

        FileInfo = null;
        CanRestoreEverything = CanCopy = CanImport = AsksForLastNumbers = false;
    }

    public async ValueTask DisposeAsync() => await CloseOpenedAsync();

    /// <summary>Leaving the screen closes the opened file (its decrypted work copy is deleted).</summary>
    public Task LeaveAsync() => CloseOpenedAsync();
}
