using System.Globalization;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Customers;
using UniversalPOS.Domain.Identity;

namespace UniversalPOS.Application.Customers;

/// <summary>
/// Imports customers from CSV (e.g. the spreadsheet's Customers sheet) with optional opening balances. All or nothing:
/// any error in any row and nothing is saved. Existing codes are updated; opening balances only for customers who have no
/// history at this store yet.
/// </summary>
public sealed class CustomerCsvImporter(
    IAuthorizationService authorization,
    PermissionResolver permissionResolver,
    ICustomerRepository customers,
    ICustomerLedgerRepository ledger,
    CustomerLedgerService ledgerService,
    IUnitOfWork unitOfWork,
    IOutboxWriter outbox,
    IAuditLog auditLog,
    IIdGenerator ids,
    IClock clock)
{
    public const int MaxRows = 10_000;
    public const string OpeningBalanceReason = "Opening balance (import)";

    public static IReadOnlyList<string> Columns { get; } =
        ["code", "name", "phone", "address", "notes", "credit_limit", "terms_days", "opening_balance"];

    private sealed record Row(int Line, string? Code, string Name, string? Phone, string? Address, string? Notes, decimal CreditLimit, int? TermsDays,
        decimal OpeningBalance);

    public async Task<CustomerImportSummary> PreviewAsync(string csv, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.CustomersView, null, cancellationToken);
        var (summary, _) = await PlanAsync(actor, csv, cancellationToken);
        return summary;
    }

    public async Task<CustomerImportSummary> ImportAsync(string csv, Guid? approvalId = null, CancellationToken cancellationToken = default)
    {
        var viewer = await authorization.EnsureAsync(Permissions.CustomersView, null, cancellationToken);
        var (preview, rows) = await PlanAsync(viewer, csv, cancellationToken);
        if (preview.HasErrors)
        {
            return preview;
        }

        var needsAdjust = rows.Any(r => r.OpeningBalance != 0);
        var actor = await authorization.EnsureAsync(needsAdjust ? Permissions.CustomersAdjust : Permissions.CustomersManage, approvalId,
            cancellationToken);
        if (needsAdjust)
        {
            var holder = actor.ApprovedBy ?? actor.UserId;
            if (!(await permissionResolver.ResolveAsync(holder, actor.BranchId, cancellationToken)).Has(Permissions.CustomersManage))
            {
                throw new ForbiddenException(Permissions.CustomersManage, "Importing customers needs the right to edit customers.");
            }
        }

        var now = clock.UtcNow;
        int added = 0, updated = 0, balances = 0;
        await unitOfWork.ExecuteAsync(async ct =>
        {
            foreach (var r in rows)
            {
                var existing = r.Code is null ? null : await customers.GetByCodeAsync(actor.TenantId, r.Code, ct);
                Customer c;
                try
                {
                    if (existing is null)
                    {
                        var code = r.Code ?? await customers.NextCodeAsync(actor.TenantId, ct);
                        c = new Customer(ids.NewId(), actor.TenantId, code, r.Name, r.Phone, r.Address, r.Notes, new Money(r.CreditLimit), r.TermsDays,
                            now, actor.UserId);
                        customers.Add(c);
                        added++;
                    }
                    else
                    {
                        c = existing;
                        c.SetDetails(r.Name, r.Phone, r.Address, r.Notes, now);
                        c.SetCredit(new Money(r.CreditLimit), r.TermsDays, now);
                        updated++;
                    }
                }
                catch (DomainException ex)
                {
                    throw new ValidationException($"Line {r.Line}: {ex.Message}", ex);
                }

                await outbox.EnqueueAsync(CustomerEvents.CustomerSaved, "customer", c.Id, CustomerLedgerService.CustomerPayload(c), ct);
                if (r.OpeningBalance != 0)
                {
                    await ledgerService.PostAsync(actor, c, CustomerTransactionType.Adjustment, new Money(r.OpeningBalance),
                        new CustomerReference("adjustment", null, null), OpeningBalanceReason, null, actor.ApprovedBy, ct);
                    balances++;
                }
            }

            await auditLog.AppendAsync(new AuditEntry("customer.imported", "customer", actor.TenantId, actor.TenantId, actor.BranchId, actor.DeviceId,
                actor.UserId, null, AuditJson.Of(new { rows = rows.Count, added, updated, openingBalances = balances, approvedBy = actor.ApprovedBy })),
                ct);
        }, cancellationToken);
        return new CustomerImportSummary(rows.Count, added, updated, balances, []);
    }

    private async Task<(CustomerImportSummary Summary, IReadOnlyList<Row> Rows)> PlanAsync(Actor actor, string csv, CancellationToken ct)
    {
        var errors = new List<CustomerImportIssue>();
        var rows = new List<Row>();
        CustomerImportSummary Fail() => new(0, 0, 0, 0, errors);
        if (string.IsNullOrWhiteSpace(csv))
        {
            errors.Add(new CustomerImportIssue(0, null, "The file is empty."));
            return (Fail(), rows);
        }

        var records = Csv.Parse(csv);
        if (records.Count < 2)
        {
            errors.Add(new CustomerImportIssue(1, null, "The file has no customer rows."));
            return (Fail(), rows);
        }

        var header = records[0].Fields.Select(h => h.Trim().ToLowerInvariant()).ToList();
        if (!header.Contains("name"))
        {
            errors.Add(new CustomerImportIssue(1, null, "Column 'name' is missing."));
        }

        foreach (var unknown in header.Where(h => !Columns.Contains(h)))
        {
            errors.Add(new CustomerImportIssue(1, null, $"Unknown column '{unknown}'."));
        }

        if (records.Count - 1 > MaxRows)
        {
            errors.Add(new CustomerImportIssue(0, null, $"The file has more than {MaxRows:N0} rows. Split it into smaller files."));
        }

        if (errors.Count > 0)
        {
            return (Fail(), rows);
        }

        var codes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (line, fields) in records.Skip(1))
        {
            if (fields.All(string.IsNullOrWhiteSpace))
            {
                continue;
            }

            if (fields.Count > header.Count)
            {
                errors.Add(new CustomerImportIssue(line, null, "The row has more values than the header."));
                continue;
            }

            var v = new Dictionary<string, string>(StringComparer.Ordinal);
            for (var i = 0; i < fields.Count; i++)
            {
                v[header[i]] = fields[i].Trim();
            }

            string? Text(string key) => v.TryGetValue(key, out var t) && t.Length > 0 ? Csv.UnprotectText(t) : null;
            var code = Text("code")?.ToUpperInvariant();
            if (code is not null && !codes.Add(code))
            {
                errors.Add(new CustomerImportIssue(line, code, "The code appears twice in the file."));
                continue;
            }

            var name = Text("name");
            if (name is null)
            {
                errors.Add(new CustomerImportIssue(line, code, "Name is required."));
                continue;
            }

            if (!TryAmount(Text("credit_limit"), out var limit) || limit < 0)
            {
                errors.Add(new CustomerImportIssue(line, code, "credit_limit must be a peso amount of 0 or more."));
                continue;
            }

            int? terms = null;
            if (Text("terms_days") is { } termsText)
            {
                if (!int.TryParse(termsText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var t) || t < 1 || t > Customer.MaxTermsDays)
                {
                    errors.Add(new CustomerImportIssue(line, code, $"terms_days must be 1 to {Customer.MaxTermsDays}, or empty."));
                    continue;
                }

                terms = t;
            }

            if (!TryAmount(Text("opening_balance"), out var opening))
            {
                errors.Add(new CustomerImportIssue(line, code, "opening_balance must be a peso amount (negative = advance)."));
                continue;
            }

            try
            {
                // Validates name, phone, address and code the same way the app does.
                _ = new Customer(Guid.CreateVersion7(), actor.TenantId, code ?? "C0000", name, Text("phone"), Text("address"), Text("notes"),
                    new Money(limit), terms, clock.UtcNow, null);
            }
            catch (DomainException ex)
            {
                errors.Add(new CustomerImportIssue(line, code, ex.Message));
                continue;
            }

            if (opening != 0 && code is not null && await customers.GetByCodeAsync(actor.TenantId, code, ct) is { } existing
                && await ledger.GetAccountAsync(actor.BranchId, existing.Id, ct) is { TransactionCount: > 0 })
            {
                errors.Add(new CustomerImportIssue(line, code, "This customer already has a balance history here. Use Adjust balance instead."));
                continue;
            }

            rows.Add(new Row(line, code, name, Text("phone"), Text("address"), Text("notes"), limit, terms, opening));
        }

        var existingCount = 0;
        foreach (var r in rows.Where(r => r.Code is not null))
        {
            if (await customers.GetByCodeAsync(actor.TenantId, r.Code!, ct) is not null)
            {
                existingCount++;
            }
        }

        return (new CustomerImportSummary(rows.Count, rows.Count - existingCount, existingCount, rows.Count(r => r.OpeningBalance != 0), errors), rows);
    }

    private static bool TryAmount(string? text, out decimal amount)
    {
        amount = 0;
        if (text is null)
        {
            return true;
        }

        if (!decimal.TryParse(text.Replace("₱", string.Empty, StringComparison.Ordinal).Replace(",", string.Empty, StringComparison.Ordinal),
                NumberStyles.Number, CultureInfo.InvariantCulture, out amount))
        {
            return false;
        }

        amount = decimal.Round(amount, 2, MidpointRounding.AwayFromZero);
        return true;
    }
}
