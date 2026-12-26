using System.Text.Json;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Security;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Domain.Identity;

namespace UniversalPOS.Application.Food.SelfOrdering;

/// <summary>Set while this device is a kiosk. It lies in the encrypted database, like every other secret-bearing setting of the device.</summary>
/// <param name="TillAddress">"192.168.1.20" or "192.168.1.20:5190".</param>
/// <param name="KioskId">This kiosk's id on the till.</param>
/// <param name="Key">This kiosk's key: messages are encrypted with it, and it is never sent.</param>
public sealed record KioskSetup(string TillAddress, Guid KioskId, string Key, string Name, string StoreName, string ExitPinHash);

/// <summary>Counts wrong exit PINs. The kiosk stands in public, so guessing must be slow.</summary>
public sealed class KioskPinGuard(IClock clock)
{
    public const int MaxTries = 5;

    /// <summary>The wait after each five wrong PINs in a row; the last one repeats.</summary>
    public static readonly IReadOnlyList<int> WaitMinutes = [1, 5, 15, 60];

    private readonly Lock _gate = new();
    private int _wrong;
    private int _waits;
    private DateTimeOffset _until;

    internal void EnsureMayTry()
    {
        lock (_gate)
        {
            if (clock.UtcNow < _until)
            {
                var minutes = Math.Max(1, (int)Math.Ceiling((_until - clock.UtcNow).TotalMinutes));
                throw new ValidationException($"Too many wrong tries. Wait {minutes} minute{(minutes == 1 ? string.Empty : "s")}.");
            }
        }
    }

    internal void Record(bool right)
    {
        lock (_gate)
        {
            if (right)
            {
                _wrong = _waits = 0;
                return;
            }

            _wrong++;
            if (_wrong >= MaxTries)
            {
                _wrong = 0;
                _until = clock.UtcNow + TimeSpan.FromMinutes(WaitMinutes[Math.Min(_waits++, WaitMinutes.Count - 1)]);
            }
        }
    }
}

/// <summary>Makes this device a kiosk and lets it out again (docs/SPRINT-19.md §4). A device that has a store keeps all its data.</summary>
public sealed class KioskSetupHandler(IAppSettingsRepository settings, ICredentialHasher hasher, IUnitOfWork unitOfWork, DeviceContextReader device,
    IAuthorizationService authorization, KioskPinGuard guard)
{
    public async Task<KioskSetup?> GetAsync(CancellationToken cancellationToken = default) =>
        await settings.GetAsync(AppSettingKeys.KioskSetup, cancellationToken) is { Length: > 0 } json
            ? JsonSerializer.Deserialize<KioskSetup>(json, SelfOrderHandler.Json) : null;

    /// <summary>Call before pairing, so a code is never used up on a set-up that can't be saved.</summary>
    public async Task CheckAsync(string? exitPin, CancellationToken cancellationToken = default)
    {
        if (exitPin is not { Length: >= SecuritySettings.AbsoluteMinPinLength and <= 12 } || !exitPin.All(char.IsAsciiDigit))
        {
            throw new ValidationException($"The exit PIN needs {SecuritySettings.AbsoluteMinPinLength} to 12 digits.");
        }

        if (await device.GetAsync(cancellationToken) is not null)
        {
            await authorization.EnsureAsync(Permissions.FoodSettingsEdit, null, cancellationToken); // this device has a store
        }
    }

    public async Task SaveAsync(string tillAddress, Guid kioskId, string key, string name, string storeName, string exitPin, CancellationToken cancellationToken = default)
    {
        await CheckAsync(exitPin, cancellationToken);
        await WriteAsync(new KioskSetup(tillAddress, kioskId, key, name, storeName, hasher.Hash(exitPin)), cancellationToken);
    }

    /// <summary>The till got another address in the network. Needs the exit PIN.</summary>
    public async Task ChangeAddressAsync(string exitPin, string tillAddress, CancellationToken cancellationToken = default) =>
        await WriteAsync(await EnsurePinAsync(exitPin, cancellationToken) with { TillAddress = tillAddress }, cancellationToken);

    /// <summary>The device stops being a kiosk. Needs the exit PIN.</summary>
    public async Task LeaveAsync(string exitPin, CancellationToken cancellationToken = default)
    {
        await EnsurePinAsync(exitPin, cancellationToken);
        await WriteAsync(null, cancellationToken);
    }

    public async Task<KioskSetup> EnsurePinAsync(string? exitPin, CancellationToken cancellationToken = default)
    {
        var setup = await GetAsync(cancellationToken) ?? throw new ValidationException("This device is not a kiosk.");
        guard.EnsureMayTry();
        var right = !string.IsNullOrEmpty(exitPin) && hasher.Verify(setup.ExitPinHash, exitPin) != CredentialCheck.Failed;
        guard.Record(right);
        return right ? setup : throw new ValidationException("The exit PIN is not right.");
    }

    private Task WriteAsync(KioskSetup? setup, CancellationToken cancellationToken) => unitOfWork.ExecuteAsync(ct =>
        settings.SetAsync(AppSettingKeys.KioskSetup, setup is null ? string.Empty : JsonSerializer.Serialize(setup, SelfOrderHandler.Json), ct), cancellationToken);
}
