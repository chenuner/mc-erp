using MC.Erp.Common.Infrastructure.Holidays;
using MC.Erp.Data;
using MC.Erp.Features.System.Entities;
using Microsoft.EntityFrameworkCore;

namespace MC.Erp.Features.System.Services;

/// <summary>
/// 一次同步的結果：寫入幾條、過期幾條、需要人工確認的提醒。
/// </summary>
public sealed record SyncHolidayOutcome(int Inserted, int Expired, IReadOnlyList<string> Warnings);

/// <summary>
/// 年度假期日曆：查詢、手動維護、從 1823 同步。
/// 同步先抓成功才動資料庫，抓取失敗時整年的假期不會被清空。
/// </summary>
public sealed class HolidayCalendarService(
    ErpDbContext db,
    PublicHolidayClient client,
    ILogger<HolidayCalendarService> logger)
{
    public Task<List<Holiday>> ListAsync(int year, CancellationToken ct = default)
        => db.Holidays.Where(holiday => holiday.Year == year).OrderBy(holiday => holiday.Date).ToListAsync(ct);

    public async Task<(bool UseWinterSolstice, DateOnly? Date)> GetSettingsAsync(int year,
        CancellationToken ct = default)
    {
        var setting = await db.HolidaySettings.AsNoTracking().FirstOrDefaultAsync(item => item.Year == year, ct);
        return setting is null ? (false, null) : (setting.UseWinterSolstice, setting.WinterSolsticeDate);
    }

    public async Task<HolidaySetting> SaveSettingsAsync(int year, bool useWinterSolstice, DateOnly? winterSolsticeDate,
        CancellationToken ct = default)
    {
        if (useWinterSolstice && winterSolsticeDate is null)
        {
            throw new InvalidOperationException("選了冬節就要填日期");
        }

        if (winterSolsticeDate is DateOnly date && date.Year != year)
        {
            throw new InvalidOperationException("冬節日期必須落在該年份");
        }

        var setting = await db.HolidaySettings.FirstOrDefaultAsync(item => item.Year == year, ct);
        if (setting is null)
        {
            setting = new HolidaySetting { Year = year };
            db.HolidaySettings.Add(setting);
        }

        setting.UseWinterSolstice = useWinterSolstice;
        setting.WinterSolsticeDate = useWinterSolstice ? winterSolsticeDate : null;
        setting.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return setting;
    }

    public async Task<SyncHolidayOutcome> SyncAsync(int year, bool useWinterSolstice, DateOnly? winterSolsticeDate,
        CancellationToken ct = default)
    {
        if (useWinterSolstice && winterSolsticeDate is null)
        {
            throw new InvalidOperationException("選了冬節就要填日期");
        }

        if (winterSolsticeDate is DateOnly date && date.Year != year)
        {
            throw new InvalidOperationException("冬節日期必須落在同步的年份");
        }

        // 先抓、先解析：失敗直接拋，資料庫完全不動。
        IReadOnlyList<PublicHolidayDay> feed;
        try
        {
            feed = await client.GetAsync(ct);
        }
        catch (HttpRequestException)
        {
            throw new InvalidOperationException("連不上 1823（www.1823.gov.hk），請檢查網路後再試；假期表沒有改動");
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new InvalidOperationException("1823 回應逾時，請稍後再試；假期表沒有改動");
        }

        var build = HolidayRules.Build(feed.Where(day => day.Date.Year == year).ToList(), year,
            new HolidayChoice(useWinterSolstice, winterSolsticeDate));
        if (build.Days.Count == 0)
        {
            throw new InvalidOperationException("1823 尚未公布該年假期");
        }

        var warnings = build.Warnings.ToList();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);

        var existing = await db.Holidays.Where(holiday => holiday.Year == year).ToListAsync(ct);
        var now = DateTime.UtcNow;
        foreach (var holiday in existing)
        {
            holiday.IsDeleted = true;
            holiday.DeletedAt = now;
        }

        // 先寫入軟刪除，再插入新行，避免同日期撞過濾唯一索引。
        await db.SaveChangesAsync(ct);

        var dates = new HashSet<DateOnly>();
        var inserted = 0;
        foreach (var draft in build.Days)
        {
            if (!dates.Add(draft.Date))
            {
                warnings.Add($"{draft.Date:MM-dd} 重複，已跳過 {draft.Name}");
                continue;
            }

            db.Holidays.Add(new Holiday
            {
                Year = draft.Date.Year,
                Date = draft.Date,
                Name = draft.Name,
                Kind = draft.Kind,
                Enabled = draft.Enabled,
                Source = draft.Source,
                ExternalUid = draft.ExternalUid,
            });
            inserted++;
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        // 記住這次的選擇，下次打開頁面直接顯示。
        await SaveSettingsAsync(year, useWinterSolstice, winterSolsticeDate, ct);

        logger.LogInformation("Synced holidays for {Year}: {Inserted} inserted, {Expired} expired",
            year, inserted, existing.Count);
        return new SyncHolidayOutcome(inserted, existing.Count, warnings);
    }

    public async Task<Holiday> CreateAsync(DateOnly date, string name, bool enabled, CancellationToken ct = default)
    {
        if (await db.Holidays.AnyAsync(holiday => holiday.Year == date.Year && holiday.Date == date, ct))
        {
            throw new InvalidOperationException("這天已經有假期記錄");
        }

        var holiday = new Holiday
        {
            Year = date.Year,
            Date = date,
            Name = name.Trim(),
            Kind = HolidayKind.Public,
            Enabled = enabled,
            Source = HolidaySource.Manual,
        };
        db.Holidays.Add(holiday);
        await db.SaveChangesAsync(ct);
        return holiday;
    }

    public async Task<Holiday?> UpdateAsync(Guid id, DateOnly date, string name, bool enabled,
        CancellationToken ct = default)
    {
        var holiday = await db.Holidays.FirstOrDefaultAsync(item => item.Id == id, ct);
        if (holiday is null)
        {
            return null;
        }

        if (await db.Holidays.AnyAsync(item => item.Id != id && item.Year == date.Year && item.Date == date, ct))
        {
            throw new InvalidOperationException("這天已經有假期記錄");
        }

        holiday.Date = date;
        holiday.Year = date.Year;
        holiday.Name = name.Trim();
        holiday.Enabled = enabled;
        await db.SaveChangesAsync(ct);
        return holiday;
    }

    public async Task<bool> DeleteAsync(Guid id, CancellationToken ct = default)
    {
        var holiday = await db.Holidays.FirstOrDefaultAsync(item => item.Id == id, ct);
        if (holiday is null)
        {
            return false;
        }

        holiday.IsDeleted = true;
        holiday.DeletedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return true;
    }
}
