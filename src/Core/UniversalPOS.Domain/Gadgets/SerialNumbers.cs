using System.Security.Cryptography;
using System.Text;
using UniversalPOS.Domain.Common;

namespace UniversalPOS.Domain.Gadgets;

/// <summary>What identifies one unit of a product. Cables, thermal paste and the like have none and sell as usual.</summary>
public enum SerialTracking
{
    None = 0,
    Serial = 1,

    /// <summary>A phone or tablet with one IMEI.</summary>
    Imei = 2,

    /// <summary>A dual-SIM phone: two IMEIs, either of which finds the unit.</summary>
    DualImei = 3,
}

/// <summary>The serial of one unit: <see cref="First"/>, and the second IMEI of a dual-SIM phone.</summary>
public sealed record UnitSerial(string First, string? Second = null)
{
    public const int MaxLength = 60;

    /// <summary>Between the two IMEIs of one phone when written as text. Not a character makers use in serials.</summary>
    public const char Pair = '|';

    public string Text => Second is null ? First : $"{First}{Pair}{Second}";

    /// <summary>For receipts and screens: "SN: ABC123" or "IMEI: 35… / 35…".</summary>
    public string Display => Second is null ? First : $"{First} / {Second}";

    /// <summary>Upper case, no spaces, so a typed serial matches a scanned one.</summary>
    public static string Normalize(string? value)
    {
        var text = new string((value ?? string.Empty).Where(c => !char.IsWhiteSpace(c) && !char.IsControl(c)).ToArray()).ToUpperInvariant();
        if (text.Length == 0)
        {
            throw new DomainException("Scan or type the serial number.");
        }

        if (text.Length > MaxLength)
        {
            throw new DomainException($"A serial number is at most {MaxLength} characters.");
        }

        return text.Contains(Pair, StringComparison.Ordinal) ? throw new DomainException($"A serial number can't have the {Pair} sign.") : text;
    }

    /// <summary>Reads a serial as entered for a product and checks it against the product's kind.</summary>
    public static UnitSerial Parse(string? value, SerialTracking kind)
    {
        var parts = (value ?? string.Empty).Split(Pair);
        if (parts.Length > 2 || (parts.Length == 2 && kind != SerialTracking.DualImei))
        {
            throw new DomainException("That is more than one serial number for one unit.");
        }

        var first = Normalize(parts[0]);
        var second = parts.Length == 2 ? Normalize(parts[1]) : null;
        if (kind is SerialTracking.Imei or SerialTracking.DualImei)
        {
            CheckImei(first);
            if (second is not null)
            {
                CheckImei(second);
            }
        }

        return second == first ? throw new DomainException("Both IMEIs are the same. Scan the second one.") : new UnitSerial(first, second);
    }

    /// <summary>Several units of one line, each serial used once.</summary>
    public static IReadOnlyList<UnitSerial> ParseAll(IEnumerable<string>? values, SerialTracking kind, string productName)
    {
        var list = new List<UnitSerial>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var value in values ?? [])
        {
            UnitSerial serial;
            try
            {
                serial = Parse(value, kind);
            }
            catch (DomainException ex)
            {
                throw new DomainException($"{productName}: {ex.Message}");
            }

            if (!seen.Add(serial.First) || (serial.Second is not null && !seen.Add(serial.Second)))
            {
                throw new DomainException($"{productName}: {serial.Display} is scanned twice.");
            }

            list.Add(serial);
        }

        return list;
    }

    private static void CheckImei(string imei)
    {
        if (imei.Length != 15 || imei.Any(c => c is < '0' or > '9'))
        {
            throw new DomainException("An IMEI has 15 digits. Dial *#06# on the phone to see it.");
        }

        var sum = 0;
        for (var i = 0; i < 15; i++)
        {
            var d = imei[i] - '0';
            sum += i % 2 == 0 ? d : d * 2 / 10 + (d * 2 % 10);
        }

        if (sum % 10 != 0)
        {
            throw new DomainException($"{imei} is not a valid IMEI. Scan it again.");
        }
    }
}

/// <summary>Where a unit is now.</summary>
public enum SerialState
{
    InStock = 1,

    /// <summary>In stock, kept for a customer with a deposit.</summary>
    SetAside = 2,
    Sold = 3,

