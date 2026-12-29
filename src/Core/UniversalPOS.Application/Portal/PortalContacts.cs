using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Application.Customers;
using UniversalPOS.Application.Purchasing;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Customers;
using UniversalPOS.Domain.Purchasing;

namespace UniversalPOS.Application.Portal;

public enum PortalContactKind
{
    Customer = 1,
    Supplier = 2,
}

/// <param name="Balance">What the customer owes the stores, or what the stores owe the supplier; below zero is an advance.</param>
public sealed record PortalContactRow(Guid Id, string Code, string Name, string? Phone, decimal CreditLimit, int? TermsDays, string Status, decimal Balance);

public sealed record PortalContactsView(IReadOnlyList<PortalContactRow> Rows, int Total, int Page, int PageSize, string? Search);

/// <param name="ContactPerson">Suppliers only.</param>
/// <param name="CreditLimit">Customers only: the most one may owe at one store; 0 is cash only.</param>
public sealed record PortalContactDetails(string Name, string? ContactPerson, string? Phone, string? Address, string? Notes, decimal CreditLimit, int? TermsDays,
    string Status = "Active");

public sealed record PortalContactEdit(Guid Id, long RowVersion, string Code, PortalContactDetails Details, IReadOnlyList<PortalStoreBalance> Balances);

/// <summary>
/// Customers and suppliers on the portal (docs/SPRINT-23.md). The same rules as on a device, by the same domain classes; every device downloads the
/// change. Balances are only shown here; a supplier's payments are in PortalPayables, a customer's are made on the till. A supplier's TIN is encrypted by a device, so it is changed there.
/// </summary>
public sealed class PortalContactsHandler(IPortalCatalogStore store, IPortalQueries queries, IPortalAuditLog audit, IClock clock, IAccountStore accounts)
{
    public const int PageSize = 50;

