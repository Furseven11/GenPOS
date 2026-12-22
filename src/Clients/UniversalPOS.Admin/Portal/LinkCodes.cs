using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Application.Devices;
using UniversalPOS.Domain.Devices;
using UniversalPOS.Infrastructure.Postgres.Portal;

namespace UniversalPOS.Admin.Portal;

/// <summary>A signed-up owner's one-time code to join their account with the business on their first device.</summary>
public sealed class LinkCodeService(IAccountStore accounts, ITenantScope scope, CreateActivationCodeHandler codes, IPortalAuditLog audit)
{
    public const int Hours = 24;

    public Task<AccountInfo?> AccountAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        scope.EnterAccount(accountId);
        return accounts.GetAsync(accountId, cancellationToken);
    }

    public async Task<CreatedActivationCode> CreateAsync(ClaimsPrincipal owner, Guid accountId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(owner);
        scope.EnterAccount(accountId);
        var code = await codes.HandleAsync(ActivationCodeKind.LinkBusiness, null, null, Hours, "Made on the portal", cancellationToken, accountId);
        await audit.WriteAsync(null, Guid.Parse(owner.FindFirstValue(ClaimTypes.NameIdentifier)!), "portal.link_code_created", accountId.ToString(), cancellationToken);
        return code;
    }
}

/// <summary>
/// An owner who signed up has no business until their device is linked, which happens at the API. Until then every portal
/// page leads to /link; on the first request after it, the business is written to the owner and the session renewed.
/// </summary>
internal static class UnlinkedOwners
{
    private static readonly string[] Open = ["/link", "/logout", "/setup"];

    public static async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        var endpoint = context.GetEndpoint();
        if (!context.User.HasCode() || context.User.AccountWithoutBusiness() is not { } accountId || endpoint is null
            || endpoint.Metadata.GetMetadata<Microsoft.AspNetCore.Authorization.IAllowAnonymous>() is not null)
        {
            await next(context);
            return;
        }

        var services = context.RequestServices;
        services.GetRequiredService<ITenantScope>().EnterAccount(accountId);
        var account = await services.GetRequiredService<IAccountStore>().GetAsync(accountId, context.RequestAborted);
        if (account?.TenantId is { } tenant)
        {
            var users = services.GetRequiredService<UserManager<PortalUser>>();
            if (await users.GetUserAsync(context.User) is { } user)
            {
                if (user.TenantId is null)
                {
                    user.TenantId = tenant;
                    await users.UpdateAsync(user);
                    await services.GetRequiredService<IPortalAuditLog>().WriteAsync(tenant, user.Id, "portal.business_linked", null, context.RequestAborted);
                }

                await services.GetRequiredService<SignInManager<PortalUser>>().RefreshSignInAsync(user); // keeps "signed in with the code"
                context.Response.Redirect("/");
                return;
            }
        }

        if (!Open.Contains(context.Request.Path.Value, StringComparer.OrdinalIgnoreCase))
        {
            context.Response.Redirect("/link");
            return;
        }

        await next(context);
    }
}
