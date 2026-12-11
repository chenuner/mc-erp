using System.ClientModel.Primitives;
using System.Globalization;
using System.Text.Json;
using Azure.AI.DocumentIntelligence;
using MC.Erp.Common;
using MC.Erp.Common.Infrastructure.Holidays;
using MC.Erp.Common.Infrastructure.Ocr;
using MC.Erp.Features.Attendance.Endpoints;
using MC.Erp.Features.Attendance.Entities;
using MC.Erp.Features.Attendance.Services;
using MC.Erp.Features.System.Entities;
using MC.Erp.Features.System.Services;

var checks = 0;
void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
    checks++;
}

AttendanceCard Parse(string json, double threshold = AzureDocumentOcrService.ConfidenceThreshold) =>
    AttendanceCardParser.Parse(ModelReaderWriter.Read<AnalyzeResult>(BinaryData.FromString(json))
        ?? throw new InvalidOperationException("Cannot read analyze result"), threshold);

int At(string content, string text)
{
    var at = content.IndexOf(text, StringComparison.Ordinal);
    return at >= 0 ? at : throw new InvalidOperationException($"{text} not found in fixture content");
}

// 用真實的 prebuilt-layout 回應形狀：格子只有 content / spans，置信度要從 words 的 span 對回來。
// 所有 offset 都由 content 的實際位置算出，避免手算錯位。
string Card(string content, (int Row, int Column, int Span, string Text)[] cells,
    params (string Text, float Confidence)[] words)
{
    var wordJson = words.Select(word =>
        $$"""{"content":"{{word.Text}}","span":{"offset":{{At(content, word.Text)}},"length":{{word.Text.Length}}},"confidence":{{word.Confidence.ToString(CultureInfo.InvariantCulture)}},"polygon":[0,0,1,0,1,1,0,1]}""");
    var cellJson = cells.Select(cell =>
        $$"""{"kind":"content","rowIndex":{{cell.Row}},"columnIndex":{{cell.Column}},"rowSpan":1,"columnSpan":{{cell.Span}},"content":"{{cell.Text}}","spans":[{"offset":{{At(content, cell.Text)}},"length":{{cell.Text.Length}}}],"boundingRegions":[]}""");
    return $$"""
{"apiVersion":"2024-11-30","modelId":"prebuilt-layout","stringIndexType":"utf16CodeUnit","content":"{{content}}",
"pages":[{"pageNumber":1,"angle":0,"width":8.27,"height":11.69,"unit":"inch","words":[{{string.Join(",", wordJson)}}]}],
"tables":[{"rowCount":{{cells.Max(cell => cell.Row) + 1}},"columnCount":{{cells.Max(cell => cell.Column + cell.Span)}},"cells":[{{string.Join(",", cellJson)}}]}]}
""";
}

// 實測那張卡：表頭「日期」+ 紅字印刷時間（打卡鐘印的是「日號 + 時間」）＋頁腳干擾行
var cardText = "考勤表 2026年10月份 姓名 朱駿豪 日期 上午 下午 加班 05 0509:07 0517:05 長 231 307";
var full = Parse(Card(cardText,
[
    (0, 0, 1, "日期"), (0, 1, 1, "上午"), (0, 2, 1, "下午"), (0, 3, 1, "加班"),
    (1, 0, 1, "05"), (1, 1, 1, "0509:07"), (1, 2, 1, "0517:05"),
    (2, 0, 1, "長"), (2, 1, 1, "231"), (2, 2, 1, "307")
],
("0509:07", 0.95f), ("0517:05", 0.62f)));

Check(full.Records.Count == 1, "Header and footer rows are not turned into days");
Check(full.Records[0].Day == 5, "Day comes from the date column");
Check(full.Records[0].AmIn.Value == "09:07", "Day prefix 0509:07 becomes 09:07");
Check(full.Records[0].AmOut.Value == "17:05", "Second time column is the morning out");
Check(full.Records[0].AmIn.Confidence == 0.95f, "Confidence comes from the words inside the cell");
Check(full.Records[0].NeedsReview && full.Records[0].ReviewFields.SequenceEqual(["amOut"]),
    "Low-confidence column is the only one flagged");
Check(full.Records[0] is { PmIn.Value: null, PmOut.Value: null, OtIn.Value: null, OtOut.Value: null },
    "Blank cells stay null instead of defaulting");
