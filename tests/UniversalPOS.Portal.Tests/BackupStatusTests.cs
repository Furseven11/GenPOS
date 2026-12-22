using UniversalPOS.Admin.Portal;

namespace UniversalPOS.Portal.Tests;

/// <summary>Sprint 10 Step 4: the dashboard warns when the server's own backups fail or stop.</summary>
public sealed class BackupStatusTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_recent_good_backup_and_offsite_copy_show_no_problem()
    {
        var h = BackupStatusReader.Evaluate([
            "2026-12-21T18:30:02Z FAIL NAS not mounted",
            "2026-12-21T18:31:10Z OK tindahanmate-2026-12-22_0230.tar.age 12M",
            "2026-12-20T20:15:00Z OFFSITE_OK tindahanmate-2026-12-21_0230.tar.age",
            "garbage line",
        ], Now);
        h.Problems.ShouldBeEmpty();
        h.LastBackupAt.ShouldBe(new DateTimeOffset(2026, 12, 21, 18, 31, 10, TimeSpan.Zero));
        h.LastOffsiteAt.ShouldNotBeNull();
    }

    [Fact]
    public void Missing_late_and_failed_backups_are_problems()
    {
        BackupStatusReader.Evaluate([], Now).Problems.Single().ShouldContain("No server backup");
        BackupStatusReader.Evaluate(["2026-12-20T18:30:00Z OK a"], Now).Problems.Single().ShouldContain("late");
        var failed = BackupStatusReader.Evaluate(["2026-12-21T18:30:00Z OK a", "2026-12-22T09:00:00Z FAIL copy to NAS failed",
            "2026-12-22T09:10:00Z OFFSITE_FAIL rclone is not installed"], Now);
        failed.Problems.Count.ShouldBe(2);
        failed.Problems.ShouldNotContain(p => p.Contains("NAS", StringComparison.Ordinal)); // no details from the server
    }
}
