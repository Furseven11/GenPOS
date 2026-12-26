using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Devices;
using UniversalPOS.Application.Food.SelfOrdering;
using UniversalPOS.Application.Identity;
using UniversalPOS.Domain.Devices;
using UniversalPOS.Infrastructure.Cloud;
using UniversalPOS.Infrastructure.SelfOrdering;
using UniversalPOS.Infrastructure.Sqlite.Persistence;
using UniversalPOS.Infrastructure.Sqlite.Security;
using UniversalPOS.SampleStore;

namespace UniversalPOS.Api.Tests;

public sealed partial class DeviceToCloudTests
{
    /// <summary>Sprint 19 step 3, with everything real: phone, Cloud API, and a till with its encrypted database.</summary>
    [Fact]
    public async Task A_customer_far_from_the_till_orders_over_the_internet()
    {
        var till = await NewDeviceAsync();
        await SampleStoreBuilder.BuildAsync(new SqliteDatabaseOptions { DatabasePath = Path.Combine(_devices[^1].Directory, "universalpos.db") },
            till.GetRequiredService<ILocalKeyStore>(), "Beta till", DevicePlatform.Android, "0.33.0", DateTimeOffset.UtcNow);
        await In(till, sp => sp.GetRequiredService<SignInHandler>().SignInWithPinAsync(SampleStoreBuilder.OwnerUsername, SampleStoreBuilder.Pin));
        await In(till, sp => sp.GetRequiredService<SelfOrderDesk>().SetPhonesEnabledAsync(true));
        await In(till, sp => sp.GetRequiredService<SelfOrderDesk>().SetPhonesOnlineAsync(true));
        var server = till.GetRequiredService<SelfOrderServer>();
        await server.RefreshAsync(); // the app does this when it opens
        await WaitAsync(() => server.OnlineProblem?.Contains("not linked", StringComparison.Ordinal) == true);

        var code = await TestDevice.CreateCodeAsync(factory, ActivationCodeKind.LinkBusiness);
        await In(till, sp => sp.GetRequiredService<DeviceCloudLinkHandler>().LinkBusinessAsync(new LinkBusinessCommand(code, SampleStoreBuilder.Password)));
        await WaitAsync(() => server.OnlineProblem is null); // it connects by itself
        var phones = (await In(till, sp => sp.GetRequiredService<SelfOrderHandler>().PhoneSettingsAsync()))!;
        var device = (await till.GetRequiredService<IDeviceCredentialVault>().GetAsync())!.DeviceId;
        var page = new Uri(till.GetRequiredService<CloudPhoneMenuClient>().LinkFor(device, phones.Token)!).AbsolutePath;

        using var phone = factory.CreateClient();
        (await phone.GetAsync(page)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var menu = await phone.GetFromJsonAsync<JsonElement>(page + "menu");
        var item = menu.GetProperty("categories").EnumerateArray().SelectMany(c => c.GetProperty("items").EnumerateArray())
            .First(i => i.GetProperty("sections").GetArrayLength() == 0 && !i.GetProperty("soldOut").GetBoolean());
        async Task<(HttpStatusCode, JsonElement)> SendAsync(decimal total)
        {
            var body = JsonSerializer.Serialize(new { requestId = Guid.NewGuid(), orderType = "TakeOut", name = "Ana", total,
                lines = new[] { new { itemId = item.GetProperty("id").GetGuid(), quantity = 1, picks = Array.Empty<object>() } } });
            var reply = await phone.PostAsync(page + "orders", new StringContent(body, Encoding.UTF8, "application/json"));
            return (reply.StatusCode, await reply.Content.ReadFromJsonAsync<JsonElement>());
        }

        var price = item.GetProperty("price").GetDecimal();
        (await SendAsync(price - 1)).Item2.GetProperty("code").GetString().ShouldBe("changed"); // the till decides the price here too
        (await SendAsync(price)).Item2.GetProperty("code").GetString().ShouldBe("Q1");
        (await SendAsync(price)).Item2.GetProperty("code").GetString().ShouldBe("busy");
        var row = (await In(till, sp => sp.GetRequiredService<SelfOrderDesk>().WaitingAsync())).ShouldHaveSingleItem();
        (row.Name, row.SourceName, row.Total).ShouldBe(("Ana", "Phone, internet", price));

        // Switched off, or no till: customers are sent to the counter.
        await In(till, sp => sp.GetRequiredService<SelfOrderDesk>().SetPhonesOnlineAsync(false));
        await server.RefreshAsync();
        (await SendAsync(price)).Item1.ShouldBe(HttpStatusCode.ServiceUnavailable);
        await server.DisposeAsync();
    }

    private static async Task WaitAsync(Func<bool> until)
    {
        for (var i = 0; i < 150 && !until(); i++)
        {
            await Task.Delay(200);
        }

        until().ShouldBeTrue();
    }
}