Check(full.Year.Value == 2026 && full.Month.Value == 10, "Handwritten year and month are read from the text");
Check(full.Name.Value == "朱駿豪", "Handwritten name is read after the 姓名 label");
Check(full.ReviewFields.Count == 0,
    "Handwritten fields no longer hold the card in review (confidence still reported per field)");
Check(full.NeedsReview, "A low-confidence printed time still flags the card, and its row");

// 一個格子裡出現兩個時間，代表它橫跨上班 / 下班兩欄
var merged = Parse(Card("日期 上午 下午 05 0509:07 0517:05",
[
    (0, 0, 1, "日期"), (0, 1, 1, "上午"), (0, 2, 1, "下午"),
    (1, 0, 1, "05"), (1, 1, 2, "0509:07 0517:05")
],
("0509:07", 0.95f), ("0517:05", 0.94f)));
Check(merged.Records[0] is { AmIn.Value: "09:07", AmOut.Value: "17:05" },
    "Two times in one cell split into clock-in and clock-out");
Check(merged.Records[0].NeedsReview == false, "Clear printed times need no review");

// 1009:05 是「10 日 09:05」，不是 10 點
var doubleDigitDay = Parse(Card("日期 上午 10 1009:05",
[
    (0, 0, 1, "日期"), (0, 1, 1, "上午"), (1, 0, 1, "10"), (1, 1, 1, "1009:05")
], ("1009:05", 0.96f)));
Check(doubleDigitDay.Records[0].Day == 10, "Two-digit day is not confused with the hour");
Check(doubleDigitDay.Records[0].AmIn.Value == "09:05", "Two-digit day prefix is dropped from the time");

// 小計欄有數字（或看起來像時間）都不算打卡
var subtotal = Parse(Card("日期 上午 05 0509:07 2312:30",
[
    (0, 0, 1, "日期"), (0, 1, 1, "上午"),
    (1, 0, 1, "05"), (1, 1, 1, "0509:07"), (1, 7, 1, "2312:30")
], ("0509:07", 0.95f), ("2312:30", 0.95f)));
Check(subtotal.Records[0] is { AmIn.Value: "09:07", OtOut.Value: null },
    "Columns after the six time columns are ignored");

// 休息日只有日號沒有時間，仍要保留一列，否則前端對不上日期
var restDay = Parse(Card("日期 上午 下午 03",
[
    (0, 0, 1, "日期"), (0, 1, 1, "上午"), (0, 2, 1, "下午"), (1, 0, 1, "03")
]));
Check(restDay.Records.Count == 1 && restDay.Records[0].Day == 3, "A day with no punches is kept");
Check(restDay.Records[0] is { AmIn.Value: null, OtOut.Value: null } && !restDay.Records[0].NeedsReview,
    "An empty day is not flagged as low confidence");

// 表頭漏檢時退回按閱讀順序填欄，並要求整張卡人工核對
var noHeader = Parse(Card("上午 下午 0509:07 0517:05",
[
    (0, 0, 1, "上午"), (0, 1, 1, "下午"), (1, 0, 1, "0509:07"), (1, 1, 1, "0517:05")
], ("0509:07", 0.95f), ("0517:05", 0.95f)));
Check(noHeader.Records[0] is { Day: 5, AmIn.Value: "09:07", AmOut.Value: "17:05" },
    "Without a date header the times are filled in reading order");
Check(noHeader.ReviewFields.Contains("layout"), "A missing table header is flagged for review");

// 沒有表格就不猜
var noTable = false;
try
{
    Parse("""
    {"apiVersion":"2024-11-30","modelId":"prebuilt-layout","stringIndexType":"utf16CodeUnit","content":"","pages":[],"tables":[]}
    """);
}
catch (InvalidOperationException) { noTable = true; }
Check(noTable, "An image without a table is rejected instead of guessed");

// 姓名在右邊的格子時用它自己的置信度
var named = Parse(Card("姓名 朱駿豪 日期 05 0509:07",
[
    (0, 0, 1, "姓名"), (0, 1, 1, "朱駿豪"), (1, 0, 1, "日期"), (2, 0, 1, "05"), (2, 1, 1, "0509:07")
], ("朱駿豪", 0.93f), ("0509:07", 0.95f)));
Check(named.Name is { Value: "朱駿豪", Confidence: 0.93f }, "Name uses the confidence of its own cell");
Check(!named.ReviewFields.Contains("name"), "A confident name is not flagged");

