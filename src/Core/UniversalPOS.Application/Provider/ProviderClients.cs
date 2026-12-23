using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Abstractions.Provider;
using UniversalPOS.Application.Devices;
using UniversalPOS.Domain.Licensing;

namespace UniversalPOS.Application.Provider;

/// <summary>The signed-in person of the provider, from the cookie.</summary>
public sealed record ProviderActor(Guid UserId, string Name);

/// <summary>A refusal in words for the page.</summary>
public sealed class ProviderException(string message) : Exception(message);

public enum ClientState
{
    /// <summary>No device linked yet.</summary>
    Waiting,
    Trial,
    Active,
    EndingSoon,

    /// <summary>Ended; selling still works for the grace days.</summary>
    Grace,
    Ended,
    Suspended,
}

public sealed record NewClient(string BusinessName, string OwnerName, string Email, string Phone, string Note, ProviderService Service,
    IReadOnlyCollection<string> Modules);

/// <summary>A module as the client has it now. <see cref="InPlan"/> says whether their plan brings it.</summary>
public sealed record ClientModule(string Module, bool On, bool InPlan, DateTimeOffset? EndsAt);

/// <summary>
/// Managing clients on the provider portal (docs/SPRINT-16.md). Every change is written to the hash-chained audit log in the
/// same transaction. Each line starts with the client number; notes and phone numbers never go in the log.
/// </summary>
public sealed class ProviderClientsHandler(IProviderStore store, IIdGenerator ids, IClock clock)
{
    public const int SoonDays = 14;

    public static ClientState StateOf(ProviderClient c, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(c);
        return c switch
        {
            { Suspended: true } => ClientState.Suspended,
            { StartedAt: null } => ClientState.Waiting,
            { EndsAt: { } ends } when now >= ends.AddDays(c.GraceDays) => ClientState.Ended,
            { EndsAt: { } ends } when now >= ends => ClientState.Grace,
            { EndsAt: { } ends } when now >= ends.AddDays(-SoonDays) => ClientState.EndingSoon,
            { IsTrial: true } => ClientState.Trial,
            _ => ClientState.Active,
        };
    }

    public async Task<ProviderClient> GetAsync(Guid accountId, CancellationToken cancellationToken = default) =>
        await store.ClientAsync(accountId, cancellationToken) ?? throw new ProviderException("There is no such client.");

    /// <summary>Adds the client. The owner then gets their own sign-in through <see cref="InviteAsync"/>.</summary>
    public async Task<(Guid AccountId, int Number)> AddAsync(ProviderActor actor, NewClient client, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(client);
        var plan = await PlanAsync(client.Service.PlanCode, cancellationToken);
        Check(client.Service);
        var changes = Changes(plan, [], client.Modules, null, clock.UtcNow);
        var accountId = ids.NewId();
        var number = 0;
        await store.ExecuteAsync(async ct =>
        {
            var now = clock.UtcNow;
            number = await store.AddClientAsync(accountId, client.Email.Trim(), client.Service, now, ct)
                     ?? throw new ProviderException("That email address already belongs to a client. Each client needs their own.");
            await store.SaveNotesAsync(accountId, new(client.BusinessName, client.OwnerName, client.Phone, client.Note), now, ct);
            foreach (var (module, on) in changes)
            {
                await store.SetModuleAsync(accountId, module, on, null, now, ct);
            }

            await store.AuditAsync(null, actor.UserId, "provider.client_added", $"{number:D4} {client.BusinessName.Trim()}, plan {plan.Code}", ct);
        }, cancellationToken);
        return (accountId, number);
    }

    public async Task SaveNotesAsync(ProviderActor actor, Guid accountId, ProviderNotes notes, CancellationToken cancellationToken = default)
    {
        var client = await GetAsync(accountId, cancellationToken);
        await ChangeAsync(actor, client, "provider.notes_changed", "contact details changed",
            ct => store.SaveNotesAsync(accountId, notes, clock.UtcNow, ct), cancellationToken);
    }

    /// <summary>Plan, end date and limits: also how a trial is extended or becomes a paid plan. Nothing the client recorded changes.</summary>
    public async Task SetServiceAsync(ProviderActor actor, Guid accountId, ProviderService service, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(service);
        Check(service);
        var client = await GetAsync(accountId, cancellationToken);
        var plan = await PlanAsync(service.PlanCode, cancellationToken);
        var own = await store.ModulesAsync(accountId, cancellationToken);
        if (!SellsSomething(plan, own, clock.UtcNow))
        {
            throw new ProviderException("On that plan the client would have nothing to sell with. Switch on a way of selling first.");
        }

        var ends = service.EndsAt is { } e ? "ends " + Day(e)
            : client.StartedAt is null && plan.DurationDays is { } days ? $"{days} days from the first device" : "no end date";
        await ChangeAsync(actor, client, "provider.service_changed",
            $"plan {plan.Code}, {ends}, stores {Limit(service.MaxStores ?? plan.MaxStores)}, devices {Limit(service.MaxDevices ?? plan.MaxDevices)}",
            ct => store.SetServiceAsync(accountId, service, ct), cancellationToken);
    }

