using Hangfire;

namespace Aqsat.Infrastructure.Jobs;

/// <summary>
/// Runs the startup backfill jobs at most once per database. Each one used to be enqueued on every
/// startup and re-scanned its whole table just to write nothing. Completion is recorded in
/// Hangfire's own storage (the hash <see cref="CompletedHashKey"/>), so this needs no migration and
/// the marker sits in the same database as the data it describes. To force a re-run, delete that
/// field from the hash (or call the job by hand; the jobs themselves stay idempotent).
/// </summary>
public sealed class OneTimeBackfillRunner(
    AgencyCommissionBackfillJob agencyCommission,
    NationalIdHashBackfillJob nationalIdHash)
{
    public const string CompletedHashKey = "aqsat:one-time-backfills";
    public const string AgencyCommission = "agency-commission";
    public const string NationalIdHash = "national-id-hash-hmac";

    public async Task RunAgencyCommissionAsync(CancellationToken ct)
    {
        await agencyCommission.RunAsync(ct);
        MarkCompleted(AgencyCommission);
    }

    public async Task RunNationalIdHashAsync(CancellationToken ct)
    {
        await nationalIdHash.RunAsync(ct);
        MarkCompleted(NationalIdHash);
    }

    /// <summary>True once the named backfill has finished successfully against this database.</summary>
    public static bool IsCompleted(JobStorage storage, string name)
    {
        using var connection = storage.GetConnection();
        var entries = connection.GetAllEntriesFromHash(CompletedHashKey);
        return entries is not null && entries.ContainsKey(name);
    }

    private static void MarkCompleted(string name)
    {
        using var connection = JobStorage.Current.GetConnection();
        connection.SetRangeInHash(CompletedHashKey,
            [new KeyValuePair<string, string>(name, DateTimeOffset.UtcNow.ToString("O"))]);
    }
}