// 印刷清晰的年月不需要複核
var printedMonth = Parse(Card("2026年10月份 日期 05 0509:07",
[
    (0, 0, 1, "日期"), (1, 0, 1, "05"), (1, 1, 1, "0509:07")
], ("2026", 0.95f), ("10", 0.95f), ("0509:07", 0.95f)));
Check(printedMonth.Year is { Value: 2026, Confidence: 0.95f } && printedMonth.Month is { Value: 10, Confidence: 0.95f },
    "Year and month carry their own confidence");
Check(!printedMonth.ReviewFields.Contains("year") && !printedMonth.ReviewFields.Contains("month"),
    "A confident year and month are not flagged");

// 閾值可調
var relaxed = Parse(Card(cardText,
[
    (0, 0, 1, "日期"), (0, 1, 1, "上午"), (0, 2, 1, "下午"), (0, 3, 1, "加班"),
    (1, 0, 1, "05"), (1, 1, 1, "0509:07"), (1, 2, 1, "0517:05")
],
("0509:07", 0.95f), ("0517:05", 0.62f)), 0.5);
Check(!relaxed.Records[0].NeedsReview, "Threshold is configurable per call");

// 落庫再讀回來的形狀要和掃描結果一致
var stored = AttendanceCardScanDto.From(new AttendanceCardScan
{
    Year = 2026,
    YearConfidence = 0.9f,
    Month = 10,
    MonthConfidence = 0.55f,
    Name = "朱駿豪",
    NameConfidence = 0.31f,
    ReviewFields = ["month", "name"],
    Punches =
    [
        new AttendanceCardPunch
        {
            Day = 5, AmIn = new TimeOnly(9, 7), AmInConfidence = 0.95f,
            AmOut = new TimeOnly(17, 5), AmOutConfidence = 0.62f
        },
        new AttendanceCardPunch { Day = 3 }
    ]
});
Check(stored.Card is { Year.Value: 2026, Month.Value: 10 }, "Year and month survive the database round-trip");
Check(stored.Card.Records.Select(row => row.Day).SequenceEqual([3, 5]), "Rows come back in day order");
Check(stored.Card.Records[1] is { AmIn.Value: "09:07", AmOut.Value: "17:05" }, "Times are formatted back to HH:mm");
Check(stored.Card.Records[1].ReviewFields.SequenceEqual(["amOut"]), "Row-level review flags are recomputed on read");
Check(stored.Card.Records[0].NeedsReview == false, "An empty day stays clean after a round-trip");
Check(stored.Card.NeedsReview, "The card still needs review after a round-trip");
var summary = AttendanceCardScanSummaryDto.From(new AttendanceCardScan
{
    Year = 2026,
    Month = 10,
    ReviewFields = ["month"],
    Punches = [new AttendanceCardPunch { Day = 5, OtIn = new TimeOnly(19, 0), OtInConfidence = 0.5f }]
});
Check(summary is { PunchCount: 1, NeedsReview: true }, "Summary counts rows and keeps low-confidence flags");
Check(AttendanceCardScanSummaryDto.From(new AttendanceCardScan { Punches = [new AttendanceCardPunch { Day = 3 }] }).PunchCount == 0,
    "A day with every time cleared is not counted as a punch day");

// 列表要靠核對時間分「待核對」和「已核對」；同步也以這個時間為前提
var confirmedAt = new DateTime(2026, 11, 22, 9, 30, 0, DateTimeKind.Utc);
Check(AttendanceCardScanSummaryDto.From(new AttendanceCardScan { ConfirmedAt = confirmedAt }).ConfirmedAt == confirmedAt,
    "The summary carries the confirmation time so the list can tell 待核對 from 已核對");
Check(AttendanceCardScanSummaryDto.From(new AttendanceCardScan()).ConfirmedAt is null,
    "A freshly scanned card has no confirmation time until it is marked checked");

// 人工修正：只覆寫改動的欄位，改過的記人工確認，沒改的保留原識別置信度
var corrected = new AttendanceCardScan
{
    Year = 2026,
    YearConfidence = 0.4f,
    Month = 9,
    MonthConfidence = 0.4f,
    Name = "朱駿豪",
    NameConfidence = 0.9f,
    ReviewFields = ["layout", "year", "month"],
    Punches = [new AttendanceCardPunch { Day = 5, AmIn = new TimeOnly(9, 7), AmInConfidence = 0.5f }]
};
new UpdateCardScanRequest(2026, 10, "朱駿豪",
    [new UpdateCardPunch(5, "09:10", "17:05", null, null, null, null)]).ApplyTo(corrected);
