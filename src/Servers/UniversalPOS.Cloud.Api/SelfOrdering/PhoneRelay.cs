using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;
using Microsoft.Extensions.Caching.Memory;
using UniversalPOS.Contracts.SelfOrdering;

namespace UniversalPOS.Cloud.Api.SelfOrdering;

/// <summary>
/// Passes what customers' phones ask to the till of their store and the till's answer back (docs/SPRINT-19.md, step 3). The till calls
/// in and waits, so a store needs no open port. The server keeps nothing: calls wait in memory for seconds, and a restart only means that
/// a customer taps again. The till decides everything; this only checks which till a QR code belongs to. One API process serves all
/// tills; with more than one, a phone would have to reach the process its till is connected to.
/// </summary>
public sealed class PhoneRelay : IDisposable
{
    public const int MaxWaitingCalls = 64;
    public const int MaxCallsPerPoll = 4;
    public const int MaxPhotoBytes = 256 * 1024;

    /// <summary>How long a till's request waits for a phone. Shorter than what proxies on the way allow.</summary>
    public static readonly TimeSpan PollTime = TimeSpan.FromSeconds(20);

    public static readonly TimeSpan AnswerTime = TimeSpan.FromSeconds(12);
    private static readonly TimeSpan TillGone = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan MenuAge = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan PhotoAge = TimeSpan.FromHours(6);

    private readonly ConcurrentDictionary<Guid, Till> _tills = new();
    private readonly MemoryCache _copies = new(new MemoryCacheOptions { SizeLimit = 32 * 1024 * 1024 });

    private sealed class Till
    {
        public readonly Channel<PhoneCallDto> Calls = Channel.CreateBounded<PhoneCallDto>(new BoundedChannelOptions(MaxWaitingCalls) { FullMode = BoundedChannelFullMode.Wait });
        public readonly ConcurrentDictionary<Guid, TaskCompletionSource<PhoneAnswerDto>> Asked = new();
        public readonly SemaphoreSlim MenuGate = new(1, 1);
        public volatile string Token = string.Empty;
        public long SeenAt;

        public bool IsHere => Environment.TickCount64 - Volatile.Read(ref SeenAt) < TillGone.TotalMilliseconds;
    }

    /// <summary>The till's side. The device id comes from its access token, so a till can only answer for itself.</summary>
    public async Task<TillPollResponse> PollAsync(Guid deviceId, TillPollRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var till = _tills.GetOrAdd(deviceId, _ => new Till());
        till.Token = request.Token;
        Volatile.Write(ref till.SeenAt, Environment.TickCount64);
        foreach (var answer in request.Answers)
        {
            if (till.Asked.TryRemove(answer.Id, out var waiting))
            {
                waiting.TrySetResult(answer);
            }
        }

        var calls = new List<PhoneCallDto>();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(PollTime);
        try
        {
            await till.Calls.Reader.WaitToReadAsync(limit.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // nobody asked anything
        }

        while (calls.Count < MaxCallsPerPoll && till.Calls.Reader.TryRead(out var call))
        {
            if (till.Asked.ContainsKey(call.Id)) // else the phone has given up
            {
                calls.Add(call);
            }
        }

        Volatile.Write(ref till.SeenAt, Environment.TickCount64);
        return new TillPollResponse(calls);
    }

    /// <summary>False only when the till is connected and has another code: the QR code was replaced.</summary>
    public bool MayBeValid(Guid deviceId, string token) => !_tills.TryGetValue(deviceId, out var till) || !till.IsHere || Same(till.Token, token);

    public bool IsConnected(Guid deviceId) => _tills.TryGetValue(deviceId, out var till) && till.IsHere;

    /// <summary>Asks the till. Null when it is not connected, the code is another one, or it does not answer in time.</summary>
    public async Task<PhoneAnswerDto?> AskAsync(Guid deviceId, string token, string method, string path, string phone, string address, byte[]? body, CancellationToken ct)
    {
        if (!_tills.TryGetValue(deviceId, out var till) || !till.IsHere || !Same(till.Token, token))
        {
            return null;
        }

        var call = new PhoneCallDto(Guid.NewGuid(), method, path, phone, address, body);
        if (path == "menu")
        {
            // Every phone asks for the menu again and again; the till hears it once in ten seconds.
            await till.MenuGate.WaitAsync(ct);
            try
            {
                return await CopyOrAskAsync($"{deviceId:N}/{token}/menu", MenuAge);
            }
            finally
            {
                till.MenuGate.Release();
            }
        }

        return path.StartsWith("photo/", StringComparison.Ordinal) ? await CopyOrAskAsync($"{deviceId:N}/{token}/{path}", PhotoAge) : await SendAsync(till, call, ct);

        async Task<PhoneAnswerDto?> CopyOrAskAsync(string key, TimeSpan age)
        {
            if (_copies.TryGetValue(key, out PhoneAnswerDto? copy))
            {
                return copy;
            }

            var answer = await SendAsync(till, call, ct);
            if (answer is { Status: 200 } && (path == "menu" || answer.Body.Length <= MaxPhotoBytes))
            {
                _copies.Set(key, answer, new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = age, Size = answer.Body.Length + 200 });
            }

            return answer;
        }
    }

    private static async Task<PhoneAnswerDto?> SendAsync(Till till, PhoneCallDto call, CancellationToken ct)
    {
        var answer = new TaskCompletionSource<PhoneAnswerDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        till.Asked[call.Id] = answer;
        try
        {
            return till.Calls.Writer.TryWrite(call) ? await answer.Task.WaitAsync(AnswerTime, ct) : null;
        }
        catch (TimeoutException)
        {
            return null;
        }
        finally
        {
            till.Asked.TryRemove(call.Id, out _);
        }
    }

    private static bool Same(string a, string b) => CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));

    public void Dispose() => _copies.Dispose();
}
