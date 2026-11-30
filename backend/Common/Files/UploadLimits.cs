namespace MC.Erp.Common.Files;

/// <summary>
/// 上傳大小上限的唯一出處。改這裡要同步前端 `frontend/src/utils/cropImage.ts` 的 `MAX_UPLOAD_BYTES`
/// 與 [specs/domain/storage.md](../../../specs/domain/storage.md)。
/// </summary>
public static class UploadLimits
{
    /// <summary>通用文件（圖片 / PDF / Office / 壓縮包），與 Nginx 的 client_max_body_size 對齊。</summary>
    public const long FileBytes = 20L * 1024 * 1024;

    /// <summary>單張圖片（票據原圖、考勤卡）：只收 JPEG / PNG，OCR 對清晰度有要求，不放大檔案。</summary>
    public const long ImageBytes = 4L * 1024 * 1024;
}
