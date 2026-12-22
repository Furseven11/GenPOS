using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;
using UniversalPOS.Application.Abstractions.Devices;

namespace UniversalPOS.Infrastructure.Postgres.Persistence;

/// <summary>
/// Tells PostgreSQL which account a connection works for, before the first command that needs it (row-level security,
/// docs/DATABASE.md). A connection from the pool always gets its own value first, also an empty one, so nothing is carried
/// over from the request that used it before. A rollback undoes the setting too, so it is sent again afterwards.
/// One instance per DbContext.
/// </summary>
internal sealed class TenantSession(ITenantScope scope, bool identityStore = false) : IDbConnectionInterceptor, IDbCommandInterceptor,
    IDbTransactionInterceptor
{
    private (Guid? Tenant, Guid? Account, string? Code)? _applied;

    private bool UpToDate => _applied == (scope.TenantId, scope.AccountId, scope.CodeHash);

    private DbCommand? SettingFor(DbCommand command)
    {
        if (UpToDate)
        {
            return null;
        }

        var set = command.Connection!.CreateCommand();
        set.Transaction = command.Transaction;
        set.CommandText = "SELECT set_config('tm.tenant_id', @tenant, false), set_config('tm.code_hash', @code, false), " +
                          "set_config('tm.account_id', @account, false), set_config('tm.identity', @identity, false)";
        Add(set, "tenant", scope.TenantId?.ToString() ?? string.Empty);
        Add(set, "account", scope.AccountId?.ToString() ?? string.Empty);
        Add(set, "code", scope.CodeHash ?? string.Empty);
        Add(set, "identity", identityStore ? "on" : "off");
        return set;
    }

    private static void Add(DbCommand command, string name, string value)
    {
        var p = command.CreateParameter();
        p.ParameterName = name;
        p.Value = value;
        command.Parameters.Add(p);
    }

    private void Apply(DbCommand command)
    {
        using var set = SettingFor(command);
        if (set is not null)
        {
            set.ExecuteNonQuery();
            _applied = (scope.TenantId, scope.AccountId, scope.CodeHash);
        }
    }

    private async ValueTask ApplyAsync(DbCommand command, CancellationToken ct)
    {
        await using var set = SettingFor(command);
        if (set is not null)
        {
            await set.ExecuteNonQueryAsync(ct);
            _applied = (scope.TenantId, scope.AccountId, scope.CodeHash);
        }
    }

    public void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData) => _applied = null;

    public Task ConnectionOpenedAsync(DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        _applied = null;
        return Task.CompletedTask;
    }

    public InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
    {
        Apply(command);
        return result;
    }

    public async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
        InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        await ApplyAsync(command, cancellationToken);
        return result;
    }

    public InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
    {
        Apply(command);
        return result;
    }

    public async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData,
        InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        await ApplyAsync(command, cancellationToken);
        return result;
    }

    public InterceptionResult<object> ScalarExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<object> result)
    {
        Apply(command);
        return result;
    }

    public async ValueTask<InterceptionResult<object>> ScalarExecutingAsync(DbCommand command, CommandEventData eventData,
        InterceptionResult<object> result, CancellationToken cancellationToken = default)
    {
        await ApplyAsync(command, cancellationToken);
        return result;
    }

    public void TransactionRolledBack(DbTransaction transaction, TransactionEndEventData eventData) => _applied = null;

    public Task TransactionRolledBackAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        _applied = null;
        return Task.CompletedTask;
    }

    public void RolledBackToSavepoint(DbTransaction transaction, TransactionEventData eventData) => _applied = null;

    public Task RolledBackToSavepointAsync(DbTransaction transaction, TransactionEventData eventData, CancellationToken cancellationToken = default)
    {
        _applied = null;
        return Task.CompletedTask;
    }

    public void TransactionFailed(DbTransaction transaction, TransactionErrorEventData eventData) => _applied = null;

    public Task TransactionFailedAsync(DbTransaction transaction, TransactionErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        _applied = null;
        return Task.CompletedTask;
    }
}
