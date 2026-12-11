using System.Globalization;
using System.Text.Json;

namespace MC.Erp.Common.Infrastructure.Holidays;

/// <summary>
/// 1823 公眾假期 iCalendar JSON 裡的一天。
/// </summary>
public sealed record PublicHolidayDay(DateOnly Date, string Name, string Uid);

/// <summary>
/// 讀 1823 的港式 iCalendar JSON（https://www.1823.gov.hk/common/ical/tc.json）。
/// 只在管理員手動同步時調用，不在啟動或定時任務裡抓。
/// </summary>
public sealed class PublicHolidayClient(HttpClient http)
{
    public async Task<IReadOnlyList<PublicHolidayDay>> GetAsync(CancellationToken ct = default)
    {
        var json = await http.GetStringAsync("ical/tc.json", ct);
        return Parse(json);
    }

    /// <summary>
    /// 解析 vcalendar[0].vevent[]。dtstart 可能是字串，也可能是
    /// ["20260101", {"value":"DATE"}] 兩元素陣列；dtend / transp 不使用。
    /// </summary>
    public static IReadOnlyList<PublicHolidayDay> Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var events = document.RootElement
            .GetProperty("vcalendar")[0]
            .GetProperty("vevent");

        var days = new List<PublicHolidayDay>();
        foreach (var entry in events.EnumerateArray())
        {
            var start = entry.GetProperty("dtstart");
            var raw = start.ValueKind == JsonValueKind.Array ? start[0].GetString() : start.GetString();
            if (raw is null ||
                !DateOnly.TryParseExact(raw, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            {
                continue;
            }

            var name = entry.TryGetProperty("summary", out var summary) ? summary.GetString() ?? "" : "";
            var uid = entry.TryGetProperty("uid", out var uidElement) ? uidElement.GetString() ?? "" : "";
            days.Add(new PublicHolidayDay(date, name, uid));
        }

        return days;
    }
}
