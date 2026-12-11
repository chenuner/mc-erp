namespace MC.Erp.Features.System.Entities;

/// <summary>
/// 某一年的勞工假用冬節還是聖誕節。主鍵就是年份，每個年份最多一條。
/// </summary>
public sealed class HolidaySetting
{
    public int Year { get; set; }
    public bool UseWinterSolstice { get; set; }
    public DateOnly? WinterSolsticeDate { get; set; }
    public DateTime UpdatedAt { get; set; }
}
