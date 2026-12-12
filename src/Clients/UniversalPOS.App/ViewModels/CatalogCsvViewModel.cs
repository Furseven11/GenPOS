using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Catalog;

namespace UniversalPOS.App.ViewModels;

/// <summary>Export the catalog to CSV, or check and import a CSV file (format in docs/CATALOG-CSV.md).</summary>
public sealed partial class CatalogCsvViewModel(CommandRunner runner, IFileExchange files) : PageViewModel(runner)
{
    private string? _text;

    public ObservableCollection<string> Problems { get; } = [];

    [ObservableProperty]
    public partial string? FileName { get; set; }

    [ObservableProperty]
    public partial string Summary { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblems))]
    public partial int ProblemCount { get; set; }

    public bool HasProblems => ProblemCount > 0;

    [ObservableProperty]
    public partial bool CanImport { get; set; }

    [RelayCommand]
    private async Task ExportAsync()
    {
        var csv = await RunAsync((sp, _) => sp.GetRequiredService<CatalogCsvHandler>().ExportAsync());
        if (csv is null)
        {
            return;
        }

        var name = $"catalog-{DateTime.Now.ToString("yyyyMMdd-HHmm", CultureInfo.InvariantCulture)}.csv";
        var saved = await RunAsync((_, _) => files.SaveTextFileAsync(name, csv));
        if (saved is not null)
        {
            InfoMessage = $"Saved to {saved}";
        }
    }

    [RelayCommand]
    private async Task ChooseFileAsync()
    {
        var picked = await RunAsync((_, _) => files.PickTextFileAsync());
        if (picked is not { } file)
        {
            return;
        }

        _text = file.Text;
        FileName = file.FileName;
        var text = _text;
        var preview = await RunAsync((sp, _) => sp.GetRequiredService<CatalogCsvHandler>().PreviewAsync(text));
        Show(preview, imported: false);
    }

    [RelayCommand]
    private async Task ImportAsync()
    {
        if (_text is not { } text || !CanImport)
        {
            return;
        }

        var result = await RunAsync((sp, approvalId) => sp.GetRequiredService<CatalogCsvHandler>().ImportAsync(text, approvalId));
        Show(result, imported: result?.CanImport == true);
        if (result?.CanImport == true)
        {
            CanImport = false;
            _text = null;
            InfoMessage = "Import finished.";
        }
    }

    private void Show(CatalogImportSummary? s, bool imported)
    {
        Problems.Clear();
        if (s is null)
        {
            CanImport = false;
            return;
        }

        var verb = imported ? "Imported" : "Will import";
        Summary = $"{verb} {s.Rows} row(s): {s.NewProducts} new product(s), {s.UpdatedProducts} updated, {s.UnchangedProducts} unchanged; "
                  + $"{s.NewCategories} new categor(ies), {s.NewBrands} new brand(s), {s.NewBarcodes} new barcode(s), {s.PriceChanges} price change(s).";
        foreach (var e in s.Errors)
        {
            Problems.Add(e.Line > 0 ? $"Line {e.Line}{(e.Sku is null ? string.Empty : $" ({e.Sku})")}: {e.Message}" : e.Message);
        }

        ProblemCount = s.Errors.Count;
        CanImport = !imported && s.CanImport;
        if (s.Errors.Count > 0)
        {
            Summary = $"Nothing was imported. Fix these {s.Errors.Count} problem(s) in the file and choose it again.";
        }
    }
}
