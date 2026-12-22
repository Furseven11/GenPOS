using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Infrastructure.Postgres.Persistence;
using UniversalPOS.Infrastructure.Postgres.Portal;

namespace UniversalPOS.Admin.Portal;

/// <summary>
/// Portal user commands, run on the server only (no web page can create users):
/// <code>
/// dotnet UniversalPOS.Admin.dll admin portal-user create --tenant CODE --email owner@example.com [--name "Owner"]
/// dotnet UniversalPOS.Admin.dll admin portal-user reset --email owner@example.com   (new temporary password, authenticator again)
/// dotnet UniversalPOS.Admin.dll admin portal-user list
/// </code>
/// The temporary password is printed once; the user must choose their own and set up the authenticator at first sign-in.
/// </summary>
internal static class PortalCli
{
    public static bool IsAdminCommand(string[] args) => args is ["admin", ..];

    public static async Task<int> RunAsync(IServiceProvider root, string[] args, TextWriter output)
    {
        await using var scope = root.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var users = sp.GetRequiredService<UserManager<PortalUser>>();
        var audit = sp.GetRequiredService<IPortalAuditLog>();
        var clock = sp.GetRequiredService<IClock>();
        switch (args)
        {
            case ["admin", "portal-user", "create", .. var rest]:
            {
                var code = Option(rest, "--tenant")?.Trim().ToUpperInvariant();
                var email = Option(rest, "--email")?.Trim();
                if (string.IsNullOrEmpty(code) || string.IsNullOrEmpty(email))
                {
                    output.WriteLine("Give --tenant CODE and --email ADDRESS. Business codes: admin device list (in the API) shows them.");
                    return 2;
                }

                var tenant = await sp.GetRequiredService<CloudDbContext>().Tenants.AsNoTracking().FirstOrDefaultAsync(t => t.Code == code);
                if (tenant is null)
                {
                    output.WriteLine($"No business with code {code}. Link a device to the cloud first.");
                    return 2;
                }

                var password = TemporaryPassword();
                var user = new PortalUser
                {
                    Id = Guid.CreateVersion7(), UserName = email, Email = email, EmailConfirmed = true, TenantId = tenant.Id,
                    DisplayName = Option(rest, "--name") ?? string.Empty, MustFinishSetup = true, CreatedAt = clock.UtcNow,
                    LockoutEnabled = true,
                };
                var result = await users.CreateAsync(user, password);
                if (!result.Succeeded)
                {
                    output.WriteLine(string.Join(Environment.NewLine, result.Errors.Select(e => e.Description)));
                    return 1;
                }

                await audit.WriteAsync(tenant.Id, user.Id, "portal_user.created", email);
                output.WriteLine($"Portal user {email} for {tenant.Name} ({tenant.Code}).");
                output.WriteLine($"Temporary password (shown once): {password}");
                output.WriteLine("At first sign-in they choose their own password and set up an authenticator app.");
                return 0;
            }

            case ["admin", "portal-user", "reset", .. var rest]:
            {
                var user = await users.FindByEmailAsync(Option(rest, "--email") ?? string.Empty);
                if (user is null)
                {
                    output.WriteLine("No portal user with that email.");
                    return 2;
                }

                var password = TemporaryPassword();
                await users.RemovePasswordAsync(user);
                await users.AddPasswordAsync(user, password);
                await users.SetTwoFactorEnabledAsync(user, false);
                await users.ResetAuthenticatorKeyAsync(user);
                foreach (var login in await users.GetLoginsAsync(user))
                {
                    await users.RemoveLoginAsync(user, login.LoginProvider, login.ProviderKey); // Google is linked again at the next Google sign-in
                }

                await users.SetLockoutEndDateAsync(user, null);
                await users.ResetAccessFailedCountAsync(user);
                user.MustFinishSetup = true;
                user.MustChoosePassword = true;
                await users.UpdateAsync(user);
                await users.UpdateSecurityStampAsync(user); // signs out every open session
                await audit.WriteAsync(user.TenantId, user.Id, "portal_user.reset", user.Email);
                output.WriteLine($"Temporary password (shown once): {password}");
                output.WriteLine("Open sessions are signed out and any linked Google account is unlinked; the authenticator must be set up again.");
                return 0;
            }

            case ["admin", "portal-user", "list", ..]:
            {
                foreach (var u in await users.Users.AsNoTracking().OrderBy(u => u.Email).ToListAsync())
                {
                    output.WriteLine($"{u.Email,-36} {(u.TenantId is { } t ? $"tenant {t}" : $"account {u.AccountId}, no device yet")}  {(u.TwoFactorEnabled ? "authenticator on" : "setup pending")}" +
                                     (await users.GetLoginsAsync(u)).Count switch { 0 => string.Empty, _ => "  google linked" } +
                                     (u.LockoutEnd > DateTimeOffset.UtcNow ? "  LOCKED" : string.Empty));
                }

                return 0;
            }

            default:
                output.WriteLine("Usage: admin portal-user create --tenant CODE --email ADDRESS [--name TEXT]");
                output.WriteLine("       admin portal-user reset --email ADDRESS");
                output.WriteLine("       admin portal-user list");
                return 2;
        }
    }

    private static string? Option(IReadOnlyList<string> args, string name)
    {
        for (var i = 0; i < args.Count - 1; i++)
        {
            if (args[i] == name)
            {
                return args[i + 1];
            }
        }

        return null;
    }

    /// <summary>16 characters from an unambiguous alphabet, grouped for typing: ABCD-EFGH-JKLM-NPQR.</summary>
    internal static string TemporaryPassword()
    {
        const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789";
        var chars = Enumerable.Range(0, 16).Select(_ => alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)]).ToArray();
        return string.Join('-', chars.Chunk(4).Select(c => new string(c)));
    }
}
