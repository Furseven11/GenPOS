using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Cash;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Compliance;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Cash;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.EServices;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Application.EServices;

public static class ServiceEvents
{
    public const string Recorded = "service.recorded";
    public const string Voided = "service.voided";
    public const string WalletEntry = "service.wallet_entry";
    public const string SettingsUpdated = "service.settings_updated";
}

/// <summary>The fee and the cash to collect or give for a service of <see cref="Amount"/>.</summary>
public sealed record ServiceQuote(string ProviderCode, ServiceKind Kind, decimal Amount, decimal Fee, decimal Commission, bool FeeDeducted, decimal Collect,
    decimal Give, decimal WalletBalance);

/// <param name="Account">Customer's mobile or account number (kept encrypted, shown masked).</param>
/// <param name="Fee">Null = the fee from the fee table. Lower than the table needs services.manage (or approval).</param>
/// <param name="WalletReceived">Cash-out: the money is in the store's wallet (required).</param>
public sealed record RecordServiceCommand(string ProviderCode, string Account, string? CustomerName, decimal Amount, decimal? Fee, string? Reference,
    bool WalletReceived = false, Guid? ApprovalId = null);

/// <param name="FeeSaleId">The "Service fee" sale to print as well (null when there is no fee).</param>
public sealed record ServiceResult(Guid Id, string Number, decimal Collect, decimal Give, decimal Fee, Guid? FeeSaleId, string? FeeSeriesNumber,
    ReceiptDocument Slip);

public sealed record VoidServiceCommand(Guid ServiceId, string Reason, Guid? ApprovalId = null);

public sealed record ServiceRow(Guid Id, string Number, DateTimeOffset LocalTime, ServiceKind Kind, string KindName, string ProviderCode, string ProviderName,
    string WalletCode, string MaskedAccount, string? CustomerName, decimal Amount, decimal Fee, decimal Commission, decimal Collect, decimal Give,
    string? Reference, string? FeeSeriesNumber, ServiceTransactionStatus Status, string? VoidReason, string UserName, bool IsToday);

public sealed record ServiceProviderTotal(string ProviderCode, string ProviderName, ServiceKind Kind, int Count, decimal Amount, decimal Fees,
    decimal Commissions);

/// <summary>Services in a period. Voided ones are listed but not counted.</summary>
public sealed record ServiceList(IReadOnlyList<ServiceRow> Rows, IReadOnlyList<ServiceProviderTotal> ByProvider, int Count, decimal Amount, decimal Fees,
    decimal Commissions)
{
    public decimal Income => Fees + Commissions;
}

public sealed record ServiceWalletRow(string Code, string Name, decimal Balance, decimal LowBalance, bool IsLow, bool Active, DateTimeOffset? UpdatedLocal);

public sealed record ServiceWalletEntryRow(DateTimeOffset LocalTime, ServiceWalletEntryType Type, string Text, decimal Amount, decimal BalanceAfter,
    string? Number, string? Reason, string UserName);

/// <param name="In">True = top up (money into the store wallet); false = withdraw (money out of it).</param>
/// <param name="Source">Drawer = the cash comes from / goes to this terminal's drawer, with a cash slip.</param>
public sealed record WalletMoveCommand(string WalletCode, bool In, decimal Amount, ServiceFloatSource Source, string? Note, Guid? ApprovalId = null);

/// <param name="AppBalance">What the wallet app shows now.</param>
public sealed record ReconcileWalletCommand(string WalletCode, decimal AppBalance, string Reason, Guid? ApprovalId = null);

public sealed record SaveServiceSettingsCommand(ServiceSettings Settings, Guid? ApprovalId = null);

