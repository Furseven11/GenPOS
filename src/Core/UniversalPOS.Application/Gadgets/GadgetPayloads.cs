using System.Text.Json;
using System.Text.Json.Serialization;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Gadgets;

namespace UniversalPOS.Application.Gadgets;

/// <summary>
/// Outbox events of the Computers and gadgets module (docs/SPRINT-14.md §9). Every event carries the document's own facts
/// besides the new entry, so the order they arrive in does not matter.
/// </summary>
public static class GadgetEvents
{
    public const string Serials = "gadgets.serials";
    public const string Quotation = "gadgets.quotation";
    public const string Job = "gadgets.job";
    public const string Reservation = "gadgets.reservation";
    public const string Installment = "gadgets.installment";

    /// <summary>Stock given free under warranty, or back from the supplier. Only the server needs it.</summary>
    public const string Stock = "gadgets.stock";
    public const string SettingsUpdated = "settings.gadgets.updated";

    /// <summary>The events other devices of the store download.</summary>
    public static IReadOnlyList<string> Shared { get; } = [Serials, Quotation, Job, Reservation, Installment];

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
}

public sealed record SerialEntryPayload(Guid Id, Guid ProductId, string Sku, string ProductName, string Serial, string? Serial2, SerialEntryType Type,
    Guid UserId, string? UserName, DateTimeOffset OccurredAt, Guid? DocumentId, string? DocumentNumber, string? Party, string? Note,
    DateOnly? ReplaceUntil, DateOnly? WarrantyUntil, WarrantyBy? WarrantyBy)
{
    public SerialEntry ToEntry(Guid deviceId) => new(Id, Type, deviceId, UserId, UserName, OccurredAt.ToUniversalTime(), DocumentId, DocumentNumber, Party,
        Note, ReplaceUntil, WarrantyUntil, WarrantyBy);
}

public sealed record SerialsPayload(Guid Id, Guid TenantId, Guid BranchId, Guid DeviceId, IReadOnlyList<SerialEntryPayload> Entries)
{
    /// <summary>Units in one event; a big delivery goes up in parts.</summary>
    public const int MaxEntries = 200;
}

public sealed record GadgetStockPayload(Guid Id, Guid JobId, string JobNumber, Guid TenantId, Guid BranchId, Guid DeviceId, DateTimeOffset OccurredAt,
    IReadOnlyList<Inventory.TransferMovementPayload> Movements);

/// <summary>The whole quotation; the highest version wins.</summary>
public sealed record QuotationPayload(Guid Id, Guid TenantId, Guid BranchId, Guid DeviceId, string Number, bool IsPackage, string Title,
    QuotationStatus Status, Guid? CustomerId, string? CustomerName, string? Phone, DateOnly? ValidUntil, string? Notes, string? PreparedBy, Guid? SaleId,
    string? SaleNumber, IReadOnlyList<AgreedLine> Lines, DateTimeOffset CreatedAt, Guid? CreatedBy, DateTimeOffset UpdatedAt, long RowVersion)
{
    public static QuotationPayload From(Quotation q)
    {
        ArgumentNullException.ThrowIfNull(q);
        return new(q.Id, q.TenantId, q.BranchId, q.DeviceId, q.Number, q.IsPackage, q.Title, q.Status, q.CustomerId, q.CustomerName, q.Phone, q.ValidUntil,
            q.Notes, q.PreparedBy, q.SaleId, q.SaleNumber, q.Lines, q.CreatedAt, q.CreatedBy, q.UpdatedAt, q.RowVersion);
    }

    /// <summary>A new copy, or <paramref name="known"/> brought up to this version.</summary>
    public Quotation ToQuotation(Quotation? known = null)
    {
        var q = known ?? new Quotation(Id, TenantId, BranchId, DeviceId, Number, IsPackage, CreatedAt.ToUniversalTime(), CreatedBy ?? DeviceId);
        q.ApplyRemote(Status, Title, CustomerId, CustomerName, Phone, ValidUntil, Notes, PreparedBy, SaleId, SaleNumber, Lines, RowVersion,
            UpdatedAt.ToUniversalTime());
        return q;
    }
}

public sealed record JobEntryPayload(Guid Id, JobEntryType Type, Guid DeviceId, Guid UserId, string? UserName, DateTimeOffset OccurredAt, string? Note,
    string? Party, Guid? ApprovedBy, Guid? SaleId, string? SaleNumber, string? NewSerial, IReadOnlyList<AgreedLine>? Lines);

/// <param name="Id">The entry's id for the log; the job's own id is <paramref name="JobId"/>.</param>
public sealed record JobPayload(Guid Id, Guid JobId, Guid TenantId, Guid BranchId, Guid DeviceId, Guid OpenedOnDeviceId, string Number, JobDetails Details,
    DateTimeOffset OpenedAt, JobEntryPayload Entry)
{
    public static JobPayload From(JobOrder j, JobEntry e)
    {
        ArgumentNullException.ThrowIfNull(j);
        ArgumentNullException.ThrowIfNull(e);
        return new(e.Id, j.Id, j.TenantId, j.BranchId, e.DeviceId, j.DeviceId, j.Number, new JobDetails(j.Kind, j.CustomerName, j.Phone, j.ItemName,
                j.Serial, j.Problem, j.Accessories, j.CustomerId, j.ProductId, j.SaleId, j.SaleNumber, j.SoldOn, j.ReplaceUntil, j.WarrantyUntil,
                j.WarrantyBy), j.OpenedAt,
            new JobEntryPayload(e.Id, e.Type, e.DeviceId, e.UserId, e.UserName, e.OccurredAt, e.Note, e.Party, e.ApprovedBy, e.SaleId, e.SaleNumber,
                e.NewSerial, e.Lines.Count == 0 ? null : e.Lines));
    }

    public JobOrder ToJob() => new(JobId, TenantId, BranchId, OpenedOnDeviceId, Number, Details, OpenedAt.ToUniversalTime());

    public JobEntry ToEntry() => new(Entry.Id, Entry.Type, Entry.DeviceId, Entry.UserId, Entry.UserName, Entry.OccurredAt.ToUniversalTime(), Entry.Note,
        Entry.Party, Entry.ApprovedBy, Entry.SaleId, Entry.SaleNumber, Entry.NewSerial, Entry.Lines);
}

