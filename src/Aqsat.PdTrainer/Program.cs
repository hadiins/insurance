using Aqsat.Domain.Enums;
using Aqsat.Infrastructure;
using Aqsat.Infrastructure.Persistence;
using Aqsat.Infrastructure.Risk.Ml;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

// aqsat-pd-trainer — OFFLINE trainer for the Phase-2B Probability-of-Default model.
//
// Usage:
//   aqsat-pd-trainer "<connectionString>" <outputDir> [horizonDays] [modelVersion]
//
//   connectionString  SQL Server connection string with read access to the production/dev DB.
//   outputDir         Where pd-model.zip + pd-model.sidecar.json are written (drop these next to
//                     the API, or point Risk:Pd:ModelPath / Risk:Pd:NormalizationPath at them).
//   horizonDays       Default-window for the "default" label (default 30).
//   modelVersion      Optional version stamp (defaults to PdModel.CurrentModelVersion).
//
// It walks every agency under the DB's own Row-Level Security (setting the session context per
// agency, exactly like the nightly RiskAssessmentJob), pools the point-in-time training rows, trains
// a calibrated SdcaLogisticRegression, and prints AUC / accuracy / log-loss so you can judge quality
// BEFORE deploying the model. It never writes to the database — read-only.
//
// Exit codes: 0 = trained and artifacts written, 1 = usage, 2 = not enough data to train.

if (args.Length is < 2 or > 4)
{
    Console.Error.WriteLine("Usage: aqsat-pd-trainer \"<connectionString>\" <outputDir> [horizonDays] [modelVersion]");
    return 1;
}

var connectionString = args[0];
var outputDir = args[1];
var horizonDays = args.Length >= 3 && int.TryParse(args[2], out var h) && h > 0 ? h : 30;
var modelVersion = args.Length >= 4 ? args[3] : null;

var configuration = new ConfigurationBuilder()
    .AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["ConnectionStrings:Default"] = connectionString,
    })
    .Build();

var services = new ServiceCollection();
services.AddLogging(b => b.AddSimpleConsole(o => o.SingleLine = true));
// enableHangfireServer:false — the trainer must never start background jobs against the DB.
services.AddInfrastructure(configuration, enableHangfireServer: false);

using var serviceProvider = services.BuildServiceProvider();
using var scope = serviceProvider.CreateScope();
var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
var extractor = scope.ServiceProvider.GetRequiredService<PdTrainingDataExtractor>();

var today = DateOnly.FromDateTime(DateTime.UtcNow);

// Pool one row per customer across every agency, each read under that agency's RLS scope.
var agencyIds = await db.Organizations.AsNoTracking()
    .Where(o => o.Level == OrganizationLevel.Agency)
    .Select(o => o.Id)
    .ToListAsync();

var rows = new List<PdInput>();
foreach (var agencyId in agencyIds)
{
    AgencyContext.Current = agencyId;
    var agencyRows = await extractor.BuildAsync(horizonDays, today);
    rows.AddRange(agencyRows);
    Console.WriteLine($"agency {agencyId}: {agencyRows.Count} training rows");
}
AgencyContext.Current = null;

Console.WriteLine($"total training rows: {rows.Count} (horizon={horizonDays}d)");
if (rows.Count < 10 || rows.Count(r => r.Label) == 0 || rows.All(r => r.Label))
{
    Console.Error.WriteLine(
        "Not enough signal to train: need >=10 rows AND at least one default and one non-default. " +
        "Seed more historical installment/payment data and retry.");
    return 2;
}

var result = PdTrainer.Train(rows, outputDir, modelVersion);

Console.WriteLine();
Console.WriteLine($"model written:   {result.ModelPath}");
Console.WriteLine($"sidecar written: {result.SidecarPath}");
Console.WriteLine($"modelVersion:    {result.ModelVersion}");
Console.WriteLine($"rows:            {result.RowCount} (positives={result.PositiveCount})");
Console.WriteLine($"accuracy:        {result.Accuracy:F3}");
Console.WriteLine($"AUC:             {result.AreaUnderRocCurve:F3}");
Console.WriteLine($"log-loss:        {result.LogLoss:F3}");
Console.WriteLine();
Console.WriteLine("NOTE: these metrics are on the TRAINING data. Review them, then deploy the two files " +
    "next to the API (or set Risk:Pd:ModelPath / Risk:Pd:NormalizationPath) and restart. The rule " +
    "engine still decides; PD is advisory only.");
return 0;
