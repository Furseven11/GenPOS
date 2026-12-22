using System.Globalization;
using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Domain.Devices;
using UniversalPOS.Domain.Licensing;
using UniversalPOS.Infrastructure.Postgres.Persistence;
using UniversalPOS.Infrastructure.Postgres.Persistence.Records;

namespace UniversalPOS.Cloud.Api;

/// <summary>
/// The server owner's commands for accounts and plans (docs/SPRINT-11.md §6 step 4). They need the tm_support login; the API's
/// and the portal's own logins can't change an account. Devices take a change with their next upload.
/// </summary>
internal static class AccountCli
{
    public const string Usage = """
               admin account list
               admin account extend --business CODE | --email ADDRESS --days N
               admin account set-plan --business CODE | --email ADDRESS --plan CODE [--days N]
               admin account suspend|resume --business CODE | --email ADDRESS
               admin plan list
               admin plan set CODE [--new] [--name TEXT] [--stores N|none] [--devices N|none] [--days N|none] [--grace N] [--features all|none|a,b]
        """;

    /// <summary>Null when it is not one of these commands.</summary>
    public static async Task<int?> TryRunAsync(IServiceProvider sp, string[] args, TextWriter output, CancellationToken ct)
    {
        var db = sp.GetRequiredService<CloudDbContext>();
        var now = sp.GetRequiredService<IClock>().UtcNow;
        switch (args)
        {
            case ["admin", "account", "list"]:
                await ListAsync(db, now, output, ct);
                return 0;

            case ["admin", "account", "extend", .. var rest]:
            {
                var a = await FindAsync(db, rest, ct);
                var days = Days(rest) ?? throw new ArgumentException("Give --days N.");
                if (a.EndsAt is not { } ends)
                {
                    throw new ArgumentException(a.StartedAt is null
                        ? "This account has no linked device yet; its days start with the first device."
                        : "This account's plan has no end date.");
                }

                a.EndsAt = (ends > now ? ends : now).AddDays(days); // an ended trial gets its days from today
                return await SaveAsync(db, a, output, ct);
            }

            case ["admin", "account", "set-plan", .. var rest]:
            {
                var a = await FindAsync(db, rest, ct);
                var plan = await PlanAsync(db, Option(rest, "--plan") ?? throw new ArgumentException("Give --plan CODE (admin plan list)."), ct);
                var days = Days(rest) ?? plan.DurationDays;
                if (a.StartedAt is null && Days(rest) is not null)
                {
                    throw new ArgumentException("This account has no linked device yet. Leave out --days, or set them after the first device is linked.");
                }

                a.PlanCode = plan.Code;
                a.EndsAt = a.StartedAt is null || days is null ? null : now.AddDays(days.Value);
                return await SaveAsync(db, a, output, ct);
            }

            case ["admin", "account", "suspend" or "resume", .. var rest]:
            {
                var a = await FindAsync(db, rest, ct);
                a.Status = args[2] == "suspend" ? "Suspended" : "Active";
                return await SaveAsync(db, a, output, ct);
            }

            case ["admin", "plan", "list"]:
                foreach (var p in await db.Plans.AsNoTracking().OrderBy(p => p.Code).ToListAsync(ct))
                {
                    output.WriteLine(Describe(p));
                }

                output.WriteLine($"Features: {string.Join(", ", PlanFeatures.All.Select(f => $"{f} ({PlanFeatures.Describe(f)})"))}");
                return 0;

            case ["admin", "plan", "set", var code, .. var rest] when !code.StartsWith("--", StringComparison.Ordinal):
            {
                code = code.Trim().ToUpperInvariant();
                var p = await db.Plans.FirstOrDefaultAsync(x => x.Code == code, ct);
                if (rest.Contains("--new"))
                {
                    if (p is not null || code.Length > 20)
                    {
                        throw new ArgumentException(p is not null ? $"Plan {code} exists already." : "A plan code has at most 20 characters.");
                    }

                    p = new CloudPlanRecord { Code = code, Name = Option(rest, "--name") ?? throw new ArgumentException("Give --name for a new plan.") };
                    db.Plans.Add(p);
                }

                if (p is null)
                {
                    throw new ArgumentException($"There is no plan {code}. Add --new to make it.");
                }

                p.Name = Option(rest, "--name") ?? p.Name;
                p.MaxStores = Number(rest, "--stores", 1, p.MaxStores);
                p.MaxDevices = Number(rest, "--devices", 1, p.MaxDevices);
                p.DurationDays = Number(rest, "--days", 1, p.DurationDays);
                p.GraceDays = Number(rest, "--grace", 0, p.GraceDays) ?? throw new ArgumentException("--grace needs a number.");
                if (Option(rest, "--features") is { } features)
                {
                    p.Features = Features(features);
                }

                await db.SaveChangesAsync(ct);
                output.WriteLine(Describe(p));
                output.WriteLine("Limits and features reach the devices with their next upload. End dates of accounts that already started stay as they are.");
                return 0;
            }

            default:
                return null;
        }
    }