public sealed record ReservationEntryPayload(Guid Id, ReservationEntryType Type, Guid DeviceId, Guid UserId, string? UserName, DateTimeOffset OccurredAt,
    decimal Amount, string? MethodCode, string? MethodName, string? Reference, string? Number, string? Note, Guid? SaleId, Guid? ApprovedBy, DateOnly? Date);

/// <param name="Id">The entry's id for the log; the reservation's own id is <paramref name="ReservationId"/>.</param>
public sealed record ReservationPayload(Guid Id, Guid ReservationId, Guid TenantId, Guid BranchId, Guid DeviceId, Guid MadeOnDeviceId, string Number,
    bool IsPreOrder, Guid? CustomerId, string CustomerName, string? Phone, IReadOnlyList<AgreedLine> Lines, DateOnly Date, string? Rule, string? Notes,
    DateTimeOffset CreatedAt, ReservationEntryPayload Entry)
{
    public static ReservationPayload From(Reservation r, ReservationEntry e)
    {
        ArgumentNullException.ThrowIfNull(r);
        ArgumentNullException.ThrowIfNull(e);
        return new(e.Id, r.Id, r.TenantId, r.BranchId, e.DeviceId, r.DeviceId, r.Number, r.IsPreOrder, r.CustomerId, r.CustomerName, r.Phone, r.Lines,
            r.FirstDate, r.Rule, r.Notes, r.CreatedAt,
            new ReservationEntryPayload(e.Id, e.Type, e.DeviceId, e.UserId, e.UserName, e.OccurredAt, e.Amount.Amount, e.MethodCode, e.MethodName, e.Reference,
                e.Number, e.Note, e.SaleId, e.ApprovedBy, e.Date));
    }

    public Reservation ToReservation() => new(ReservationId, TenantId, BranchId, MadeOnDeviceId, Number, IsPreOrder, CustomerId, CustomerName, Phone, Lines,
        Date, Rule, Notes, CreatedAt.ToUniversalTime());

    public ReservationEntry ToEntry() => new(Entry.Id, Entry.Type, Entry.DeviceId, Entry.UserId, Entry.UserName, Entry.OccurredAt.ToUniversalTime(),
        new Money(Entry.Amount), Entry.MethodCode, Entry.MethodName, Entry.Reference, Entry.Number, Entry.Note, Entry.SaleId, Entry.ApprovedBy, Entry.Date);
}

public sealed record InstallmentEntryPayload(Guid Id, InstallmentEntryType Type, Guid DeviceId, Guid UserId, string? UserName, DateTimeOffset OccurredAt,
    decimal Amount, decimal Fee, string? Reference, DateOnly? PaidOn, Guid? Undoes, string? Note);

/// <param name="Id">The entry's id for the log, or the installment's own id when it is new and has no entry yet.</param>
public sealed record InstallmentPayload(Guid Id, Guid InstallmentId, Guid TenantId, Guid BranchId, Guid DeviceId, Guid SoldOnDeviceId, Guid SaleId,
    string SaleNumber, string Lender, int Months, string ApprovalCode, decimal Amount, string? CustomerName, DateTimeOffset SoldAt,
    InstallmentEntryPayload? Entry)
{
    public static InstallmentPayload From(Installment i, InstallmentEntry? e)
    {
        ArgumentNullException.ThrowIfNull(i);
        return new(e?.Id ?? i.Id, i.Id, i.TenantId, i.BranchId, e?.DeviceId ?? i.DeviceId, i.DeviceId, i.SaleId, i.SaleNumber, i.Lender, i.Months,
            i.ApprovalCode, i.Amount.Amount, i.CustomerName, i.SoldAt,
            e is null ? null : new InstallmentEntryPayload(e.Id, e.Type, e.DeviceId, e.UserId, e.UserName, e.OccurredAt, e.Amount.Amount, e.Fee.Amount,
                e.Reference, e.PaidOn, e.Undoes, e.Note));
    }

    public Installment ToInstallment() => new(InstallmentId, TenantId, BranchId, SoldOnDeviceId, SaleId, SaleNumber, Lender, Months, ApprovalCode,
        new Money(Amount), CustomerName, SoldAt.ToUniversalTime());

    public InstallmentEntry? ToEntry() => Entry is not { } e ? null : new InstallmentEntry(e.Id, e.Type, e.DeviceId, e.UserId, e.UserName,
        e.OccurredAt.ToUniversalTime(), new Money(e.Amount), new Money(e.Fee), e.Reference, e.PaidOn, e.Undoes, e.Note);
}
