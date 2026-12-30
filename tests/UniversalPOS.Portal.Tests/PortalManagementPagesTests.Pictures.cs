using System.Net;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using UniversalPOS.Infrastructure.Postgres.Persistence;

namespace UniversalPOS.Portal.Tests;

/// <summary>The picture on a product's page (docs/SPRINT-42.md); js/picture.js sends these forms.</summary>
public sealed partial class PortalManagementPagesTests
{
    private static async Task<HttpResponseMessage> SendPictureAsync(HttpClient client, Guid product, byte[]? picture, string? page = null, string action = "", bool token = true)
    {
        page ??= await client.GetStringAsync($"/products/{product}");
        var card = Regex.Match(page, "<form class=\"card picture-card\".*?</form>", RegexOptions.Singleline).Value;
        using var form = new MultipartFormDataContent { { new StringContent(Regex.Match(card, "name=\"pictureversion\" value=\"(\\d+)\"").Groups[1].Value), "pictureversion" } };
        if (token)
        {
            form.Add(new StringContent(Token().Match(card).Groups[1].Value), "__RequestVerificationToken");
        }

        if (picture is not null)
        {
            var file = new ByteArrayContent(picture);
            file.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
            form.Add(file, "picture", "picture.jpg");
        }

        return await client.PostAsync($"/products/{product}/picture{action}", form);
    }

    [Fact]
    public async Task Owner_chooses_changes_and_removes_the_picture_of_a_product()
    {
        var b = await SignedInAsync();
        var product = await AddProductAsync(b, "PIC-1", "Sardines 155g");
        var address = $"/products/{product}";
        var before = await b.Client.GetStringAsync(address);
        Text(before).ShouldContain("Choose a picture");
        before.ShouldNotContain("data-picture-shown");

        byte[] picture = [0xFF, 0xD8, 0xFF, .. Guid.NewGuid().ToByteArray(), .. new byte[500]];
        (await SendPictureAsync(b.Client, product, picture)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var page = Text(await b.Client.GetStringAsync(address));
        page.ShouldContain("On 0 of 1 counters.");
        page.ShouldContain("Not yet on: Counter 1 (needs app 0.45.0)");
        var shown = await b.Client.GetAsync(Regex.Match(page, "<img src=\"([^\"]+)\"[^>]*data-picture-shown").Groups[1].Value);
        shown.Content.Headers.ContentType!.MediaType.ShouldBe("image/jpeg");
        shown.Headers.CacheControl!.Private.ShouldBeTrue();
        (await shown.Content.ReadAsByteArrayAsync()).ShouldBe(picture);

        // Refused: a page from before the change, no token, another kind of file, another owner.
        (await SendPictureAsync(b.Client, product, picture, before)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await SendPictureAsync(b.Client, product, picture, token: false)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var wrong = await SendPictureAsync(b.Client, product, new byte[500]);
        wrong.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await wrong.Content.ReadAsStringAsync()).ShouldContain("Choose a photo");
        var stranger = await SignedInAsync();
        var own = await AddProductAsync(stranger, "PIC-1", "Sardines 155g");
        (await stranger.Client.GetAsync(shown.RequestMessage!.RequestUri)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await SendPictureAsync(stranger.Client, product, picture, await stranger.Client.GetStringAsync($"/products/{own}"))).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        (await SendPictureAsync(b.Client, product, null, action: "/remove")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await b.Client.GetStringAsync(address)).ShouldNotContain("data-picture-shown");
        await using var db = factory.OpenAll();
        (await db.MasterRecords.Where(m => m.TenantId == b.Tenant && m.Kind == "product_picture").Select(m => m.Payload).SingleAsync()).Length.ShouldBeLessThan(400);
    }
}
