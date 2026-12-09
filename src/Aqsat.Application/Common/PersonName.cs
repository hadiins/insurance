namespace Aqsat.Application.Common;

/// <summary>
/// FirstName and LastName are the editable parts; FullName is the stored copy every list,
/// statement, report and SMS reads. Composing it in one place keeps the two from drifting apart
/// (they did: the completion screen wrote the parts and left the full name stale).
/// </summary>
public static class PersonName
{
    public static string Compose(string firstName, string lastName) =>
        $"{firstName.Trim()} {lastName.Trim()}".Trim();

    /// <summary>First+Last when both are known, otherwise the stored FullName (imported rows and
    /// rows that predate the split only have the full name).</summary>
    public static string Display(string? firstName, string? lastName, string? fullName)
    {
        var composed = $"{firstName?.Trim()} {lastName?.Trim()}".Trim();
        return composed.Length > 0 ? composed : fullName?.Trim() ?? "";
    }
}
