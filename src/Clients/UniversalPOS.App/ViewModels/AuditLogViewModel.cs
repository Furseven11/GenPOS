using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Identity;

namespace UniversalPOS.App.ViewModels;

/// <summary>Read-only audit trail, newest first, filtered by action and date.</summary>
public sealed partial class AuditLogViewModel(CommandRunner runner) : PageViewModel(runner)
{
    public ObservableCollection<ListRow> Entries { get; } = [];

    [ObservableProperty]
    public partial string ActionFilter { get; set; } = string.Empty;

    [ObservableProperty]
    public partial DateTime? FromDate { get; set; } = DateTime.Today.AddDays(-7);

    [ObservableProperty]
    public partial DateTime? ToDate { get; set; } = DateTime.Today;

    [RelayCommand]
    public async Task LoadAsync()
    {
        DateTimeOffset? from = FromDate is { } f ? new DateTimeOffset(f.Date, TimeZoneInfo.Local.GetUtcOffset(f.Date)) : null;
        DateTimeOffset? to = null;
        if (ToDate is { } t)
        {
            var nextDay = t.Date.AddDays(1);
            to = new DateTimeOffset(nextDay, TimeZoneInfo.Local.GetUtcOffset(nextDay));
        }

        var prefix = string.IsNullOrWhiteSpace(ActionFilter) ? null : ActionFilter.Trim();
        var items = await RunAsync((sp, approvalId) => sp.GetRequiredService<AuditLogViewer>()
            .ListAsync(new AuditLogQuery(from, to, null, prefix, 500), approvalId));
        if (items is null)
        {
            return;
        }

        Entries.Clear();
        foreach (var item in items)
        {
            Entries.Add(new ListRow(Guid.Empty, $"#{item.Sequence}  {item.Action}",
                $"{item.OccurredAt.ToLocalTime():yyyy-MM-dd HH:mm:ss} · {item.EntityType}"));
        }

        if (Entries.Count == 0)
        {
            InfoMessage = "No entries for these filters.";
        }
    }
}
