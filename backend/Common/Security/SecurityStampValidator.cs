using System.Security.Claims;
using MC.Erp.Features.Identity.Repositories;

namespace MC.Erp.Common.Security;

/// <summary>
/// Token 撤銷：JWT 本身簽發後不可撤回，所以每次請求比對 token 裡的 stamp 與資料庫現值。
/// 改密碼、停用、刪除用戶時換 stamp，舊 token 下一個請求就 401。
/// 開銷是每個請求一次按主鍵的查詢（identity_users 很小），比 refresh token 簡單得多。
/// </summary>
public static class SecurityStampValidator
{
    public const string ClaimType = "sstamp";

    /// <summary>返回拒絕原因；null 表示憑據仍然有效。</summary>
    public static async Task<string?> ValidateAsync(ClaimsPrincipal? principal, IUserRepository userRepo, CancellationToken ct = default)
    {
        if (principal?.Identity?.IsAuthenticated != true)
            return "未登錄";

        // 舊格式的 token 沒有 stamp，一律拒絕，強制重新登錄
        var stamp = principal.FindFirst(ClaimType)?.Value;
        if (string.IsNullOrEmpty(stamp))
            return "憑據缺少版本資訊";

        var userIdText = principal.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (!Guid.TryParse(userIdText, out var userId))
            return "憑據無效";

        var user = await userRepo.GetByIdAsync(userId, ct);
        if (user is null)
            return "帳號不存在或已刪除";
        if (!user.IsActive)
            return "帳號已停用";
        if (user.SecurityStamp != stamp)
            return "登錄狀態已失效（密碼已變更）";

        return null;
    }
}