    /// <summary>Adds days to the end date; a service that already ended gets them from today.</summary>
    /// <param name="shownEnd">The end date the page showed. Pressing the button twice, or an old page, then can't add the days twice.</param>
    public async Task ExtendAsync(ProviderActor actor, Guid accountId, int days, DateTimeOffset? shownEnd, CancellationToken cancellationToken = default)
    {
        if (days is < 1 or > 3660)
        {
            throw new ProviderException("Give 1 to 3660 days.");
        }

        var c = await GetAsync(accountId, cancellationToken);
        if (c.EndsAt is not { } ends)
        {
            throw new ProviderException(c.StartedAt is null ? "Their days start with their first device." : "This client has no end date.");
        }

        if (shownEnd != ends)
        {
            throw new ProviderException($"Not extended: the end date changed since you opened this page. It is now {Day(ends)}. Check it, then extend again if you still want to.");
        }

        var now = clock.UtcNow;
        var until = (ends > now ? ends : now).AddDays(days);
        await ChangeAsync(actor, c, "provider.extended", $"{days} days, ends {Day(until)}",
            ct => store.SetServiceAsync(accountId, new(c.PlanCode, until, c.MaxStores, c.MaxDevices), ct), cancellationToken);
    }

    public async Task SetSuspendedAsync(ProviderActor actor, Guid accountId, bool suspended, string? reason, CancellationToken cancellationToken = default)
    {
        var client = await GetAsync(accountId, cancellationToken);
        await ChangeAsync(actor, client, suspended ? "provider.suspended" : "provider.resumed", Short(reason, suspended ? "suspended" : "resumed"),
            ct => store.SetSuspendedAsync(accountId, suspended, ct), cancellationToken);
    }

    public async Task<IReadOnlyList<ClientModule>> ModulesAsync(ProviderClient client, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        var plan = await PlanAsync(client.PlanCode, cancellationToken);
        var own = await store.ModulesAsync(client.AccountId, cancellationToken);
        var info = Info(plan, own);
        return PlanFeatures.All.Select(m => new ClientModule(m, info.Includes(m, clock.UtcNow), InPlan(plan, m),
            own.FirstOrDefault(o => o.Module == m && o.Included)?.EndsAt)).ToList();
    }

    /// <summary>Gives the client exactly these modules. A module that has an end date and stays on keeps it, unless a new one is given.</summary>
    public async Task SetModulesAsync(ProviderActor actor, Guid accountId, IReadOnlyCollection<string> on, IReadOnlyDictionary<string, DateTimeOffset?> ends,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ends);
        var client = await GetAsync(accountId, cancellationToken);
        var plan = await PlanAsync(client.PlanCode, cancellationToken);
        var own = await store.ModulesAsync(accountId, cancellationToken);
        var now = clock.UtcNow;
        var changes = Changes(plan, own, on, ends, now);
        if (changes.Count == 0)
        {
            return;
        }

