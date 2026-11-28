namespace MC.Erp.Common;

/// <summary>列表端點的分頁參數歸一化：頁碼 1–100000、每頁 1–100。
/// 越界直接夾住，不把 page=0 的負數 Skip 或 pageSize=1000000 的巨量 Take 丟給資料庫。</summary>
public static class Pagination
{
    public const int MaxPage = 100_000;
    public const int MaxPageSize = 100;

    public static (int Page, int PageSize) Normalize(int? page, int? pageSize)
        => (Math.Clamp(page ?? 1, 1, MaxPage), Math.Clamp(pageSize ?? 20, 1, MaxPageSize));
}
