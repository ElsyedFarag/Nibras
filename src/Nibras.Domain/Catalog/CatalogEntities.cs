namespace Nibras.Domain.Catalog;

/// <summary>الكتالوج يُدار من لوحة الإدارة ولا يُكتب صلبًا (الملحق ب).</summary>
public class Subject
{
    public int Id { get; set; }
    public string NameAr { get; set; } = "";
    public string NameEn { get; set; } = "";

    /// <summary>مثل: مواد دراسية، لغات، اختبارات.</summary>
    public string Category { get; set; } = "";

    public bool IsActive { get; set; } = true;
}

public class EducationStage
{
    public int Id { get; set; }
    public string NameAr { get; set; } = "";
    public string NameEn { get; set; } = "";

    /// <summary>مسار الثانوية (اختياري).</summary>
    public string? Track { get; set; }

    public int SortOrder { get; set; }
    public bool IsActive { get; set; } = true;
}

public class City
{
    public int Id { get; set; }
    public string NameAr { get; set; } = "";
    public string NameEn { get; set; } = "";
    public bool IsActive { get; set; } = true;
}

public class District
{
    public int Id { get; set; }
    public int CityId { get; set; }
    public string NameAr { get; set; } = "";
    public string NameEn { get; set; } = "";
    public bool IsActive { get; set; } = true;
}