    /// <summary>Sent to another store.</summary>
    Moved = 4,

    /// <summary>Taken out of stock: damaged, lost, or the delivery was reversed.</summary>
    Removed = 5,

    /// <summary>The customer's unit is here for a claim or repair.</summary>
    InService = 6,

    /// <summary>A bad unit the store took over (swap or damaged return). Not for sale.</summary>
    Defective = 7,
    AtSupplier = 8,
}

public enum SerialEntryType
{
    Received = 1,

    /// <summary>Added by hand for stock that was here before serials were used.</summary>
    Registered = 2,
    Sold = 3,
    SaleVoided = 4,
    Returned = 5,
    ReturnedDamaged = 6,
    TransferOut = 7,
    TransferIn = 8,
    TransferBack = 9,
    Removed = 10,
    SetAside = 11,
    Freed = 12,

    /// <summary>Given to the customer in place of a bad unit, with the bad unit's warranty dates.</summary>
    GivenAsReplacement = 13,

    /// <summary>The customer's unit came in for a claim or repair.</summary>
    TakenIn = 14,
    HandedBack = 15,

    /// <summary>The store keeps the bad unit after a swap.</summary>
    TakenOver = 16,
    SentToSupplier = 17,
    BackFromSupplier = 18,

    /// <summary>Repaired or replaced by the supplier and back in stock.</summary>
    BackInStock = 19,

    /// <summary>A manager looked at a unit that was sold without ever being scanned in.</summary>
    Checked = 20,
}

/// <summary>One thing that happened to a unit. Append-only.</summary>
public sealed class SerialEntry
{
    public SerialEntry(Guid id, SerialEntryType type, Guid deviceId, Guid userId, string? userName, DateTimeOffset occurredAt,
        Guid? documentId = null, string? documentNumber = null, string? party = null, string? note = null, DateOnly? replaceUntil = null,
        DateOnly? warrantyUntil = null, WarrantyBy? warrantyBy = null)
    {
        Id = Guard.NotEmpty(id, nameof(id));
        Type = Enum.IsDefined(type) ? type : throw new DomainException("Unknown serial number record.");
        DeviceId = Guard.NotEmpty(deviceId, nameof(deviceId));
        UserId = Guard.NotEmpty(userId, nameof(userId));
        UserName = Guard.Optional(userName, "User", 100);
        OccurredAt = Guard.Utc(occurredAt, nameof(occurredAt));
        DocumentId = documentId;
        DocumentNumber = Guard.Optional(documentNumber, "Document number", 40);
        Party = Guard.Optional(party, "Name", 120);
        Note = Guard.Optional(note, "Note", 300);
        ReplaceUntil = replaceUntil;
        WarrantyUntil = warrantyUntil;
        WarrantyBy = warrantyBy;
    }

    private SerialEntry() { }

    public Guid Id { get; private set; }

    public SerialEntryType Type { get; private set; }

    public Guid DeviceId { get; private set; }

    public Guid UserId { get; private set; }

    public string? UserName { get; private set; }

    public DateTimeOffset OccurredAt { get; private set; }

    public Guid? DocumentId { get; private set; }

    public string? DocumentNumber { get; private set; }

    /// <summary>The supplier it came from or went to, the customer, or the other store.</summary>
    public string? Party { get; private set; }

    public string? Note { get; private set; }

    public DateOnly? ReplaceUntil { get; private set; }

    public DateOnly? WarrantyUntil { get; private set; }

    public WarrantyBy? WarrantyBy { get; private set; }

    /// <summary>Puts the unit with a customer.</summary>
    public bool GoesToCustomer => Type is SerialEntryType.Sold or SerialEntryType.GivenAsReplacement;

    public bool BringsIn => Type is SerialEntryType.Received or SerialEntryType.Registered or SerialEntryType.TransferIn;
}

/// <summary>
/// One unit of a product in one store, by its serial. What it is now is worked out from its entries in the order they
/// happened, so every device of the store gets the same answer whatever order the entries arrive in. It never changes stock:
/// quantities stay in the stock ledger.
/// </summary>
public sealed class SerialUnit : Entity, ITenantOwned
{
    private readonly List<SerialEntry> _entries = [];