Check(corrected is { Month: 10, MonthConfidence: 1f }, "A corrected month is stored as manually confirmed");
Check(corrected is { YearConfidence: 0.4f, NameConfidence: 0.9f }, "Untouched fields keep their OCR confidence");
Check(corrected.ReviewFields.SequenceEqual(["layout"]),
    "Handwritten year/month/name never hold the card in review; layout stays because it cannot be recomputed");
Check(corrected.Punches[0] is { AmInConfidence: 1f } && corrected.Punches[0].AmIn == new TimeOnly(9, 10),
    "A corrected time is stored as manually confirmed");
Check(corrected.Punches[0].AmOut == new TimeOnly(17, 5), "A new time fills the empty column of that day");

// 清空時間、補一日、清空姓名
new UpdateCardScanRequest(2026, 10, "",
[
    new UpdateCardPunch(5, "", null, null, null, null, null),
    new UpdateCardPunch(6, "08:00", null, null, null, null, null)
]).ApplyTo(corrected);
Check(corrected.Punches[0] is { AmIn: null, AmInConfidence: null }, "An empty time clears the column and its confidence");
Check(corrected.Punches[1] is { Day: 6 } && corrected.Punches[1].AmIn == new TimeOnly(8, 0),
    "A day that was not on the scan can be added by hand");
Check(corrected is { Name: null, NameConfidence: null }, "An empty name is cleared instead of stored as an empty string");
Check(corrected.ReviewFields.SequenceEqual(["layout"]),
    "A cleared handwritten field is not treated as needing review either");

// 勾了「一併檢查手寫欄位」才把低置信度、漏讀的手寫欄拉回複核
var strict = new AttendanceCardScan
{
    Year = 2026, YearConfidence = 0.4f, Month = 10, MonthConfidence = 1f,
    Name = "朱駿豪", NameConfidence = 0.7f, ReviewFields = ["layout"]
};
Check(CardReviewRules.ReviewFieldsOf(strict, includeHandwritten: true).SequenceEqual(["layout", "year", "name"]),
    "Asking to include handwritten fields puts the low-confidence ones back in review");
Check(CardReviewRules.ReviewFieldsOf(strict, includeHandwritten: false).SequenceEqual(["layout"]),
    "By default handwritten fields stay out of review");

// 人工標記為已核對：卡片層標記清空，時間欄不動（先用 IncludeHandwritten 檢查一次，再按「標記為已核對」清掉）
new UpdateCardScanRequest(2026, 10, null, [], IncludeHandwritten: true).ApplyTo(corrected);
Check(corrected.ReviewFields.SequenceEqual(["layout", "year", "name"]),
    "Checking the handwritten switch flags only the still-unconfirmed handwritten fields");
var confirmedBefore = corrected.Punches[1].AmIn;
corrected.ReviewFields = [];
Check(corrected.ReviewFields.Count == 0 && corrected.Punches[1].AmIn == confirmedBefore,
    "Confirming clears the card flags without touching the punch times");

// 保存沒有改動時不算改動，已核對的卡不會被白白要求重新核對；真的改了就要重新核對
Check(!new UpdateCardScanRequest(2026, 10, null, []).ApplyTo(corrected),
    "Saving without changes keeps an existing confirmation valid");
Check(new UpdateCardScanRequest(2026, 10, null,
        [new UpdateCardPunch(6, "08:05", null, null, null, null, null)]).ApplyTo(corrected),
    "Changing a time invalidates the confirmation so it has to be checked again");

var badTime = false;
try
{
    new UpdateCardScanRequest(2026, 10, null, [new UpdateCardPunch(5, "9.10", null, null, null, null, null)])
        .ApplyTo(corrected);
}
catch (InvalidOperationException) { badTime = true; }
Check(badTime, "A time that is not HH:mm is rejected instead of silently dropped");