        await ChangeAsync(actor, client, "provider.modules_changed",
            string.Join(", ", changes.Select(c => $"{c.Module} {(on.Contains(c.Module) ? "on" : "off")}")), async ct =>
            {
                foreach (var (module, included) in changes)
                {
                    await store.SetModuleAsync(accountId, module, included, included == true ? ends.GetValueOrDefault(module) : null, now, ct);
                }
            }, cancellationToken);
    }

    /// <summary>
    /// The off switch (Sprint 17): takes a feature away from every client until it is switched on again, for when it breaks. What
    /// each client bought and each store's own switches stay as they are.
    /// </summary>
    public async Task SetFeatureStoppedAsync(ProviderActor actor, string module, bool stopped, string? reason, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (!PlanFeatures.Stoppable.Contains(module))
        {
            throw new ProviderException("That can't be switched off for everyone. A way of selling is changed on each client's own page.");
        }

        await store.ExecuteAsync(async ct =>
        {
            if (!await store.SetFeatureStoppedAsync(module, stopped, ct))
            {
                throw new ProviderException($"{PlanFeatures.Describe(module)} is already {(stopped ? "off" : "on")}.");
            }

            await store.AuditAsync(null, actor.UserId, stopped ? "provider.feature_stopped" : "provider.feature_started",
                $"- {PlanFeatures.Describe(module)}: {Short(reason, "no reason given")}", ct);
        }, cancellationToken);
    }

    /// <summary>Everything that needs a look, newest first: what the server logged, and devices that stopped uploading.</summary>
    /// <param name="accountId">One client's only.</param>
    public async Task<IReadOnlyList<ProviderProblem>> ProblemsAsync(Guid? accountId = null, CancellationToken cancellationToken = default)
    {
        var now = clock.UtcNow;
        var quiet = (await store.DevicesAsync(accountId, cancellationToken))
            .Where(d => !d.Blocked && d.LastUploadAt is { } last && now - last > Portal.PortalDashboardHandler.QuietDevice)
            .Select(d => new ProviderProblem("quiet", d.AccountId, d.ClientNumber, d.Business, d.Name, d.Store, string.Empty, 1, d.LastUploadAt!.Value));
        return (await store.ProblemsAsync(cancellationToken)).Where(p => accountId is null || p.AccountId == accountId).Concat(quiet)
            .OrderByDescending(p => p.At).ToList();
    }

    /// <summary>Blocks one device: its next contact with the cloud is refused. What is on the device stays there.</summary>
    public async Task BlockDeviceAsync(ProviderActor actor, ProviderDevice device, string? reason, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(device);
        var client = await GetAsync(device.AccountId, cancellationToken);
        await ChangeAsync(actor, client, "provider.device_blocked", $"{device.Name} at {device.Store}: {Short(reason, "no reason given")}",
            ct => store.BlockDeviceAsync(device.Id, "blocked by the provider: " + Short(reason, "no reason given"), clock.UtcNow, ct), cancellationToken);
    }

    /// <summary>
    /// A link for a new owner to choose their own password. Returns the code to put in the link, or null when it is emailed
    /// instead, because the client already has a sign-in or records.
    /// </summary>
    public async Task<string?> InviteAsync(ProviderActor actor, Guid accountId, CancellationToken cancellationToken = default)
    {
        var client = await GetAsync(accountId, cancellationToken);
        if (client.TenantId is not null || client.HasOwner)
        {
            await EmailLinkAsync(actor, client, null, cancellationToken);
            return null;
        }

        var code = CloudSecrets.NewToken();
        var name = (await store.NotesAsync(accountId, cancellationToken)).OwnerName;
        await ChangeAsync(actor, client, "provider.owner_invited", "link shown to the provider", async ct =>
        {
            if (!await store.InviteNewOwnerAsync(ids.NewId(), accountId, name, CloudSecrets.Hash(code), ct))
            {
                throw new ProviderException("This client has no email address, or already has a sign-in.");
            }
        }, cancellationToken);
        return code;
    }

    /// <summary>For an owner who lost the password or phone: a link goes to the owner's own email address. The provider doesn't see it.</summary>
    public async Task ResetOwnerAsync(ProviderActor actor, Guid accountId, Guid ownerId, CancellationToken cancellationToken = default) =>
        await EmailLinkAsync(actor, await GetAsync(accountId, cancellationToken), ownerId, cancellationToken);

    public async Task RequestVisitAsync(ProviderActor actor, Guid accountId, string? reason, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var client = await GetAsync(accountId, cancellationToken);
        var why = (reason ?? string.Empty).Trim();
        await ChangeAsync(actor, client, "provider.records_requested", Short(why, "-"), async ct =>
        {
            var answer = await store.RequestVisitAsync(ids.NewId(), accountId, actor.Name, why, ct);
            if (answer != "asked")
            {
                throw new ProviderException(answer switch
                {
                    "no_records" => "This client has no records yet.",
                    "no_reason" => "Say why you need to look. The owner reads it before they answer.",
                    _ => "There is already a request or an open visit for this client.",
                });
            }
        }, cancellationToken);
    }

    public async Task EndVisitAsync(ProviderActor actor, Guid accountId, CancellationToken cancellationToken = default)
    {
        var client = await GetAsync(accountId, cancellationToken);
        await ChangeAsync(actor, client, "provider.records_closed", "closed by the provider", ct => store.EndVisitAsync(accountId, ct), cancellationToken);
    }

    /// <summary>
    /// Called before each page of a client's reports is read. Refuses without an allowed, running visit (the database refuses
    /// too) and writes which page is opened, so the owner sees it. No line, no page.
    /// </summary>
    public async Task<ProviderVisit> EnterRecordsAsync(ProviderActor actor, ProviderClient client, string page, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        var visit = (await store.VisitsAsync(client.AccountId, cancellationToken)).FirstOrDefault(v => v.IsOpen(clock.UtcNow))
                    ?? throw new ProviderException("The owner's permission has ended or was not given.");
        await ChangeAsync(actor, client, "provider.records_viewed", page, _ => Task.CompletedTask, cancellationToken);
        return visit;
    }

    private async Task EmailLinkAsync(ProviderActor actor, ProviderClient client, Guid? ownerId, CancellationToken cancellationToken) =>
        await ChangeAsync(actor, client, ownerId is null ? "provider.owner_invited" : "provider.owner_reset", "link emailed to the owner only", async ct =>
        {
            if (!await store.EmailOwnerLinkAsync(ids.NewId(), client.AccountId, ownerId, ct))
            {
                throw new ProviderException("There is no email address to send the link to. Add this owner on the server: tm-admin.sh portal-user create.");
            }
        }, cancellationToken);

    private Task ChangeAsync(ProviderActor actor, ProviderClient client, string action, string detail, Func<CancellationToken, Task> change,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        return store.ExecuteAsync(async ct =>
        {
            await change(ct);
            await store.AuditAsync(client.TenantId, actor.UserId, action, $"{client.Number} {detail}", ct);
        }, cancellationToken);
    }

    private async Task<ProviderPlan> PlanAsync(string code, CancellationToken ct) =>
        (await store.PlansAsync(ct)).FirstOrDefault(p => p.Code == code) ?? throw new ProviderException("Choose a plan.");

    private static void Check(ProviderService service)
    {
        if (service.MaxStores is < 1 or > 10_000 || service.MaxDevices is < 1 or > 10_000)
        {
            throw new ProviderException("Stores and devices must be 1 or more, or empty for the plan's number.");
        }
    }

    /// <summary>The rows to write so that the client has exactly <paramref name="on"/>; null puts a module back to the plan.</summary>
    private static List<(string Module, bool? Included)> Changes(ProviderPlan plan, IReadOnlyList<ProviderModule> own, IReadOnlyCollection<string> on,
        IReadOnlyDictionary<string, DateTimeOffset?>? ends, DateTimeOffset now)
    {
        if (on.FirstOrDefault(m => !PlanFeatures.All.Contains(m)) is { } unknown)
        {
            throw new ProviderException($"Unknown module '{unknown}'.");
        }

        if (!PlanFeatures.SellingModules.Any(on.Contains))
        {
            throw new ProviderException("Keep at least one way of selling: store, carinderia, fast food or computers.");
        }

        if (ends?.FirstOrDefault(e => e.Value <= now) is { Value: not null } past)
        {
            throw new ProviderException($"The end date of {PlanFeatures.Describe(past.Key)} has passed.");
        }

        var info = Info(plan, own);
        var result = new List<(string, bool?)>();
        foreach (var module in PlanFeatures.All)
        {
            var wanted = on.Contains(module);
            var mine = own.FirstOrDefault(o => o.Module == module);
            if (wanted == info.Includes(module, now) && (!wanted || mine?.EndsAt == ends?.GetValueOrDefault(module) || InPlan(plan, module)))
            {
                continue;
            }

            result.Add((module, wanted == InPlan(plan, module) ? null : wanted));
        }

        return result;
    }

    private static bool SellsSomething(ProviderPlan plan, IReadOnlyList<ProviderModule> own, DateTimeOffset now) =>
        PlanFeatures.SellingModules.Any(m => Info(plan, own).Includes(m, now));

    private static bool InPlan(ProviderPlan plan, string module) =>
        module == PlanFeatures.Store || plan.Features.Contains(PlanFeatures.Everything) || plan.Features.Contains(module);

    private static AccountInfo Info(ProviderPlan p, IReadOnlyList<ProviderModule> own) =>
        new(Guid.Empty, null, new PlanInfo(p.Code, p.Name, p.MaxStores, p.MaxDevices, p.Features, p.DurationDays, p.GraceDays, p.IsTrial), false, null,
            default, null, null, own.Select(m => new AccountModule(m.Module, m.Included, m.EndsAt)).ToList());

    private static string Day(DateTimeOffset at) => at.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    private static string Limit(int? limit) => limit?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "no limit";

    private static string Short(string? text, string otherwise) =>
        string.IsNullOrWhiteSpace(text) ? otherwise : text.Trim()[..Math.Min(text.Trim().Length, 300)];
}
