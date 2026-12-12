using MC.Erp.Common.Files;

namespace MC.Erp.Features.System.Services;

/// <summary>
/// 共用設定的純函數：DB/API 之外可以單獨測的 merge、清理、驗證。
/// </summary>
public static class SystemSettingLogic
{
    /// <summary>列印用：null / 空白等於回預設（管理員不能真的清空文字，這是刻意）。</summary>
    public static string? EffectiveText(string? stored, string? defaultValue) =>
        string.IsNullOrWhiteSpace(stored) ? defaultValue : stored.Trim();

    /// <summary>寫入用：空白存 null，去掉前後空白，超過定義長度拒絕。</summary>
    public static string? NormalizeText(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim();
        if (trimmed.Length > maxLength) throw new InvalidOperationException($"文字不可超過 {maxLength} 字");
        return trimmed;
    }

    public static Guid? ParseFileId(string? value) =>
        Guid.TryParse(value, out var id) && id != Guid.Empty ? id : null;

    public static string ResolveLabel(string? dbLabel, string definitionLabel) =>
        string.IsNullOrWhiteSpace(dbLabel) ? definitionLabel : dbLabel.Trim();

    /// <summary>設定圖片上限沿用既有上傳限制，不在這裡另外寫死 4MB。</summary>
    public static bool ImageSizeAllowed(long sizeBytes) =>
        sizeBytes > 0 && sizeBytes <= UploadLimits.ImageBytes;
}
