using MC.Erp.Common.Domain;

namespace MC.Erp.Features.System.Entities;

/// <summary>
/// 每日匯率：1 單位 CurrencyCode 兌多少 HKD。
/// 只追加、不軟刪（不繼承 AuditableEntity）；同一幣種同一交易日唯一。
/// </summary>
public sealed class ExchangeRate : Entity
{
    public string CurrencyCode { get; set; } = "";
    public DateOnly RateDate { get; set; }
    public decimal RateToHkd { get; set; }
    public string Source { get; set; } = "ECB";
    public DateTime FetchedAt { get; set; }
}