/// <summary>
/// E-wallet cash-in/cash-out, bank transfer, load and bills payments (Sprint 08d). Record-only: the store does the transfer in
/// its own app and the POS records it. The principal is drawer cash (<see cref="CashMovementKind.ServiceIn"/>/<see cref="CashMovementKind.ServiceOut"/>)
/// and a store-wallet ledger line, never a sale; the fee is sold as the built-in "Service fee" item in the same unit of work.
/// </summary>
public sealed class ServiceHandler(
    IAuthorizationService authorization,
    PermissionResolver permissionResolver,
    IServiceTransactionRepository services,
    IServiceWalletRepository wallets,
    IServiceSettingsRepository settings,
    IAppSettingsRepository appSettings,
    IProductRepository products,
    IUnitRepository units,
    ITaxRepository taxes,
    IPriceListRepository priceLists,
    IPriceRepository prices,
    ICashRepository cash,
    CashDrawer drawer,
    ShiftHandler shifts,
    CashSupport support,
    CheckoutHandler checkout,
    CartPricer pricer,
    ComplianceService compliance,
    IDocumentNumberer numberer,
    IUnitOfWork unitOfWork,
    IOutboxWriter outbox,
    IAuditLog auditLog,
    IIdGenerator ids,
    IClock clock)
{
    public const string NumberPrefix = "SVC";
    public const string FeeSku = "SVCFEE";

    public async Task<ServiceSettings> GetSettingsAsync(CancellationToken cancellationToken = default)
    {
        var actor = authorization.RequireSignedIn();
        return await settings.GetAsync(actor.TenantId, cancellationToken);
    }

    public async Task SaveSettingsAsync(SaveServiceSettingsCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.ServicesManage, command.ApprovalId, cancellationToken);
        Rule(() =>
        {
            command.Settings.Validate();
            return true;
        });
        var before = await settings.GetAsync(actor.TenantId, cancellationToken);
        await unitOfWork.ExecuteAsync(async ct =>
        {
            await settings.SaveAsync(actor.TenantId, command.Settings, actor.UserId, ct);
            var version = await ServiceSetupSync.NextVersionAsync(appSettings, ct);
            await outbox.EnqueueAsync(ServiceEvents.SettingsUpdated, ServiceSetupSync.Kind, actor.TenantId,
                new ServiceSetupPayload(actor.TenantId, command.Settings, version), ct);
            await auditLog.AppendAsync(new AuditEntry("settings.services_updated", "service_settings", actor.TenantId, actor.TenantId, actor.BranchId,
                actor.DeviceId, actor.UserId, AuditJson.Of(before), AuditJson.Of(new { values = command.Settings, approvedBy = actor.ApprovedBy })), ct);
        }, cancellationToken);
    }

    /// <summary>The fee table's fee and the cash to collect or give (no rights needed beyond signing in).</summary>
    public async Task<ServiceQuote> QuoteAsync(string providerCode, decimal amount, decimal? fee = null, CancellationToken cancellationToken = default)
    {
        var actor = authorization.RequireSignedIn();
        var s = await settings.GetAsync(actor.TenantId, cancellationToken);
        var provider = ActiveProvider(s, providerCode);
        var wallet = await wallets.GetAsync(actor.BranchId, provider.WalletCode, cancellationToken);
        var amt = Math.Max(0, amount);
        var f = fee ?? s.FeeFor(provider, amt);
        var deducted = provider.Kind == ServiceKind.CashOut && s.CashOutFeeDeducted;
        var (collect, give) = Cash(provider.Kind, amt, f, deducted);
        return new ServiceQuote(provider.Code, provider.Kind, amt, f, ServiceSettings.CommissionFor(provider, amt), deducted, collect, give,
            wallet?.Balance.Amount ?? 0m);
    }

    public async Task<ServiceResult> RecordAsync(RecordServiceCommand command, PaperWidth width, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var signedIn = authorization.RequireSignedIn();
        var s = await settings.GetAsync(signedIn.TenantId, cancellationToken);
        var provider = ActiveProvider(s, command.ProviderCode);
        if (command.Amount <= 0 || command.Amount != decimal.Round(command.Amount, 2))
        {
            throw new ValidationException("Enter the amount in pesos and centavos.");
        }

        var tableFee = s.FeeFor(provider, command.Amount);
        var fee = command.Fee ?? tableFee;
        if (fee < 0 || fee != decimal.Round(fee, 2))
        {
            throw new ValidationException("Enter the fee in pesos and centavos.");
        }

        // A fee below the table (a discount for a suki) needs a manager.
        var needed = fee < tableFee ? new[] { Permissions.ServicesManage, Permissions.ServicesSell } : [Permissions.ServicesSell];
        var actor = await ApprovalRules.EnsureAllAsync(authorization, permissionResolver, needed, command.ApprovalId, cancellationToken);
        if (provider.Kind == ServiceKind.CashOut && !command.WalletReceived)
        {
            throw new ValidationException("Check the store's wallet first: tick \"Money received in our wallet\" once the money is there.");
        }

        var account = (command.Account ?? string.Empty).Trim();
        if (account.Length == 0)
        {
            throw new ValidationException(provider.Kind == ServiceKind.Bills ? "Enter the account number on the bill." : "Enter the mobile or account number.");
        }

        if (account.Length > 40)
        {
            throw new ValidationException("The number is too long (40 characters at most).");
        }

        var customerName = string.IsNullOrWhiteSpace(command.CustomerName) ? null : command.CustomerName.Trim();
        if (customerName is null && s.NameRequiredFrom > 0 && command.Amount >= s.NameRequiredFrom)
        {
            throw new ValidationException($"Enter the customer's name (needed from {s.NameRequiredFrom:N2}).");
        }

        var deducted = provider.Kind == ServiceKind.CashOut && s.CashOutFeeDeducted;
        if (deducted && fee >= command.Amount)
        {
            throw new ValidationException("The fee must be less than the cash-out amount.");
        }

        var (collect, give) = Cash(provider.Kind, command.Amount, fee, deducted);
        var shift = await drawer.ShiftAsync(actor, cancellationToken);
        if (give > 0 && shift is not null)
        {
            var expected = CashSession.Expected(shift.StartingFund, await cash.ListMovementsAsync([shift.Id], cancellationToken));
            if (new Money(give) > expected)
            {
                throw new ValidationException($"The drawer should only have {expected.Amount:N2} in cash.");
            }
        }

        var cashMethod = (await pricer.SettingsAsync(actor.TenantId, cancellationToken)).PaymentMethods.FirstOrDefault(m => m.IsCash && m.Active)
                         ?? throw new ValidationException("Turn on a cash payment method first (App settings › Payment methods).");
        Product? feeProduct = null;
        if (fee > 0)
        {
            feeProduct = await EnsureFeeProductAsync(actor, cancellationToken);
        }

        var protectedAccount = await compliance.ProtectAsync(account, cancellationToken);
        var commission = ServiceSettings.CommissionFor(provider, command.Amount);
        var now = clock.UtcNow;
        ServiceTransaction? tx = null;
        await unitOfWork.ExecuteAsync(async ct =>
        {
            var wallet = await WalletAsync(actor, provider.WalletCode, now, ct);
            var number = await numberer.NextAsync(actor.BranchId, actor.DeviceId, NumberPrefix, ct);
            CompleteSaleResult? sale = null;
            if (feeProduct is not null)
            {
                sale = await checkout.CompleteCoreAsync(actor, new CompleteSaleCommand(
                    new CartInput(PriceMode.Auto, [new CartLineInput(feeProduct.Id, feeProduct.BaseUnitId, 1, OverridePrice: fee)],
                        CustomerName: customerName),
                    [new TenderInput(cashMethod.Code, fee)]), true, ct);
            }

            tx = Rule(() => new ServiceTransaction(ids.NewId(), actor.TenantId, actor.BranchId, actor.DeviceId, actor.UserId, number, provider, wallet.Id,
                protectedAccount, ServiceTransaction.Last4(account), customerName, new Money(command.Amount), new Money(fee), deducted, new Money(commission),
                command.Reference, sale?.SaleId, sale?.SeriesNumber, now, actor.ApprovedBy));
            services.Add(tx);
            drawer.Record(actor, shift, tx.Kind == ServiceKind.CashOut ? CashMovementKind.ServiceOut : CashMovementKind.ServiceIn, tx.Id, number,
                [new DrawerLine(cashMethod.Code, cashMethod.Name, true, tx.PrincipalCash.Amount)], now, Note(tx));
            var entry = Rule(() => wallet.Post(ids.NewId(), actor.DeviceId, actor.UserId, ServiceWalletEntryType.Service, tx.WalletEffect, "service", tx.Id,
                number, null, now, actor.ApprovedBy));
            wallets.Add(entry);
            await outbox.EnqueueAsync(ServiceEvents.Recorded, "service_transaction", tx.Id, Payload(tx), ct);
            await WalletEventAsync(wallet, entry, ct);
            await auditLog.AppendAsync(new AuditEntry("service.recorded", "service_transaction", tx.Id, actor.TenantId, actor.BranchId, actor.DeviceId,
                actor.UserId, null, AuditJson.Of(new
                {
                    number, kind = tx.Kind.ToString(), provider = tx.ProviderCode, amount = tx.Amount.Amount, fee = tx.Fee.Amount, tableFee,
                    commission = tx.Commission.Amount, tx.Reference, feeDocument = tx.FeeSeriesNumber, approvedBy = actor.ApprovedBy,
                })), ct);
        }, cancellationToken);

        var t = tx!;
        var slip = await SlipAsync(actor, t, width, account, cancellationToken);
        return new ServiceResult(t.Id, t.Number, t.Collect.Amount, t.Give.Amount, t.Fee.Amount, t.FeeSaleId, t.FeeSeriesNumber, slip);
    }

    /// <summary>Voids a service the same day (services.void or approval): drawer and wallet are put back and the fee sale is voided.</summary>
    public async Task VoidAsync(VoidServiceCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.ServicesVoid, command.ApprovalId, cancellationToken);
        var tx = await services.GetAsync(command.ServiceId, cancellationToken);
        if (tx is null || tx.TenantId != actor.TenantId || tx.BranchId != actor.BranchId)
        {
            throw new ValidationException("Service not found.");
        }

        if (tx.Status == ServiceTransactionStatus.Voided)
        {
            throw new ValidationException("This service is already voided.");
        }

        if (string.IsNullOrWhiteSpace(command.Reason))
        {
            throw new ValidationException("Enter the reason for the void.");
        }

        var now = clock.UtcNow;
        var zone = await support.ZoneAsync(actor, cancellationToken);
        if (StoreTime.Day(tx.OccurredAt, zone) != StoreTime.Day(now, zone))
        {
            throw new ValidationException("Only today's services can be voided. Correct an older one with a wallet reconciliation.");
        }

        var shift = await drawer.ShiftAsync(actor, cancellationToken);
        var cashMethod = (await pricer.SettingsAsync(actor.TenantId, cancellationToken)).PaymentMethods.FirstOrDefault(m => m.IsCash)
                         ?? new PaymentMethodSetting("CASH", "Cash", true, false);
        await unitOfWork.ExecuteAsync(async ct =>
        {
            var wallet = await wallets.GetAsync(actor.BranchId, tx.WalletCode, ct) ?? throw new InvalidOperationException("The service's wallet is missing.");
            Rule(() =>
            {
                tx.Void(command.Reason, actor.UserId, now);
                return true;
            });
            if (tx.FeeSaleId is { } saleId)
            {
                await checkout.VoidCoreAsync(actor, new VoidSaleCommand(saleId, "Service voided: " + command.Reason.Trim()), ct);
            }

            drawer.Record(actor, shift, tx.Kind == ServiceKind.CashOut ? CashMovementKind.ServiceIn : CashMovementKind.ServiceOut, tx.Id, tx.Number,
                [new DrawerLine(cashMethod.Code, cashMethod.Name, true, -tx.PrincipalCash.Amount)], now, "Void: " + Note(tx));
            var entry = Rule(() => wallet.Post(ids.NewId(), actor.DeviceId, actor.UserId, ServiceWalletEntryType.ServiceVoid, -tx.WalletEffect,
                "service_void", tx.Id, tx.Number, command.Reason, now, actor.ApprovedBy));
            wallets.Add(entry);
            await outbox.EnqueueAsync(ServiceEvents.Voided, "service_transaction", tx.Id,
                new { tx.Id, tx.Number, tx.VoidReason, tx.VoidedBy, tx.VoidedAt, actor.ApprovedBy }, ct);
            await WalletEventAsync(wallet, entry, ct);
            await auditLog.AppendAsync(new AuditEntry("service.voided", "service_transaction", tx.Id, actor.TenantId, actor.BranchId, actor.DeviceId,
                actor.UserId, null, AuditJson.Of(new { tx.Number, amount = tx.Amount.Amount, fee = tx.Fee.Amount, command.Reason, approvedBy = actor.ApprovedBy })),
                ct);
        }, cancellationToken);
    }

    /// <summary>The service slip again (marked VOIDED for a voided service). The number stays masked.</summary>
    public async Task<ReceiptDocument> GetSlipAsync(Guid serviceId, PaperWidth width, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.ServicesSell, null, cancellationToken);
        var tx = await services.GetAsync(serviceId, cancellationToken);
        if (tx is null || tx.BranchId != actor.BranchId)
        {
            throw new ValidationException("Service not found.");
        }

        return await SlipAsync(actor, tx, width, null, cancellationToken);
    }

    /// <summary>The customer's full number (services.manage or approval; audited).</summary>
    public async Task<string> RevealAccountAsync(Guid serviceId, Guid? approvalId = null, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.ServicesManage, approvalId, cancellationToken);
        var tx = await services.GetAsync(serviceId, cancellationToken);
        if (tx is null || tx.BranchId != actor.BranchId)
        {
            throw new ValidationException("Service not found.");
        }

        var value = await compliance.UnprotectOrNullAsync(tx.AccountProtected, cancellationToken) ?? string.Empty;
        await unitOfWork.ExecuteAsync(async ct =>
            await auditLog.AppendAsync(new AuditEntry("service.account_viewed", "service_transaction", tx.Id, actor.TenantId, actor.BranchId,
                actor.DeviceId, actor.UserId, null, AuditJson.Of(new { tx.Number, approvedBy = actor.ApprovedBy })), ct), cancellationToken);
        return value;
    }

    public async Task<ServiceList> ListAsync(DateOnly from, DateOnly to, string? search = null, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.ServicesSell, null, cancellationToken);
        return await ListCoreAsync(actor, from, to, search, cancellationToken);
    }

    /// <summary>Services in the store-local period without a permission check (reports check their own).</summary>
    internal async Task<ServiceList> ListCoreAsync(Actor actor, DateOnly from, DateOnly to, string? search, CancellationToken cancellationToken)
    {
        if (to < from)
        {
            throw new ValidationException("The end date is before the start date.");
        }

        var zone = await support.ZoneAsync(actor, cancellationToken);
        var today = StoreTime.Day(clock.UtcNow, zone);
        var rows = await services.ListAsync(actor.BranchId, StoreTime.Bounds(from, zone).From, StoreTime.Bounds(to, zone).To, cancellationToken);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var q = search.Trim();
            rows = rows.Where(r => r.Number.Contains(q, StringComparison.OrdinalIgnoreCase)
                                   || (r.Reference?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false)
                                   || (r.AccountLast4?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false)
                                   || (r.CustomerName?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false)
                                   || r.ProviderName.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        var names = await support.NamesAsync(rows.Select(r => r.UserId), cancellationToken);
        var done = rows.Where(r => r.Status == ServiceTransactionStatus.Done).ToList();
        var byProvider = done.GroupBy(r => r.ProviderCode)
            .Select(g => new ServiceProviderTotal(g.Key, g.First().ProviderName, g.First().Kind, g.Count(), g.Sum(r => r.Amount.Amount),
                g.Sum(r => r.Fee.Amount), g.Sum(r => r.Commission.Amount)))
            .OrderBy(p => p.Kind).ThenByDescending(p => p.Amount)
            .ToList();
        return new ServiceList(
            rows.Select(r => new ServiceRow(r.Id, r.Number, StoreTime.ToLocal(r.OccurredAt, zone), r.Kind, ServiceSettings.KindName(r.Kind), r.ProviderCode,
                r.ProviderName, r.WalletCode, r.MaskedAccount, r.CustomerName, r.Amount.Amount, r.Fee.Amount, r.Commission.Amount, r.Collect.Amount,
                r.Give.Amount, r.Reference, r.FeeSeriesNumber, r.Status, r.VoidReason, names[r.UserId], StoreTime.Day(r.OccurredAt, zone) == today)).ToList(),
            byProvider,
            done.Count,
            done.Sum(r => r.Amount.Amount),
            done.Sum(r => r.Fee.Amount),
            done.Sum(r => r.Commission.Amount));
    }

    /// <summary>The store's wallets from the settings with their balances (any signed-in user: Home shows low floats).</summary>
    public async Task<IReadOnlyList<ServiceWalletRow>> ListWalletsAsync(CancellationToken cancellationToken = default)
    {
        var actor = authorization.RequireSignedIn();
        return await WalletRowsAsync(actor, cancellationToken);
    }

    internal async Task<IReadOnlyList<ServiceWalletRow>> WalletRowsAsync(Actor actor, CancellationToken cancellationToken)
    {
        var s = await settings.GetAsync(actor.TenantId, cancellationToken);
        var zone = await support.ZoneAsync(actor, cancellationToken);
        var rows = (await wallets.ListAsync(actor.BranchId, cancellationToken)).ToDictionary(w => w.Code, StringComparer.OrdinalIgnoreCase);
        var result = s.Wallets.Select(w =>
        {
            rows.TryGetValue(w.Code, out var row);
            var balance = row?.Balance.Amount ?? 0m;
            return new ServiceWalletRow(w.Code, w.Name, balance, w.LowBalance, w.Active && w.LowBalance > 0 && balance < w.LowBalance, w.Active,
                row is null ? null : StoreTime.ToLocal(row.UpdatedAt, zone));
        }).ToList();

        // A wallet removed from the settings that still holds money stays visible.
        result.AddRange(rows.Values.Where(r => s.Wallet(r.Code) is null && r.Balance != Money.Zero)
            .Select(r => new ServiceWalletRow(r.Code, r.Code, r.Balance.Amount, 0, false, false, StoreTime.ToLocal(r.UpdatedAt, zone))));
        return result;
    }

    public async Task<IReadOnlyList<ServiceWalletEntryRow>> ListWalletEntriesAsync(string walletCode, int take = 100, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.ServicesManage, null, cancellationToken);
        var wallet = await wallets.GetAsync(actor.BranchId, walletCode, cancellationToken);
        if (wallet is null)
        {
            return [];
        }

        var zone = await support.ZoneAsync(actor, cancellationToken);
        var entries = await wallets.ListEntriesAsync(wallet.Id, take, cancellationToken);
        var names = await support.NamesAsync(entries.Select(e => e.UserId), cancellationToken);
        return entries.Select(e => new ServiceWalletEntryRow(StoreTime.ToLocal(e.OccurredAt, zone), e.Type, EntryText(e.Type), e.Amount.Amount,
            e.BalanceAfter.Amount, e.ReferenceNumber, e.Reason, names[e.UserId])).ToList();
    }

    /// <summary>Top up or withdraw a store wallet. Through the drawer it also writes a cash out (top up) or cash in (withdraw) slip.</summary>
    public async Task<CashSlipResult?> MoveWalletAsync(WalletMoveCommand command, PaperWidth width, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var needed = command.Source == ServiceFloatSource.Drawer
            ? new[] { Permissions.ServicesManage, command.In ? Permissions.CashOut : Permissions.CashIn }
            : [Permissions.ServicesManage];
        var actor = await ApprovalRules.EnsureAllAsync(authorization, permissionResolver, needed, command.ApprovalId, cancellationToken);
        var s = await settings.GetAsync(actor.TenantId, cancellationToken);
        var setting = s.Wallet(command.WalletCode) ?? throw new ValidationException("Choose a wallet.");
        if (command.Amount <= 0 || command.Amount != decimal.Round(command.Amount, 2))
        {
            throw new ValidationException("Enter the amount in pesos and centavos.");
        }

        if (!Enum.IsDefined(command.Source))
        {
            throw new ValidationException("Choose where the money comes from or goes to.");
        }

        CashSession? shift = null;
        if (command.Source == ServiceFloatSource.Drawer)
        {
            shift = command.In
                ? await shifts.ShiftForCashOutAsync(actor, command.Amount, cancellationToken)
                : await drawer.ShiftAsync(actor, cancellationToken) ?? throw new ValidationException("Open a shift first to put the cash in the drawer.");
        }

        var note = string.IsNullOrWhiteSpace(command.Note) ? null : command.Note.Trim();
        var now = clock.UtcNow;
        CashSlipResult? slip = null;
        await unitOfWork.ExecuteAsync(async ct =>
        {
            var wallet = await WalletAsync(actor, setting.Code, now, ct);
            string? number = null;
            if (shift is not null)
            {
                var text = (command.In ? "Top up " : "Withdraw from ") + setting.Name + (note is null ? "" : ": " + note);
                (slip, _) = await shifts.WriteSlipAsync(actor, shift, command.In ? CashMovementKind.CashOut : CashMovementKind.CashIn,
                    CashReason.ServiceFloat, command.In ? -command.Amount : command.Amount, text, width, ct);
                number = slip.Number;
            }

            var type = command.In ? ServiceWalletEntryType.TopUp : ServiceWalletEntryType.Withdraw;
            var entry = Rule(() => wallet.Post(ids.NewId(), actor.DeviceId, actor.UserId, type, new Money(command.In ? command.Amount : -command.Amount),
                command.In ? "topup" : "withdraw", null, number, (command.Source == ServiceFloatSource.Drawer ? "Drawer" : "Outside the drawer")
                + (note is null ? "" : ": " + note), now, actor.ApprovedBy));
            wallets.Add(entry);
            await WalletEventAsync(wallet, entry, ct);
            await auditLog.AppendAsync(new AuditEntry(command.In ? "service.wallet_topup" : "service.wallet_withdraw", "service_wallet", wallet.Id,
                actor.TenantId, actor.BranchId, actor.DeviceId, actor.UserId, null,
                AuditJson.Of(new { wallet.Code, amount = command.Amount, source = command.Source.ToString(), slip = number, note, approvedBy = actor.ApprovedBy })),
                ct);
        }, cancellationToken);
        return slip;
    }

    /// <summary>Sets the wallet's balance to what its app shows: the difference is an adjustment line with the reason.</summary>
    public async Task<decimal> ReconcileAsync(ReconcileWalletCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.ServicesManage, command.ApprovalId, cancellationToken);
        var s = await settings.GetAsync(actor.TenantId, cancellationToken);
        var setting = s.Wallet(command.WalletCode) ?? throw new ValidationException("Choose a wallet.");
        if (command.AppBalance != decimal.Round(command.AppBalance, 2))
        {
            throw new ValidationException("Enter the balance in pesos and centavos.");
        }

        if (string.IsNullOrWhiteSpace(command.Reason))
        {
            throw new ValidationException("Enter the reason for the difference.");
        }

        var now = clock.UtcNow;
        decimal difference = 0;
        await unitOfWork.ExecuteAsync(async ct =>
        {
            var wallet = await WalletAsync(actor, setting.Code, now, ct);
            difference = command.AppBalance - wallet.Balance.Amount;
            if (difference == 0)
            {
                throw new ValidationException("The wallet already shows this balance.");
            }

            var entry = Rule(() => wallet.Post(ids.NewId(), actor.DeviceId, actor.UserId, ServiceWalletEntryType.Adjustment, new Money(difference),
                "reconcile", null, null, command.Reason, now, actor.ApprovedBy));
            wallets.Add(entry);
            await WalletEventAsync(wallet, entry, ct);
            await auditLog.AppendAsync(new AuditEntry("service.wallet_reconciled", "service_wallet", wallet.Id, actor.TenantId, actor.BranchId,
                actor.DeviceId, actor.UserId, null,
                AuditJson.Of(new { wallet.Code, appBalance = command.AppBalance, difference, command.Reason, approvedBy = actor.ApprovedBy })), ct);
        }, cancellationToken);
        return difference;
    }

    private static EServiceProvider ActiveProvider(ServiceSettings s, string code) =>
        s.Provider(code ?? string.Empty) is { Active: true } p && s.Wallet(p.WalletCode) is { Active: true }
            ? p
            : throw new ValidationException("Choose a service.");

    internal static (decimal Collect, decimal Give) Cash(ServiceKind kind, decimal amount, decimal fee, bool feeDeducted) =>
        kind == ServiceKind.CashOut
            ? (feeDeducted ? 0 : fee, feeDeducted ? amount - fee : amount)
            : (amount + fee, 0);

    private static string Note(ServiceTransaction tx) => $"{tx.ProviderName} {ServiceSettings.KindName(tx.Kind).ToLowerInvariant()}";

    private static string EntryText(ServiceWalletEntryType type) => type switch
    {
        ServiceWalletEntryType.TopUp => "Top up",
        ServiceWalletEntryType.Withdraw => "Withdraw",
        ServiceWalletEntryType.Service => "Service",
        ServiceWalletEntryType.ServiceVoid => "Service voided",
        ServiceWalletEntryType.Adjustment => "Reconciled",
        _ => type.ToString(),
    };

    private async Task<ServiceWallet> WalletAsync(Actor actor, string code, DateTimeOffset now, CancellationToken ct)
    {
        var wallet = await wallets.GetAsync(actor.BranchId, code, ct);
        if (wallet is null)
        {
            wallet = new ServiceWallet(ids.NewId(), actor.TenantId, actor.BranchId, code, now);
            wallets.Add(wallet);
        }

        return wallet;
    }

    private async Task WalletEventAsync(ServiceWallet wallet, ServiceWalletEntry entry, CancellationToken ct) =>
        await outbox.EnqueueAsync(ServiceEvents.WalletEntry, "service_wallet_entry", entry.Id, new
        {
            entry.Id, entry.TenantId, entry.BranchId, entry.WalletId, WalletCode = wallet.Code, entry.DeviceId, entry.UserId, Type = entry.Type.ToString(),
            Amount = entry.Amount.Amount, BalanceAfter = entry.BalanceAfter.Amount, entry.ReferenceType, entry.ReferenceId, entry.ReferenceNumber,
            entry.Reason, entry.OccurredAt, entry.ApprovedBy,
        }, ct);

    private static object Payload(ServiceTransaction tx) => new
    {
        tx.Id, tx.TenantId, tx.BranchId, tx.DeviceId, tx.UserId, tx.Number, Kind = tx.Kind.ToString(), tx.ProviderCode, tx.ProviderName, tx.WalletId,
        tx.WalletCode, tx.AccountProtected, tx.AccountLast4, tx.CustomerName, Amount = tx.Amount.Amount, Fee = tx.Fee.Amount, tx.FeeDeducted,
        Commission = tx.Commission.Amount, tx.Reference, tx.FeeSaleId, tx.FeeSeriesNumber, tx.OccurredAt, tx.ApprovedBy,
    };

    private async Task<ReceiptDocument> SlipAsync(Actor actor, ServiceTransaction tx, PaperWidth width, string? account, CancellationToken ct)
    {
        var header = await support.HeaderAsync(actor, tx.OccurredAt, ct);
        var zone = await support.ZoneAsync(actor, ct);
        var masked = account is null ? tx.MaskedAccount : Mask(account);
        return ReceiptBuilder.BuildServiceSlip(new ServiceSlipData(header, tx.Number, ServiceSettings.KindName(tx.Kind), tx.ProviderName, masked,
            tx.CustomerName, tx.Amount.Amount, tx.Fee.Amount, tx.FeeDeducted, tx.Collect.Amount, tx.Give.Amount, tx.Reference, tx.FeeSeriesNumber,
            await support.NameAsync(tx.UserId, ct), StoreTime.ToLocal(tx.OccurredAt, zone), tx.Status == ServiceTransactionStatus.Voided), width);
    }

    private static string Mask(string account) => ServiceTransaction.Last4(account) is { } last ? "•••• " + last : string.Empty;

    /// <summary>
    /// The built-in "Service fee" product (SKU SVCFEE, service type, VATable, ₱0 default price, price set per sale from the fee
    /// table). Created once per business in its own unit of work so the till can price it. The owner may change its tax
    /// category on the product screen if the tax practitioner says so.
    /// </summary>
    private async Task<Product> EnsureFeeProductAsync(Actor actor, CancellationToken ct)
    {
        var id = Catalog.SeedIds.For(actor.TenantId, "product:service-fee");
        var existing = await products.GetAsync(id, ct) ?? await products.GetBySkuAsync(actor.TenantId, FeeSku, ct);
        if (existing is not null)
        {
            if (!existing.AllowPriceOverride || !existing.IsActive)
            {
                throw new ValidationException($"The {FeeSku} \"Service fee\" product must be active and allow price changes (Products screen).");
            }

            return existing;
        }

        var unit = (await units.ListAsync(actor.TenantId, ct)).FirstOrDefault(u => u.Code == "PC")
                   ?? throw new ValidationException("The PC unit is missing.");
        var tax = (await taxes.ListCategoriesAsync(actor.TenantId, ct)).FirstOrDefault(t => t.Code == DefaultTaxCategories.Vat)
                  ?? throw new ValidationException("The VAT tax category is missing.");
        var now = clock.UtcNow;
        var product = Rule(() => new Product(id, actor.TenantId, FeeSku, "Service fee", "Service fee", ProductType.Service, unit.Id, tax.Id, null, null,
            true, now, actor.UserId));
        var lists = await priceLists.ListAsync(actor.TenantId, ct);
        var defaultList = lists.FirstOrDefault(l => l.IsDefault);
        PriceList? newList = null;
        if (defaultList is null)
        {
            newList = new PriceList(Catalog.SeedIds.For(actor.TenantId, "price-list:default"), actor.TenantId, PriceList.DefaultCode, "Default prices", null, now);
            defaultList = newList;
        }

        var price = new ProductPrice(ids.NewId(), actor.TenantId, defaultList.Id, product.Id, unit.Id, Money.Zero, now, now, actor.UserId);
        await unitOfWork.ExecuteAsync(async c =>
        {
            products.Add(product);
            await outbox.EnqueueAsync(Catalog.CatalogEvents.ProductCreated, "product", product.Id, Catalog.CatalogPayloads.Product(product), c);
            if (newList is not null)
            {
                priceLists.Add(newList);
                await outbox.EnqueueAsync(Catalog.CatalogEvents.PriceListCreated, "price_list", newList.Id,
                    new { newList.Id, newList.TenantId, newList.Code, newList.Name, newList.BranchId }, c);
            }

            prices.Add(price);
            await outbox.EnqueueAsync(Catalog.CatalogEvents.PriceSet, "product_price", price.Id, Catalog.CatalogPayloads.Price(price), c);
            await auditLog.AppendAsync(new AuditEntry("product.created", "product", product.Id, actor.TenantId, actor.BranchId, actor.DeviceId, actor.UserId,
                null, AuditJson.Of(new { product.Sku, product.Name, builtIn = "services" })), c);
        }, ct);
        return product;
    }

    private static T Rule<T>(Func<T> change)
    {
        try
        {
            return change();
        }
        catch (DomainException ex)
        {
            throw new ValidationException(ex.Message, ex);
        }
    }
}
