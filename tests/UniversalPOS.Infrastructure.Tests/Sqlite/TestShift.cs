using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Cash;

namespace UniversalPOS.Infrastructure.Tests.Sqlite;

/// <summary>Selling needs an open shift from Sprint 07; older persistence tests open one right after sign-in.</summary>
internal static class TestShift
{
    public static async Task EnsureOpenAsync(IServiceProvider services)
    {
        var shifts = services.GetRequiredService<ShiftHandler>();
        if ((await shifts.GetStatusAsync()).Open is null)
            await shifts.OpenAsync(new OpenShiftCommand(1000m));
    }
}
