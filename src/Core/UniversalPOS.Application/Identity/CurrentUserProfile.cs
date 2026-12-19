using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Domain.Identity;

namespace UniversalPOS.Application.Identity;

/// <summary>What the header's profile menu shows about the signed-in user. No secrets, IDs or personal numbers.</summary>
public sealed record CurrentUserProfile(string DisplayName, string Username, IReadOnlyList<string> RoleNames)
{
    /// <summary>"Owner", "Manager", "Manager, Cashier"; empty when the user has no active role here.</summary>
    public string RoleText => string.Join(", ", RoleNames);
}

/// <summary>Reads the signed-in user's name and the names of their active roles at the current store.</summary>
public sealed class CurrentUserProfileHandler(ICurrentSession session, IUserRepository users, IRoleRepository roles)
{
    /// <summary>Null when nobody is signed in.</summary>
    public async Task<CurrentUserProfile?> GetAsync(CancellationToken cancellationToken = default)
    {
        if (session.Current is not { } current)
        {
            return null;
        }

        var user = await users.GetAsync(current.UserId, cancellationToken);
        if (user is null)
        {
            return new CurrentUserProfile(current.DisplayName, current.Username, []);
        }

        var allRoles = await roles.ListAsync(user.TenantId, cancellationToken);
        var names = user.RoleIdsAt(current.BranchId)
            .Select(id => allRoles.FirstOrDefault(r => r.Id == id))
            .Where(r => r is { Status: RoleStatus.Active })
            .Select(r => r!.Name)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.CurrentCulture)
            .ToList();
        return new CurrentUserProfile(user.DisplayName, user.Username, names);
    }
}
