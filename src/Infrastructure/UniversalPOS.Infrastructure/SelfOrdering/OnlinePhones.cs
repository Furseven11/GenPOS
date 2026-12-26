using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Devices;
using UniversalPOS.Application.Food.SelfOrdering;
using UniversalPOS.Contracts.SelfOrdering;
using UniversalPOS.Infrastructure.Cloud;

namespace UniversalPOS.Infrastructure.SelfOrdering;

/// <summary>
/// Keeps the till connected to the server while the QR menu also works over the internet (docs/SPRINT-19.md, step 3): it asks the server
/// for what phones want, does it, and brings the answers with the next question. The till opens the connection, so the store's router
/// needs no change.
/// </summary>
internal sealed class OnlinePhones(IServiceScopeFactory scopes, Func<PhoneCallDto, CancellationToken, Task<SmallHttpReply>> answer, ILogger logger, Action changed)
    : IAsyncDisposable
{
    private static readonly TimeSpan FirstWait = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan LongestWait = TimeSpan.FromMinutes(1);

    private readonly CancellationTokenSource _stop = new();
    private Task _loop = Task.CompletedTask;

    /// <summary>Why phones can't reach this till over the internet now; null while it works.</summary>
    public string? Problem { get; private set; } = "Connecting to the server…";

    public void Start() => _loop = Task.Run(() => RunAsync(_stop.Token));

    private async Task RunAsync(CancellationToken ct)
    {
        IReadOnlyList<PhoneAnswerDto> answers = [];
        var wait = FirstWait;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                TillPollResponse response;
                await using (var scope = scopes.CreateAsyncScope())
                {
                    var sp = scope.ServiceProvider;
                    if (await sp.GetRequiredService<IDeviceCredentialVault>().GetAsync(ct) is null)
                    {
                        throw new CloudRequestException(string.Empty, 0, "This device is not linked to a cloud account. Link it in Settings › Cloud account.");
                    }

                    if ((await sp.GetRequiredService<SelfOrderHandler>().PhoneSettingsAsync(ct)) is not { Enabled: true, Online: true } phones)
                    {
                        return;
                    }

                    response = await sp.GetRequiredService<CloudPhoneMenuClient>().PollAsync(new TillPollRequest(phones.Token, answers), ct);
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
                logger.LogInformation(ex, "The internet menu is not connected; trying again in {Seconds} s", wait.TotalSeconds);
                answers = [];
                Tell(ex is CloudRequestException { StatusCode: 404 } ? "The server does not have this feature yet. Update the server first."
                    : ex is CloudRequestException ? ex.Message : "The connection to the server failed.");
                try
                {
                    await Task.Delay(wait, ct);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                wait = wait * 2 > LongestWait ? LongestWait : wait * 2;
            }
        }
    }

    private async Task<PhoneAnswerDto> DoAsync(PhoneCallDto call, CancellationToken ct)
    {
        try
        {
            var reply = await answer(call, ct);
            return new PhoneAnswerDto(call.Id, reply.Status, reply.ContentType, reply.Body);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Answering a phone over the internet failed");
            return new PhoneAnswerDto(call.Id, 500, "application/json", "{\"code\":\"offline\"}"u8.ToArray());
        }
    }

    private void Tell(string? problem)
    {
        if (problem != Problem)
        {
            Problem = problem;
            changed();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        await _loop;
        _stop.Dispose();
    }
}
