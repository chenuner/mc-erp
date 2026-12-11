using MC.Erp.Features.Attendance.Entities;

namespace MC.Erp.Features.Attendance.Services;

/// <summary>
/// 考勤卡 → 打卡明細 → 薪酬表 的換算規則。全部是純函數、不碰資料庫，方便直接驗證。
/// 日後要改工數算法（例如改成半天 0.5 工）、OT 倍率或 MPF 金額，只需要改這裡。
/// </summary>
public static class AttendanceRules
{
    /// <summary>OT 時薪倍率：時薪 × 1.5。</summary>
    public const decimal OvertimeRatio = 1.5m;

    /// <summary>一天工時，用來把日薪換成時薪。</summary>
    public const decimal HoursPerDay = 8m;

    /// <summary>每一個總工數的 MPF 供款，僱主和僱員各一份。</summary>
    public const decimal MpfPerWorkDay = 50m;

    /// <summary>由考勤卡導入的打卡明細都會帶這個備註，方便在打卡明細列表上認出來源。</summary>
    public const string ImportedRemark = "考勤卡導入";

    /// <summary>假日補出來的打卡明細用這個備註，和正常導入的明細分開。</summary>
    public const string HolidayRemark = "法定假日";

    /// <summary>香港時區偏移。資料庫存 UTC，而卡上印的是香港時間。</summary>
    private static readonly TimeSpan HongKongOffset = TimeSpan.FromHours(8);

    /// <summary>六個時間欄位全空＝當天沒上班（休息日），不會產生打卡明細。</summary>
    public static bool HasTime(AttendanceCardPunch punch) =>
        punch is not { AmIn: null, AmOut: null, PmIn: null, PmOut: null, OtIn: null, OtOut: null };

    /// <summary>
    /// 一列明細換成一筆打卡記錄：上班取上午上班（缺就用下午上班），下班取下午下班（缺就用上午下班）。
    /// 卡上是香港時間，存庫一律換成 UTC。**下班早於上班也照原樣存**，不在這裡推日期：
    /// 卡上沒有日期，加一天只是猜；識別錯一個數字就會被「合理化」成跨夜（例如 17:05 讀成 07:05 變成 22 小時）。
    /// 由同步結果回一句提醒，讓使用者自己決定要不要把下班日期改成次日。
    /// 加班時數另計到 <see cref="AttendanceRecord.OvertimeHours"/>，不影響上下班時間。
    /// 職位和地盤一起寫進明細，薪酬表再按這兩個欄位分組出多行。
    /// <paramref name="sourceScanId"/> 記下來源考勤卡，重新同步時只替換自己導入的那批。
    /// </summary>
    public static AttendanceRecord ToRecord(int year, int month, AttendanceCardPunch punch, Guid workerId,
        Guid siteDictId, Guid? positionDictId, Guid sourceScanId)
    {
        var start = punch.AmIn ?? punch.PmIn ?? punch.OtIn
            ?? throw new InvalidOperationException($"第 {punch.Day} 日沒有任何打卡時間");
        var end = punch.PmOut ?? punch.AmOut ?? punch.OtOut;

        var clockIn = HongKong(year, month, punch.Day, start);
        DateTime? clockOut = end is { } value ? HongKong(year, month, punch.Day, value) : null;

        return new AttendanceRecord
        {
            WorkerId = workerId,
            SiteDictId = siteDictId,
            PositionDictId = positionDictId,
            ClockInTime = clockIn,
            ClockOutTime = clockOut,
            OvertimeHours = OvertimeHoursOf(punch),
            // 考勤卡只有打卡時間，沒有假期資訊；導入時一律不是勞工假，由同步服務按假日日曆再打勾
            IsLaborLeave = false,
            Remark = ImportedRemark,
            SourceScanId = sourceScanId
        };
    }

    /// <summary>
    /// 假日補出來的一筆打卡明細：09:00–17:00（香港時間）、勞工假、備註「法定假日」。
    /// 職位和地盤用本次同步的值，來源掃描記本卡，重新同步時會連同這筆一起替換。
    /// </summary>
    public static AttendanceRecord HolidayRecord(int year, int month, int day, Guid workerId, Guid siteDictId,
        Guid? positionDictId, Guid sourceScanId) => new()
    {
        WorkerId = workerId,
        SiteDictId = siteDictId,
        PositionDictId = positionDictId,
        ClockInTime = HongKong(year, month, day, new TimeOnly(9, 0)),
        ClockOutTime = HongKong(year, month, day, new TimeOnly(17, 0)),
        IsLaborLeave = true,
        Remark = HolidayRemark,
        SourceScanId = sourceScanId,
    };

