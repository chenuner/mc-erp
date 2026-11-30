using MC.Erp.Features.Accounting.Repositories;

namespace MC.Erp.Features.Accounting.Services;

public sealed class AccountingFileProtectionService(ReceiptRepository repo)
{
    public Task<bool> IsReferencedAsync(Guid fileId) => repo.IsFileReferencedAsync(fileId);

    /// <summary>這張圖被票據引用時的識別狀態（Processing / Succeeded / NotStarted…）；沒被引用回 null。</summary>
    public Task<string?> OcrStatusAsync(Guid fileId) => repo.FileOcrStatusAsync(fileId);
}