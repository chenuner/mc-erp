using System.IO.Compression;
using MC.Erp.Common.Files;
using MC.Erp.Common.Security;
using MC.Erp.Data;
using MC.Erp.Features.Storage.Entities;
using MC.Erp.Features.Accounting.Services;
using MC.Erp.Features.System.Entities;
using MC.Erp.Features.System.Services;
using Microsoft.EntityFrameworkCore;

namespace MC.Erp.Features.Storage.Services;

/// <summary>
/// 文件服務：上傳 / 列表 / 下載 / 刪除
/// </summary>
/// <remarks>
/// 落盤名是隨機 GUID + 原擴展名，原名只存在資料庫 storage_files.OriginalName：
/// 本地開發：D:\DevCode\mc-erp\backend\storage-files\xxxx.png（Storage:RootPath 相對工作目錄 backend）
/// 生產環境：容器內 /app/storage-files/xxxx.png（docker volume storage 掛載，重建容器不丟文件）
/// </remarks>
public sealed class FileService(ErpDbContext db, IFileStorage storage, ICurrentUser user, SysDictService dictService,
    SysDictGroupService groupService, AccountingFileProtectionService accounting, IHttpContextAccessor context,
    ILogger<FileService> logger)
{
    /// <summary>
    /// 可以當「文件類別」的字典分組：文件庫只認這幾類，職位分類、驗證分組之類不該出現在上傳與篩選裡。
    /// 新增一類文件就在這裡加一個分組代碼。
    /// </summary>
    public static readonly string[] FileTypeGroups =
        ["Accounting", "AccountingDocumentType", "AccountingSiteCategory", "AttendanceCard", "AccountingVariationOrder", "SystemDocumentAsset"];

    /// <summary>按分組篩選的寫法：type=group:Accounting 代表整個分組（分組本身不是字典項，沒有 id）。</summary>
    public const string GroupPrefix = "group:";

    /// <summary>這些分組的文件只給 Admin 看和傳。EF 查詢內不可呼叫，直接寫明分組條件。</summary>
    private static bool IsAdminOnlyGroup(string? group) =>
        group is "Accounting" or "AccountingVariationOrder" or "SystemDocumentAsset";

    public async Task<FileItem> 上传Async(Guid type, string originalName, string contentType, long sizeBytes, Stream content, CancellationToken ct = default,
        bool allowDisabledType = false)
    {
        ct = context.HttpContext?.RequestAborted ?? ct;
        // allowDisabledType：會計票據換原圖時沿用它原本的分類。分類停用後不該再被新文件選中，
        // 但既有票據連「換一張圖」都做不到是死路（ReceiptService.AttachImageAsync）。
        var dict = allowDisabledType
            ? await dictService.GetByIdAsync(type, ct) ?? throw new InvalidOperationException("請選擇有效且啟用的文件類別")
            : await dictService.EnsureEnabledAsync(type, null, "請選擇有效且啟用的文件類別", ct);
        if (!FileTypeGroups.Contains(dict.GroupName)) throw new InvalidOperationException("這個分組不能當文件類別");
        if (IsAdminOnlyGroup(dict.GroupName) && !user.IsInRole("Admin")) throw new UnauthorizedAccessException();

        var saved = await storage.SaveAsync(content, originalName, ct);
        // 按 MD5 去重：同內容在磁盤上只留一份，剛寫的這份若重複就丟掉，改用既有的 StoredName。
        // 元數據（原名、類別、上傳人、時間）仍然各自一行，所以同一張圖可以一次當收據、一次當考勤卡。
        var storedName = await DeduplicateAsync(saved.StoredName, saved.Md5, ct);
        var file = new FileItem
        {
            Type = dict.Id,
            TypeDict = dict,
            OriginalName = originalName,
            StoredName = storedName,
            Md5 = saved.Md5,
            ContentType = contentType,
            SizeBytes = sizeBytes,
            UploaderId = user.UserId,
            UploaderName = user.Username,
        };

        db.FileItems.Add(file);
        await db.SaveChangesAsync(ct);
        return file;
    }

    /// <summary>
    /// 回傳應該使用的 StoredName：已經有同 MD5 且未刪除的記錄就沿用它，並把剛寫的物理文件刪掉。
    /// 只跟有 MD5 的記錄比對（歷史資料 Md5 為空，認不出內容）。
    /// 併發上傳同一份新內容時可能兩邊都查不到、各寫一份，不會出錯，這個系統的併發量不值得加鎖。
    /// </summary>
    private async Task<string> DeduplicateAsync(string storedName, string md5, CancellationToken ct)
    {
        var existing = await db.FileItems.AsNoTracking()
            .Where(item => item.Md5 == md5)
            .OrderBy(item => item.CreatedAt).ThenBy(item => item.Id)
            .Select(item => item.StoredName)
            .FirstOrDefaultAsync(ct);
        if (existing is null) return storedName;
        await storage.DeleteAsync(storedName, ct);
        return existing;
    }

    /// <summary>
    /// 列表的類別篩選：空 = 全部；group:xxx = 整個分組；字典項 id = 該項連同下級子樹（子樹按 ParentId 走，識別碼會重新編號）。
    /// </summary>
    public async Task<List<Guid>?> 解析類別Async(string? type, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(type)) return null;
        if (type.StartsWith(GroupPrefix, StringComparison.Ordinal))
        {
            var ids = await dictService.GroupDictIdsAsync(type[GroupPrefix.Length..], ct);
            if (ids.Count == 0) throw new InvalidOperationException("分組不存在或底下沒有分類");
            return ids;
        }
        if (!Guid.TryParse(type, out var id)) throw new InvalidOperationException("無效的文件類別");
        return await dictService.SubtreeIdsAsync(id, ct);
    }

    /// <summary>
    /// 文件類別的可選清單：只回白名單分組（含停用項，歷史文件要能按停用類別篩選）。
    /// 前端據此建樹，不用再把整份字典拉下來。
    /// </summary>
    public async Task<(List<SysDictGroup> Groups, List<SysDict> Dicts)> 類別選項Async(CancellationToken ct = default)
    {
        var groups = new List<SysDictGroup>();
        var dicts = new List<SysDict>();
        foreach (var summary in await groupService.ListAsync(ct))
        {
            if (!FileTypeGroups.Contains(summary.Group.Code)) continue;
            // 非 Admin 看不到會計／變更單據的圖片，篩選裡也不該出現這些分組
            if (IsAdminOnlyGroup(summary.Group.Code) && !user.IsInRole("Admin")) continue;
            groups.Add(summary.Group);
            dicts.AddRange(await dictService.ListByGroupAsync(summary.Group.Code, ct));
        }
        return (groups, dicts);
    }

    public async Task<(List<FileItem> Items, int Total)> 列表Async(List<Guid>? types, int page, int pageSize, CancellationToken ct)
    {
        var query = db.FileItems
            .AsNoTracking()
            .Where(f => !f.IsDeleted && (types == null || (f.Type != null && types.Contains(f.Type.Value))))
            .Where(f => user.IsInRole("Admin") || f.TypeDict == null
                || (f.TypeDict.GroupName != "Accounting" && f.TypeDict.GroupName != "AccountingVariationOrder" && f.TypeDict.GroupName != "SystemDocumentAsset"));
        var total = await query.CountAsync(ct);
        // 批量上傳的時間戳常常相同，加 Id 當次序，分頁才不會重複或漏行
        var items = await query
            .Include(f => f.TypeDict)
            .OrderByDescending(f => f.CreatedAt).ThenByDescending(f => f.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .ToListAsync(ct);
        return (items, total);
    }

    public async Task<FileItem?> FindAsync(Guid id, CancellationToken ct = default)
    {
        ct = context.HttpContext?.RequestAborted ?? ct;
        return await db.FileItems.AsNoTracking().Include(file => file.TypeDict)
            .FirstOrDefaultAsync(file => file.Id == id && !file.IsDeleted, ct);
    }

    public async Task<(Stream Content, FileItem File)?> 下载Async(Guid id, CancellationToken ct = default)
    {
        ct = context.HttpContext?.RequestAborted ?? ct;
        var file = await db.FileItems.AsNoTracking().Include(f => f.TypeDict).FirstOrDefaultAsync(f => f.Id == id && !f.IsDeleted, ct);
        if (IsAdminOnlyGroup(file?.TypeDict?.GroupName) && !user.IsInRole("Admin")) throw new UnauthorizedAccessException();
        return file is null ? null : (storage.OpenRead(file.StoredName), file);
    }

    /// <summary>
    /// 按內容（MD5）取文件。上傳已按 MD5 去重，同一個摘要的物理文件唯一，所以回哪一筆的字節都一樣；
    /// 元數據取最早上傳的一筆，讓結果穩定可重現。
    /// </summary>
    public async Task<(Stream Content, FileItem File)?> 按Md5下载Async(string md5, CancellationToken ct = default)
    {
        ct = context.HttpContext?.RequestAborted ?? ct;
        if (md5.Length != 32 || !md5.All(Uri.IsHexDigit)) return null;

        var normalizedMd5 = md5.ToLowerInvariant();
        var query = db.FileItems.AsNoTracking().Include(f => f.TypeDict)
            .Where(f => f.Md5 == normalizedMd5 && !f.IsDeleted);
        if (!user.IsInRole("Admin"))
        {
            query = query.Where(f => f.TypeDict == null
                || (f.TypeDict.GroupName != "Accounting" && f.TypeDict.GroupName != "AccountingVariationOrder" && f.TypeDict.GroupName != "SystemDocumentAsset"));
        }

        var file = await query.OrderBy(f => f.CreatedAt).ThenBy(f => f.Id).FirstOrDefaultAsync(ct);
        return file is null ? null : (storage.OpenRead(file.StoredName), file);
    }

    public async Task 设置类别Async(Guid id, Guid type)
    {
        if (!user.IsInRole("Admin")) throw new UnauthorizedAccessException();
        var ct = context.HttpContext?.RequestAborted ?? default;
        var dict = await dictService.EnsureEnabledAsync(type, "Accounting", "請選擇有效支出分類", ct);
        var file = await db.FileItems.Include(item => item.TypeDict).FirstOrDefaultAsync(item => item.Id == id, ct);
        if (file?.TypeDict?.GroupName != "Accounting") throw new InvalidOperationException("會計圖片不存在");
        file.Type = dict.Id;
        file.TypeDict = dict;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// 用低清圖替換文件內容（文件庫的「壓縮」）。保留同一個 FileItem id：
    /// 票據原圖、考勤卡記的都是這個 id，換內容不用動任何關聯。
    /// </summary>
    public async Task<FileItem> 压缩Async(Guid id, IFormFile image, CancellationToken ct = default)
    {
        ct = context.HttpContext?.RequestAborted ?? ct;
        var file = await db.FileItems.Include(f => f.TypeDict)
                       .FirstOrDefaultAsync(f => f.Id == id && !f.IsDeleted, ct)
                   ?? throw new InvalidOperationException("文件不存在");
        if (IsAdminOnlyGroup(file.TypeDict?.GroupName) && !user.IsInRole("Admin")) throw new UnauthorizedAccessException();
        if (!file.ContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("只有圖片可以壓縮");
        // 識別進行中不接受換圖：OCR 可能讀到換到一半或換完的低清圖，等它結束再說
        if (await accounting.OcrStatusAsync(id) == "Processing") throw new InvalidOperationException("這張圖正在識別，請稍後再壓縮");

        await using var stream = image.OpenReadStream();
        // 檔頭判定會把流還原到開頭，SaveAsync 直接接著讀
        var contentType = await ImageContent.DetectAsync(stream, ct)
                          ?? throw new InvalidOperationException("請上傳 JPEG 或 PNG 圖片");
        var saved = await storage.SaveAsync(stream, image.FileName, ct);
        var storedName = await DeduplicateAsync(saved.StoredName, saved.Md5, ct);

        var previous = file.StoredName;
        file.StoredName = storedName;
        file.Md5 = saved.Md5;
        file.ContentType = contentType;
        file.SizeBytes = image.Length;
        // 壓縮輸出一定是 JPEG，副檔名跟著改，下載回來才不會帶著 .png 卻打不開
        if (contentType == "image/jpeg") file.OriginalName = Path.ChangeExtension(file.OriginalName, ".jpg");
        await db.SaveChangesAsync(ct);

        // 舊內容可能被別筆記錄共用（MD5 去重），沒人用了才刪磁盤文件
        if (previous != storedName)
        {
            var stillUsed = await db.FileItems.AsNoTracking().AnyAsync(other => other.StoredName == previous, ct);
            if (!stillUsed) await storage.DeleteAsync(previous, ct);
        }
        return file;
    }

    public async Task<Stream> 打包Async(IReadOnlyList<(Guid FileId, string Path)> entries)
    {
        var ct = context.HttpContext?.RequestAborted ?? default;
        var temporary = new FileStream(Path.Combine(Path.GetTempPath(), $"mc-erp-{Guid.NewGuid():N}.zip"),
            FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
        try
        {
            var missing = new List<string>();
            using (var archive = new ZipArchive(temporary, ZipArchiveMode.Create, true))
            {
                foreach (var (fileId, path) in entries)
                {
                    ct.ThrowIfCancellationRequested();
                    Stream? content = null;
                    try
                    {
                        content = (await 下载Async(fileId, ct))?.Content;
                    }
                    catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
                    {
                        // 資料庫有記錄、磁盤檔案卻不在：當成缺檔，不讓整份導出失敗
                    }

                    if (content is null)
                    {
                        missing.Add(path);
                        logger.LogWarning("導出票據 ZIP 缺原圖：{Path}（fileId={FileId}）", path, fileId);
                        continue;
                    }

                    await using (content)
                    {
                        var entry = archive.CreateEntry(path, CompressionLevel.NoCompression);
                        await using var destination = entry.Open();
                        await content.CopyToAsync(destination, ct);
                    }
                }

                // 5000 張裡壞一張就整份 500 的話，只能二分日期排查；缺檔改成清單，只有全缺才算失敗
                if (missing.Count == entries.Count) throw new InvalidOperationException("票據原圖全部不存在，無法提取");
                if (missing.Count > 0)
                {
                    var manifest = archive.CreateEntry("manifest.txt", CompressionLevel.NoCompression);
                    await using var writer = new StreamWriter(manifest.Open());
                    await writer.WriteLineAsync($"缺少原圖 {missing.Count} / {entries.Count} 張：");
                    foreach (var path in missing) await writer.WriteLineAsync(path);
                }
            }
            temporary.Position = 0;
            return temporary;
        }
        catch { await temporary.DisposeAsync(); throw; }
    }

    public async Task<bool> 删除Async(Guid id, CancellationToken ct = default)
    {
        ct = context.HttpContext?.RequestAborted ?? ct;
        var file = await db.FileItems.Include(f => f.TypeDict).FirstOrDefaultAsync(f => f.Id == id && !f.IsDeleted, ct);
        if (file is null) return false;
        if (IsAdminOnlyGroup(file.TypeDict?.GroupName) && !user.IsInRole("Admin")) throw new UnauthorizedAccessException();
        if (await accounting.IsReferencedAsync(id)) throw new InvalidOperationException("圖片已關聯會計票據，不能刪除");

        file.IsDeleted = true;
        file.DeletedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);

        // 按 MD5 去重後，同一個物理文件可能被多筆記錄共用：還有未刪除的記錄在用就先留著，
        // 最後一筆記錄刪掉時才真正刪磁盤文件（file 已軟刪除，查詢過濾會排除它）
        var stillUsed = await db.FileItems.AsNoTracking().AnyAsync(other => other.StoredName == file.StoredName, ct);
        if (!stillUsed) await storage.DeleteAsync(file.StoredName, ct);
        return true;
    }
}
