namespace MC.Erp.Features.System.Entities;

/// <summary>
/// 共用設定：單表 key-value。Key 是主鍵，新增設定只加行、不改表。
/// </summary>
public sealed class SystemSetting
{
    public string Key { get; set; } = string.Empty;
    public string? Label { get; set; }
    public string GroupCode { get; set; } = string.Empty;
    public string? Value { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}
