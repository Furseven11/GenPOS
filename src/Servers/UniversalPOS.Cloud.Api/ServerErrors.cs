using System.Data.Common;
using System.Security.Claims;
using UniversalPOS.Application.Abstractions;

namespace UniversalPOS.Web;

/// <summary>
/// Counts an unexpected error for the provider's Problems page (docs/SPRINT-17.md) and lets it go on to the normal error
/// answer. Used by the Cloud API and the owner portal. Only the route's pattern and the kind of error are kept.
/// </summary>
public static class ServerErrors
{
    public static IApplicationBuilder UseServerErrorLog(this IApplicationBuilder app, string source, Func<ClaimsPrincipal, Guid?> tenantOf) =>
        app.Use(async (context, next) =>
        {
            try
            {
                await next(context);
            }
            catch (Exception ex) when (!context.RequestAborted.IsCancellationRequested && ex is not BadHttpRequestException)
            {
                await WriteAsync(context, source, tenantOf(context.User), ex);
                throw;
            }
        });

    /// <summary>"PostgresException 42501": the type, and the database's own code when there is one. Never the message.</summary>
    internal static string KindOf(Exception ex)
    {
        for (var e = ex; e is not null; e = e.InnerException)
        {
            if (e is DbException { SqlState: { Length: 5 } state })
            {
                return $"{e.GetType().Name} {state}";
            }
        }

        return ex.GetType().Name;
    }

    private static async Task WriteAsync(HttpContext context, string source, Guid? tenant, Exception error)
    {
        try
        {
            // The request's own database connection may be what failed, so this uses a new one, and not for long.
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await using var scope = context.RequestServices.GetRequiredService<IServiceScopeFactory>().CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IServerErrorLog>().WriteAsync(source, tenant,
                (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? "no page", KindOf(error), limit.Token);
        }
#pragma warning disable CA1031 // the first error is the one that matters; it goes on in any case
        catch (Exception ex)
#pragma warning restore CA1031
        {
            context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("UniversalPOS.Web.ServerErrors")
                .LogWarning(ex, "An error could not be counted for the provider");
        }
    }
}
