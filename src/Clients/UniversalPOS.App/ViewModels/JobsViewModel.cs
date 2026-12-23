using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Gadgets;
using UniversalPOS.Domain.Gadgets;

namespace UniversalPOS.App.ViewModels;

/// <summary>Warranty claims and repairs, oldest work first in the shop's eyes: the late ones say so.</summary>
public sealed partial class JobsViewModel(CommandRunner runner, INavigator navigator) : RecordListViewModel(runner, navigator, Routes.Job)
{
    protected override async Task<IReadOnlyList<RecordRow>?> ReadAsync(string? text, bool openOnly) =>
        (await RunAsync((sp, _) => sp.GetRequiredService<JobHandler>().ListAsync(text, openOnly)))?.Select(j => new RecordRow(j.Id,
            $"{j.Number} · {j.ItemName}",
            string.Join(" · ", new[]
            {
                j.Kind == JobKind.Claim ? "Claim" : "Repair", j.StatusText, j.SentTo is { } to && j.Status == JobStatus.AtSupplier ? to : null, j.CustomerName, j.Phone,
                j.Serial is { } sn ? "SN " + SerialItem.From(sn).Display : null, j.AgeDays == 0 ? "today" : j.AgeDays == 1 ? "1 day" : $"{j.AgeDays} days",
            }.Where(x => !string.IsNullOrEmpty(x))),
            j.Late ? $"Open {j.AgeDays} days: a warranty repair should take 30 days at most"
                : j.UnitOpen ? "The swapped unit still has to be settled" : null)).ToList();

    [RelayCommand]
    private Task NewClaimAsync() => NewAsync(JobKind.Claim);

    [RelayCommand]
    private Task NewRepairAsync() => NewAsync(JobKind.Repair);

    private Task NewAsync(JobKind kind) => Navigator.GoToAsync(Routes.Job, new Dictionary<string, object> { [Routes.JobParameter] = new JobStart(kind) });
}
