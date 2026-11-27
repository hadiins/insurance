namespace Aqsat.Application.Import;

/// <summary>One row of an import dry run: what a commit would do with it, and why.</summary>
public sealed record ImportDryRunRow(int RowNumber, string? PolicyNumber, string Status, string? Reason);

public sealed record ImportPreviewColumn(string Header, DetectedDateFormat DateFormat, DetectedCurrencyScale CurrencyScale);

public sealed record ImportPreview(
    IReadOnlyList<ImportPreviewColumn> Columns,
    IReadOnlyList<IReadOnlyList<string>> SampleRows,
    IReadOnlyList<ImportTargetField> TargetFields);

public sealed record ImportCommitReport(Guid BatchId, int NewCount, int DuplicateCount, int FailedCount);