    public SerialUnit(Guid tenantId, Guid branchId, Guid productId, string sku, string productName, UnitSerial serial)
        : base(IdFor(branchId, productId, (serial ?? throw new ArgumentNullException(nameof(serial))).First))
    {
        TenantId = Guard.NotEmpty(tenantId, nameof(tenantId));
        BranchId = Guard.NotEmpty(branchId, nameof(branchId));
        ProductId = Guard.NotEmpty(productId, nameof(productId));
        Sku = Guard.Required(sku, "SKU", 60);
        ProductName = Guard.Required(productName, "Product name", 200);
        Serial = serial.First;
        Serial2 = serial.Second;
    }

    private SerialUnit() { }

    public Guid TenantId { get; private set; }

    public Guid BranchId { get; private set; }

    public Guid ProductId { get; private set; }

    public string Sku { get; private set; } = null!;

    public string ProductName { get; private set; } = null!;

    public string Serial { get; private set; } = null!;

    public string? Serial2 { get; private set; }

    public SerialState State { get; private set; } = SerialState.InStock;

    /// <summary>Sold here without ever being scanned in: a manager should look at it.</summary>
    public bool NeedsCheck { get; private set; }

    /// <summary>Two sales of the same unit with nothing in between (two offline counters).</summary>
    public bool SoldTwice { get; private set; }

    public string? SupplierName { get; private set; }

    public DateTimeOffset? ReceivedAt { get; private set; }

    /// <summary>The sale that put it with its customer; also kept while it is back for a claim.</summary>
    public Guid? SaleId { get; private set; }

    public string? SaleNumber { get; private set; }

    public DateTimeOffset? SoldAt { get; private set; }

    public string? CustomerName { get; private set; }

    public DateOnly? ReplaceUntil { get; private set; }

    public DateOnly? WarrantyUntil { get; private set; }

