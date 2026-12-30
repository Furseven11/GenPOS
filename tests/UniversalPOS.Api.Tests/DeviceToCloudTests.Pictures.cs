using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Devices;
using UniversalPOS.Application.Portal;
using UniversalPOS.Application.Sales;
using UniversalPOS.Application.Sync;
using UniversalPOS.Contracts.Sync;
using UniversalPOS.Infrastructure.Sqlite.Persistence;

namespace UniversalPOS.Api.Tests;

/// <summary>Product pictures from the owner's portal to real devices (docs/SPRINT-42.md): the server only hands them on.</summary>
public sealed partial class DeviceToCloudTests
{
    /// <summary>Bytes that start like a JPEG; the server looks no further, the browser made it.</summary>
    private static byte[] NewPicture()
    {
        var bytes = new byte[2000];
        Random.Shared.NextBytes(bytes);
        (bytes[0], bytes[1], bytes[2]) = (0xFF, 0xD8, 0xFF);
        return bytes;
    }

    private Task<PortalPicture> PictureAsync(Guid tenant, Guid product) =>
        PortalAsync(tenant, (sp, actor) => sp.GetRequiredService<PortalPictureHandler>().GetAsync(actor, product));

    private Task SetPictureAsync(Guid tenant, Guid product, byte[]? picture) => PortalAsync(tenant, async (sp, actor) =>
    {
        var handler = sp.GetRequiredService<PortalPictureHandler>();
        var version = (await handler.GetAsync(actor, product)).RowVersion;
        await (picture is null ? handler.RemoveAsync(actor, product, version) : handler.SaveAsync(actor, product, version, picture));
        return true;
    });

    private Task<byte[]?> LookAsync(Guid tenant, Guid product, string hash) =>
        PortalAsync(tenant, (sp, actor) => sp.GetRequiredService<PortalPictureHandler>().ReadAsync(actor, product, hash));

    private static Task FetchAsync(ServiceProvider till) => till.GetRequiredService<PictureSync>().RunAsync();

    /// <summary>The hash of what the till shows for the product.</summary>
    private static Task<string?> ShownAsync(ServiceProvider till, Guid product) => In(till, async sp =>
    {
        var file = await sp.GetRequiredService<LocalDbContext>().Products.AsNoTracking().Where(p => p.Id == product).Select(p => p.ImageFile).SingleAsync();
        return file is null ? null : await sp.GetRequiredService<IProductPictureFiles>().ReadAsync(file) is { } content ? ProductPictures.HashOf(content) : "no file";
    });

    private string[] Waiting(Guid tenant) =>
        Directory.Exists(Path.Combine(factory.Pictures, tenant.ToString("N"))) ? Directory.GetFiles(Path.Combine(factory.Pictures, tenant.ToString("N")), "*.jpg") : [];

    /// <summary>The server's clean-up, as if the pictures had come this long ago.</summary>
    private async Task ClearAsync(Guid tenant, TimeSpan age)
    {
        foreach (var file in Waiting(tenant))
        {
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow - age);
        }

