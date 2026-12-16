namespace Aqsat.Application.Common;

/// <summary>
/// ریال → تومان. Every money column stores whole toman (<c>decimal(18,0)</c>), while Iranian
/// source files print rials; dividing by ten leaves a 0–9 rial remainder that cannot be stored.
/// The conversion is made explicit here — round half away from zero, the same rule SQL Server applies
/// on its own — so the rounding is a stated decision in one place instead of an implicit cast at the
/// DB boundary in the middle of an import row, where nothing records what happened to the remainder.
/// </summary>
public static class IranianMoney
{
    public static decimal RialsToToman(decimal rials) =>
        Math.Round(rials / 10m, 0, MidpointRounding.AwayFromZero);
}