    public WarrantyBy? WarrantyBy { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public long RowVersion { get; private set; } = 1;

    public IReadOnlyList<SerialEntry> Entries => _entries;

    public UnitSerial UnitSerial => new(Serial, Serial2);

    public WarrantyDates? Warranty => ReplaceUntil is null && WarrantyUntil is null ? null
        : new WarrantyDates(ReplaceUntil, WarrantyUntil, WarrantyBy ?? Gadgets.WarrantyBy.Store);

    public bool CanBeSold => State is SerialState.InStock or SerialState.SetAside;

    /// <summary>The same unit gets the same id on every device of the store. Shaped as UUID v7.</summary>
    public static Guid IdFor(Guid branchId, Guid productId, string serial)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes($"{branchId:N}/{productId:N}/{serial}")).AsSpan(0, 16).ToArray();
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x70);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes, bigEndian: true);
    }

    /// <summary>Adds the entry unless it is already here, and works the unit out again.</summary>
    /// <returns>False when the entry was known.</returns>
    public bool Apply(SerialEntry entry, string? secondSerial = null)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (_entries.Any(e => e.Id == entry.Id))
        {
            return false;
        }

        _entries.Add(entry);
        Serial2 ??= secondSerial;
        Recompute();
        RowVersion++;
        return true;
    }

    private void Recompute()
    {
        var known = false;
        var soldOpen = false;
        SerialState? before = null;
        State = SerialState.InStock;
        NeedsCheck = SoldTwice = false;
        SupplierName = SaleNumber = CustomerName = null;
        ReceivedAt = SoldAt = null;
        SaleId = null;
        ReplaceUntil = WarrantyUntil = null;
        WarrantyBy = null;
        foreach (var e in _entries.OrderBy(e => e.OccurredAt).ThenBy(e => e.Id))
        {
            var was = State;
            switch (e.Type)
            {
                case SerialEntryType.Received or SerialEntryType.Registered or SerialEntryType.TransferIn:
                    if (e.Type == SerialEntryType.Received || SupplierName is null)
                    {
                        SupplierName = e.Party;
                    }

                    ReceivedAt = e.OccurredAt;
                    State = SerialState.InStock;
                    known = true;
                    soldOpen = false;
                    break;
                case SerialEntryType.Sold or SerialEntryType.GivenAsReplacement:
                    NeedsCheck |= !known;
                    SoldTwice |= soldOpen;
                    known = soldOpen = true;
                    State = SerialState.Sold;
                    (SaleId, SaleNumber, SoldAt, CustomerName) = (e.DocumentId, e.DocumentNumber, e.OccurredAt, e.Party);
                    (ReplaceUntil, WarrantyUntil, WarrantyBy) = (e.ReplaceUntil, e.WarrantyUntil, e.WarrantyBy);
                    break;
                case SerialEntryType.SaleVoided or SerialEntryType.Returned or SerialEntryType.ReturnedDamaged:
                    // A void of one of two sales leaves the unit with the other customer.
                    if (e.Type == SerialEntryType.SaleVoided && SoldTwice)
                    {
                        SoldTwice = false;
                        break;
                    }

                    State = e.Type == SerialEntryType.ReturnedDamaged ? SerialState.Defective : SerialState.InStock;
                    soldOpen = false;
                    ClearSale();
                    break;
                case SerialEntryType.TransferBack or SerialEntryType.Freed or SerialEntryType.BackInStock:
                    if (e.Type != SerialEntryType.Freed || State == SerialState.SetAside)
                    {
                        State = SerialState.InStock;
                    }

                    break;
                case SerialEntryType.TransferOut:
                    State = SerialState.Moved;
                    break;
                case SerialEntryType.Removed:
                    State = SerialState.Removed;
                    break;
                case SerialEntryType.SetAside:
                    State = SerialState.SetAside;
                    break;
                case SerialEntryType.TakenIn:
                    State = SerialState.InService;
                    known = true;
                    break;
                case SerialEntryType.HandedBack:
                    State = SerialState.Sold;
                    break;
                case SerialEntryType.TakenOver:
                    State = SerialState.Defective;
                    soldOpen = false;
                    ClearSale();
                    break;
                case SerialEntryType.SentToSupplier:
                    before = was;
                    State = SerialState.AtSupplier;
                    break;
                case SerialEntryType.BackFromSupplier:
                    State = before ?? SerialState.InService;
                    break;
                case SerialEntryType.Checked:
                    NeedsCheck = false;
                    break;
            }

            UpdatedAt = e.OccurredAt;
        }
    }

    private void ClearSale()
    {
        SaleId = null;
        SaleNumber = CustomerName = null;
        SoldAt = null;
        ReplaceUntil = WarrantyUntil = null;
        WarrantyBy = null;
    }

    public static string StateName(SerialState state) => state switch
    {
        SerialState.InStock => "In stock",
        SerialState.SetAside => "Set aside",
        SerialState.Sold => "Sold",
        SerialState.Moved => "Sent to another branch",
        SerialState.Removed => "Taken out of stock",
        SerialState.InService => "Here for claim or repair",
        SerialState.Defective => "Bad unit, kept by the store",
        SerialState.AtSupplier => "At the supplier",
        _ => state.ToString(),
    };

    public static string EntryName(SerialEntryType type) => type switch
    {
        SerialEntryType.Received => "Received",
        SerialEntryType.Registered => "Added by hand",
        SerialEntryType.Sold => "Sold",
        SerialEntryType.SaleVoided => "Sale voided",
        SerialEntryType.Returned => "Returned",
        SerialEntryType.ReturnedDamaged => "Returned damaged",
        SerialEntryType.TransferOut => "Sent to another branch",
        SerialEntryType.TransferIn => "Received from another branch",
        SerialEntryType.TransferBack => "Back from a transfer",
        SerialEntryType.Removed => "Taken out of stock",
        SerialEntryType.SetAside => "Set aside",
        SerialEntryType.Freed => "No longer set aside",
        SerialEntryType.GivenAsReplacement => "Given as replacement",
        SerialEntryType.TakenIn => "Taken in for claim or repair",
        SerialEntryType.HandedBack => "Handed back to the customer",
        SerialEntryType.TakenOver => "Bad unit kept by the store",
        SerialEntryType.SentToSupplier => "Sent to the supplier",
        SerialEntryType.BackFromSupplier => "Back from the supplier",
        SerialEntryType.BackInStock => "Back in stock",
        SerialEntryType.Checked => "Checked by a manager",
        _ => type.ToString(),
    };
}
