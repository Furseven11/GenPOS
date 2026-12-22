using System.Text.Json;
using UniversalPOS.Contracts.Sync;

namespace UniversalPOS.Application.Sync;

/// <summary>One change of the server's master store, in sequence order.</summary>
public sealed record MasterChange(long Seq, string Kind, Guid Id, long RowVersion, string PayloadJson);

/// <summary>Read side of the server's master store (Sprint 10 Step 3), always for one business.</summary>
public interface ICloudMasterPull
{
    Task<IReadOnlyList<MasterChange>> AfterAsync(Guid tenantId, long after, int max, CancellationToken cancellationToken = default);
}

/// <summary>
/// Server side of the download: the business's master data changed after the device's cursor. The business comes from the
/// device's token, never from the request.
/// </summary>
public sealed class PullMasterHandler(ICloudMasterPull store)
{
    public const string Stream = "master";
    public const int MaxPage = 500;

    public async Task<PullResponse> HandleAsync(Guid tenantId, long after, int max, CancellationToken cancellationToken = default)
    {
        var take = Math.Clamp(max, 1, MaxPage);
        var rows = await store.AfterAsync(tenantId, Math.Max(0, after), take + 1, cancellationToken);
        var page = rows.Take(take).ToList();
        var changes = page.Select(r =>
        {
            using var doc = JsonDocument.Parse(r.PayloadJson);
            return new SyncChangeDto(r.Seq, r.Kind, r.Id, r.RowVersion, doc.RootElement.Clone());
        }).ToList();
        return new PullResponse(Stream, page.Count == 0 ? Math.Max(0, after) : page[^1].Seq, rows.Count > take, changes);
    }
}
