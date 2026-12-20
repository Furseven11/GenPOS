using UniversalPOS.Application.Common;

namespace UniversalPOS.Application.Identity;

/// <summary>Commands that need several rights ask for one approval: the strongest missing right, from a manager who holds all of them.</summary>
internal static class ApprovalRules
{
    /// <param name="needed">Rights in order of strength, the strongest first.</param>
    public static async Task<Actor> EnsureAllAsync(IAuthorizationService authorization, PermissionResolver resolver, IReadOnlyList<string> needed,
        Guid? approvalId, CancellationToken ct)
    {
        var actor = authorization.RequireSignedIn();
        var mine = await resolver.ResolveAsync(actor.UserId, actor.BranchId, ct);
        var missing = needed.Where(p => !mine.Has(p)).ToList();
        if (missing.Count == 0)
        {
            return await authorization.EnsureAsync(needed[0], null, ct);
        }

        var approved = await authorization.EnsureAsync(missing[0], approvalId, ct);
        if (approved.ApprovedBy is { } approver && missing.Count > 1)
        {
            var theirs = await resolver.ResolveAsync(approver, actor.BranchId, ct);
            var lacking = missing.Skip(1).FirstOrDefault(p => !theirs.Has(p));
            if (lacking is not null)
            {
                throw new ForbiddenException(lacking, "The approving manager may not do all of this.");
            }
        }

        return approved;
    }
}
