using System.Globalization;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.Extensions.Primitives;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Application.Portal;
using UniversalPOS.Application.Sync;

namespace UniversalPOS.Admin.Portal;

/// <summary>Product pictures (docs/SPRINT-42.md): js/picture.js makes the chosen photo small and sends it here, apart from the product's form.</summary>
public static class PictureFiles
{
    public static string Path(Guid productId) => $"/products/{productId}/picture";

    public static void MapPictureFiles(this IEndpointRouteBuilder app)
    {
        app.MapGet("/products/{id:guid}/picture/{hash}", async (HttpContext http, PortalPictureHandler pictures, Guid id, string hash) =>
        {
            if (await pictures.ReadAsync(http.User.Actor(), id, hash, http.RequestAborted) is not { } picture)
            {
                http.Response.Headers.CacheControl = "no-store"; // a counter may be online the next time
                return Results.Text("No counter that has it is online.", statusCode: StatusCodes.Status404NotFound);
            }

            // Its address names exactly this picture, so the owner's own browser may keep it. Nothing between here and there may.
            http.Response.Headers.CacheControl = new StringValues("private, max-age=31536000, immutable");
            return Results.Bytes(picture, "image/jpeg");
        });

        // Checked by hand (the endpoints read no bound form model).
        app.MapPost("/products/{id:guid}/picture", (HttpContext http, IAntiforgery antiforgery, PortalPictureHandler pictures, Guid id) =>
            ChangeAsync(http, antiforgery, async form =>
            {
                if (form.Files.GetFile("picture") is not { Length: > 0 and <= ProductPictures.MaxBytes } file)
                {
                    throw new PortalCatalogException("This picture can't be used. Choose a photo (JPG or PNG).");
                }

                using var content = new MemoryStream();
                await file.CopyToAsync(content, http.RequestAborted);
                await pictures.SaveAsync(http.User.Actor(), id, Version(form), content.ToArray(), http.RequestAborted);
            })).DisableAntiforgery();
        app.MapPost("/products/{id:guid}/picture/remove", (HttpContext http, IAntiforgery antiforgery, PortalPictureHandler pictures, Guid id) =>
            ChangeAsync(http, antiforgery, form => pictures.RemoveAsync(http.User.Actor(), id, Version(form), http.RequestAborted))).DisableAntiforgery();
    }

    private static async Task<IResult> ChangeAsync(HttpContext http, IAntiforgery antiforgery, Func<IFormCollection, Task> change)
    {
        if (!http.Request.HasFormContentType || !await antiforgery.IsRequestValidAsync(http))
        {
            return Results.Text("This page was open too long. Reload it and try again.", statusCode: StatusCodes.Status400BadRequest);
        }

        try
        {
            await change(await http.Request.ReadFormAsync(http.RequestAborted));
            return Results.Text("saved");
        }
        catch (PortalCatalogException ex)
        {
            return Results.Text(ex.Message, statusCode: StatusCodes.Status409Conflict);
        }
        catch (PortalNotFoundException ex)
        {
            return Results.Text(ex.Message, statusCode: StatusCodes.Status404NotFound);
        }
    }

    private static long Version(IFormCollection form) => long.TryParse(form["pictureversion"], NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : -1;
}
