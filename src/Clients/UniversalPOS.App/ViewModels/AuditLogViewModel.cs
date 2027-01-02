using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using UniversalPOS.App.Hardware;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Compliance;
using UniversalPOS.Application.Identity;

namespace UniversalPOS.App.ViewModels;

public sealed record AuditRow(string Title, string Detail, string? Values);

/// <summary>Read-only audit trail, newest first: who did what and the values, filtered by action and date, exported or printed.</summary>
public sealed partial class AuditLogViewModel(CommandRunner runner, INavigator navigator, IFileExchange files, IPrinterSettingsStore printerSettings,
    IReceiptPrinterService printer, ILogger<AuditLogViewModel> logger) : PageViewModel(runner)
{
    private const int ShownRows = 500;
    private const int MaxValues = 600;

    public ObservableCollection<AuditRow> Entries { get; } = [];

    [ObservableProperty]
    public partial string ActionFilter { get; set; } = string.Empty;

    [ObservableProperty]
    public partial DateTime? FromDate { get; set; } = DateTime.Today.AddDays(-7);

    [ObservableProperty]
    public partial DateTime? ToDate { get; set; } = DateTime.Today;

    private DateOnly From => DateOnly.FromDateTime(FromDate ?? DateTime.Today);

    private DateOnly To => DateOnly.FromDateTime(ToDate ?? DateTime.Today);

    private string? Prefix => string.IsNullOrWhiteSpace(ActionFilter) ? null : ActionFilter.Trim();

    [RelayCommand]
    public async Task LoadAsync()
    {
        var (from, to, prefix) = (From, To, Prefix);
        var items = await RunAsync((sp, approvalId) => sp.GetRequiredService<AuditLogViewer>().RowsAsync(from, to, prefix, ShownRows, approvalId));
        if (items is null)
        {
            return;
        }

        Entries.Clear();
        foreach (var i in items)
        {
            var values = (i.OldValues is null ? string.Empty : $"Before: {i.OldValues}\n") + (i.NewValues is null ? string.Empty : $"After: {i.NewValues}");
            values = values.Trim();
            Entries.Add(new AuditRow($"{i.UserName} · {i.Action}", $"#{i.Sequence} · {i.LocalTime:yyyy-MM-dd HH:mm:ss} · {i.EntityType}",
                values.Length == 0 ? null : values.Length > MaxValues ? values[..MaxValues] + "..." : values));
        }

        InfoMessage = Entries.Count switch
        {
            0 => "No entries for these filters.",
            ShownRows => $"Showing the newest {ShownRows}. Export the file for all of them.",
            _ => null,
        };
    }

    [RelayCommand]
    private async Task ExportAsync()
    {
        const string csv = "Spreadsheet (CSV)";
        var choice = await navigator.ChooseAsync("Export as", [csv, "Text (TXT)"]);
        if (choice is null)
        {
            return;
        }

        var (from, to, prefix) = (From, To, Prefix);
        var format = choice == csv ? ExportFormat.Csv : ExportFormat.Text;
        var file = await RunAsync((sp, approvalId) => sp.GetRequiredService<AuditLogViewer>().ExportAsync(from, to, format, prefix, approvalId));
        if (file is null)
        {
            return;
        }

        var saved = await RunAsync((_, _) => files.SaveTextFileAsync(file.FileName, file.Content));
        if (saved is not null)
        {
            InfoMessage = $"Saved {file.Count} lines to {saved}.";
        }
    }

    [RelayCommand]
    private async Task PrintAsync()
    {
        var (from, to, prefix) = (From, To, Prefix);
        var width = printerSettings.Get().PaperWidth;
        var document = await RunAsync((sp, approvalId) => sp.GetRequiredService<AuditLogViewer>().PrintAsync(from, to, width, prefix, approvalId));
        if (document is not null)
        {
            ErrorMessage = await DocumentOutput.PrintAsync(printer, logger, document, openDrawer: false);
        }
    }
}
