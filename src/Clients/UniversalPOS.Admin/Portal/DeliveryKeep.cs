using Microsoft.AspNetCore.Antiforgery;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Application.Portal;

namespace UniversalPOS.Admin.Portal;

/// <summary>Keeps an unfinished delivery while the owner types (docs/SPRINT-32.md): js/receive.js sends the whole form here now and then.</summary>
public static class DeliveryKeep
{
    public const string Path = "/stock/receive/keep";

    public static void MapDeliveryKeep(this IEndpointRouteBuilder app) =>
        app.MapPost(Path, async (HttpContext http, IAntiforgery antiforgery, PortalDraftHandler drafts) =>
        {
            if (!await antiforgery.IsRequestValidAsync(http))
            {
                return Results.BadRequest("Open the page again.");
            }

            try
            {
                return Results.Text(await KeepAsync(drafts, http.User.Actor(), await http.Request.ReadFormAsync(http.RequestAborted), http.RequestAborted) ? "kept" : "empty");
            }
            catch (PortalCatalogException ex)
            {
                return Results.Text(ex.Message, statusCode: StatusCodes.Status409Conflict);
            }
        }).DisableAntiforgery(); // checked by hand above (the endpoint reads no bound form model)

    public static Task<bool> KeepAsync(PortalDraftHandler drafts, PortalActor actor, IFormCollection form, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(drafts);
        ArgumentNullException.ThrowIfNull(form);
        return drafts.KeepAsync(actor, Id(form, "id") ?? Guid.Empty, Id(form, "page") ?? Guid.Empty, Id(form, "basis"), Read(form), ct);
    }

    public static Guid? Id(IFormCollection form, string name) => Guid.TryParse(form[name], out var id) ? id : null;

    private static PortalDraftContent Read(IFormCollection form) =>
        new(form["store"].ToString(), form["supplier"].ToString(), form["reference"].ToString(), form["notes"].ToString(), form["paid"].ToString(),
            form["paidamount"].ToString(), form["due"].ToString(), Enumerable.Range(0, PortalStockHandler.MaxLines).Select(i =>
                new PortalDraftLine(form[$"item.{i}"].ToString(), form[$"quantity.{i}"].ToString(), form[$"cost.{i}"].ToString(), form[$"remark.{i}"].ToString(),
                    form[$"serials.{i}"].ToString(), form[$"expires.{i}"].ToString())).ToList(), form["service"].ToString());

    /// <summary>The boxes of the form as they were kept.</summary>
    public static Dictionary<string, string> Boxes(PortalDraftContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        var boxes = new Dictionary<string, string>
        {
            ["store"] = content.Store, ["supplier"] = content.Supplier, ["reference"] = content.Reference, ["notes"] = content.Notes,
            ["paid"] = content.Paid, ["paidamount"] = content.PaidAmount, ["due"] = content.Due, ["service"] = content.Service ?? string.Empty,
        };
        for (var i = 0; i < content.Lines.Count; i++)
        {
            (boxes[$"item.{i}"], boxes[$"quantity.{i}"], boxes[$"cost.{i}"], boxes[$"remark.{i}"]) =
                (content.Lines[i].Item, content.Lines[i].Quantity, content.Lines[i].Cost, content.Lines[i].Remark);
            (boxes[$"serials.{i}"], boxes[$"expires.{i}"]) = (content.Lines[i].Serials, content.Lines[i].Expires);
        }

        return boxes;
    }
}