        await using var scope = factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantScope>().Enter(tenant);
        await scope.ServiceProvider.GetRequiredService<PictureSyncHandler>().ClearAsync(tenant);
    }

    [Fact]
    public async Task A_picture_from_the_portal_reaches_every_counter_and_then_leaves_the_server()
    {
        var (a, code, ids) = await LinkedBusinessAsync("PI");
        var (product, _) = await NewStockItemAsync(a, "PIC-1");
        await SyncAllAsync(a);
        var b = await JoinTillAsync(code, "MAIN", "ben");
        await SyncAllAsync(a, b);
        (await PictureAsync(ids.TenantId, product)).Hash.ShouldBeNull();

        var picture = NewPicture();
        await SetPictureAsync(ids.TenantId, product, picture);
        var hash = ProductPictures.HashOf(picture);
        var now = await PictureAsync(ids.TenantId, product);
        (now.Hash, now.Counters, now.Missing.Count).ShouldBe((hash, 2, 2));
        (await LookAsync(ids.TenantId, product, hash)).ShouldBe(picture); // the owner sees it at once

        // One counter is off: the picture waits for it, also after the other has it.
        await FetchAsync(a);
        (await ShownAsync(a, product)).ShouldBe(ProductPictures.HashOf(picture));
        (await PictureAsync(ids.TenantId, product)).Missing.Count.ShouldBe(1);
        await ClearAsync(ids.TenantId, TimeSpan.FromDays(2));
        Waiting(ids.TenantId).Length.ShouldBe(1);

        await FetchAsync(b);
        (await ShownAsync(b, product)).ShouldBe(ProductPictures.HashOf(picture));
        (await PictureAsync(ids.TenantId, product)).Missing.ShouldBeEmpty();
        await ClearAsync(ids.TenantId, TimeSpan.FromMinutes(5));
        Waiting(ids.TenantId).Length.ShouldBe(1); // the owner may still look at it
        await ClearAsync(ids.TenantId, TimeSpan.FromHours(2));
        Waiting(ids.TenantId).ShouldBeEmpty();

        // The database, and so its backup, holds the picture's name and never the picture.
        (await CountAsync("SELECT COUNT(*) FROM sync.master_records WHERE kind = 'product_picture' AND id = @id AND length(payload::text) < 400", product)).ShouldBe(1);

        // Showing a picture is not a change of the product: nothing goes back up.
        (await SyncOf(a).SyncNowAsync()).Pushed.ShouldBe(0);
    }

    [Fact]
    public async Task A_counter_added_later_and_the_portal_get_the_picture_from_another_counter()
    {
        var (a, code, ids) = await LinkedBusinessAsync("PL");
        var (product, _) = await NewStockItemAsync(a, "PIC-2");
        await SyncAllAsync(a);
        var picture = NewPicture();
        var hash = ProductPictures.HashOf(picture);
        await SetPictureAsync(ids.TenantId, product, picture);
        await FetchAsync(a);
        await ClearAsync(ids.TenantId, TimeSpan.FromHours(2));
        Waiting(ids.TenantId).ShouldBeEmpty();

        // The portal asks the counters that are online.
        var look = LookAsync(ids.TenantId, product, hash);
        while (!look.IsCompleted)
        {
            await FetchAsync(a);
            await Task.Delay(100);
        }

        (await look).ShouldBe(picture);
        await ClearAsync(ids.TenantId, TimeSpan.FromHours(2));
        Waiting(ids.TenantId).ShouldBeEmpty();

        // A new counter asks, the old one lends it, the new one takes it.
        var b = await JoinTillAsync(code, "MAIN", "ben");
        await SyncAllAsync(a, b);
        await FetchAsync(b);
        await FetchAsync(a);
        await FetchAsync(b);
        (await ShownAsync(b, product)).ShouldBe(ProductPictures.HashOf(picture));
        (await PictureAsync(ids.TenantId, product)).Missing.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_picture_the_only_copy_of_which_is_on_the_server_is_never_cleared()
    {
        var (a, code, ids) = await LinkedBusinessAsync("PO");
        var (product, _) = await NewStockItemAsync(a, "PIC-3");
        await SyncAllAsync(a);
        var b = await JoinTillAsync(code, "MAIN", "ben");
        await SyncAllAsync(a, b);
        Internet(a, false);
        Internet(b, false);
        var picture = NewPicture();
        await SetPictureAsync(ids.TenantId, product, picture);
        await FetchAsync(a); // offline: nothing happens, nothing fails
        (await ShownAsync(a, product)).ShouldBeNull();
        await ClearAsync(ids.TenantId, TimeSpan.FromDays(60));
        Waiting(ids.TenantId).Length.ShouldBe(1);

        // One counter has it. The one that stays off for more than a week gets it from that one later.
        Internet(a, true);
        await FetchAsync(a);
        await ClearAsync(ids.TenantId, TimeSpan.FromDays(8));
        Waiting(ids.TenantId).ShouldBeEmpty();
        Internet(b, true);
        await FetchAsync(b);
        await FetchAsync(a);
        await FetchAsync(b);
        (await ShownAsync(b, product)).ShouldBe(ProductPictures.HashOf(picture));
    }

    [Fact]
    public async Task A_new_picture_replaces_the_old_one_and_removing_it_leaves_a_counters_own_photo()
    {
        var (a, code, ids) = await LinkedBusinessAsync("PR");
        var (product, _) = await NewStockItemAsync(a, "PIC-4");
        await SyncAllAsync(a);
        var b = await JoinTillAsync(code, "MAIN", "ben");
        await SyncAllAsync(a, b);
        var (first, second) = (NewPicture(), NewPicture());
        await SetPictureAsync(ids.TenantId, product, first);
        await FetchAsync(a);
        await SetPictureAsync(ids.TenantId, product, second);
        await FetchAsync(a);
        await FetchAsync(b);
        (await ShownAsync(a, product)).ShouldBe(ProductPictures.HashOf(second));
        (await ShownAsync(b, product)).ShouldBe(ProductPictures.HashOf(second));
        (await In(a, sp => sp.GetRequiredService<IProductPictureFiles>().ReadAsync(ProductPictures.FileOf(new PictureKey(product, ProductPictures.HashOf(first)))))).ShouldBeNull();

        // Counter 1 takes its own photo afterwards; the owner removes the picture.
        await In(a, async sp =>
        {
            await sp.GetRequiredService<IProductPictureFiles>().WriteAsync("own.jpg", first);
            await sp.GetRequiredService<ProductSalesSetupHandler>().SetImageAsync(new SetProductImageCommand(product, "own.jpg"));
        });
        await SetPictureAsync(ids.TenantId, product, null);
        await FetchAsync(a);
        await FetchAsync(b);
        (await ShownAsync(a, product)).ShouldBe(ProductPictures.HashOf(first));
        (await ShownAsync(b, product)).ShouldBeNull();
        (await PictureAsync(ids.TenantId, product)).Hash.ShouldBeNull();
        await ClearAsync(ids.TenantId, TimeSpan.FromHours(2));
        Waiting(ids.TenantId).ShouldBeEmpty();
    }

    [Fact]
    public async Task Pictures_stay_inside_the_business_and_only_the_chosen_one_is_taken_back()
    {
        var (a, _, ids) = await LinkedBusinessAsync("PX");
        var (product, _) = await NewStockItemAsync(a, "PIC-5");
        await SyncAllAsync(a);
        var picture = NewPicture();
        var key = new PictureKey(product, ProductPictures.HashOf(picture));
        await SetPictureAsync(ids.TenantId, product, picture);

        var (other, _, otherIds) = await LinkedBusinessAsync("PY");
        (await other.GetRequiredService<ICloudPictureApi>().GetAsync(key)).ShouldBeNull();
        (await LookAsync(otherIds.TenantId, product, key.Hash)).ShouldBeNull();
        await Should.ThrowAsync<PortalNotFoundException>(() => SetPictureAsync(otherIds.TenantId, product, NewPicture()));

        // Nobody waits for it, or it is another picture: not taken.
        async Task<int?> GiveAsync(byte[] content) => (await Should.ThrowAsync<CloudRequestException>(async () => await a.GetRequiredService<ICloudPictureApi>().GiveAsync(key, content,
            Convert.ToBase64String(await a.GetRequiredService<IDeviceKeyStore>().SignAsync(UniversalPOS.Contracts.Devices.DeviceSigning.PushPayload(content)))))).StatusCode;
        (await GiveAsync(picture)).ShouldBe(409);
        await FetchAsync(a);
        await ClearAsync(ids.TenantId, TimeSpan.FromHours(2));
        new Infrastructure.Postgres.Sync.PictureShelf(factory.Pictures).Want(ids.TenantId, key).ShouldBeTrue();
        (await GiveAsync(NewPicture())).ShouldBe(409);
        Waiting(ids.TenantId).ShouldBeEmpty();

        await Should.ThrowAsync<PortalCatalogException>(() => SetPictureAsync(ids.TenantId, product, new byte[2000]));
        await Should.ThrowAsync<PortalCatalogException>(() => SetPictureAsync(ids.TenantId, product, [0xFF, 0xD8, 0xFF, .. new byte[ProductPictures.MaxBytes]]));
    }
}
