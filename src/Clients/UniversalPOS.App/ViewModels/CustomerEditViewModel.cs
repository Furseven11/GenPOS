using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Customers;
using UniversalPOS.Domain.Customers;

namespace UniversalPOS.App.ViewModels;

/// <summary>Add or edit a customer. Credit limit, terms and status need customers.manage (or a manager's approval).</summary>
public sealed partial class CustomerEditViewModel(CommandRunner runner, INavigator navigator) : PageViewModel(runner)
{
    private Guid? _id;

    public IReadOnlyList<string> Statuses { get; } = ["Active", "Blocked (charges need a manager)", "Inactive (hidden at the till)"];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsExisting))]
    public partial bool IsNew { get; set; } = true;

    public bool IsExisting => !IsNew;

    [ObservableProperty]
    public partial string Heading { get; set; } = "New customer";

    [ObservableProperty]
    public partial string Code { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Name { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Phone { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Address { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Notes { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string CreditLimit { get; set; } = "0";

    [ObservableProperty]
    public partial string TermsDays { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Status { get; set; } = "Active";

    [ObservableProperty]
    public partial string CreditHint { get; set; } = string.Empty;

    public async Task LoadAsync(Guid? id)
    {
        _id = id;
        var canManage = await RunAsync((sp, _) => sp.GetRequiredService<CustomerHandler>().CanManageAsync());
        CreditHint = canManage
            ? "Credit limit 0 = cash only: every charge needs a manager."
            : "Only a manager can give credit. Saving a limit above 0 asks for a manager.";
        if (id is not { } existing)
        {
            return;
        }

        var d = await RunAsync((sp, _) => sp.GetRequiredService<CustomerHandler>().GetAsync(existing));
        if (d is null)
        {
            return;
        }

        IsNew = false;
        Heading = $"Edit {d.Name}";
        Code = d.Code;
        Name = d.Name;
        Phone = d.Phone ?? string.Empty;
        Address = d.Address ?? string.Empty;
        Notes = d.Notes ?? string.Empty;
        CreditLimit = d.CreditLimit.ToString("0.##", System.Globalization.CultureInfo.CurrentCulture);
        TermsDays = d.TermsDays?.ToString(System.Globalization.CultureInfo.CurrentCulture) ?? string.Empty;
        Status = Statuses[(int)d.Status - 1];
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (!Numbers.TryParse(string.IsNullOrWhiteSpace(CreditLimit) ? "0" : CreditLimit, out var limit) || limit < 0)
        {
            ErrorMessage = "Enter the credit limit in pesos (0 for cash only).";
            return;
        }

        int? terms = null;
        if (!string.IsNullOrWhiteSpace(TermsDays))
        {
            if (!int.TryParse(TermsDays, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.CurrentCulture, out var t))
            {
                ErrorMessage = "Enter the terms as a number of days, or leave it empty.";
                return;
            }

            terms = t;
        }

        var status = (CustomerStatus)(Math.Max(0, Statuses.ToList().IndexOf(Status)) + 1);
        string? Opt(string v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();
        var (name, phone, address, notes, code) = (Name, Opt(Phone), Opt(Address), Opt(Notes), Opt(Code));
        bool ok;
        if (_id is { } id)
        {
            ok = await RunAsync((sp, approvalId) => sp.GetRequiredService<CustomerHandler>().UpdateAsync(
                new UpdateCustomerCommand(id, name, phone, address, notes, limit, terms, status, approvalId)));
        }
        else
        {
            ok = await RunAsync((sp, approvalId) => sp.GetRequiredService<CustomerHandler>().AddAsync(
                new AddCustomerCommand(code, name, phone, address, notes, limit, terms, approvalId))) != Guid.Empty;
        }

        if (ok)
        {
            await navigator.BackAsync();
        }
    }
}
