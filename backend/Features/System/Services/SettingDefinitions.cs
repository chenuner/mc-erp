namespace MC.Erp.Features.System.Services;

public enum SettingKind { Text, File }

public sealed record SettingDefinition(
    string Key, string Label, string GroupCode, SettingKind Kind,
    string? DefaultValue, int MaxLength, string? FileCode);

/// <summary>
/// 共用設定的唯一出處：8 個 key 的 label / group / kind / 預設 / 長度 / 檔案分類碼。
/// 新增設定要同時加 key、seed 行、這裡的定義和頁面；未知 key 一律 throw。
/// </summary>
public static class SettingDefinitions
{
    public static readonly IReadOnlyList<SettingDefinition> All =
    [
        new("CompanyNameZh", "公司中文名", "company", SettingKind.Text, "銘成工程有限公司", 200, null),
        new("CompanyNameEn", "公司英文名", "company", SettingKind.Text, "MSUCCE ENGINEERING CO. LIMITED", 200, null),
        new("LogoFileId", "公司 Logo", "company", SettingKind.File, null, 0, "logo"),
        new("SignatureFileId", "公司簽名圖", "company", SettingKind.File, null, 0, "signature"),
        new("ChopFileId", "公司章", "company", SettingKind.File, null, 0, "chop"),
        new("VOSignaturePrefix", "VO 上款", "vo", SettingKind.Text, "For and on behalf of", 200, null),
        new("VOSignatureCompanyName", "VO 簽名區英文名", "vo", SettingKind.Text, "Msucce Engineering CO., Ltd", 200, null),
        new("VOSignatureLabel", "VO 底部標籤", "vo", SettingKind.Text, "(Company Chop & Signature)", 200, null)
    ];

    public static readonly IReadOnlyDictionary<string, SettingDefinition> ByKey =
        All.ToDictionary(item => item.Key, StringComparer.Ordinal);

    public static SettingDefinition Get(string key) =>
        ByKey.TryGetValue(key, out var definition)
            ? definition
            : throw new InvalidOperationException($"未知的設定 key：{key}");
}
