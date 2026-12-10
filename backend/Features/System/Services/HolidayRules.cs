using MC.Erp.Common.Infrastructure.Holidays;
using MC.Erp.Features.System.Entities;

namespace MC.Erp.Features.System.Services;

/// <summary>
/// 同步選項：是否用冬節代替聖誕節（冬節日期由使用者填，系統不猜）。
/// </summary>
public sealed record HolidayChoice(bool UseWinterSolstice, DateOnly? WinterSolsticeDate);

/// <summary>
/// 一條待入庫的假期（純數據，不碰資料庫）。
/// </summary>
public sealed record HolidayDraft(DateOnly Date, string Name, HolidayKind Kind, bool Enabled,
    HolidaySource Source, string? ExternalUid);

/// <summary>
/// 分類結果：按日期排序的假期 + 需要人工確認的提醒。
/// </summary>
public sealed record HolidayBuild(IReadOnlyList<HolidayDraft> Days, IReadOnlyList<string> Warnings);

/// <summary>
/// 把 1823 的公眾假期名單分類成法定／公眾，並處理冬節替換、農曆年初二補初四。
/// 純函數，不碰資料庫，方便 checks 覆蓋。
/// </summary>
public static class HolidayRules
{
    /// <summary>
    /// 該年應有的法定假日天數（《僱傭條例》逐步增加的舊制）。
    /// </summary>
    public static int ExpectedStatutoryDays(int year) => year switch
    {
        <= 2025 => 14,
        <= 2027 => 15,
        <= 2029 => 16,
        _ => 17,
    };

    /// <summary>
    /// 名稱是否屬於該年的法定假日家族；受難節、復活節星期一按年份才計入。
    /// </summary>
    public static bool IsStatutory(string name, int year)
    {
        if (name == "耶穌受難節")
        {
            return year >= 2028;
        }

        if (name == "耶穌受難節翌日")
        {
            return year >= 2030;
        }

        if (name.StartsWith("復活節星期一", StringComparison.Ordinal))
        {
            return year >= 2026;
        }

        string[] families =
        [
            "一月一日", "農曆年", "清明節", "勞動節", "佛誕", "端午節",
            "香港特別行政區成立紀念日", "中秋節翌日", "國慶日", "重陽節", "聖誕節",
        ];
        return families.Any(family => name.StartsWith(family, StringComparison.Ordinal));
    }

    /// <summary>
    /// 把該年的 1823 名單分類；名單裡多出來的日子（如 2026 的受難節兩天）預設為關閉。
    /// </summary>
    public static HolidayBuild Build(IReadOnlyList<PublicHolidayDay> feed, int year, HolidayChoice choice)
    {
        if (choice.UseWinterSolstice && choice.WinterSolsticeDate is null)
        {
            throw new InvalidOperationException("選了冬節就要填日期");
        }

        if (choice.WinterSolsticeDate is DateOnly winterDate && winterDate.Year != year)
        {
            throw new InvalidOperationException("冬節日期必須落在同步的年份");
        }

        var warnings = new List<string>();
        var drafts = feed
            .Where(day => day.Date.Year == year)
            .GroupBy(day => day.Date)
            .Select(group => group.First())
            .OrderBy(day => day.Date)
            .Select(day => new HolidayDraft(day.Date, day.Name, HolidayKind.Public, false,
                HolidaySource.Ical, day.Uid))
            .ToList();
        var byDate = drafts.ToDictionary(draft => draft.Date);

        void Mark(DateOnly date)
        {
            if (byDate.TryGetValue(date, out var draft))
            {
                byDate[date] = draft with { Kind = HolidayKind.Statutory, Enabled = true };
            }
        }

        // 農曆年：名單已排除周日，取前三天就是初一／初三／初四（初二被周日吃掉時由初四補）。
        var lunar = drafts.Where(draft => draft.Name.StartsWith("農曆年", StringComparison.Ordinal)).ToList();
        if (lunar.Count < 3)
        {
            warnings.Add($"{year} 農曆年不足三天，請人工核對");
        }
        else
        {
            foreach (var day in lunar.Take(3))
            {
                Mark(day.Date);
            }

            var fourth = lunar.Take(3).FirstOrDefault(day => day.Name.Contains("初四", StringComparison.Ordinal));
            if (fourth is not null)
            {
                warnings.Add($"{year} 農曆年初二落在周日，已按初四（{fourth.Date:MM-dd}）補足三天，請確認");
            }
        }

        (string Name, int FromYear)[] families =
        [
            ("一月一日", 0), ("清明節", 0), ("復活節星期一", 2026), ("勞動節", 0), ("佛誕", 0),
            ("端午節", 0), ("香港特別行政區成立紀念日", 0), ("中秋節翌日", 0), ("國慶日", 0),
            ("重陽節", 0), ("聖誕節", 0), ("聖誕節後第一個周日", 0),
            ("耶穌受難節", 2028), ("耶穌受難節翌日", 2030),
        ];
        foreach (var (name, fromYear) in families)
        {
            var found = drafts.FirstOrDefault(draft => draft.Name == name);
            if (found is null && !name.EndsWith("翌日", StringComparison.Ordinal))
            {
                found = drafts.FirstOrDefault(draft => draft.Name == name + "翌日");
            }

            if (found is null)
            {
                if (year >= fromYear)
                {
                    warnings.Add($"{year} 找不到 {name}");
                }

                continue;
            }

            if (year >= fromYear)
            {
                Mark(found.Date);
            }
        }

        if (choice.UseWinterSolstice)
        {
            var christmas = drafts.FirstOrDefault(draft => draft.Name == "聖誕節");
            if (christmas is not null)
            {
                byDate[christmas.Date] = byDate[christmas.Date] with { Kind = HolidayKind.Public, Enabled = false };
            }

            drafts.Add(new HolidayDraft(choice.WinterSolsticeDate!.Value, "冬節", HolidayKind.Statutory, true,
                HolidaySource.Manual, null));
            byDate[choice.WinterSolsticeDate.Value] = drafts[^1];
        }

        return new HolidayBuild(byDate.Values.OrderBy(draft => draft.Date).ToList(), warnings);
    }
}
