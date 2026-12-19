using Aqsat.Domain.Common;

namespace Aqsat.Domain;

/// <summary>
/// طبقه‌بندی مشاغل — global reference data (no AgencyId), the same way InsuranceLine is: every
/// agency picks from one shared table. Needed for مسئولیت/حوادث/آتش‌سوزی issuance, where the
/// insured's occupation and its official risk class affect underwriting.
/// </summary>
public class Occupation : SoftDeletableEntity
{
    public string Title { get; set; } = default!;

    /// <summary>طبقهٔ شغلی رسمی بیمه‌گر، ۱ تا ۸ (۱ کم‌خطرترین). هر ردیف طبقه دارد، ولی nullable
    /// برای ردیفی که بعداً بدون طبقه‌بندی اضافه شود.</summary>
    public int? ClassTier { get; set; }

    public int SortOrder { get; set; }
    public bool IsActive { get; set; } = true;
}
