using System.Net;
using static UniversalPOS.Provider.Tests.ProviderFactory;

namespace UniversalPOS.Provider.Tests;

[Collection(ProviderCollection.Name)]
public sealed class ProviderSignInTests(ProviderFactory factory)
{
    [Theory]
    [InlineData("/")]
    [InlineData("/clients")]
    [InlineData("/clients/new")]
    [InlineData("/clients/01900000-0000-7000-8000-000000000000")]
    [InlineData("/clients/01900000-0000-7000-8000-000000000000/records")]
    [InlineData("/devices")]
    [InlineData("/plans")]
    [InlineData("/activity")]
    [InlineData("/setup")]
    public async Task No_page_opens_without_signing_in(string path) => PathOf(await factory.Browser().GetAsync(path)).ShouldBe("/login");

    [Fact]
    public async Task Only_the_name_localhost_is_answered()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/login");
        request.Headers.Host = "pos.fourseventechnology.com";
        (await factory.Browser().SendAsync(request)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task First_sign_in_needs_an_own_password_and_a_code_before_any_page_opens()
    {
        var (email, temporary) = await factory.PersonAsync();
        var client = factory.Browser();
        PathOf(await PostAsync(client, "/login", new() { ["email"] = email, ["password"] = temporary })).ShouldBe("/setup");
        PathOf(await client.GetAsync("/clients")).ShouldBe("/login"); // the password alone opens nothing
        (await client.GetStringAsync("/setup")).ShouldContain("Finish setting up");
        async Task<string> TryAsync(string password, string confirm, string code) =>
            await (await PostAsync(client, "/setup", new() { ["password"] = password, ["confirm"] = confirm, ["code"] = code })).Content.ReadAsStringAsync();
        (await TryAsync("short", "short", "1")).ShouldContain("at least 14");
        (await TryAsync(temporary, temporary, "1")).ShouldContain("another password than the temporary one");
        (await TryAsync(OwnPassword, OwnPassword, "000000")).ShouldContain("not right");
        PathOf(await PostAsync(client, "/setup", new() { ["password"] = OwnPassword, ["confirm"] = OwnPassword, ["code"] = await factory.CodeAsync(email) })).ShouldBe("/");
        var home = await client.GetAsync("/");
        home.StatusCode.ShouldBe(HttpStatusCode.OK);
        home.Headers.CacheControl!.NoStore.ShouldBeTrue();
        (await factory.CommandAsync("list")).ShouldContain("authenticator on");
    }

    [Fact]
    public async Task A_code_works_once_and_five_wrong_ones_lock_the_account()
    {
        var (_, email) = await factory.SignedInAsync();
        var code = await factory.CodeAsync(email);
        var first = await PasswordAsync(email);
        PathOf(await PostAsync(first, "/login/code", new() { ["code"] = code })).ShouldBe("/");
        var second = await PasswordAsync(email);
        (await SendAsync(second, code)).ShouldContain("just used");
        for (var i = 0; i < 4; i++)
        {
            (await SendAsync(second, "000000")).ShouldContain("not right");
        }

        (await SendAsync(second, "000000")).ShouldContain("Too many wrong codes");
        factory.Forget(email);
        (await SendAsync(second, await factory.CodeAsync(email))).ShouldContain("Too many wrong codes");
        (await (await PostAsync(factory.Browser(), "/login", new() { ["email"] = email, ["password"] = OwnPassword })).Content.ReadAsStringAsync())
            .ShouldContain("Email or password is wrong"); // no hint that the password was right
        (await first.GetAsync("/clients")).StatusCode.ShouldBe(HttpStatusCode.OK); // someone guessing can't throw the real person out
    }

    [Fact]
    public async Task Server_reset_and_disable_end_the_old_sign_in()
    {
        var (_, email) = await factory.SignedInAsync();
        var temporary = Password(await factory.CommandAsync("reset", "--email", email));
        (await SignInAsync(email, OwnPassword)).ShouldBeNull();
        (await SignInAsync(email, temporary)).ShouldBe("/setup");
        await factory.CommandAsync("disable", "--email", email);
        (await SignInAsync(email, temporary)).ShouldBeNull();
        (await factory.CommandAsync("list")).ShouldContain("disabled");
    }

    [Fact]
    public async Task Signing_out_closes_the_portal_and_needs_the_page_token()
    {
        var (client, _) = await factory.SignedInAsync();
        using var none = new FormUrlEncodedContent([]);
        (await client.PostAsync("/logout", none)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await client.GetAsync("/")).StatusCode.ShouldBe(HttpStatusCode.OK);
        var form = System.Text.RegularExpressions.Regex.Match(await client.GetStringAsync("/"), "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value;
        using var real = new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = form });
        PathOf(await client.PostAsync("/logout", real)).ShouldBe("/login");
        PathOf(await client.GetAsync("/")).ShouldBe("/login");
    }

    private async Task<string?> SignInAsync(string email, string password)
    {
        var response = await PostAsync(factory.Browser(), "/login", new() { ["email"] = email, ["password"] = password });
        return response.StatusCode == HttpStatusCode.Redirect ? PathOf(response) : null;
    }

    private async Task<HttpClient> PasswordAsync(string email)
    {
        var client = factory.Browser();
        PathOf(await PostAsync(client, "/login", new() { ["email"] = email, ["password"] = OwnPassword })).ShouldBe("/login/code");
        return client;
    }

    private static async Task<string> SendAsync(HttpClient client, string code) =>
        await (await PostAsync(client, "/login/code", new() { ["code"] = code })).Content.ReadAsStringAsync();
}