    private static async Task ListAsync(CloudDbContext db, DateTimeOffset now, TextWriter output, CancellationToken ct)
    {
        var rows = await (from a in db.Accounts.AsNoTracking()
                          join p in db.Plans on a.PlanCode equals p.Code
                          join t in db.Tenants on a.TenantId equals (Guid?)t.Id into ts
                          from t in ts.DefaultIfEmpty()
                          orderby a.CreatedAt
                          select new
                          {
                              a, p, Code = (string?)t.Code, Name = (string?)t.Name,
                              Devices = db.DeviceCredentials.Count(c => c.TenantId == a.TenantId && c.Status == DeviceCredentialStatus.Active),
                          }).ToListAsync(ct);
        output.WriteLine("Business              Plan        State           Ends (PH)         Devices  Owner / name");
        foreach (var r in rows)
        {
            output.WriteLine($"{r.Code ?? "(no device yet)",-20}  {r.a.PlanCode,-10}  {State(r.a, r.p, now),-14}  " +
                             $"{(r.a.EndsAt is { } e ? Local(e) : "-"),-16}  {$"{r.Devices}/{r.p.MaxDevices?.ToString(CultureInfo.InvariantCulture) ?? "any"}",-7}  " +
                             string.Join("  ", new[] { r.a.OwnerEmail, r.Name }.Where(x => x is not null)));
        }

        if (rows.Count == 0)
        {
            output.WriteLine("No accounts.");
        }
    }

    private static string State(CloudAccountRecord a, CloudPlanRecord p, DateTimeOffset now) => a switch
    {
        { Status: not "Active" } => "SUSPENDED",
        { StartedAt: null } => "not started",
        { EndsAt: { } ends } when now >= ends.AddDays(p.GraceDays) => "no new sales",
        { EndsAt: { } ends } when now >= ends => "grace days",
        _ => "active",
    };

    private static async Task<CloudAccountRecord> FindAsync(CloudDbContext db, string[] args, CancellationToken ct)
    {
        var (business, email) = (Option(args, "--business")?.Trim().ToUpperInvariant(), Option(args, "--email")?.Trim().ToLowerInvariant());
        if (business is null == email is null)
        {
            throw new ArgumentException("Give --business CODE or --email ADDRESS (admin account list).");
        }

        return await db.Accounts.FirstOrDefaultAsync(a => business != null
                   ? db.Tenants.Any(t => t.Id == a.TenantId && t.Code == business)
                   : a.OwnerEmail == email, ct)
               ?? throw new ArgumentException($"No account for {business ?? email}.");
    }

    private static async Task<CloudPlanRecord> PlanAsync(CloudDbContext db, string code, CancellationToken ct)
    {
        code = code.Trim().ToUpperInvariant();
        return await db.Plans.FirstOrDefaultAsync(p => p.Code == code, ct) ?? throw new ArgumentException($"There is no plan {code} (admin plan list).");
    }

    private static async Task<int> SaveAsync(CloudDbContext db, CloudAccountRecord a, TextWriter output, CancellationToken ct)
    {
        await db.SaveChangesAsync(ct);
        output.WriteLine($"Plan {a.PlanCode}, {a.Status.ToLowerInvariant()}, {(a.EndsAt is { } e ? $"ends {Local(e)} (PH)" : "no end date")}. Devices take it with their next upload.");
        return 0;
    }

    private static string Describe(CloudPlanRecord p) =>
        $"{p.Code,-10}  {p.Name}: stores {Text(p.MaxStores)}, devices {Text(p.MaxDevices)}, days {Text(p.DurationDays)}, grace {p.GraceDays}, " +
        $"features {(p.Features.Length == 0 ? "basic only" : p.Features.Contains(PlanFeatures.Everything) ? "all" : string.Join(",", p.Features))}{(p.IsTrial ? ", trial" : string.Empty)}";

    private static string Text(int? limit) => limit?.ToString(CultureInfo.InvariantCulture) ?? "no limit";

    private static string Local(DateTimeOffset at) => at.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    private static int? Days(string[] args) => Option(args, "--days") is { } d
        ? int.TryParse(d, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n is > 0 and <= 3660 ? n : throw new ArgumentException("--days must be 1 to 3660.")
        : null;

    /// <summary>The option's number, null for "none", or what the plan has now when it is left out.</summary>
    private static int? Number(string[] args, string name, int least, int? current) => Option(args, name) switch
    {
        null => current,
        "none" => null,
        var text when int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n >= least && n <= 100_000 => n,
        _ => throw new ArgumentException($"{name} must be a number from {least}, or none."),
    };

    private static string[] Features(string text)
    {
        if (text is "all" or "none")
        {
            return text == "all" ? [PlanFeatures.Everything] : [];
        }

        var features = text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct().ToArray();
        return features.FirstOrDefault(f => !PlanFeatures.All.Contains(f)) is { } unknown
            ? throw new ArgumentException($"Unknown feature '{unknown}'. Use {string.Join(", ", PlanFeatures.All)}, all or none.")
            : features;
    }

    private static string? Option(string[] args, string name)
    {
        var i = Array.IndexOf(args, name);
        return i < 0 ? null : i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal) ? args[i + 1]
            : throw new ArgumentException($"{name} needs a value.");
    }
}
