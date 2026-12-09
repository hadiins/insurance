namespace Aqsat.Application.Sms;

/// <summary>
/// The two placeholders that every reminder shares (owner request 2026-12-08): {CustomerName} and
/// {VehicleType}. They are optional extras on top of each template's own tokens, so an unresolved
/// value is replaced with an empty string — a customer must never receive literal braces just
/// because a prospect renewal has no vehicle on file.
/// </summary>
public static class SmsTemplatePlaceholders
{
    public const string CustomerName = "{CustomerName}";
    public const string VehicleType = "{VehicleType}";

    public static string Apply(string body, string? customerName, string? vehicleType) =>
        body
            .Replace(CustomerName, customerName?.Trim() ?? string.Empty)
            .Replace(VehicleType, vehicleType?.Trim() ?? string.Empty);

    /// <summary>VehicleType is free text and often empty on imported rows while Make/Model are
    /// filled, so the readable fallback is "Make Model" rather than a blank in the SMS.</summary>
    public static string? VehicleTypeOrModel(string? vehicleType, string? make, string? model)
    {
        if (!string.IsNullOrWhiteSpace(vehicleType))
        {
            return vehicleType.Trim();
        }

        var composed = $"{make?.Trim()} {model?.Trim()}".Trim();
        return composed.Length > 0 ? composed : null;
    }
}
