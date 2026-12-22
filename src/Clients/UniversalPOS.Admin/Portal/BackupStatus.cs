using System.Globalization;

namespace UniversalPOS.Admin.Portal;

/// <summary>What the dashboard says about the server's own backups.</summary>
public sealed record BackupHealth(bool Configured, DateTimeOffset? LastBackupAt, DateTimeOffset? LastOffsiteAt, IReadOnlyList<string> Problems);

/// <summary>
/// Reads the copy of tm-backup.sh results (lines "2026-12-22T18:30:01Z OK tindahanmate-….tar.age 12M") from
/// <c>Portal:BackupStatusPath</c>. Only times and pass/fail are shown, never paths or details.
/// </summary>
public sealed class BackupStatusReader(IConfiguration configuration, TimeProvider time)
{
    /// <summary>Nightly at 02:30, so a copy older than this means at least one night was missed.</summary>
    public static readonly TimeSpan BackupLate = TimeSpan.FromHours(30);

    /// <summary>Weekly offsite copy.</summary>
    public static readonly TimeSpan OffsiteLate = TimeSpan.FromDays(8);

    public async Task<BackupHealth> ReadAsync(CancellationToken cancellationToken = default)
    {
        if (configuration["Portal:BackupStatusPath"] is not { Length: > 0 } path)
        {
            return new BackupHealth(false, null, null, []);
        }

        string[] lines;
        try
        {
            lines = File.Exists(path) ? await File.ReadAllLinesAsync(path, cancellationToken) : [];
        }
        catch (IOException)
        {
            lines = [];
        }
        catch (UnauthorizedAccessException)
        {
            lines = [];
        }

        return Evaluate(lines, time.GetUtcNow());
    }

    public static BackupHealth Evaluate(IEnumerable<string> lines, DateTimeOffset now)
    {
        DateTimeOffset? ok = null, fail = null, offsiteOk = null, offsiteFail = null;
        foreach (var line in lines)
        {
            var parts = line.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2 || !DateTimeOffset.TryParse(parts[0], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at))
            {
                continue;
            }

            switch (parts[1])
            {
                case "OK":
                    ok = at;
                    break;
                case "FAIL":
                    fail = at;
                    break;
                case "OFFSITE_OK":
                    offsiteOk = at;
                    break;
                case "OFFSITE_FAIL":
                    offsiteFail = at;
                    break;
            }
        }

        var problems = new List<string>();
        if (ok is null)
        {
            problems.Add("No server backup has finished yet. Run: tm-backup.sh status (on the server).");
        }
        else if (now - ok > BackupLate)
        {
            problems.Add("The server's nightly backup is late. Check the NAS and run: tm-backup.sh status.");
        }

        if (fail is { } f && (ok is null || f > ok))
        {
            problems.Add("The last server backup failed. Run: tm-backup.sh status (on the server).");
        }

        if (offsiteFail is { } of && (offsiteOk is null || of > offsiteOk))
        {
            problems.Add("The last offsite backup copy failed.");
        }
        else if (offsiteOk is { } oo && now - oo > OffsiteLate)
        {
            problems.Add("The weekly offsite backup copy is late.");
        }

        return new BackupHealth(true, ok, offsiteOk, problems);
    }
}
