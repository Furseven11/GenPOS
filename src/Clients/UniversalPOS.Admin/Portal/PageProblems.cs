using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Diagnostics;

namespace UniversalPOS.Web;

/// <summary>
/// The page shown when a request is refused, in words that fit the reason (docs/SPRINT-18.md). Used by the owner portal and
/// the provider portal.
/// </summary>
public static class PageProblems
{
    public const string Path = "/not-found";

    /// <summary>Refused requests get the site's own page. Goes before the parts that refuse.</summary>
    public static IApplicationBuilder UsePageProblems(this IApplicationBuilder app)
    {
        app.UseStatusCodePagesWithReExecute(Path, createScopeForStatusCodePages: true);
        return app.Use(async (context, next) =>
        {
            if (context.Features.Get<IStatusCodeReExecuteFeature>() is not null)
            {
                // The page is only read: a refused form must not be handled again, and its failed check must not refuse this page too.
                context.Request.Method = HttpMethods.Get;
                context.Request.ContentType = null;
                context.Features.Set<IAntiforgeryValidationFeature>(null);
            }

            await next(context);
            if (context.Response is { StatusCode: StatusCodes.Status400BadRequest, HasStarted: false })
            {
                context.Response.ContentType = null; // Blazor names a type but writes nothing for an old form, which left the page blank
            }
        });
    }

    /// <summary>An address that does not exist answers "not found" to everybody, instead of asking a stranger to sign in for it.</summary>
    public static IApplicationBuilder UseRealNotFound(this IApplicationBuilder app) => app.Use((context, next) =>
    {
        if (context.GetEndpoint() is not null)
        {
            return next(context);
        }

        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return Task.CompletedTask;
    });

    public static (string Title, string Text) Describe(int status) => status switch
    {
        StatusCodes.Status400BadRequest => ("This page was open too long",
            "Nothing was saved. Go back, reload the page and send it again."),
        StatusCodes.Status401Unauthorized or StatusCodes.Status403Forbidden => ("You can't open this page", "Your sign-in does not allow it."),
        StatusCodes.Status413PayloadTooLarge => ("That was too much at once", "Nothing was saved. Shorten what you typed and send it again."),
        StatusCodes.Status429TooManyRequests => ("Too many tries from your connection", "Please wait a few minutes, then go back and try again."),
        StatusCodes.Status503ServiceUnavailable => ("Not available right now", "Please try again in a moment."),
        _ => ("Page not found", "That address is not part of the portal."),
    };
}
