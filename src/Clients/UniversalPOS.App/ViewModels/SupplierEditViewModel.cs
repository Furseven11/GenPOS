using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Purchasing;
using UniversalPOS.Domain.Purchasing;

namespace UniversalPOS.App.ViewModels;

/// <summary>Add or edit a supplier (suppliers.manage). The TIN is stored encrypted.</summary>
public sealed partial class SupplierEditViewModel(CommandRunner runner, INavigator navigator) : PageViewModel(runner)
{
    private Guid? _id;

    public IReadOnlyList<string> Statuses { get; } = ["Active", "Inactive (hidden from pickers)"];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsExisting))]
    public partial bool IsNew { get; set; } = true;

    public bool IsExisting => !IsNew;

    [ObservableProperty]
    public partial string Heading { get; set; } = "New supplier";

    [ObservableProperty]
    public partial string Code { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Name { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ContactPerson { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Phone { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Address { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Tin { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string TermsDays { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Notes { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Status { get; set; } = "Active";

    public async Task LoadAsync(Guid? id)
    {
        _id = id;
        if (id is not { } existing)
        {
            return;
        }

        var d = await RunAsync((sp, _) => sp.GetRequiredService<SupplierHandler>().GetAsync(existing));
        if (d is null)
        {
            return;
        }

        IsNew = false;
        Heading = $"Edit {d.Name}";
        Code = d.Code;
        Name = d.Name;
        ContactPerson = d.ContactPerson ?? string.Empty;
        Phone = d.Phone ?? string.Empty;
        Address = d.Address ?? string.Empty;
        Tin = d.Tin ?? string.Empty;
        TermsDays = d.TermsDays?.ToString(CultureInfo.CurrentCulture) ?? string.Empty;
        Notes = d.Notes ?? string.Empty;
        Status = Statuses[d.Status == SupplierStatus.Inactive ? 1 : 0];
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        int? terms = null;
        if (!string.IsNullOrWhiteSpace(TermsDays))
        {
            if (!int.TryParse(TermsDays, NumberStyles.Integer, CultureInfo.CurrentCulture, out var t) || t < 0)
            {
                ErrorMessage = "Enter the terms as a number of days, or leave it empty (pay on delivery).";
                return;
            }

            terms = t;
        }

        static string? Opt(string v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();
        var input = new SupplierInput(Name, Opt(ContactPerson), Opt(Phone), Opt(Address), Opt(Tin), terms, Opt(Notes));
        var status = Status == Statuses[1] ? SupplierStatus.Inactive : SupplierStatus.Active;
        var code = Opt(Code);
        bool ok;
        if (_id is { } id)
        {
            ok = await RunAsync((sp, approvalId) => sp.GetRequiredService<SupplierHandler>().UpdateAsync(new UpdateSupplierCommand(id, input, status, approvalId)));
        }
        else
        {
            ok = await RunAsync((sp, approvalId) => sp.GetRequiredService<SupplierHandler>().AddAsync(new AddSupplierCommand(code, input, approvalId)))
                 != Guid.Empty;
        }

        if (ok)
        {
            await navigator.BackAsync();
        }
    }
}
