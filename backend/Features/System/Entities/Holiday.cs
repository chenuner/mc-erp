using MC.Erp.Common.Domain;

namespace MC.Erp.Features.System.Entities;

/// <summary>
/// 假期類型：法定假日（《僱傭條例》15 天）或公眾假期（含受難節等非最低標準的額外日子）。
/// </summary>
public enum HolidayKind
{
    Statutory,
    Public,
}

/// <summary>
/// 假期來源：1823 ical 同步，或管理員手動維護。
/// </summary>
public enum HolidaySource
{
    Ical,
    Manual,
}

/// <summary>
/// 年度假期日曆（表 attendance_holidays）。按年份維護，同步時舊行軟刪除，查詢只看未刪除的行。
/// </summary>
public sealed class Holiday : AuditableEntity
{
    /// <summary>
    /// 所屬年份，與 <see cref="Date"/> 的年份一致（手動改日期時由 Service 同步）。
    /// </summary>
    public int Year { get; set; }

    /// <summary>
    /// 假期日期（香港時區的日曆日）。
    /// </summary>
    public DateOnly Date { get; set; }

    /// <summary>
    /// 假期名稱，例如「勞動節」「佛誕翌日」。
    /// </summary>
    public string Name { get; set; } = "";

    /// <summary>
    /// 法定或公眾。
    /// </summary>
    public HolidayKind Kind { get; set; }

    /// <summary>
    /// 是否啟用。關閉後考勤同步不會把它當假日。
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// 資料來源。
    /// </summary>
    public HolidaySource Source { get; set; }

    /// <summary>
    /// 1823 ical 的 UID，手動新增時為 null。
    /// </summary>
    public string? ExternalUid { get; set; }
}
