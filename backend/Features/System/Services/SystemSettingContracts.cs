namespace MC.Erp.Features.System.Services;

/// <summary>
/// 共用設定的一行：Kind 為 text|file；FileTypeId 由 SystemDocumentAsset 字典的 code 解析，找不到為 null。
/// </summary>
public sealed record SystemSettingItem(
    string Key, string Label, string GroupCode, string? Value,
    string Kind, int MaxLength, Guid? FileTypeId);

public sealed record SystemSettingsResponse(IReadOnlyList<SystemSettingItem> Settings);

/// <summary>PUT 只改有帶的 key；值為 null 或空白代表清除。</summary>
public sealed record UpdateSystemSettingsRequest(Dictionary<string, string?> Values);