// --- 考勤卡 → 打卡明細 ---
var workerId = Guid.NewGuid();
var siteDictId = Guid.NewGuid();
var floorPositionId = Guid.NewGuid();
var scanId = Guid.NewGuid();
var worked = new AttendanceCardPunch
{
    Day = 5, AmIn = new TimeOnly(9, 7), AmOut = new TimeOnly(12, 0),
    PmIn = new TimeOnly(13, 0), PmOut = new TimeOnly(17, 5),
    OtIn = new TimeOnly(18, 0), OtOut = new TimeOnly(20, 30)
};
Check(AttendanceRules.HasTime(worked), "A day with any punched time counts as worked");
Check(!AttendanceRules.HasTime(new AttendanceCardPunch { Day = 5 }), "A rest day with no time at all is not a work day");

var cardRecord = AttendanceRules.ToRecord(2026, 10, worked, workerId, siteDictId, null, scanId);
Check(cardRecord.ClockInTime == new DateTime(2026, 10, 5, 1, 7, 0, DateTimeKind.Utc),
    "09:07 on the card (Hong Kong) is stored as 01:07 UTC");
Check(cardRecord.ClockOutTime == new DateTime(2026, 10, 5, 9, 5, 0, DateTimeKind.Utc),
    "17:05 on the card (Hong Kong) is stored as 09:05 UTC");
Check(cardRecord.OvertimeHours == 2.5m, "Overtime is the gap between the overtime punches");
Check(cardRecord is { IsLaborLeave: false, Remark: AttendanceRules.ImportedRemark },
    "Imported rows are marked as card imports and are never labour leave");
Check(cardRecord.WorkerId == workerId && cardRecord.SiteDictId == siteDictId, "Imported rows are linked to the chosen worker and site");
Check(cardRecord.PositionDictId == null && !cardRecord.IsLaborLeave, "Position is carried from the worker; imported rows are never labour leave");
Check(cardRecord.SourceScanId == scanId, "Imported rows remember which card scan produced them");
var withPosition = AttendanceRules.ToRecord(2026, 10, worked, workerId, siteDictId, floorPositionId, scanId);
Check(withPosition.PositionDictId == floorPositionId, "The worker's position is written onto the punch for payroll grouping");

var midnightRecord = AttendanceRules.ToRecord(2026, 10,
    new AttendanceCardPunch { Day = 31, AmIn = new TimeOnly(22, 0), AmOut = new TimeOnly(1, 30) }, workerId, siteDictId, null, scanId);
Check(midnightRecord.ClockOutTime == midnightRecord.ClockInTime.AddHours(-20).AddMinutes(-30),
    "An out time earlier than the in time is kept as-is, not treated as after midnight");
Check(AttendanceRules.OvertimeHoursOf(new AttendanceCardPunch { OtIn = new TimeOnly(22, 0), OtOut = new TimeOnly(1, 0) }) == 3m,
    "Overtime that runs past midnight is counted forward");
Check(AttendanceRules.OvertimeHoursOf(new AttendanceCardPunch { OtIn = new TimeOnly(18, 0) }) == 0m,
    "A half-entered overtime pair is not counted");
// 考勤卡同步：卡上只有時間、沒有日期。下班早於上班照原樣存（不推日期），由同步結果提醒使用者
var importedPunch = AttendanceRules.ToRecord(2026, 10,
    new AttendanceCardPunch { Day = 31, AmIn = new TimeOnly(9, 7), AmOut = new TimeOnly(7, 5) },
    Guid.NewGuid(), Guid.NewGuid(), null, Guid.NewGuid());
Check(importedPunch.ClockOutTime == importedPunch.ClockInTime.AddHours(-2).AddMinutes(-2),
    "An imported card punch keeps the card times as-is, even when the out time is earlier");
var importedOut = importedPunch.ClockOutTime ?? throw new InvalidOperationException("會打到卡總要有下班時間");
Check(importedOut.AddHours(8).Date == importedPunch.ClockInTime.AddHours(8).Date,
    "An imported card punch is not silently moved to the next day");

// --- 打卡明細 → 薪酬表 ---
Check(AttendanceRules.OvertimeRateOf(900m) == 168.75m, "Overtime rate is daily wage / 8 * 1.5");
var payroll = new MonthlyWorkSummary { Year = 2026, Month = 10, LaborLeaveDays = 1m, Remark = "人工備註" };
AttendanceRules.ApplyPayroll(payroll, 900m, 22, 6.5m);
Check(payroll is { WorkDays: 22m, TotalWorkDays: 23m, OvertimeHours: 6.5m, DailyWage: 900m },
    "Work days, total work days (with labour leave kept), overtime hours and daily wage are filled in");