    /// <summary>
    /// 這張卡沒打卡、該員工當天也沒有任何明細時才補；已經有明細就只回提醒，不重複計工數。
    /// </summary>
    public static bool ShouldCreateHolidayRecord(bool thisCardHasPunch, bool workerAlreadyHasRecord) =>
        !thisCardHasPunch && !workerAlreadyHasRecord;

    /// <summary>
    /// 加班時數＝加班下班 − 加班上班。只有一邊就當沒有加班；
    /// 下班早於上班代表加班到凌晨，加 24 小時補回來。
    /// </summary>
    public static decimal OvertimeHoursOf(AttendanceCardPunch punch)
    {
        if (punch.OtIn is not { } start || punch.OtOut is not { } end) return 0m;
        var span = end.ToTimeSpan() - start.ToTimeSpan();
        if (span < TimeSpan.Zero) span += TimeSpan.FromDays(1);
        return Math.Round((decimal)span.TotalHours, 2, MidpointRounding.AwayFromZero);
    }

    /// <summary>
    /// 工數：目前「一天一筆打卡明細 = 1 工」，回傳 decimal 以便日後直接改成半天 0.5 工或按工時折算。
    /// </summary>
    public static decimal WorkDaysOf(IEnumerable<AttendanceRecord> records) =>
        records.Count(record => !record.IsLaborLeave);

    /// <summary>
    /// OT 時薪＝日薪 ÷ 8 × 1.5（日薪 900 → 168.75），即普通時薪的 1.5 倍。
    /// 這裡**不先舍入**：日薪 1,850 的時薪是 346.875，先舍成 346.88 再乘小時數會比實際多 0.02。
    /// 金額只在 <see cref="ApplyPayroll"/> 最後舍一次。
    /// </summary>
    public static decimal OvertimeRateOf(decimal dailyWage) =>
        dailyWage / HoursPerDay * OvertimeRatio;

    /// <summary>
    /// 按打卡明細重算薪酬表的計算欄位：工數、總工數、O.T.、MPF、實付人工、總數。
    /// 勞工假由呼叫端先按明細打勾數填好，這裡只讀不寫；Remark 也保持不變。
    /// 公式：總工數 = 工數 + 勞工假；OT 時薪 = 日薪 ÷ 8 × 1.5，OT 金額 = O.T. 小時 × OT 時薪；
    /// MPF = (工數 + 勞工假) × 50（僱主、僱員各一份）；
    /// 實付人工 = 日薪 × 總工數 − MPF（僱員）+ OT 金額；
    /// 總數 = MPF（僱主）+ MPF（僱員）+ 實付人工。
    /// </summary>
    public static void ApplyPayroll(MonthlyWorkSummary summary, decimal dailyWage, decimal workDays, decimal overtimeHours)
    {
        summary.DailyWage = Money(dailyWage);
        summary.WorkDays = workDays;
        summary.TotalWorkDays = workDays + summary.LaborLeaveDays;
        summary.OvertimeHours = Money(overtimeHours);
        summary.OvertimeAmount = Money(summary.OvertimeHours * OvertimeRateOf(summary.DailyWage));
        summary.MpfEmployer = Money(summary.TotalWorkDays * MpfPerWorkDay);
        summary.MpfEmployee = summary.MpfEmployer;
        summary.ActualPay = Money(summary.DailyWage * summary.TotalWorkDays - summary.MpfEmployee + summary.OvertimeAmount);
        summary.TotalAmount = summary.MpfEmployer + summary.MpfEmployee + summary.ActualPay;
    }

    /// <summary>某個香港月份對應的 UTC 時間範圍（含下界、不含上界），打卡明細和薪酬查詢都用它。</summary>
    public static (DateTime Start, DateTime End) MonthRange(int year, int month)
    {
        var first = new DateTime(year, month, 1, 0, 0, 0, DateTimeKind.Utc);
        return (first - HongKongOffset, first.AddMonths(1) - HongKongOffset);
    }

    /// <summary>一筆打卡時間（UTC）屬於哪個香港年月；薪酬表和考勤卡按月歸屬都靠它。</summary>
    public static (int Year, int Month) HongKongMonth(DateTime utc)
    {
        var local = utc + HongKongOffset;
        return (local.Year, local.Month);
    }

    /// <summary>把卡上的香港時間（年月日 + 時分）換成 UTC。</summary>
    private static DateTime HongKong(int year, int month, int day, TimeOnly time) =>
        new DateTime(year, month, day, time.Hour, time.Minute, 0, DateTimeKind.Utc) - HongKongOffset;

    /// <summary>金額一律四捨五入到 2 位小數，和資料庫的 decimal(18,2) 對齊。</summary>
    private static decimal Money(decimal value) => Math.Round(value, 2, MidpointRounding.ToEven);
}
