namespace Aqsat.Infrastructure.Bale;

public sealed class BaleOptions
{
    public const string SectionName = "Bale";

    /// <summary>tapi.bale.ai — the bot API host. The business-API path prefix ("business/") is
    /// applied by the client per call, not here, because only some methods exist in that variant.</summary>
    public string BaseUrl { get; set; } = "https://tapi.bale.ai";

    public int TimeoutSeconds { get; set; } = 15;
}