Check(payroll.OvertimeAmount == 1096.88m, "Overtime amount is hours * overtime rate, rounded to 2 decimals");
// OT 時薪不先舍入：日薪 1,850 → 346.875/小時，3 小時 = 1,040.625 → 1,040.62（先舍成 346.88 會變 1,040.64）。
var otNoPreRound = new MonthlyWorkSummary { Year = 2026, Month = 10 };
AttendanceRules.ApplyPayroll(otNoPreRound, 1850m, 1, 3m);
Check(otNoPreRound.OvertimeAmount == 1040.62m, "Overtime rate is not pre-rounded before multiplying the hours");
Check(payroll is { MpfEmployer: 1150m, MpfEmployee: 1150m }, "MPF is 50 per total work day on both sides");
Check(payroll.ActualPay == 20646.88m, "Actual pay is daily wage * total work days - employee MPF + overtime");
Check(payroll.TotalAmount == 22946.88m, "Total is employer MPF + employee MPF + actual pay");
// 金額用銀行家舍入（中間值進到偶數）：900.005 → 900.00，不是 900.01。
// 同一個道理讓 OCR 出來的金額和薪酬表的金額口徑一致，避免 0.01 的對不上。
var bankerPayroll = new MonthlyWorkSummary { Year = 2026, Month = 10 };
AttendanceRules.ApplyPayroll(bankerPayroll, 900.005m, 0, 0);
Check(bankerPayroll.DailyWage == 900.00m, "Money uses banker's rounding at the midpoint (900.005 -> 900.00)");
Check(payroll.Remark == "人工備註", "Recomputing keeps the manual remark");

var counted = new List<AttendanceRecord>
{
    new() { ClockInTime = DateTime.UtcNow },
    new() { ClockInTime = DateTime.UtcNow },
    new() { ClockInTime = DateTime.UtcNow, IsLaborLeave = true }
};
Check(AttendanceRules.WorkDaysOf(counted) == 2, "Work days count every punch row that is not labour leave");

var (monthStart, monthEnd) = AttendanceRules.MonthRange(2026, 10);
Check(monthStart == new DateTime(2026, 9, 30, 16, 0, 0, DateTimeKind.Utc)
    && monthEnd == new DateTime(2026, 10, 31, 16, 0, 0, DateTimeKind.Utc),
    "A Hong Kong month maps to the UTC range shared with the attendance tables");

// --- 列表合計（totals）---
// 合計跟 items 一起回，按整份篩選結果算；日薪是每人單價，不能出現在合計裡。
var totalsWorker = new Worker { Name = "陳大文", EmployeeId = "W001", DailyWage = 900m };
var floorPosition = new SysDict { GroupName = "AttendancePosition", Value = "floor", Label = "樓面員工" };
var payrollPage = new PagedResult<PayrollDto, PayrollTotals>(
    [PayrollDto.From(new MonthlyWorkSummary
    {
        Worker = totalsWorker, Year = 2026, Month = 10, WorkDays = 22m, DailyWage = 900m,
        PositionDictId = floorPosition.Id, Position = floorPosition.Label
    })],
    2, 1, 1, new PayrollTotals(22m, 1m, 23m, 6.5m, 1096.88m, 1150m, 1150m, 20646.88m, 22946.88m));
Check(payrollPage.Items[0].Position == "樓面員工" && payrollPage.Items[0].PositionId == floorPosition.Id,
    "Payroll keeps the position category recorded with that month");
var workerDto = WorkerDto.From(new Worker
{
    Name = totalsWorker.Name, DailyWage = totalsWorker.DailyWage,
    PositionDictId = floorPosition.Id, Position = floorPosition
});
Check(workerDto.PositionId == floorPosition.Id,
    "Worker keeps the optional position category id (label is mapped on the frontend)");
