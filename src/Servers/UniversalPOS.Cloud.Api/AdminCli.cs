using System.Globalization;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Devices;
using UniversalPOS.Cloud.Api.Auth;
using UniversalPOS.Domain.Devices;

namespace UniversalPOS.Cloud.Api;

/// <summary>
/// Owner/admin commands run on the server (or the dev PC) with the API's own configuration, without starting the
/// web host. Until the portal has login and MFA (Phase 8) this is the only way to create activation codes or revoke
/// devices, so there is no remote admin endpoint to attack.
/// <code>
/// dotnet UniversalPOS.Cloud.Api.dll admin activation-code create --kind link-business [--hours 24] [--note "..."]
/// dotnet UniversalPOS.Cloud.Api.dll admin activation-code create --kind join-branch --tenant ACME --branch MAIN
/// dotnet UniversalPOS.Cloud.Api.dll admin device list
/// dotnet UniversalPOS.Cloud.Api.dll admin device revoke &lt;device-id&gt; [--reason "lost"]
/// dotnet UniversalPOS.Cloud.Api.dll admin sync status|parked|retry-parked
/// dotnet UniversalPOS.Cloud.Api.dll admin signing-key generate
/// </code>
/// </summary>
internal static class AdminCli
{
    public static bool IsAdminCommand(string[] args) => args.Length > 0 && args[0] == "admin";

    /// <summary>Commands that need no database or configuration.</summary>
    public static bool TryRunOffline(string[] args, TextWriter output)
    {
        if (args is ["admin", "signing-key", "generate", ..])
        {
            output.WriteLine(DeviceTokenSigningKey.GeneratePem());
            return true;
        }

        return false;
    }

    public static async Task<int> RunAsync(IServiceProvider services, string[] args, TextWriter output, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        await using var scope = services.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        try
        {
            switch (args)
            {
                case ["admin", "activation-code", "create", .. var rest]:
                {
                    var kind = Option(rest, "--kind") switch
                    {
                        "link-business" => ActivationCodeKind.LinkBusiness,
                        "join-branch" => ActivationCodeKind.JoinBranch,
                        _ => throw new ArgumentException("--kind must be link-business or join-branch."),
                    };
                    int? hours = Option(rest, "--hours") is { } h ? int.Parse(h, CultureInfo.InvariantCulture) : null;
                    var created = await sp.GetRequiredService<CreateActivationCodeHandler>()
                        .HandleAsync(kind, Option(rest, "--tenant"), Option(rest, "--branch"), hours, Option(rest, "--note"), ct);
                    output.WriteLine($"Activation code: {created.Code}");
                    output.WriteLine($"Kind:            {(kind == ActivationCodeKind.LinkBusiness ? "link-business" : "join-branch")}" +
                                     (created.TenantCode is null ? string.Empty : $" ({created.TenantCode}/{created.BranchCode})"));
                    output.WriteLine($"Expires (UTC):   {created.ExpiresAt:yyyy-MM-dd HH:mm}");
                    output.WriteLine("Single use. Type it on the device under \"Link to account\". It is not stored in readable form.");
                    return 0;
                }

                case ["admin", "device", "list", ..]:
                {
                    var devices = await sp.GetRequiredService<RevokeDeviceHandler>().ListAsync(ct);
                    foreach (var d in devices)
                    {
                        output.WriteLine($"{d.DeviceId}  {d.TenantCode}/{d.BranchCode}  {d.Platform,-8} {d.CredentialStatus ?? "not enrolled",-12} {d.DeviceName}");
                    }

                    if (devices.Count == 0)
                    {
                        output.WriteLine("No devices.");
                    }

                    return 0;
                }

                case ["admin", "device", "revoke", var id, .. var rest]:
                {
                    await sp.GetRequiredService<RevokeDeviceHandler>()
                        .HandleAsync(Guid.Parse(id), Option(rest, "--reason") ?? "revoked by owner", ct);
                    output.WriteLine($"Device {id} revoked. Its next sync is refused; local data on the device is kept.");
                    return 0;
                }

                case ["admin", "sync", "status", ..]:
                {
                    var rows = await sp.GetRequiredService<ICloudInboxProcessing>().DeviceSummaryAsync(ct);
                    output.WriteLine("Device                                Last upload (UTC)   Waiting  Done     Parked  Name");
                    foreach (var r in rows)
                    {
                        output.WriteLine($"{r.DeviceId}  {(r.LastReceivedAt is { } at ? at.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : "never"),-18}  " +
                                         $"{r.Pending,-7}  {r.Processed,-7}  {r.Parked,-6}  {r.DeviceName}");
                    }

                    if (rows.Count == 0)
                    {
                        output.WriteLine("No devices.");
                    }

                    return 0;
                }

                case ["admin", "sync", "parked", ..]:
                {
                    var rows = await sp.GetRequiredService<ICloudInboxProcessing>().ListParkedAsync(100, ct);
                    foreach (var r in rows)
                    {
                        output.WriteLine($"{r.ReceivedAt:yyyy-MM-dd HH:mm}  {r.SourceDeviceId}  {r.EventType}  {r.AggregateId}  {r.Error}");
                    }

                    output.WriteLine(rows.Count == 0 ? "Nothing parked." : $"{rows.Count} parked (newest first, up to 100).");
                    return 0;
                }

                case ["admin", "sync", "retry-parked", ..]:
                {
                    var count = await sp.GetRequiredService<ICloudInboxProcessing>().RequeueParkedAsync(ct);
                    output.WriteLine($"{count} parked record(s) put back in line; the API processes them within seconds.");
                    return 0;
                }

                default:
                    output.WriteLine("Usage: admin activation-code create --kind link-business|join-branch [--tenant CODE --branch CODE] [--hours N] [--note TEXT]");
                    output.WriteLine("       admin device list");
                    output.WriteLine("       admin device revoke <device-id> [--reason TEXT]");
                    output.WriteLine("       admin sync status | admin sync parked | admin sync retry-parked");
                    output.WriteLine("       admin signing-key generate");
                    return 2;
            }
        }
        catch (Exception ex) when (ex is CloudRequestException or ArgumentException or FormatException)
        {
            output.WriteLine($"Error: {ex.Message}");
            return 1;
        }
    }

    private static string? Option(string[] args, string name)
    {
        var i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }
}
