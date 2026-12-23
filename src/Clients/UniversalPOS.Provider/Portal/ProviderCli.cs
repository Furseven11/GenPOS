using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Provider;
using UniversalPOS.Infrastructure.Postgres.Provider;

namespace UniversalPOS.Provider.Portal;

/// <summary>
/// The only way to add someone to the provider portal: a command on the server, with the support login (tm-admin.sh provider-user).
/// The website's own login may not add people.
/// </summary>
internal static class ProviderCli
{
    public static async Task<int> RunAsync(IServiceProvider root, string[] args, TextWriter output)
    {
        await using var scope = root.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ProviderUser>>();
        var store = scope.ServiceProvider.GetRequiredService<IProviderStore>();
        switch (args)
        {
            case ["admin", "provider-user", "create", "--email", var email, .. var rest] when rest is [] or ["--name", _]:
            {
                var password = TemporaryPassword();
                var user = new ProviderUser
                {
                    Id = Guid.CreateVersion7(), UserName = email.Trim(), Email = email.Trim(), EmailConfirmed = true, LockoutEnabled = true,
                    DisplayName = rest is [_, var name] ? name : "Provider", CreatedAt = scope.ServiceProvider.GetRequiredService<IClock>().UtcNow,
                };
                var made = await users.CreateAsync(user, password);
                if (!made.Succeeded)
                {
                    output.WriteLine(string.Join(Environment.NewLine, made.Errors.Select(e => e.Description)));
                    return 1;
                }

                await store.AuditAsync(null, user.Id, "provider.user_created", "- " + user.Email);
                Show(output, user, password);
                return 0;
            }

            case ["admin", "provider-user", "reset" or "disable", "--email", var email]:
            {
                if (await users.FindByEmailAsync(email.Trim()) is not { } user)
                {
                    output.WriteLine("Nobody with that email.");
                    return 2;
                }

                var password = TemporaryPassword(); // a disabled person's old password stops working too
                await users.RemovePasswordAsync(user);
                await users.AddPasswordAsync(user, password);
                await users.SetTwoFactorEnabledAsync(user, false);
                await users.RemoveAuthenticationTokenAsync(user, "[AspNetUserStore]", "AuthenticatorKey");
                await users.ResetAccessFailedCountAsync(user);
                await users.SetLockoutEndDateAsync(user, args[2] == "disable" ? DateTimeOffset.MaxValue : null);
                user.MustFinishSetup = true;
                await users.UpdateAsync(user);
                await users.UpdateSecurityStampAsync(user); // signs out every open session
                await store.AuditAsync(null, user.Id, args[2] == "disable" ? "provider.user_disabled" : "provider.user_reset", "- " + user.Email);
                if (args[2] == "disable")
                {
                    output.WriteLine($"{user.Email} can't sign in any more. provider-user reset lets them in again.");
                    return 0;
                }

                Show(output, user, password);
                return 0;
            }

            case ["admin", "provider-user", "list"]:
                foreach (var u in await users.Users.AsNoTracking().OrderBy(u => u.Email).ToListAsync())
                {
                    output.WriteLine($"{u.Email,-36} {u.DisplayName,-20} {(u.LockoutEnd == DateTimeOffset.MaxValue ? "disabled" : u.LockoutEnd > DateTimeOffset.UtcNow ? "locked for some minutes"
                        : u.MustFinishSetup ? "setup pending" : "authenticator on")}");
                }

                return 0;

            default:
                output.WriteLine("Usage: admin provider-user create --email ADDRESS [--name TEXT]");
                output.WriteLine("       admin provider-user reset|disable --email ADDRESS");
                output.WriteLine("       admin provider-user list");
                return 2;
        }
    }

    private static void Show(TextWriter output, ProviderUser user, string password)
    {
        output.WriteLine($"Provider portal sign-in for {user.Email}");
        output.WriteLine($"Temporary password (shown once): {password}");
        output.WriteLine("At first sign-in they choose their own password and set up an authenticator app.");
    }

    private static string TemporaryPassword() =>
        string.Join('-', RandomNumberGenerator.GetString("ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789", 20).Chunk(5).Select(c => new string(c)));
}
