using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;

namespace UniversalPOS.Portal.Tests;

/// <summary>Sprint 18: a refused request gets a page that says why, with the right status.</summary>
[Collection(PortalCollection.Name)]
public sealed class PageProblemTests(PortalFactory factory)
{
    private static readonly WebApplicationFactoryClientOptions NoRedirect = new() { AllowAutoRedirect = false };

    [Theory]
    [InlineData("/nope")]
    [InlineData("/products/nope")]
    [InlineData("/wp-login.php")]
    public async Task An_unknown_address_is_not_found_also_for_a_stranger(string path)
    {
        using var client = factory.CreateClient(NoRedirect);
        using var answer = await client.GetAsync(new Uri(path, UriKind.Relative));
        answer.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await answer.Content.ReadAsStringAsync()).ShouldContain("Page not found");
        (await client.GetAsync(new Uri("/products", UriKind.Relative))).StatusCode.ShouldBe(HttpStatusCode.Redirect); // a real page still asks to sign in
    }

    [Fact]
    public async Task A_form_that_was_open_too_long_says_so()
    {
        using var client = factory.CreateClient(NoRedirect);
        using var form = new FormUrlEncodedContent(new Dictionary<string, string> { ["_handler"] = "login", ["Input.Email"] = "a@example.com", ["__RequestVerificationToken"] = "old" });
        using var answer = await client.PostAsync(new Uri("/login", UriKind.Relative), form);
        answer.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await answer.Content.ReadAsStringAsync()).ShouldContain("This page was open too long");
    }

    [Fact]
    public async Task Too_many_requests_get_a_page_and_how_long_to_wait()
    {
        await using var strict = factory.WithWebHostBuilder(b => b.UseSetting("Portal:Limits:ReadsPerMinute", "3").UseSetting("Portal:Limits:SignInPer5Minutes", "1"));
        using var client = strict.CreateClient(NoRedirect);
        await PostAsync();
        await CheckAsync(await PostAsync());
        for (var i = 0; i < 3; i++)
        {
            (await client.GetAsync(new Uri("/login", UriKind.Relative))).StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        await CheckAsync(await client.GetAsync(new Uri("/login", UriKind.Relative)));
        (await client.GetAsync(new Uri("/health", UriKind.Relative))).StatusCode.ShouldBe(HttpStatusCode.OK); // the watcher may always ask

        async Task<HttpResponseMessage> PostAsync()
        {
            using var form = new FormUrlEncodedContent(new Dictionary<string, string> { ["_handler"] = "login" });
            return await client.PostAsync(new Uri("/login", UriKind.Relative), form);
        }

        static async Task CheckAsync(HttpResponseMessage answer)
        {
            answer.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
            answer.Headers.RetryAfter.ShouldNotBeNull();
            (await answer.Content.ReadAsStringAsync()).ShouldContain("Too many tries from your connection");
        }
    }
}
