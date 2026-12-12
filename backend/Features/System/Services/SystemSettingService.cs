using MC.Erp.Common.Files;
using MC.Erp.Data;
using MC.Erp.Features.Storage.Services;
using MC.Erp.Features.System.Entities;
using Microsoft.EntityFrameworkCore;

namespace MC.Erp.Features.System.Services;

/// <summary>
/// 共用設定：raw（庫存值）給設定頁，effective（庫存值或預設）給打印與前端展示。
/// 圖片 key 只存 FileItem id，寫入前核對分類與大小，換圖後清理沒人再用的舊檔。
/// </summary>
public sealed class SystemSettingService(ErpDbContext db, FileService files, ILogger<SystemSettingService> logger)
{
    private const string AssetGroup = "SystemDocumentAsset";

    /// <summary>設定頁要的原始值：沒有存過就是 null，前端才看得出哪些是自訂的。</summary>
    public async Task<List<SystemSettingItem>> GetRawAsync(CancellationToken ct = default)
    {
        var rows = await db.SystemSettings.AsNoTracking().ToDictionaryAsync(item => item.Key, ct);
        var assetTypeIds = await ResolveAssetTypeIdsAsync(ct);

        return SettingDefinitions.All.Select(definition =>
        {
            rows.TryGetValue(definition.Key, out var row);
            return new SystemSettingItem(
                definition.Key,
                SystemSettingLogic.ResolveLabel(row?.Label, definition.Label),
                string.IsNullOrWhiteSpace(row?.GroupCode) ? definition.GroupCode : row!.GroupCode.Trim(),
                row?.Value,
                definition.Kind == SettingKind.File ? "file" : "text",
                definition.MaxLength,
                definition.FileCode is not null && assetTypeIds.TryGetValue(definition.FileCode, out var typeId)
                    ? typeId
                    : null);
        }).ToList();
    }

    /// <summary>打印要用的值：文字沒存過就回預設；圖片沒存過就是 null。</summary>
    public async Task<List<SystemSettingItem>> GetEffectiveAsync(CancellationToken ct = default)
    {
        var raw = await GetRawAsync(ct);
        return raw.Select(item =>
            SettingDefinitions.Get(item.Key) is { Kind: SettingKind.Text } definition
                ? item with { Value = SystemSettingLogic.EffectiveText(item.Value, definition.DefaultValue) }
                : item).ToList();
    }

    /// <summary>
    /// 只改有帶的 key：先全部驗證，再 upsert；未知 key、文字過長、圖片不合規一律 400。
    /// </summary>
    public async Task SaveAsync(IReadOnlyDictionary<string, string?> values, CancellationToken ct = default)
    {
        var normalized = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (key, value) in values)
        {
            var definition = SettingDefinitions.Get(key);
            if (definition.Kind == SettingKind.Text)
            {
                normalized[key] = SystemSettingLogic.NormalizeText(value, definition.MaxLength);
                continue;
            }

            // 圖片 key 留空代表清除，不需要驗證檔案
            if (string.IsNullOrWhiteSpace(value))
            {
                normalized[key] = null;
                continue;
            }

            var fileId = SystemSettingLogic.ParseFileId(value)
                ?? throw new InvalidOperationException($"「{definition.Label}」的圖片 ID 格式不正確");
            var file = await files.FindAsync(fileId, ct)
                ?? throw new InvalidOperationException($"「{definition.Label}」的圖片不存在");
            if (file.TypeDict?.GroupName != AssetGroup || file.TypeDict.Value != definition.FileCode)
                throw new InvalidOperationException($"「{definition.Label}」須使用系統文件資產分類");
            if (!file.ContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"「{definition.Label}」必須是圖片");
            if (!SystemSettingLogic.ImageSizeAllowed(file.SizeBytes))
                throw new InvalidOperationException($"「{definition.Label}」不可超過 {UploadLimits.ImageBytes / 1024 / 1024} MB");

            normalized[key] = fileId.ToString();
        }

        var rows = await db.SystemSettings.ToDictionaryAsync(item => item.Key, ct);
        var now = DateTime.UtcNow;
        var replacedFiles = new List<Guid>();
        foreach (var (key, value) in normalized)
        {
            var definition = SettingDefinitions.Get(key);
            if (!rows.TryGetValue(key, out var row))
            {
                row = new SystemSetting { Key = key, CreatedAt = now };
                db.SystemSettings.Add(row);
                rows[key] = row;
            }

            if (string.IsNullOrWhiteSpace(row.Label)) row.Label = definition.Label;
            if (string.IsNullOrWhiteSpace(row.GroupCode)) row.GroupCode = definition.GroupCode;

            // 只有圖片 key 換掉舊值才需要收舊檔（重新存同一個 id 不動）
            if (definition.Kind == SettingKind.File
                && !string.Equals(row.Value, value, StringComparison.Ordinal)
                && SystemSettingLogic.ParseFileId(row.Value) is Guid oldId)
                replacedFiles.Add(oldId);

            row.Value = value;
            row.UpdatedAt = now;
        }

        await db.SaveChangesAsync(ct);

        foreach (var oldId in replacedFiles.Distinct())
        {
            // 舊檔可能同時被其他設定引用，還有人用就不能刪
            if (rows.Values.Any(item => SystemSettingLogic.ParseFileId(item.Value) == oldId)) continue;
            try
            {
                await files.删除Async(oldId, ct);
            }
            catch (Exception exception)
            {
                // 清理失敗不影響儲存結果，記一筆再繼續
                logger.LogWarning(exception, "清理舊設定圖片 {FileId} 失敗", oldId);
            }
        }
    }

    private async Task<Dictionary<string, Guid>> ResolveAssetTypeIdsAsync(CancellationToken ct)
    {
        var assets = await db.SysDicts.AsNoTracking()
            .Where(dict => dict.GroupName == AssetGroup)
            .ToListAsync(ct);
        return assets
            .GroupBy(dict => dict.Value, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => group.OrderBy(dict => dict.Sort).ThenBy(dict => dict.Id).First().Id,
                StringComparer.Ordinal);
    }
}