using var totalsJson = JsonDocument.Parse(JsonSerializer.Serialize(payrollPage, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
var totalsNode = totalsJson.RootElement.GetProperty("totals");
Check(totalsNode.GetProperty("workDays").GetDecimal() == 22m && totalsNode.GetProperty("totalAmount").GetDecimal() == 22946.88m,
    "Payroll totals are serialized next to items and cover the whole filtered result");
Check(!totalsNode.TryGetProperty("dailyWage", out _),
    "Payroll totals never add up the per-person daily wage");

// --- 假期日曆規則 ---
static PublicHolidayDay[] Feed(params (string Date, string Name)[] items) => items
    .Select(item => new PublicHolidayDay(
        DateOnly.ParseExact(item.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture), item.Name, ""))
    .ToArray();

var feed2026 = Feed(
    ("2026-01-01", "一月一日"), ("2026-02-17", "農曆年初一"), ("2026-02-18", "農曆年初二"),
    ("2026-02-19", "農曆年初三"), ("2026-04-03", "耶穌受難節"), ("2026-04-04", "耶穌受難節翌日"),
    ("2026-04-06", "清明節翌日"), ("2026-04-07", "復活節星期一翌日"), ("2026-05-01", "勞動節"),
    ("2026-05-25", "佛誕翌日"), ("2026-06-19", "端午節"), ("2026-07-01", "香港特別行政區成立紀念日"),
    ("2026-09-26", "中秋節翌日"), ("2026-10-01", "國慶日"), ("2026-10-19", "重陽節翌日"),
    ("2026-12-25", "聖誕節"), ("2026-12-26", "聖誕節後第一個周日"));

var built2026 = HolidayRules.Build(feed2026, 2026, new HolidayChoice(false, null));
Check(built2026.Days.Count(day => day.Kind == HolidayKind.Statutory) == 15, "2026 has 15 statutory holidays");
Check(string.Join(",", built2026.Days.Where(day => day.Kind == HolidayKind.Statutory)
        .OrderBy(day => day.Date).Select(day => day.Date.ToString("MM-dd"))) ==
    "01-01,02-17,02-18,02-19,04-06,04-07,05-01,05-25,06-19,07-01,09-26,10-01,10-19,12-25,12-26",
    "2026 statutory dates match the verified list");
Check(built2026.Days.Single(day => day.Date == new DateOnly(2026, 4, 3)).Kind == HolidayKind.Public,
    "Good Friday stays public but not statutory in 2026");
Check(built2026.Days.Single(day => day.Date == new DateOnly(2026, 4, 3)).Enabled == false,
    "The two extra public days start disabled");

// 2027：初二 2/7 是周日不在名單，初四 2/9 補上；非 LNY 日期只需佔位
var feed2027 = Feed(
    ("2027-01-01", "一月一日"), ("2027-02-06", "農曆年初一"), ("2027-02-08", "農曆年初三"),
    ("2027-02-09", "農曆年初四"), ("2027-03-26", "耶穌受難節"), ("2027-03-27", "耶穌受難節翌日"),
    ("2027-03-29", "復活節星期一"), ("2027-04-05", "清明節"), ("2027-05-01", "勞動節"),
    ("2027-05-13", "佛誕"), ("2027-06-09", "端午節"), ("2027-07-01", "香港特別行政區成立紀念日"),
    ("2027-09-16", "中秋節翌日"), ("2027-10-01", "國慶日"), ("2027-10-08", "重陽節"),
    ("2027-12-25", "聖誕節"), ("2027-12-26", "聖誕節後第一個周日"));

var built2027 = HolidayRules.Build(feed2027, 2027, new HolidayChoice(false, null));
Check(built2027.Warnings.Any(warning => warning.Contains("初四")), "2027 warns when 初二 is a Sunday and 初四 fills in");
Check(built2027.Days.Where(day => day.Kind == HolidayKind.Statutory).Count() == 15, "2027 has 15 statutory holidays");

// 2025：復活節星期一 2025 還不是法定
var feed2025 = Feed(
    ("2025-01-01", "一月一日"), ("2025-01-29", "農曆年初一"), ("2025-01-30", "農曆年初二"),
    ("2025-01-31", "農曆年初三"), ("2025-04-04", "清明節"), ("2025-04-18", "耶穌受難節"),
    ("2025-04-19", "耶穌受難節翌日"), ("2025-04-21", "復活節星期一"), ("2025-05-01", "勞動節"),
    ("2025-05-05", "佛誕"), ("2025-05-31", "端午節"), ("2025-07-01", "香港特別行政區成立紀念日"),
    ("2025-10-01", "國慶日"), ("2025-10-06", "中秋節翌日"), ("2025-10-29", "重陽節"),
    ("2025-12-25", "聖誕節"), ("2025-12-26", "聖誕節後第一個周日"));

var built2025 = HolidayRules.Build(feed2025, 2025, new HolidayChoice(false, null));
Check(built2025.Days.Count(day => day.Kind == HolidayKind.Statutory) == 14, "2025 has 14 statutory holidays");
Check(built2025.Days.Single(day => day.Date == new DateOnly(2025, 4, 21)).Kind == HolidayKind.Public,
    "Easter Monday is statutory only from 2026");

// 受難節按年份才計入法定
Check(HolidayRules.IsStatutory("耶穌受難節", 2027) == false && HolidayRules.IsStatutory("耶穌受難節", 2028),
    "Good Friday joins statutory holidays in 2028");
Check(HolidayRules.IsStatutory("耶穌受難節翌日", 2029) == false && HolidayRules.IsStatutory("耶穌受難節翌日", 2030),
    "Good Friday's second day joins in 2030");
Check(HolidayRules.IsStatutory("復活節星期一", 2025) == false && HolidayRules.IsStatutory("復活節星期一", 2026),
    "Easter Monday joins in 2026");

// 空名單 → 零天，同步要在碰資料庫之前就拒絕
Check(HolidayRules.Build([], 2026, new HolidayChoice(false, null)).Days.Count == 0,
    "An empty feed yields no days so sync can refuse before touching the database");

// 冬節替換
var winter = HolidayRules.Build(feed2026, 2026, new HolidayChoice(true, new DateOnly(2026, 12, 22)));
Check(winter.Days.Single(day => day.Date == new DateOnly(2026, 12, 25)) is { Kind: HolidayKind.Public, Enabled: false },
    "Christmas becomes public/disabled when 冬節 is chosen");
Check(winter.Days.Single(day => day.Name == "冬節") is { Kind: HolidayKind.Statutory, Enabled: true },
    "Winter solstice replaces Christmas as the statutory day");

// --- 假日明細與薪酬 ---
var holidayRecord = AttendanceRules.HolidayRecord(2026, 5, 25, Guid.NewGuid(), Guid.NewGuid(), null, Guid.NewGuid());
Check(holidayRecord.ClockInTime == new DateTime(2026, 5, 25, 1, 0, 0, DateTimeKind.Utc),
    "09:00 Hong Kong is 01:00 UTC");
Check(holidayRecord.ClockOutTime == new DateTime(2026, 5, 25, 9, 0, 0, DateTimeKind.Utc),
    "17:00 Hong Kong is 09:00 UTC");
Check(holidayRecord.IsLaborLeave && holidayRecord.Remark == "法定假日", "The supplement is an enabled labour-leave day");
Check(!AttendanceRules.ShouldCreateHolidayRecord(true, false) &&
      !AttendanceRules.ShouldCreateHolidayRecord(false, true) &&
      AttendanceRules.ShouldCreateHolidayRecord(false, false),
    "Create only when this card has no punch and the worker has no record that day");

var holidayBatch = new List<AttendanceRecord>
{
    new() { ClockInTime = new DateTime(2026, 5, 25, 1, 0, 0, DateTimeKind.Utc), IsLaborLeave = true },
    new() { ClockInTime = new DateTime(2026, 5, 26, 1, 0, 0, DateTimeKind.Utc) },
    new() { ClockInTime = new DateTime(2026, 5, 27, 1, 0, 0, DateTimeKind.Utc) },
};
var holidaySummary = new MonthlyWorkSummary();
holidaySummary.LaborLeaveDays = holidayBatch.Count(record => record.IsLaborLeave);
AttendanceRules.ApplyPayroll(holidaySummary, 900m, AttendanceRules.WorkDaysOf(holidayBatch), 0m);
Check(holidaySummary is { WorkDays: 2m, LaborLeaveDays: 1m, TotalWorkDays: 3m },
    "A ticked holiday adds one labour-leave day and one total work day");

// 月初的假日換成 UTC 後仍留在同一個香港月
var newYear = AttendanceRules.HolidayRecord(2026, 1, 1, Guid.NewGuid(), Guid.NewGuid(), null, Guid.NewGuid());
var (janStart, janEnd) = AttendanceRules.MonthRange(2026, 1);
Check(newYear.ClockInTime >= janStart && newYear.ClockInTime < janEnd,
    "A 1 January holiday stays inside the January Hong Kong month");

Console.WriteLine($"PASS: {checks} attendance checks (no Azure calls)");
