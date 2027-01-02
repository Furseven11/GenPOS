using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Inventory;

namespace UniversalPOS.Application.Tests;

/// <summary>Only what a test puts in; real ones are read in DeliveryReportPersistenceTests and DeviceToCloudTests.</summary>
internal sealed partial class FakeStore : IDeliveryRepository
{
    public DeliveryFacts Deliveries { get; set; } = new([], Array.Empty<int>().ToLookup(_ => Guid.Empty, _ => (Reports.DeliveryLine)null!), false, [], []);

    public Task<IReadOnlyDictionary<Guid, BranchDelivery>> CopiesAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyDictionary<Guid, BranchDelivery>>(new Dictionary<Guid, BranchDelivery>());

    public void Add(BranchDelivery copy) => throw new NotSupportedException();

    public Task<DeliveryFacts> FactsAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc, BusinessArea? area, CancellationToken cancellationToken = default) => Task.FromResult(Deliveries);
}
