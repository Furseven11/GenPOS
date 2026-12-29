using System.Text.Json;
using System.Text.Json.Nodes;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Application.Sync;

namespace UniversalPOS.Application.Portal;

/// <param name="Kind">One of <see cref="DeviceLogKinds.All"/>, or null for everything.</param>
/// <param name="NeedsLook">Only the lines worth a look.</param>
/// <param name="Page">From 1.</param>
public sealed record PortalLogFilter(Guid? StoreId, Guid? DeviceId, Guid? UserId, string? Kind, bool NeedsLook, DateTimeOffset From, DateTimeOffset To, int Page = 1);

/// <summary>A line with the names behind its ids.</summary>
/// <param name="Subject">The product, customer, supplier or person it is about.</param>
public sealed record PortalLogRow(PortalLogLine Line, string Device, Guid? StoreId, string Store, string? Person, string? Subject, string? ApprovedBy, string? Requester);

public sealed record PortalLogView(IReadOnlyList<PortalLogRow> Rows, bool More, IReadOnlyList<PortalDevice> Devices, IReadOnlyList<PortalNamed> People,
    IReadOnlyList<PortalDevice> TooOld);

/// <summary>What happened on each counter (docs/SPRINT-35.md): its own audit trail plus the sales it uploaded, newest first.</summary>
public sealed class PortalDeviceLogHandler(IPortalDeviceLogs logs, IPortalQueries queries, IPortalCatalogStore catalog)
{
    public const int PageSize = 100;

    /// <summary>The first app that sends its log.</summary>
    public static readonly Version FirstApp = new(0, 40, 0);

    /// <summary>Beyond this many pages a shorter period or a filter is quicker.</summary>
    public const int MaxPage = 50;

    public async Task<PortalLogView> PageAsync(PortalActor actor, PortalLogFilter filter, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(filter);
        var skip = (Math.Clamp(filter.Page, 1, MaxPage) - 1) * PageSize;
        var found = await logs.ListAsync(actor.TenantId, filter, skip + PageSize + 1, cancellationToken);
        var lines = found.Skip(skip).Take(PageSize).ToList();
        var devices = await queries.DevicesAsync(actor.TenantId, cancellationToken);
        var stores = (await queries.StoresAsync(actor.TenantId, cancellationToken)).ToDictionary(s => s.Id, s => s.Name);
        var people = (await catalog.MasterAsync(actor.TenantId, "user", cancellationToken))
            .Select(u => new PortalNamed(u.Id, NameOf(u.PayloadJson))).Where(u => u.Name.Length > 0).OrderBy(u => u.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        var personNames = people.ToDictionary(p => p.Id, p => p.Name);
        var subjects = await logs.NamesAsync(actor.TenantId,
            lines.Where(l => l.EntityType is "product" or "customer" or "supplier").Select(l => l.EntityId).Distinct().ToList(), cancellationToken);
        var byId = devices.ToDictionary(d => d.Id);

        string? Person(string? id) => Guid.TryParse(id, out var g) ? personNames.GetValueOrDefault(g) : null;
        var rows = lines.Select(l => new PortalLogRow(l, byId.GetValueOrDefault(l.DeviceId)?.Name ?? "Removed counter", l.StoreId,
            stores.GetValueOrDefault(l.StoreId) ?? string.Empty, l.UserId is { } u ? personNames.GetValueOrDefault(u) : null,
            l.EntityType == "user" ? personNames.GetValueOrDefault(l.EntityId) : subjects.GetValueOrDefault(l.EntityId),
            Person(l.Facts.GetValueOrDefault("approvedBy")), Person(l.Facts.GetValueOrDefault("requester")))).ToList();
        var shown = devices.Where(d => (filter.StoreId is null || d.StoreId == filter.StoreId) && (filter.DeviceId is null || d.Id == filter.DeviceId));
        return new PortalLogView(rows, found.Count > skip + PageSize && filter.Page < MaxPage, devices, people,
            shown.Where(d => !d.IsBlocked && !(Version.TryParse(d.AppVersion, out var v) && v >= FirstApp)).ToList());
    }

    private static string NameOf(string json)
    {
        try
        {
            var payload = JsonNode.Parse(json);
            return payload?["displayName"]?.GetValue<string>() ?? payload?["username"]?.GetValue<string>() ?? string.Empty;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return string.Empty;
        }
    }
}