    public async Task<PortalContactsView> ListAsync(PortalActor actor, PortalContactKind kind, string? search, int page, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var text = string.IsNullOrWhiteSpace(search) ? null : search.Trim();
        var balances = (await store.BalancesAsync(actor.TenantId, Kind(kind), null, cancellationToken)).GroupBy(b => b.ContactId)
            .ToDictionary(g => g.Key, g => g.Sum(b => b.Balance));
        var rows = (await store.MasterAsync(actor.TenantId, Kind(kind), cancellationToken)).Select(r => Read(r, kind))
            .Where(c => text is null || new[] { c.Code, c.Details.Name, c.Details.Phone, c.Details.ContactPerson }
                .Any(t => t?.Contains(text, StringComparison.CurrentCultureIgnoreCase) == true))
            .OrderBy(c => c.Details.Status == "Inactive").ThenBy(c => c.Details.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(c => c.Code, StringComparer.Ordinal)
            .ToList();
        page = Math.Clamp(page, 1, Math.Max(1, (rows.Count + PageSize - 1) / PageSize));
        return new PortalContactsView(rows.Skip((page - 1) * PageSize).Take(PageSize).Select(c => new PortalContactRow(c.Id, c.Code, c.Details.Name, c.Details.Phone,
            c.Details.CreditLimit, c.Details.TermsDays, c.Details.Status, balances.GetValueOrDefault(c.Id))).ToList(), rows.Count, page, PageSize, text);
    }

    public async Task<PortalContactEdit> GetAsync(PortalActor actor, PortalContactKind kind, Guid id, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var contact = Read(await FindAsync(actor, kind, id, cancellationToken), kind);
        var stores = (await queries.StoresAsync(actor.TenantId, cancellationToken)).ToDictionary(s => s.Id, s => s.Name);
        var balances = (await store.BalancesAsync(actor.TenantId, Kind(kind), id, cancellationToken)).Where(b => b.Balance != 0)
            .Select(b => new PortalStoreBalance(stores.GetValueOrDefault(b.StoreId, "A branch"), b.Balance)).OrderBy(b => b.Store, StringComparer.CurrentCultureIgnoreCase);
        return contact with { Balances = balances.ToList() };
    }

    /// <param name="id">Made with the page, so a form sent twice adds one record.</param>
    /// <param name="code">Empty: the next of the portal's own codes, which no till gives out by itself.</param>
    public async Task AddAsync(PortalActor actor, PortalContactKind kind, Guid id, string? code, PortalContactDetails input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(input);
        await PortalPlan.EnsureCentralAsync(accounts, actor, cancellationToken);
        if (id == Guid.Empty)
        {
            throw new PortalCatalogException("Open the page again and redo it.");
        }

        var all = (await store.MasterAsync(actor.TenantId, Kind(kind), cancellationToken)).Select(r => Read(r, kind)).ToList();
        if (all.Any(c => c.Id == id))
        {
            return;
        }

        // A code is never given twice: the counters keep the one of a deleted record.
        var gone = (await store.DeletedAsync(actor.TenantId, Kind(kind), cancellationToken)).Select(r => Read(r, kind).Code).ToList();
        var wanted = string.IsNullOrWhiteSpace(code) ? NextCode(kind, all.Select(c => c.Code).Concat(gone)) : code.Trim().ToUpperInvariant();
        if (all.FirstOrDefault(c => string.Equals(c.Code, wanted, StringComparison.OrdinalIgnoreCase)) is { } taken)
        {
            throw new PortalCatalogException($"The code {wanted} is already used by {taken.Details.Name}.");
        }

        if (gone.Any(c => string.Equals(c, wanted, StringComparison.OrdinalIgnoreCase)))
        {
            throw new PortalCatalogException($"The code {wanted} belongs to a {Kind(kind)} you deleted. Type another code, or leave it empty.");
        }

        EnsureNameFree(kind, all, id, input);
        var now = clock.UtcNow;
        var payload = Checked(actor.TenantId, id, wanted, kind, input, now);
        payload["rowVersion"] = 1;
        payload["updatedAt"] = now;
        if (!await store.SaveAsync(actor.TenantId, actor.UserId, [new PortalMasterWrite(Kind(kind), id, null, 0, 1, payload.ToJsonString())], now, cancellationToken))
        {
            throw new PortalCatalogException("It could not be added. Try again.");
        }

        // The code only, as in the devices' audit log: no names or numbers of people.
        await audit.WriteAsync(actor.TenantId, actor.UserId, Kind(kind) + ".added", wanted, cancellationToken);
    }

    public async Task SaveAsync(PortalActor actor, PortalContactKind kind, Guid id, long rowVersion, PortalContactDetails input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(input);
        await PortalPlan.EnsureCentralAsync(accounts, actor, cancellationToken);
        var found = await FindAsync(actor, kind, id, cancellationToken);
        var changedMeanwhile = $"This {Kind(kind)} was changed on a counter while you were editing. Open it again and redo your change.";
        if (found.RowVersion != rowVersion)
        {
            throw new PortalCatalogException(changedMeanwhile);
        }

        var old = Read(found, kind);
        var now = clock.UtcNow;
        var made = Checked(actor.TenantId, id, old.Code, kind, input, now);
        var p = JsonNode.Parse(found.PayloadJson)!.AsObject();
        // Only what the page shows is replaced; a supplier's encrypted TIN and anything a newer app added stay as they are.
        var changes = Shown(kind).Where(f => !Same(p[f], made[f])).ToList();
        if (changes.Count == 0)
        {
            return;
        }

        if (changes.Contains("name") || changes.Contains("phone"))
        {
            EnsureNameFree(kind, (await store.MasterAsync(actor.TenantId, Kind(kind), cancellationToken)).Select(r => Read(r, kind)), id, input);
        }

        foreach (var field in changes)
        {
            p[field] = made[field]?.DeepClone();
        }

        var version = found.RowVersion + 1;
        p["rowVersion"] = version;
        p["updatedAt"] = now;
        if (!await store.SaveAsync(actor.TenantId, actor.UserId, [new PortalMasterWrite(Kind(kind), id, null, found.RowVersion, version, p.ToJsonString())], now,
                cancellationToken))
        {
            throw new PortalCatalogException(changedMeanwhile);
        }

        // Money and state with their values, personal details by the name of the box only.
        var told = changes.Select(f => f switch
        {
            "creditLimit" => string.Create(CultureInfo.InvariantCulture, $"credit limit {old.Details.CreditLimit:0.00} to {made[f]!.GetValue<decimal>():0.00}"),
            "termsDays" => $"terms {old.Details.TermsDays?.ToString(CultureInfo.InvariantCulture) ?? "none"} to {made[f]?.ToString() ?? "none"}",
            "status" => $"status {old.Details.Status} to {made[f]}",
            "contactPerson" => "contact person",
            _ => f,
        });
        await audit.WriteAsync(actor.TenantId, actor.UserId, Kind(kind) + ".edited", $"{old.Code}: {string.Join("; ", told)}", cancellationToken);
    }

    /// <summary>Checks the input with the devices' own rules and gives the record as a device would send it.</summary>
    private static JsonObject Checked(Guid tenantId, Guid id, string code, PortalContactKind kind, PortalContactDetails d, DateTimeOffset now) =>
        PortalNewProductHandler.Rule(() =>
        {
            object payload;
            if (kind == PortalContactKind.Customer)
            {
                if (d.CreditLimit > 99_999_999m)
                {
                    throw new DomainException("The credit limit can be at most 99,999,999.");
                }

                var c = new Customer(id, tenantId, code, d.Name, d.Phone, d.Address, d.Notes, new Money(d.CreditLimit), d.TermsDays, now, null);
                c.SetStatus(Status<CustomerStatus>(d.Status), now);
                payload = CustomerLedgerService.CustomerPayload(c);
            }
            else
            {
                var s = new Supplier(id, tenantId, code, d.Name, d.ContactPerson, d.Phone, d.Address, null, d.TermsDays, d.Notes, now, null);
                s.SetStatus(Status<SupplierStatus>(d.Status), now);
                payload = SupplierHandler.Payload(s);
            }

            return JsonSerializer.SerializeToNode(payload, JsonSerializerOptions.Web)!.AsObject();
        });

    private static T Status<T>(string status) where T : struct, Enum =>
        Enum.GetNames<T>().Contains(status, StringComparer.Ordinal) ? Enum.Parse<T>(status) : throw new DomainException("Choose one of the listed states.");

    /// <summary>As on a device: one supplier per name, and one customer per name and phone.</summary>
    private static void EnsureNameFree(PortalContactKind kind, IEnumerable<PortalContactEdit> all, Guid self, PortalContactDetails input)
    {
        var same = all.FirstOrDefault(c => c.Id != self && string.Equals(c.Details.Name, input.Name?.Trim(), StringComparison.CurrentCultureIgnoreCase)
            && (kind == PortalContactKind.Supplier || string.Equals(c.Details.Phone ?? string.Empty, input.Phone?.Trim() ?? string.Empty, StringComparison.Ordinal)));
        if (same is not null)
        {
            throw new PortalCatalogException(kind == PortalContactKind.Supplier ? $"{same.Details.Name} ({same.Code}) already exists."
                : $"{same.Details.Name} ({same.Code}) already exists with the same phone. Use that customer or add a phone number.");
        }
    }

    /// <summary>
    /// CW0001, SW0001. Tills number C0001 and S0001 on by themselves, also offline; a series of its own can never meet a code that a till gave out
    /// and has not uploaded yet, which the other devices would refuse.
    /// </summary>
    private static string NextCode(PortalContactKind kind, IEnumerable<string> codes)
    {
        var prefix = kind == PortalContactKind.Customer ? "CW" : "SW";
        var last = codes.Where(c => c.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .Select(c => int.TryParse(c.AsSpan(2), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0).DefaultIfEmpty(0).Max();
        return string.Create(CultureInfo.InvariantCulture, $"{prefix}{last + 1:0000}");
    }

    private async Task<PortalMasterRecord> FindAsync(PortalActor actor, PortalContactKind kind, Guid id, CancellationToken ct) =>
        await store.MasterAsync(actor.TenantId, Kind(kind), id, ct) ?? throw new PortalNotFoundException($"This {Kind(kind)} is not in your business.");

    private static PortalContactEdit Read(PortalMasterRecord r, PortalContactKind kind)
    {
        using var doc = JsonDocument.Parse(r.PayloadJson);
        var p = doc.RootElement;
        return new PortalContactEdit(r.Id, r.RowVersion, Text("code") ?? "?", new PortalContactDetails(Text("name") ?? "?",
            kind == PortalContactKind.Supplier ? Text("contactPerson") : null, Text("phone"), Text("address"), Text("notes"),
            p.TryGetProperty("creditLimit", out var limit) && limit.ValueKind == JsonValueKind.Number ? limit.GetDecimal() : 0,
            p.TryGetProperty("termsDays", out var terms) && terms.ValueKind == JsonValueKind.Number ? terms.GetInt32() : null, Text("status") ?? "Active"), []);

        string? Text(string name) => p.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    }

    private static string[] Shown(PortalContactKind kind) => kind == PortalContactKind.Customer
        ? ["name", "phone", "address", "notes", "creditLimit", "termsDays", "status"]
        : ["name", "contactPerson", "phone", "address", "notes", "termsDays", "status"];

    private static bool Same(JsonNode? a, JsonNode? b) =>
        a?.GetValueKind() == JsonValueKind.Number && b?.GetValueKind() == JsonValueKind.Number
            ? decimal.Parse(a.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture) == decimal.Parse(b.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture)
            : JsonNode.DeepEquals(a, b);

    private static string Kind(PortalContactKind kind) => kind == PortalContactKind.Customer ? "customer" : "supplier";
}
