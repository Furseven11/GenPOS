using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Devices;
using UniversalPOS.Application.StoreOrders;
using UniversalPOS.Contracts.SelfOrdering;
using UniversalPOS.Contracts.StoreOrders;
using UniversalPOS.Infrastructure.Cloud;
using UniversalPOS.Infrastructure.SelfOrdering;

namespace UniversalPOS.Infrastructure.StoreOrders;

/// <summary>
/// Keeps the counter that gets a branch's QR orders connected to the server (docs/SPRINT-48.md): it asks for what customers want, does it, and brings the
/// answers with the next question. The counter opens the connection, so the store's router needs no change and nothing listens here. Next to it, it tells
/// the server what accepted orders hold, and ends orders whose time is over.
/// </summary>
public sealed class StoreOrderConnection : IAsyncDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly TimeSpan FirstWait = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan LongestWait = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan TidyEvery = TimeSpan.FromSeconds(30);

    /// <summary>The list of items is worked out at most this often, however many customers look.</summary>
    private static readonly TimeSpan MenuAge = TimeSpan.FromSeconds(15);

    private readonly string _photos;
    private readonly IServiceScopeFactory _scopes;
    private readonly StoreOrderSignal _signal;
    private readonly ILogger<StoreOrderConnection> _logger;
    private readonly SemaphoreSlim _starting = new(1, 1);
    private readonly SemaphoreSlim _menuGate = new(1, 1);
    private readonly SemaphoreSlim _work = new(4, 4);
    private readonly SemaphoreSlim _wake = new(0, 1);
    private CancellationTokenSource? _stop;
    private Task _loops = Task.CompletedTask;
    private MenuCopy? _menu;
    private volatile bool _holdsChanged = true;

    public StoreOrderConnection(SelfOrderServerOptions options, IServiceScopeFactory scopes, StoreOrderSignal signal, ILogger<StoreOrderConnection> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(signal);
        (_photos, _scopes, _signal, _logger) = (options.PhotosDirectory, scopes, signal, logger);
        signal.SettingsChanged += OnSettingsChanged;
        signal.HoldsChanged += OnHoldsChanged;
    }

    private sealed record MenuCopy(byte[] Body, long MadeAt);

    /// <summary>Pictures of items or orders that customers were shown: the only ones they can ask for.</summary>
    private readonly ConcurrentDictionary<string, byte> _shown = new(StringComparer.Ordinal);

    /// <summary>Why customers can't reach this counter now; null while it works or is not needed.</summary>
    public string? Problem { get; private set; }

    /// <summary>Customers can order through this counter: the app has to stay awake.</summary>
    public bool IsRunning => _stop is not null;

    public event EventHandler? StateChanged;

    private async void OnSettingsChanged(object? sender, EventArgs e) => await RefreshAsync();

    private void OnHoldsChanged(object? sender, EventArgs e)
    {
        (_holdsChanged, _menu) = (true, null);
        Wake();
    }

    private void Wake()
    {
        try
        {
            _wake.Release();
        }
        catch (SemaphoreFullException)
        {
            // it is awake already
        }
    }

    /// <summary>Starts or stops to match what the server said. Safe to call at any time; it never throws.</summary>
    public async Task RefreshAsync()
    {
        await _starting.WaitAsync();
        try
        {
            bool on;
            await using (var scope = _scopes.CreateAsyncScope())
            {
                // Also on a counter that gets no orders any more: customers' names must not stay there.
                await scope.ServiceProvider.GetRequiredService<StoreOrderDesk>().TidyAsync();
                on = await scope.ServiceProvider.GetRequiredService<StoreOrderDesk>().IsCounterAsync();
            }

            if (on && _stop is null)
            {
                _stop = new CancellationTokenSource();
                var ct = _stop.Token;
                _holdsChanged = true;
                _loops = Task.WhenAll(Task.Run(() => AnswerLoopAsync(ct), ct), Task.Run(() => HoldsLoopAsync(ct), ct));
                StateChanged?.Invoke(this, EventArgs.Empty);
            }
            else if (!on && _stop is not null)
            {
                await StopAsync();
                Problem = null;
                StateChanged?.Invoke(this, EventArgs.Empty);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogError(ex, "QR orders could not be started or stopped");
        }
        finally
        {
            _starting.Release();
        }
    }

    private async Task StopAsync()
    {
        if (_stop is { } stop)
        {
            await stop.CancelAsync();
            try
            {
                await _loops;
            }
            catch (OperationCanceledException)
            {
                // stopped before it began
            }

            stop.Dispose();
            _stop = null;
        }
    }

    private async Task AnswerLoopAsync(CancellationToken ct)
    {
        IReadOnlyList<PhoneAnswerDto> answers = [];
        var wait = FirstWait;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                TillPollResponse response;
                await using (var scope = _scopes.CreateAsyncScope())
                {
                    var sp = scope.ServiceProvider;
                    await EnsureLinkedAsync(sp, ct);
                    var (_, paused, _) = await sp.GetRequiredService<StoreOrderDesk>().ForServerAsync(ct);
                    response = await sp.GetRequiredService<CloudStoreOrderClient>().PollAsync(new StoreTillPollRequest(answers, paused), ct);
                }

                (answers, wait) = ([], FirstWait);
                Tell(null);
                answers = await Task.WhenAll(response.Calls.Select(c => DoAsync(c, ct)));
            }
            catch (Exception) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogInformation(ex, "QR orders are not connected; trying again in {Seconds} s", wait.TotalSeconds);
                answers = [];
                Tell(ex is CloudRequestException { Message.Length: > 0 } ? ex.Message : "The connection to the server failed.");
                if (!await PauseAsync(wait, ct))
                {
                    return;
                }

                wait = Longer(wait);
            }
        }
    }

    /// <summary>Tells the server what is held after every change, again and again until it has it, and looks after orders whose time is over.</summary>
    private async Task HoldsLoopAsync(CancellationToken ct)
    {
        var wait = FirstWait;
        while (!ct.IsCancellationRequested)
        {
            var next = TidyEvery;
            try
            {
                await using var scope = _scopes.CreateAsyncScope();
                var sp = scope.ServiceProvider;
                await sp.GetRequiredService<StoreOrderDesk>().TidyAsync(ct);
                if (_holdsChanged)
                {
                    await EnsureLinkedAsync(sp, ct);
                    _holdsChanged = false; // before reading, so a change meanwhile is sent too
                    try
                    {
                        await sp.GetRequiredService<CloudStoreOrderClient>().HoldsAsync(new StoreHoldsRequest((await sp.GetRequiredService<StoreOrderDesk>().ForServerAsync(ct)).Holds), ct);
                    }
                    catch
                    {
                        _holdsChanged = true;
                        throw;
                    }
                }

                wait = FirstWait;
            }
            catch (Exception) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogInformation(ex, "The server does not know yet what QR orders hold; trying again in {Seconds} s", wait.TotalSeconds);
                (next, wait) = (wait, Longer(wait));
            }

            try
            {
                await _wake.WaitAsync(next, ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private static async Task EnsureLinkedAsync(IServiceProvider sp, CancellationToken ct)
    {
        if (await sp.GetRequiredService<IDeviceCredentialVault>().GetAsync(ct) is null)
        {
            throw new CloudRequestException(string.Empty, 0, "This device is not linked to a cloud account. Link it in Settings › Cloud account.");
        }
    }

    private static TimeSpan Longer(TimeSpan wait) => wait * 2 > LongestWait ? LongestWait : wait * 2;

    private static async Task<bool> PauseAsync(TimeSpan time, CancellationToken ct)
    {
        try
        {
            await Task.Delay(time, ct);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    // ---- What customers ask ----
    private async Task<PhoneAnswerDto> DoAsync(PhoneCallDto call, CancellationToken ct)
    {
        await _work.WaitAsync(ct); // many customers must not slow down the cashier's own work
        try
        {
            await using var scope = _scopes.CreateAsyncScope();
            var counter = scope.ServiceProvider.GetRequiredService<IStoreOrderCounter>();
            switch (call.Method, call.Path.Split('/', 2))
            {
                case ("GET", ["menu"]):
                    return new PhoneAnswerDto(call.Id, 200, "application/json", (await MenuAsync(counter, ct)).Body);
                case ("GET", ["photo", var name]):
                    return await PhotoAsync(call.Id, name, ct);
                case ("POST", ["check"]):
                    return Reply(call.Id, 200, await counter.CheckAsync(Read<StoreCart>(call.Body), ct));
                case ("POST", ["orders"]):
                    var sent = Read<StoreOrderSent>(call.Body);
                    var (code, link) = await counter.SubmitAsync(sent.Order.Deserialize<StoreOrderRequest>(Json) ?? throw new JsonException(), sent.Poster, call.Phone, ct);
                    return Reply(call.Id, 200, new StoreOrderTaken(code, link));
                case ("GET", ["status", var order]):
                    var view = await counter.StatusAsync(order, call.Phone, ct);
                    Show(view.Items.Select(i => i.Photo));
                    return Reply(call.Id, 200, view);
                case ("POST", ["cancel", var order]):
                    await counter.CancelAsync(order, call.Phone, ct);
                    return Reply(call.Id, 200, new { });
                default:
                    return Refuse(call.Id, 404, "gone");
            }
        }
        catch (StoreOrderRefusedException ex)
        {
            if (ex.Reason == StoreOrderRefusal.Changed)
            {
                _menu = null;
            }

            return ex.Reason switch
            {
                StoreOrderRefusal.Changed => Refuse(call.Id, 409, "changed"),
                StoreOrderRefusal.Busy => Refuse(call.Id, 429, "busy"),
                StoreOrderRefusal.Mine => Refuse(call.Id, 429, "mine"),
                StoreOrderRefusal.Invalid => Refuse(call.Id, 400, "invalid", ex.Message),
                StoreOrderRefusal.Gone => Refuse(call.Id, 404, "gone"),
                StoreOrderRefusal.Done => Refuse(call.Id, 410, "done"),
                _ => Refuse(call.Id, 503, "closed"),
            };
        }
        catch (JsonException)
        {
            return Refuse(call.Id, 400, "page");
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
        {
            _logger.LogError(ex, "Answering a customer of the QR order page failed");
            return Refuse(call.Id, 500, "failed");
        }
        finally
        {
            _work.Release();
        }
    }

    private async Task<MenuCopy> MenuAsync(IStoreOrderCounter counter, CancellationToken ct)
    {
        await _menuGate.WaitAsync(ct);
        try
        {
            if (_menu is { } copy && Environment.TickCount64 - copy.MadeAt < MenuAge.TotalMilliseconds)
            {
                return copy;
            }

            var menu = await counter.MenuAsync(ct);
            Show(menu.Items.Select(i => i.Photo));
            return _menu = new MenuCopy(JsonSerializer.SerializeToUtf8Bytes(menu, Json), Environment.TickCount64);
        }
        finally
        {
            _menuGate.Release();
        }
    }

    private void Show(IEnumerable<string?> photos)
    {
        foreach (var photo in photos.OfType<string>())
        {
            _shown.TryAdd(photo, 0);
        }
    }

    private async Task<PhoneAnswerDto> PhotoAsync(Guid id, string name, CancellationToken ct)
    {
        var type = Path.GetExtension(name).ToUpperInvariant() switch { ".JPG" or ".JPEG" => "image/jpeg", ".PNG" => "image/png", _ => null };
        var path = Path.Combine(_photos, name);
        return type is null || !_shown.ContainsKey(name) || Path.GetFileName(name) != name || !File.Exists(path) ? Refuse(id, 404, "gone")
            : new PhoneAnswerDto(id, 200, type, await File.ReadAllBytesAsync(path, ct));
    }

    private static T Read<T>(byte[]? body) => JsonSerializer.Deserialize<T>(body ?? [], Json) ?? throw new JsonException();

    private static PhoneAnswerDto Reply(Guid id, int status, object value) => new(id, status, "application/json", JsonSerializer.SerializeToUtf8Bytes(value, Json));

    private static PhoneAnswerDto Refuse(Guid id, int status, string code, string? message = null) => Reply(id, status, new { code, message });

    private void Tell(string? problem)
    {
        if (problem != Problem)
        {
            Problem = problem;
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public async ValueTask DisposeAsync()
    {
        _signal.SettingsChanged -= OnSettingsChanged;
        _signal.HoldsChanged -= OnHoldsChanged;
        await StopAsync();
        _starting.Dispose();
        _menuGate.Dispose();
        _work.Dispose();
        _wake.Dispose();
    }
}
