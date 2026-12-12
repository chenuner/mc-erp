using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using MC.Erp.Features.Accounting.Endpoints;
using MC.Erp.Features.Accounting.Services;
using Microsoft.Extensions.Configuration;
using Npgsql;

internal static class IntegrationChecks
{
    public static async Task RunAsync()
    {
        var backend = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../backend"));
        var configuration = new ConfigurationBuilder().AddJsonFile(Path.Combine(backend, "appsettings.json"))
            .AddJsonFile(Path.Combine(backend, "appsettings.Development.json"), true).AddEnvironmentVariables().Build();
        var connectionString = configuration.GetConnectionString("Default") ?? throw new InvalidOperationException("Database configuration missing");
        var databaseName = $"mc_erp_accounting_check_{Guid.NewGuid():N}";
        var temporaryRoot = Path.Combine(Path.GetTempPath(), databaseName);
        Directory.CreateDirectory(temporaryRoot);
        await using var adminConnection = new NpgsqlConnection(connectionString);
        await adminConnection.OpenAsync();
        await using (var create = new NpgsqlCommand($"CREATE DATABASE {databaseName}", adminConnection)) await create.ExecuteNonQueryAsync();
        var isolatedConnection = new NpgsqlConnectionStringBuilder(connectionString) { Database = databaseName }.ConnectionString;
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        var start = new ProcessStartInfo("dotnet") { WorkingDirectory = backend, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add(Path.Combine(backend, "bin/Release/net10.0/MC.Erp.dll"));
        start.ArgumentList.Add("--urls");
        start.ArgumentList.Add($"http://127.0.0.1:{port}");
        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Development";
        start.Environment["ConnectionStrings__Default"] = isolatedConnection;
        start.Environment["Storage__RootPath"] = temporaryRoot;
        start.Environment["AZURE_DOC_KEY"] = "";
        start.Environment["AZURE_DOC_ENDPOINT"] = "";
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Cannot start backend");
        var standardOutput = process.StandardOutput.ReadToEndAsync();
        var standardError = process.StandardError.ReadToEndAsync();
        var count = 0;
        void Check(bool condition, string name)
        {
            if (!condition) throw new InvalidOperationException($"API check failed: {name}");
            count++;
        }
        using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}/api/"), Timeout = TimeSpan.FromSeconds(30) };
        try
        {
            var ready = false;
            for (var attempt = 0; attempt < 60; attempt++)
            {
                if (process.HasExited) throw new InvalidOperationException($"Backend exited: {await standardError}");
                try { using var health = await client.GetAsync("../health"); ready = health.IsSuccessStatusCode; }
                catch (HttpRequestException) { }
                if (ready) break;
                await Task.Delay(500);
            }
            Check(ready, "startup and migrations");
            using (var denied = await client.GetAsync("accounting/receipts")) Check(denied.StatusCode == HttpStatusCode.Unauthorized, "anonymous rejected");
            using var login = await client.PostAsJsonAsync("identity/login", new { username = "admin", password = "Admin@123" });
            login.EnsureSuccessStatusCode();
            var auth = await login.Content.ReadFromJsonAsync<JsonElement>();
            var token = auth.GetProperty("token").GetString()!;
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

            async Task<JsonElement> Get(string path)
            {
                using var response = await client.GetAsync(path);
                response.EnsureSuccessStatusCode();
                return await response.Content.ReadFromJsonAsync<JsonElement>();
            }
            async Task<JsonElement> Post(string path, object data)
            {
                using var response = await client.PostAsJsonAsync(path, data);
                if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"POST {path}: {response.StatusCode} {await response.Content.ReadAsStringAsync()}");
                return await response.Content.ReadFromJsonAsync<JsonElement>();
            }
            // 直接種一筆本地匯率，讓折算不依賴外網（Frankfurter 沒 SLA，測試不能靠它）
            async Task SeedRateAsync(string currency, DateOnly date, decimal rateToHkd)
            {
                await using var seed = new NpgsqlConnection(isolatedConnection);
                await seed.OpenAsync();
                await using var command = new NpgsqlCommand(
                    """
                    INSERT INTO sys_exchange_rates ("Id", "CurrencyCode", "RateDate", "RateToHkd", "Source", "FetchedAt")
                    VALUES (@id, @currency, @date, @rate, 'ECB', now())
                    ON CONFLICT ("CurrencyCode", "RateDate") DO NOTHING
                    """, seed);
                command.Parameters.AddWithValue("id", Guid.NewGuid());
                command.Parameters.AddWithValue("currency", currency);
                command.Parameters.AddWithValue("date", date);
                command.Parameters.AddWithValue("rate", rateToHkd);
                await command.ExecuteNonQueryAsync();
            }
            var status = await Get("accounting/status");
            Check(!status.GetProperty("ocrConfigured").GetBoolean(), "unconfigured OCR state");
            var categories = await Get("system/dicts/group/Accounting");
            Check(categories.GetArrayLength() == 7, "new database category seed");
            var materialId = categories.EnumerateArray().Single(dict => dict.GetProperty("value").GetString() == "materials").GetProperty("id").GetGuid();
            var pendingId = categories.EnumerateArray().Single(dict => dict.GetProperty("value").GetString() == "pending").GetProperty("id").GetGuid();
            var temporaryCategory = await Post("system/dicts", new { groupName = "Accounting", label = "Temporary" });
            using (var deleteTemporary = await client.DeleteAsync($"system/dicts/{temporaryCategory.GetProperty("id").GetGuid()}"))
                Check(deleteTemporary.StatusCode == HttpStatusCode.NoContent, "unreferenced Accounting category can be deleted");
            var documents = await Get("system/dicts/group/AccountingDocumentType");
            var documentId = documents[0].GetProperty("id").GetGuid();
            var secondDocumentId = documents[1].GetProperty("id").GetGuid();

            var customGroup = await Post("system/dict-groups", new { name = "Check Group" });
            var customGroupId = customGroup.GetProperty("id").GetGuid();
            var customGroupCode = customGroup.GetProperty("code").GetString()!;
            var dictOne = await Post("system/dicts", new { groupName = customGroupCode, label = "First" });
            var dictTwo = await Post("system/dicts", new { groupName = customGroupCode, label = "Second" });
            var dictOneId = dictOne.GetProperty("id").GetGuid();
            var dictTwoId = dictTwo.GetProperty("id").GetGuid();
            Check(dictOne.GetProperty("value").GetString() == "1" && dictTwo.GetProperty("value").GetString() == "2", "dict values auto-numbered");
            using (var reorder = await client.PutAsJsonAsync("system/dicts/reorder", new { groupName = customGroupCode, ids = new[] { dictTwoId, dictOneId } }))
            {
                Check(reorder.StatusCode == HttpStatusCode.OK, "reorder accepted");
                var reordered = await Get($"system/dicts/group/{customGroupCode}");
                Check(reordered[0].GetProperty("id").GetGuid() == dictTwoId, "reorder persisted");
            }
            using (var invalidReorder = await client.PutAsJsonAsync("system/dicts/reorder", new { groupName = customGroupCode, ids = new[] { dictOneId } }))
                Check(invalidReorder.StatusCode == HttpStatusCode.BadRequest, "incomplete reorder rejected");
            var groups = await Get("system/dict-groups");
            Check(groups.EnumerateArray().Any(group => group.GetProperty("code").GetString() == customGroupCode
                && group.GetProperty("itemCount").GetInt32() == 2), "group item counts");
            using (var duplicateValue = await client.PostAsJsonAsync("system/dicts", new { groupName = customGroupCode, label = "Duplicate", value = "1" }))
                Check(duplicateValue.StatusCode == HttpStatusCode.BadRequest, "duplicate dict value rejected");
            using (var deleteFilledGroup = await client.DeleteAsync($"system/dict-groups/{customGroupId}"))
                Check(deleteFilledGroup.StatusCode == HttpStatusCode.BadRequest, "filled group cannot be deleted");
            using (var lockSystemValue = await client.PutAsJsonAsync($"system/dicts/{pendingId}", new { value = "changed" }))
                Check(lockSystemValue.StatusCode == HttpStatusCode.BadRequest, "system group dict value locked");
            var systemGroup = groups.EnumerateArray().Single(group => group.GetProperty("code").GetString() == "Accounting");
            using (var deleteSystemGroup = await client.DeleteAsync($"system/dict-groups/{systemGroup.GetProperty("id").GetGuid()}"))
                Check(deleteSystemGroup.StatusCode == HttpStatusCode.BadRequest, "system group cannot be deleted");
            var categoryA = (await Post("system/dicts", new { groupName = "AccountingSiteCategory", label = "Export A", value = "a", enabled = true })).GetProperty("id").GetGuid();
            var categoryB = (await Post("system/dicts", new { groupName = "AccountingSiteCategory", label = "Export B", value = "b", enabled = true })).GetProperty("id").GetGuid();
            var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jWZkAAAAASUVORK5CYII=");
            async Task<ReceiptResponse> Create(Guid document)
            {
                using var response = await client.PostAsJsonAsync("accounting/receipts", new { documentTypeDictId = document });
                if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"Create: {response.StatusCode} {await response.Content.ReadAsStringAsync()}");
                return (await response.Content.ReadFromJsonAsync<ReceiptResponse>())!;
            }
            async Task<ReceiptResponse> Attach(Guid receiptId, byte[] bytes)
            {
                using var form = new MultipartFormDataContent();
                var image = new ByteArrayContent(bytes);
                image.Headers.ContentType = new MediaTypeHeaderValue("image/png");
                form.Add(image, "file", "same.png");
                using var response = await client.PostAsync($"accounting/receipts/{receiptId}/image", form);
                if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"Attach: {response.StatusCode} {await response.Content.ReadAsStringAsync()}");
                return (await response.Content.ReadFromJsonAsync<ReceiptResponse>())!;
            }
            async Task<ReceiptResponse> Upload(Guid document, byte[] bytes) => await Attach((await Create(document)).Id, bytes);

            // 手動錄入：沒有原圖也可以先建票據
            var manual = await Create(documentId);
            Check(manual.FileItemId == null && manual.FileName == null, "manual receipt has no image");
            Check(manual.Type == pendingId, "manual receipt starts as pending category");
            Check(manual.OcrStatus == "NotStarted", "manual receipt starts without OCR");
            using (var invalidForm = new MultipartFormDataContent())
            {
                invalidForm.Add(new ByteArrayContent([1, 2, 3]), "file", "bad.png");
                using var invalidImage = await client.PostAsync($"accounting/receipts/{manual.Id}/image", invalidForm);
                Check(invalidImage.StatusCode == HttpStatusCode.BadRequest, "invalid image signature rejected");
            }
            using (var oversizedForm = new MultipartFormDataContent())
            {
                oversizedForm.Add(new ByteArrayContent(new byte[4 * 1024 * 1024 + 1]), "file", "large.png");
                using var oversizedImage = await client.PostAsync($"accounting/receipts/{manual.Id}/image", oversizedForm);
                Check(oversizedImage.StatusCode == HttpStatusCode.BadRequest, "oversized image rejected");
            }
            using (var stillNoImage = await client.GetAsync($"accounting/receipts/{manual.Id}"))
            {
                var unchanged = (await stillNoImage.Content.ReadFromJsonAsync<ReceiptResponse>())!;
                Check(unchanged.FileItemId == null, "rejected image leaves receipt unchanged");
            }
            using (var noImageRecognize = await client.PostAsync($"accounting/receipts/{manual.Id}/recognize", null))
            {
                Check(noImageRecognize.StatusCode == HttpStatusCode.BadRequest, "OCR without original rejected");
                Check((await noImageRecognize.Content.ReadAsStringAsync()).Contains("原圖"), "OCR without original explains missing image");
            }
            using (var noImageDownload = await client.GetAsync($"accounting/receipts/{manual.Id}/image"))
                Check(noImageDownload.StatusCode == HttpStatusCode.NotFound, "missing original returns 404");

            var first = await Upload(documentId, png);
            var second = await Upload(secondDocumentId, png);
            Check(first.Md5 == Convert.ToHexStringLower(MD5.HashData(png)) && second.Md5 == first.Md5,
                "MD5 is recorded and identical uploads share it");
            // 按 MD5 去重：兩筆記錄各有一行元數據，但磁盤上只有一份文件
            await using (var dedupe = new NpgsqlConnection(isolatedConnection))
            {
                await dedupe.OpenAsync();
                await using var distinctStoredNames = new NpgsqlCommand(
                    """SELECT count(DISTINCT "StoredName") FROM storage_files WHERE "Id" IN (@first, @second)""", dedupe);
                distinctStoredNames.Parameters.AddWithValue("first", first.FileItemId!.Value);
                distinctStoredNames.Parameters.AddWithValue("second", second.FileItemId!.Value);
                Check(Convert.ToInt64(await distinctStoredNames.ExecuteScalarAsync()) == 1L,
                    "identical content is written to disk once");
            }
            Check(first.Amount == null && first.ReceiptDate == null, "new receipt has no date or amount");
            using (var missing = await client.PostAsync($"accounting/receipts/{first.Id}/recognize", null)) Check(missing.StatusCode == HttpStatusCode.BadRequest, "OCR unavailable preserves draft");
            using (var image = await client.GetAsync($"accounting/receipts/{first.Id}/image")) Check((await image.Content.ReadAsByteArrayAsync()).SequenceEqual(png), "original retained");
            var previousOriginal = second.FileItemId;
            second = await Attach(second.Id, png);
            Check(second.FileItemId != previousOriginal, "image replacement rewrites original");
            using (var replacedImage = await client.GetAsync($"accounting/receipts/{second.Id}/image"))
                Check((await replacedImage.Content.ReadAsByteArrayAsync()).SequenceEqual(png), "replacement image served");
            using (var removedOriginal = await client.GetAsync($"storage/files/{previousOriginal}/download"))
                Check(removedOriginal.StatusCode == HttpStatusCode.NotFound, "replaced original removed");

            async Task<ReceiptResponse> Save(ReceiptResponse receipt, Guid category, DateOnly date)
            {
                var request = new UpdateReceiptRequest(receipt.Version, receipt.DocumentTypeDictId,
                    materialId, category, date, 110m, "HKD", "Supplier", "INV-1", null);
                using var response = await client.PutAsJsonAsync($"accounting/receipts/{receipt.Id}", request);
                if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"Save: {response.StatusCode} {await response.Content.ReadAsStringAsync()}");
                return (await response.Content.ReadFromJsonAsync<ReceiptResponse>())!;
            }
            var staleVersion = first.Version;
            first = await Save(first, categoryB, new DateOnly(2026, 1, 1));
            second = await Save(second, categoryA, new DateOnly(2026, 12, 31));
            manual = await Save(manual, categoryB, new DateOnly(2026, 6, 1));
            Check(manual.FileItemId == null && manual.Type == materialId, "manual receipt saves category without image");
            using (var staleSave = await client.PutAsJsonAsync($"accounting/receipts/{first.Id}",
                new UpdateReceiptRequest(staleVersion, documentId, materialId, categoryB, new DateOnly(2026, 1, 1), 1m, "HKD", null, null, null)))
                Check(staleSave.StatusCode == HttpStatusCode.Conflict, "stale edit rejected");
            var filtered = await Get($"accounting/receipts?start=2026-01-01&end=2026-01-01&type={materialId}");
            Check(filtered.GetProperty("total").GetInt32() == 1, "inclusive date and category filtering");
            filtered = await Get($"accounting/receipts?siteCategoryDictId={categoryB}");
            Check(filtered.GetProperty("total").GetInt32() == 2
                && filtered.GetProperty("items").EnumerateArray().All(item => item.GetProperty("siteCategoryDictId").GetGuid() == categoryB),
                "site category filtering");
            filtered = await Get($"accounting/receipts?documentTypeDictId={secondDocumentId}");
            Check(filtered.GetProperty("total").GetInt32() == 1, "document type filtering");
            filtered = await Get("accounting/receipts?start=2026-01-01&end=2026-12-31&pageSize=1");
            Check(filtered.GetProperty("total").GetInt32() == 3 && filtered.GetProperty("items").GetArrayLength() == 1, "list pagination and image-free receipt listed");
            Check(!filtered.GetProperty("items").EnumerateArray().Any(item =>
                    item.TryGetProperty("ocrText", out _) || item.TryGetProperty("ocrResult", out _)),
                "list response omits OCR text and suggestion");
            using (var detailJson = await client.GetAsync($"accounting/receipts/{first.Id}"))
                Check((await detailJson.Content.ReadAsStringAsync()).Contains("\"ocrText\"", StringComparison.Ordinal),
                    "detail response still carries OCR text");
            // 合計按整份篩選結果算，pageSize=1 時仍然是 3 張的合計
            var totals = filtered.GetProperty("totals");
            var allHkd = totals.GetProperty("amounts").EnumerateArray().Single();
            Check(allHkd.GetProperty("currencyCode").GetString() == "HKD" && allHkd.GetProperty("count").GetInt32() == 3
                && allHkd.GetProperty("amount").GetDecimal() == 330m && totals.GetProperty("missingAmount").GetInt32() == 0,
                "totals cover the whole filtered result, not the current page");
            // 換一種幣種後合計分幣種列出，HKD 和 USD 不會加在一起
            // （先種一筆 USD 匯率，讓折算走本地表，整合檢查不依賴外網）
            await SeedRateAsync("USD", new DateOnly(2026, 6, 1), 7.8m);
            using (var usd = await client.PutAsJsonAsync($"accounting/receipts/{manual.Id}",
                new UpdateReceiptRequest(manual.Version, manual.DocumentTypeDictId, materialId, categoryB,
                    new DateOnly(2026, 6, 1), 110m, "USD", "Supplier", "INV-1", null)))
            {
                Check(usd.StatusCode == HttpStatusCode.OK, "receipt currency changed");
                manual = (await usd.Content.ReadFromJsonAsync<ReceiptResponse>())!;
            }
            // 保存票據時就折算：110 USD × 7.8 = 858.00 HKD，匯率與匯率日一起存下來
            Check(manual.HkdAmount == 858.00m && manual.ExchangeRate == 7.8m
                && manual.ExchangeRateDate == new DateOnly(2026, 6, 1), "saving a foreign receipt converts to HKD");
            var currencyTotals = (await Get("accounting/receipts?start=2026-01-01&end=2026-12-31"))
                .GetProperty("totals").GetProperty("amounts").EnumerateArray().ToList();
            Check(currencyTotals.Count == 2
                && currencyTotals.Single(item => item.GetProperty("currencyCode").GetString() == "HKD").GetProperty("amount").GetDecimal() == 220m
                && currencyTotals.Single(item => item.GetProperty("currencyCode").GetString() == "USD").GetProperty("amount").GetDecimal() == 110m,
                "amount totals are kept per currency");
            await using (var zipStream = await client.GetStreamAsync("accounting/receipts/export?start=2026-01-01&end=2026-12-31"))
            using (var archive = new ZipArchive(zipStream, ZipArchiveMode.Read))
            {
                Check(archive.Entries.Count == 2, "ZIP exports only receipts with originals, beyond current page");
                foreach (var entry in archive.Entries)
                {
                    await using var content = entry.Open();
                    using var bytes = new MemoryStream();
                    await content.CopyToAsync(bytes);
                    Check(bytes.ToArray().SequenceEqual(png), "ZIP original bytes unchanged");
                }
            }
            using (var deleted = await client.DeleteAsync($"storage/files/{first.FileItemId!.Value}")) Check(deleted.StatusCode == HttpStatusCode.BadRequest, "linked original cannot be deleted");
            using (var deleted = await client.DeleteAsync($"system/dicts/{materialId}")) Check(deleted.StatusCode == HttpStatusCode.Conflict, "referenced category cannot be deleted");
            using (var invalid = await client.GetAsync("accounting/receipts?start=2026-12-31&end=2026-01-01")) Check(invalid.StatusCode == HttpStatusCode.BadRequest, "invalid date range rejected");
            using (var empty = await client.GetAsync("accounting/receipts/export?start=2025-01-01&end=2025-12-31")) Check(empty.StatusCode == HttpStatusCode.NotFound, "empty ZIP explicitly rejected");
            await using (var database = new NpgsqlConnection(isolatedConnection))
            {
                await database.OpenAsync();
                await using var clearMd5 = new NpgsqlCommand("UPDATE storage_files SET \"Md5\" = NULL WHERE \"Id\" = @id", database);
                clearMd5.Parameters.AddWithValue("id", second.FileItemId!.Value);
                await clearMd5.ExecuteNonQueryAsync();
            }
            await using (var noMd5 = await client.GetStreamAsync($"accounting/receipts/export?siteCategoryDictId={categoryA}"))
            using (var archive = new ZipArchive(noMd5, ZipArchiveMode.Read)) Check(archive.Entries.Count == 1, "historical null MD5 still exports");
            first = await client.GetFromJsonAsync<ReceiptResponse>($"accounting/receipts/{first.Id}") ?? throw new InvalidOperationException();
            first = await Save(first, categoryB, new DateOnly(2026, 1, 1));
            Check(first.Amount == 110m && first.CurrencyCode == "HKD", "saved receipt keeps amount and currency");

            // ---- 工作台支出統計（儀表盤）----
            // 2026-12 早就有一張(second：材料、地盤A、12-31、110 HKD)。這裡再種：
            // 2026-12-03 地盤B 100 HKD；2026-09/10 三張與一張「金額填了但沒幣種」；
            // 待補匯率那張用 ZWL（ECB 沒有這個幣別，打不通外網時也不會被補上），測試不依賴外網。
            async Task<ReceiptResponse> SeedReceiptAsync(Guid category, Guid? site, DateOnly date,
                decimal? amount, string? currency, Guid document = default)
            {
                // 建票據的請求不收日期／金額（參數只為下面保存那一步準備），這裡只負責建
                using var created = await client.PostAsJsonAsync("accounting/receipts", new { documentTypeDictId = document == default ? documentId : document });
                if (!created.IsSuccessStatusCode) throw new InvalidOperationException($"Seed create: {created.StatusCode} {await created.Content.ReadAsStringAsync()}");
                var draft = (await created.Content.ReadFromJsonAsync<ReceiptResponse>())!;
                using var saved = await client.PutAsJsonAsync($"accounting/receipts/{draft.Id}",
                    new UpdateReceiptRequest(draft.Version, draft.DocumentTypeDictId, category, site, date, amount, currency, null, null, null));
                if (!saved.IsSuccessStatusCode) throw new InvalidOperationException($"Seed save: {saved.StatusCode} {await saved.Content.ReadAsStringAsync()}");
                return (await saved.Content.ReadFromJsonAsync<ReceiptResponse>())!;
            }
            await SeedReceiptAsync(materialId, categoryB, new DateOnly(2026, 12, 3), 100m, "HKD");
            await SeedReceiptAsync(materialId, categoryA, new DateOnly(2026, 10, 20), 50m, "HKD");
            await SeedReceiptAsync(materialId, categoryA, new DateOnly(2026, 9, 15), 30m, "HKD");
            var pendingRate = await SeedReceiptAsync(materialId, categoryA, new DateOnly(2026, 10, 5), 77m, "ZWL");
            Check(pendingRate.HkdAmount == null && pendingRate.Amount == 77m, "currency without an ECB quote stays pending");
            var noCurrency = await SeedReceiptAsync(materialId, categoryA, new DateOnly(2026, 10, 4), 5m, null);
            Check(noCurrency.HkdAmount == null, "amount without currency is not converted");

            var stats = await Get("accounting/stats/spending?month=2026-12");
            Check(stats.GetProperty("month").GetString() == "2026-12"
                && stats.GetProperty("monthStart").GetString() == "2026-12-01"
                && stats.GetProperty("monthEnd").GetString() == "2026-12-31", "stats echoes month and range");
            // 本月：second 110(地盤A) + 12-03 100(地盤B)。待補匯率那張在 10 月，只驗它不進分類金額
            Check(stats.GetProperty("totalHkd").GetDecimal() == 210.00m, "stats month total");
            Check(stats.GetProperty("receiptCount").GetInt32() == 2, "stats receipt count");
            Check(stats.GetProperty("pendingRateCount").GetInt32() == 0, "stats pending rate count");
            // 2026-11 一張票據都沒有：上月合計要回 null，前端才能顯示「—」而不是 +100%
            Check(stats.GetProperty("previousMonthTotalHkd").ValueKind == JsonValueKind.Null, "stats previous month null when empty");
            var statsDaily = stats.GetProperty("daily");
            Check(statsDaily.GetArrayLength() == 31, "stats daily fills whole month");
            Check(statsDaily[2].GetProperty("date").GetString() == "2026-12-03"
                && statsDaily[2].GetProperty("totalHkd").GetDecimal() == 100.00m
                && statsDaily[2].GetProperty("count").GetInt32() == 1, "stats daily groups by date");
            Check(statsDaily[0].GetProperty("totalHkd").GetDecimal() == 0m
                && statsDaily[30].GetProperty("totalHkd").GetDecimal() == 110.00m, "stats daily zero-fills");
            var statsTrend = stats.GetProperty("monthlyTrend");
            Check(statsTrend.GetArrayLength() == 12
                && statsTrend[0].GetProperty("month").GetString() == "2026-01"
                && statsTrend[11].GetProperty("month").GetString() == "2026-12", "stats trend spans 12 months");
            Check(statsTrend.EnumerateArray().First(item => item.GetProperty("month").GetString() == "2026-09")
                    .GetProperty("totalHkd").GetDecimal() == 30.00m
                && statsTrend.EnumerateArray().First(item => item.GetProperty("month").GetString() == "2026-10")
                    .GetProperty("totalHkd").GetDecimal() == 50.00m, "stats trend monthly totals");
            var statsCategories = stats.GetProperty("categories");
            Check(statsCategories.GetArrayLength() == 1 && statsCategories[0].GetProperty("name").GetString() == "材料"
                && statsCategories[0].GetProperty("totalHkd").GetDecimal() == 210.00m
                && statsCategories[0].GetProperty("count").GetInt32() == 2
                && statsCategories[0].GetProperty("share").GetDecimal() == 1.0m, "stats categories desc with share");
            var statsSites = stats.GetProperty("sites");
            Check(statsSites.GetArrayLength() == 2
                && statsSites[0].GetProperty("name").GetString() == "Export A"
                && statsSites[0].GetProperty("totalHkd").GetDecimal() == 110.00m
                && statsSites[1].GetProperty("name").GetString() == "Export B"
                && statsSites[1].GetProperty("totalHkd").GetDecimal() == 100.00m, "stats sites sorted desc");
            // 待補匯率的口徑：10 月那張 ZWL 有金額、有幣種、沒有港元金額，要算進待補
            var pendingMonth = await Get("accounting/stats/spending?month=2026-10");
            Check(pendingMonth.GetProperty("totalHkd").GetDecimal() == 50.00m
                && pendingMonth.GetProperty("receiptCount").GetInt32() == 3
                && pendingMonth.GetProperty("pendingRateCount").GetInt32() == 1
                && pendingMonth.GetProperty("categories").GetArrayLength() == 1, "pending rate receipts counted but not summed");
            // 沒有票據的月份：金額 0、上月有數；沒有上月數據時不能編一個數字出來
            var emptyMonth = await Get("accounting/stats/spending?month=2026-07");
            Check(emptyMonth.GetProperty("totalHkd").GetDecimal() == 0m && emptyMonth.GetProperty("receiptCount").GetInt32() == 0
                && emptyMonth.GetProperty("previousMonthTotalHkd").GetDecimal() == 858.00m, "empty month still reports previous total");
            Check(emptyMonth.GetProperty("categories").GetArrayLength() == 0 && emptyMonth.GetProperty("sites").GetArrayLength() == 0,
                "empty month has no ranking rows");
            var firstMonth = await Get("accounting/stats/spending?month=2026-01");
            Check(firstMonth.GetProperty("monthlyTrend").GetArrayLength() == 12
                && firstMonth.GetProperty("monthlyTrend")[0].GetProperty("month").GetString() == "2025-02"
                && firstMonth.GetProperty("monthlyTrend")[11].GetProperty("month").GetString() == "2026-01", "trend crosses the year without drift");
            using (var badMonth = await client.GetAsync("accounting/stats/spending?month=2027-01"))
                Check(badMonth.StatusCode == HttpStatusCode.BadRequest, "future month rejected");
            using (var badFormat = await client.GetAsync("accounting/stats/spending?month=2026-1"))
                Check(badFormat.StatusCode == HttpStatusCode.BadRequest, "bad month format rejected");
            var currentStats = await Get("accounting/stats/spending");
            Check(currentStats.GetProperty("month").GetString()!.Length == 7, "stats defaults to current month");
            Check(currentStats.GetProperty("daily").GetArrayLength() >= 28, "default month has full daily series");

            // 必填規則：地盤分類仍必填；日期、金額、幣種可以留空
            var doomed = await Upload(documentId, png);
            using (var incomplete = await client.PutAsJsonAsync($"accounting/receipts/{doomed.Id}",
                new UpdateReceiptRequest(doomed.Version, documentId, materialId, null, null, null, null, null, null, null)))
                Check(incomplete.StatusCode == HttpStatusCode.BadRequest, "site category still required");
            using (var sparse = await client.PutAsJsonAsync($"accounting/receipts/{doomed.Id}",
                new UpdateReceiptRequest(doomed.Version, documentId, materialId, categoryA, null, null, null, null, null, null)))
            {
                Check(sparse.StatusCode == HttpStatusCode.OK, "date, amount and currency are optional");
                doomed = (await sparse.Content.ReadFromJsonAsync<ReceiptResponse>())!;
                Check(doomed.ReceiptDate == null && doomed.Amount == null && doomed.CurrencyCode == null, "optional fields stay empty");
            }
            var sparseTotals = (await Get("accounting/receipts")).GetProperty("totals");
            File.WriteAllText(Path.Combine(Path.GetTempPath(), "totals-debug.json"), sparseTotals.GetRawText());
            Check(sparseTotals.GetProperty("missingAmount").GetInt32() == 1
                // 種子 5 張(manual/12-03/11-20/10-15/ZWL) + 12-04 那張只有金額沒幣種 + first + second
                && sparseTotals.GetProperty("amounts").EnumerateArray().Sum(item => item.GetProperty("count").GetInt32()) == 8,
                "receipts without an amount are counted but not summed");
            using (var confirmGone = await client.PostAsJsonAsync($"accounting/receipts/{doomed.Id}/confirm", new { doomed.Version }))
                Check(confirmGone.StatusCode == HttpStatusCode.NotFound, "confirm endpoint removed");
            doomed = await Save(doomed, categoryA, new DateOnly(2026, 3, 1));
            var doomedFileId = doomed.FileItemId!.Value;
            using (var deleted = await client.DeleteAsync($"accounting/receipts/{doomed.Id}"))
                Check(deleted.StatusCode == HttpStatusCode.NoContent, "receipt deleted");
            using (var gone = await client.GetAsync($"accounting/receipts/{doomed.Id}"))
                Check(gone.StatusCode == HttpStatusCode.NotFound, "deleted receipt hidden");
            using (var goneImage = await client.GetAsync($"accounting/receipts/{doomed.Id}/image"))
                Check(goneImage.StatusCode == HttpStatusCode.NotFound, "deleted receipt image gone");
            using (var goneFile = await client.GetAsync($"storage/files/{doomedFileId}/download"))
                Check(goneFile.StatusCode == HttpStatusCode.NotFound, "deleted receipt original cleaned up");
            // 去重後這個物理文件還被 first / second 共用，刪掉一筆記錄不能連別人的圖一起刪
            using (var sharedOriginal = await client.GetAsync($"storage/files/{first.FileItemId}/download"))
                Check(sharedOriginal.StatusCode == HttpStatusCode.OK, "shared physical file survives deleting one of its records");
            using (var again = await client.DeleteAsync($"accounting/receipts/{doomed.Id}"))
                Check(again.StatusCode == HttpStatusCode.NotFound, "deleting missing receipt rejected");

            await using (var schema = new NpgsqlConnection(isolatedConnection))
            {
                await schema.OpenAsync();
                await using var table = new NpgsqlCommand(
                    "SELECT count(*) FROM information_schema.tables WHERE table_name = 'accounting_variation_orders'", schema);
                Check(Convert.ToInt64(await table.ExecuteScalarAsync()) == 1, "variation order table exists");
                await using var foreignKeys = new NpgsqlCommand(
                    "SELECT count(*) FROM pg_constraint WHERE conrelid = 'accounting_variation_orders'::regclass AND contype = 'f'", schema);
                Check(Convert.ToInt64(await foreignKeys.ExecuteScalarAsync()) == 0, "variation order table has no foreign keys");
            }
            var variationDictionary = await Get("system/dicts/group/AccountingVariationOrder");
            Check(variationDictionary.EnumerateArray().Any(dict =>
                dict.GetProperty("value").GetString() == "photo"), "variation photo dictionary seeded");

            // 變更單據：CRUD、篩選、子樹、匯出、照片校驗與清理（全部只給 Admin）
            var photoTypeId = variationDictionary.EnumerateArray()
                .Single(dict => dict.GetProperty("value").GetString() == "photo").GetProperty("id").GetGuid();
            async Task<Guid> UploadVariationPhoto(Guid type, byte[] bytes)
            {
                using var form = new MultipartFormDataContent();
                var image = new ByteArrayContent(bytes);
                image.Headers.ContentType = new MediaTypeHeaderValue("image/png");
                form.Add(image, "file", "vo.png");
                using var response = await client.PostAsync($"storage/files?type={type}", form);
                if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"Upload variation photo: {response.StatusCode}");
                return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
            }
            var beforePhoto = await UploadVariationPhoto(photoTypeId, png);
            var afterPhoto = await UploadVariationPhoto(photoTypeId, png.Concat(new byte[] { 9 }).ToArray());
            JsonElement createdOrder;
            using (var createOrder = await client.PostAsJsonAsync("variation-orders", new
            {
                siteCategoryDictId = categoryA,
                eventAt = "2026-01-01T10:00:00+08:00",
                beforeAt = "2026-01-01T09:00:00+08:00",
                afterAt = "2026-01-01T11:00:00+08:00",
                beforePhotoId = beforePhoto,
                afterPhotoId = afterPhoto,
                remark = "  test  ",
                laborDays = 3
            }))
            {
                Check(createOrder.StatusCode == HttpStatusCode.Created, "variation order created");
                Check(createOrder.Headers.Location != null, "variation create returns Location header");
                createdOrder = await createOrder.Content.ReadFromJsonAsync<JsonElement>();
            }
            var orderId = createdOrder.GetProperty("id").GetGuid();
            var orderVersion = createdOrder.GetProperty("version").GetGuid();
            Check(createdOrder.GetProperty("siteName").GetString() == "Export A"
                  && createdOrder.GetProperty("sitePath").GetString() == "Export A"
                  && createdOrder.GetProperty("remark").GetString() == "test"
                  && createdOrder.GetProperty("laborDays").GetInt32() == 3,
                "variation detail carries site name/path and trimmed remark");
            var orderList = await Get($"variation-orders?siteCategoryId={categoryA}");
            Check(orderList.GetProperty("total").GetInt32() == 1, "variation order listed by site");
            Check((await Get($"variation-orders/{orderId}")).GetProperty("beforeAt").ValueKind != JsonValueKind.Null,
                "variation detail keeps reserved before/after time");
            using (var stale = await client.PutAsJsonAsync($"variation-orders/{orderId}", new
            {
                version = Guid.NewGuid(), siteCategoryDictId = categoryA,
                eventAt = "2026-01-01T10:00:00+08:00", beforePhotoId = beforePhoto,
                afterPhotoId = afterPhoto, remark = "stale", laborDays = 3
            }))
                Check(stale.StatusCode == HttpStatusCode.Conflict, "stale variation order edit rejected");

            // 可空時間：無日期範圍含 EventAt=null，有任一側範圍排除 null
            var undatedOrder = await Post("variation-orders", new
            {
                siteCategoryDictId = categoryA, eventAt = (string?)null,
                beforePhotoId = (Guid?)null, afterPhotoId = (Guid?)null, remark = "undated", laborDays = (int?)null
            });
            Check(undatedOrder.GetProperty("eventAt").ValueKind == JsonValueKind.Null, "variation event time is optional");
            Check((await Get($"variation-orders?siteCategoryId={categoryA}")).GetProperty("total").GetInt32() == 2,
                "list without date range includes undated order");
            var rangedOrders = await Get(
                $"variation-orders?siteCategoryId={categoryA}&startAt=2025-12-31T16:00:00Z&endAt=2026-12-31T16:00:00Z");
            Check(rangedOrders.GetProperty("total").GetInt32() == 1, "date range excludes orders without event time");
            using (var inverted = await client.GetAsync(
                $"variation-orders?siteCategoryId={categoryA}&startAt=2026-12-31T00:00:00Z&endAt=2026-01-01T00:00:00Z"))
            {
                Check(inverted.StatusCode == HttpStatusCode.OK, "inverted variation date range is accepted");
                Check((await inverted.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("total").GetInt32() == 0,
                    "inverted variation date range is empty");
            }
            var allSitesList = await Get("variation-orders");
            Check(allSitesList.GetProperty("total").GetInt32() == 2,
                "variation list without site includes all sites");
            Check(allSitesList.GetProperty("items").EnumerateArray().Any(item =>
                    item.GetProperty("id").GetGuid() == orderId
                    && item.GetProperty("siteName").GetString() == "Export A"
                    && item.GetProperty("sitePath").GetString() == "Export A"),
                "variation list without site populates site name and path");

            // 子樹：選上級地盤要連下級的變更單據一起列出，匯出也一樣
            var voParent = await Post("system/dicts", new { groupName = "AccountingSiteCategory", label = "VO Parent" });
            var voParentId = voParent.GetProperty("id").GetGuid();
            var voChild = await Post("system/dicts", new { groupName = "AccountingSiteCategory", label = "VO Child", parentId = voParentId });
            var voChildId = voChild.GetProperty("id").GetGuid();
            var childOrder = await Post("variation-orders", new
            {
                siteCategoryDictId = voChildId, eventAt = "2026-02-02T10:00:00+08:00",
                beforePhotoId = (Guid?)null, afterPhotoId = (Guid?)null, remark = "child", laborDays = 1
            });
            Check(childOrder.GetProperty("siteCategoryDictId").GetGuid() == voChildId,
                "variation order keeps child site category");
            var subtreeList = await Get($"variation-orders?siteCategoryId={voParentId}");
            Check(subtreeList.GetProperty("total").GetInt32() == 1
                  && subtreeList.GetProperty("items")[0].GetProperty("siteName").GetString() == "VO Child"
                  && subtreeList.GetProperty("items")[0].GetProperty("sitePath").GetString() == "VO Parent / VO Child",
                "variation site filter includes descendants and site path");
            var nonEmptyExport = await Get($"variation-orders/for-export?siteCategoryId={voParentId}");
            Check(nonEmptyExport.GetProperty("siteName").GetString() == "VO Parent"
                  && nonEmptyExport.GetProperty("sitePath").GetString() == "VO Parent"
                  && nonEmptyExport.GetProperty("items").GetArrayLength() == 1
                  && nonEmptyExport.GetProperty("items")[0].GetProperty("sitePath").GetString() == "VO Parent / VO Child",
                "variation export uses the selected site and includes descendants");
            using (var emptyExport = await client.GetAsync(
                $"variation-orders/for-export?siteCategoryId={categoryA}&startAt=2025-01-01T00:00:00Z&endAt=2025-12-31T00:00:00Z"))
            {
                Check(emptyExport.StatusCode == HttpStatusCode.OK, "empty variation export is 200");
                Check((await emptyExport.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("items").GetArrayLength() == 0,
                    "empty variation export has no items");
            }

            // 校驗：備註 2000 字、地盤必填且屬地盤分組、照片分類／大小／重複引用
            using (var longRemark = await client.PostAsJsonAsync("variation-orders", new
                { siteCategoryDictId = categoryA, remark = new string('字', 2001) }))
                Check(longRemark.StatusCode == HttpStatusCode.BadRequest, "variation remark limited to 2000 characters");
            using (var noSite = await client.PostAsJsonAsync("variation-orders", new { siteCategoryDictId = Guid.Empty }))
                Check(noSite.StatusCode == HttpStatusCode.BadRequest, "variation order requires a site");
            using (var invalidSite = await client.PostAsJsonAsync("variation-orders", new { siteCategoryDictId = materialId }))
                Check(invalidSite.StatusCode == HttpStatusCode.BadRequest, "variation site must come from the site category group");
            using (var wrongCategoryPhoto = await client.PostAsJsonAsync("variation-orders", new
                { siteCategoryDictId = categoryA, beforePhotoId = first.FileItemId!.Value }))
                Check(wrongCategoryPhoto.StatusCode == HttpStatusCode.BadRequest, "variation photo must use its own category");
            using (var reusedPhoto = await client.PostAsJsonAsync("variation-orders", new
                { siteCategoryDictId = categoryA, beforePhotoId = afterPhoto }))
                Check(reusedPhoto.StatusCode == HttpStatusCode.BadRequest, "variation photo cannot be shared by two orders");
            var oversizedPhoto = await UploadVariationPhoto(photoTypeId, new byte[4 * 1024 * 1024 + 1]);
            using (var oversizedOrder = await client.PostAsJsonAsync("variation-orders", new
                { siteCategoryDictId = categoryA, beforePhotoId = oversizedPhoto }))
                Check(oversizedOrder.StatusCode == HttpStatusCode.BadRequest, "variation photo over 4 MB rejected");

            // 換照片後舊檔軟刪除；刪單據後記錄與照片都不再可下載
            var replacementPhoto = await UploadVariationPhoto(photoTypeId, png.Concat(new byte[] { 7 }).ToArray());
            using (var updateOrder = await client.PutAsJsonAsync($"variation-orders/{orderId}", new
            {
                version = orderVersion, siteCategoryDictId = categoryA,
                eventAt = "2026-01-01T10:00:00+08:00", beforePhotoId = replacementPhoto,
                afterPhotoId = afterPhoto, remark = "updated", laborDays = 4
            }))
            {
                Check(updateOrder.StatusCode == HttpStatusCode.OK, "variation order updated");
                var updated = await updateOrder.Content.ReadFromJsonAsync<JsonElement>();
                Check(updated.GetProperty("version").GetGuid() != orderVersion
                      && updated.GetProperty("beforePhotoId").GetGuid() == replacementPhoto
                      && updated.GetProperty("remark").GetString() == "updated",
                    "variation update rotates version and replaces photo");
            }
            using (var oldPhoto = await client.GetAsync($"storage/files/{beforePhoto}/download"))
                Check(oldPhoto.StatusCode == HttpStatusCode.NotFound, "replaced variation photo is cleaned up");
            using (var newPhoto = await client.GetAsync($"storage/files/{replacementPhoto}/download"))
                Check(newPhoto.StatusCode == HttpStatusCode.OK, "replacement variation photo is downloadable");
            using (var deleteOrder = await client.DeleteAsync($"variation-orders/{orderId}"))
                Check(deleteOrder.StatusCode == HttpStatusCode.NoContent, "variation order deleted");
            using (var goneOrder = await client.GetAsync($"variation-orders/{orderId}"))
                Check(goneOrder.StatusCode == HttpStatusCode.NotFound, "deleted variation order hidden");
            using (var deletedPhoto = await client.GetAsync($"storage/files/{replacementPhoto}/download"))
                Check(deletedPhoto.StatusCode == HttpStatusCode.NotFound, "deleted variation order photo cleaned up");
            using (var deletedAfterPhoto = await client.GetAsync($"storage/files/{afterPhoto}/download"))
                Check(deletedAfterPhoto.StatusCode == HttpStatusCode.NotFound, "deleted variation order after photo cleaned up");
            using (var missingOrder = await client.GetAsync($"variation-orders/{Guid.NewGuid()}"))
                Check(missingOrder.StatusCode == HttpStatusCode.NotFound, "missing variation order returns 404");
            using (var missingPut = await client.PutAsJsonAsync($"variation-orders/{Guid.NewGuid()}", new
                   {
                       version = Guid.NewGuid(), siteCategoryDictId = categoryA
                   }))
                Check(missingPut.StatusCode == HttpStatusCode.NotFound, "updating missing variation order returns 404");
            using (var missingDelete = await client.DeleteAsync($"variation-orders/{Guid.NewGuid()}"))
                Check(missingDelete.StatusCode == HttpStatusCode.NotFound, "deleting missing variation order returns 404");

            // 留一張 VO 照片給 Worker 權限檢查：Admin 可下載、Worker 不可見
            var workerPhoto = await UploadVariationPhoto(photoTypeId, png.Concat(new byte[] { 5 }).ToArray());
            var workerOrder = await Post("variation-orders", new
            {
                siteCategoryDictId = categoryA, eventAt = "2026-03-03T10:00:00+08:00",
                beforePhotoId = workerPhoto, afterPhotoId = (Guid?)null, remark = "worker", laborDays = (int?)null
            });
            Check(workerOrder.GetProperty("beforePhotoId").GetGuid() == workerPhoto,
                "variation order keeps its before photo");

            // 真的登錄一個 Worker：合成的 token 沒有資料庫 SecurityStamp，會被驗證器拒成 401
            const string workerPassword = "Worker@12345";
            var worker = await Post("identity/users", new { username = "check-worker", password = workerPassword });
            var workerRoleId = (await Get("identity/roles")).GetProperty("items").EnumerateArray()
                .Single(role => role.GetProperty("name").GetString() == "Worker").GetProperty("id").GetGuid();
            using (var assigned = await client.PostAsync($"identity/users/{worker.GetProperty("id").GetGuid()}/roles/{workerRoleId}", null))
                assigned.EnsureSuccessStatusCode();
            using (var workerLogin = await client.PostAsJsonAsync("identity/login", new { username = "check-worker", password = workerPassword }))
            {
                workerLogin.EnsureSuccessStatusCode();
                var workerToken = (await workerLogin.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString()!;
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", workerToken);
            }
            using (var denied = await client.GetAsync("accounting/receipts")) Check(denied.StatusCode == HttpStatusCode.Forbidden, $"worker Accounting rejected ({denied.StatusCode})");
            using (var denied = await client.GetAsync($"storage/files/{first.FileItemId!.Value}/download")) Check(denied.StatusCode == HttpStatusCode.Forbidden, "worker Storage bypass rejected");
            using (var deniedVariation = await client.GetAsync("variation-orders"))
                Check(deniedVariation.StatusCode == HttpStatusCode.Forbidden, "worker variation orders rejected");
            using (var deniedVariationForm = new MultipartFormDataContent())
            {
                var image = new ByteArrayContent(png);
                image.Headers.ContentType = new MediaTypeHeaderValue("image/png");
                deniedVariationForm.Add(image, "file", "vo.png");
                using var deniedVariationUpload = await client.PostAsync($"storage/files?type={photoTypeId}", deniedVariationForm);
                Check(deniedVariationUpload.StatusCode == HttpStatusCode.Forbidden, "worker variation photo upload rejected");
            }
            using (var deniedVariationPhoto = await client.GetAsync($"storage/files/{workerPhoto}/download"))
                Check(deniedVariationPhoto.StatusCode == HttpStatusCode.Forbidden, "worker variation photo download rejected");
            var hiddenVariationPhotos = await Get($"storage/files?type={photoTypeId}");
            Check(hiddenVariationPhotos.GetProperty("total").GetInt32() == 0
                  && hiddenVariationPhotos.GetProperty("items").GetArrayLength() == 0,
                "worker list hides variation photos");
            filtered = await Get("storage/files");
            Check(filtered.GetProperty("items").GetArrayLength() == 0 && filtered.GetProperty("total").GetInt32() == 0,
                "worker list hides Accounting images");
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            var allFiles = await Get("storage/files");
            var allFileCount = allFiles.GetProperty("total").GetInt32();
            Check(allFiles.GetProperty("items").GetArrayLength() == allFileCount, "storage list returns one page of items with total");
            var secondPage = await Get("storage/files?pageSize=1&page=2");
            Check(allFileCount >= 2 && secondPage.GetProperty("items").GetArrayLength() == 1
                && secondPage.GetProperty("page").GetInt32() == 2, "storage list paginates by page size");
            // 文件類別只認白名單分組；篩選可以按整個分組（分組本身沒有 id）
            var storageTypes = await Get("storage/types");
            var typeGroups = storageTypes.GetProperty("groups").EnumerateArray()
                .Select(item => item.GetProperty("code").GetString()!).ToList();
            Check(typeGroups.Count > 0
                && typeGroups.All(code => code is "Accounting" or "AccountingDocumentType" or "AccountingSiteCategory"
                    or "AccountingVariationOrder" or "AttendanceCard" or "SystemDocumentAsset"),
                "storage types only expose whitelisted groups");
            var typeDictGroups = storageTypes.GetProperty("dicts").EnumerateArray()
                .Select(item => item.GetProperty("groupName").GetString()!).Distinct().ToList();
            Check(typeDictGroups.Count > 0 && typeDictGroups.All(typeGroups.Contains),
                "storage types dicts all belong to the listed groups");
            using (var rejected = new MultipartFormDataContent())
            {
                rejected.Add(new ByteArrayContent([1, 2, 3]), "file", "rejected.txt");
                using var wrongGroup = await client.PostAsync($"storage/files?type={dictOneId}", rejected);
                Check(wrongGroup.StatusCode == HttpStatusCode.BadRequest, "group outside the file type whitelist rejected");
            }
            var byGroup = await Get("storage/files?type=group:Accounting");
            Check(byGroup.GetProperty("total").GetInt32() >= 1 && byGroup.GetProperty("items").EnumerateArray()
                .All(item => item.GetProperty("type").ValueKind != JsonValueKind.Null), "storage list filters by a whole group");

            // 文件庫「壓縮」：只換一個 FileItem 的內容，id 不變，票據原圖、考勤卡的引用不受影響
            var pngPlus = png.Concat(new byte[] { 0, 1, 2, 3 }).ToArray();
            string storageFileId;
            using (var seedForm = new MultipartFormDataContent())
            {
                var seed = new ByteArrayContent(pngPlus);
                seed.Headers.ContentType = new MediaTypeHeaderValue("image/png");
                seedForm.Add(seed, "file", "scan.png");
                using var stored = await client.PostAsync($"storage/files?type={documentId}", seedForm);
                stored.EnsureSuccessStatusCode();
                storageFileId = (await stored.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
            }
            using (var replaceForm = new MultipartFormDataContent())
            {
                replaceForm.Add(new ByteArrayContent(png), "image", "scan.png");
                using var replaced = await client.PostAsync($"storage/files/{storageFileId}/compress", replaceForm);
                replaced.EnsureSuccessStatusCode();
                var file = await replaced.Content.ReadFromJsonAsync<JsonElement>();
                Check(file.GetProperty("id").GetString() == storageFileId
                      && file.GetProperty("md5").GetString() == Convert.ToHexStringLower(MD5.HashData(png))
                      && file.GetProperty("sizeBytes").GetInt64() == png.Length,
                    "storage compression rewrites content in place");
            }
            using (var replacedDownload = await client.GetAsync($"storage/files/{storageFileId}/download"))
                Check((await replacedDownload.Content.ReadAsByteArrayAsync()).SequenceEqual(png), "storage compression serves the replaced content");
            using (var textForm = new MultipartFormDataContent())
            {
                textForm.Add(new ByteArrayContent([1, 2, 3]), "file", "note.txt");
                using var text = await client.PostAsync($"storage/files?type={documentId}", textForm);
                text.EnsureSuccessStatusCode();
                var textId = (await text.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
                using var rejectForm = new MultipartFormDataContent();
                rejectForm.Add(new ByteArrayContent(png), "image", "note.png");
                using var rejectedCompress = await client.PostAsync($"storage/files/{textId}/compress", rejectForm);
                Check(rejectedCompress.StatusCode == HttpStatusCode.BadRequest, "storage compression rejects non-images");
            }

            // 票據正在識別時不接受換圖，避免 OCR 讀到換到一半的低清圖
            await using (var processing = new NpgsqlConnection(isolatedConnection))
            {
                await processing.OpenAsync();
                await using var mark = new NpgsqlCommand(
                    """UPDATE accounting_receipts SET "OcrStatus" = 'Processing', "OcrStartedAt" = now() WHERE "Id" = @id""",
                    processing);
                mark.Parameters.AddWithValue("id", first.Id);
                await mark.ExecuteNonQueryAsync();
            }
            using (var busyForm = new MultipartFormDataContent())
            {
                busyForm.Add(new ByteArrayContent(png), "image", "busy.png");
                using var busy = await client.PostAsync($"storage/files/{first.FileItemId}/compress", busyForm);
                Check(busy.StatusCode == HttpStatusCode.BadRequest, "storage compression waits for running OCR");
            }
            await using (var reset = new NpgsqlConnection(isolatedConnection))
            {
                await reset.OpenAsync();
                await using var clear = new NpgsqlCommand(
                    """UPDATE accounting_receipts SET "OcrStatus" = 'NotStarted', "OcrStartedAt" = NULL WHERE "Id" = @id""",
                    reset);
                clear.Parameters.AddWithValue("id", first.Id);
                await clear.ExecuteNonQueryAsync();
            }

            using (var disablePending = await client.PutAsJsonAsync($"system/dicts/{pendingId}", new { enabled = false }))
                Check(disablePending.StatusCode == HttpStatusCode.BadRequest, "pending category cannot be disabled");
            using (var deletePending = await client.DeleteAsync($"system/dicts/{pendingId}"))
                Check(deletePending.StatusCode == HttpStatusCode.Conflict, "pending category cannot be deleted");
            using (var disableDocument = await client.PutAsJsonAsync($"system/dicts/{documentId}", new { enabled = false }))
                disableDocument.EnsureSuccessStatusCode();
            using (var disableLastDocument = await client.PutAsJsonAsync($"system/dicts/{secondDocumentId}", new { enabled = false }))
                Check(disableLastDocument.StatusCode == HttpStatusCode.BadRequest, "last document type cannot be disabled");
            using (var enableDocument = await client.PutAsJsonAsync($"system/dicts/{documentId}", new { enabled = true }))
                enableDocument.EnsureSuccessStatusCode();
            using (var disabled = await client.PutAsJsonAsync($"system/dicts/{materialId}", new { enabled = false })) disabled.EnsureSuccessStatusCode();
            filtered = await Get("accounting/receipts");
            Check(filtered.GetProperty("total").GetInt32() == 8, "disabled category history retained");
            using (var enableMaterial = await client.PutAsJsonAsync($"system/dicts/{materialId}", new { enabled = true }))
                enableMaterial.EnsureSuccessStatusCode();
            using (var deleteDictOne = await client.DeleteAsync($"system/dicts/{dictOneId}")) deleteDictOne.EnsureSuccessStatusCode();
            using (var deleteDictTwo = await client.DeleteAsync($"system/dicts/{dictTwoId}")) deleteDictTwo.EnsureSuccessStatusCode();
            // 匯率回填：先種一筆 CNY 匯率，再插一張「有金額但沒有港元金額」的票據，
            // 回填後必須寫入港元金額、用的匯率與匯率日，但不得改動 Version（回填不是使用者保存）
            var rateDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1));
            var pendingReceiptId = Guid.NewGuid();
            var pendingReceiptVersion = Guid.NewGuid();
            await using (var seed = new NpgsqlConnection(isolatedConnection))
            {
                await seed.OpenAsync();
                await using var rate = new NpgsqlCommand(
                    """
                    INSERT INTO sys_exchange_rates ("Id", "CurrencyCode", "RateDate", "RateToHkd", "Source", "FetchedAt")
                    VALUES (@id, 'CNY', @date, 1.17, 'ECB', now())
                    ON CONFLICT ("CurrencyCode", "RateDate") DO NOTHING
                    """, seed);
                rate.Parameters.AddWithValue("id", Guid.NewGuid());
                rate.Parameters.AddWithValue("date", rateDate);
                await rate.ExecuteNonQueryAsync();
                await using var receipt = new NpgsqlCommand(
                    """
                    INSERT INTO accounting_receipts ("Id", "Version", "DocumentTypeDictId", "Type", "ReceiptDate",
                        "Amount", "CurrencyCode", "OcrStatus", "IsDeleted", "CreatedAt", "UpdatedAt")
                    VALUES (@id, @version, @document, @type, @date, 1000, 'CNY', 'NotStarted', false, now(), now())
                    """, seed);
                receipt.Parameters.AddWithValue("id", pendingReceiptId);
                receipt.Parameters.AddWithValue("version", pendingReceiptVersion);
                receipt.Parameters.AddWithValue("document", documentId);
                receipt.Parameters.AddWithValue("type", pendingId);
                receipt.Parameters.AddWithValue("date", rateDate);
                await receipt.ExecuteNonQueryAsync();
            }
            var pendingBefore = (await Get("system/exchange-rates")).GetProperty("pendingReceipts").GetInt32();
            var backfilled = await Post("system/exchange-rates/backfill", new { });
            Check(backfilled.GetProperty("updated").GetInt32() >= 1, "backfill converts pending receipt");
            var converted = await Get($"accounting/receipts/{pendingReceiptId}");
            Check(converted.GetProperty("hkdAmount").GetDecimal() == 1170.00m, "backfill writes HKD amount");
            Check(converted.GetProperty("exchangeRate").GetDecimal() == 1.17m, "backfill stores applied rate");
            Check(converted.GetProperty("exchangeRateDate").GetString() == rateDate.ToString("yyyy-MM-dd"),
                "backfill stores rate date");
            Check(converted.GetProperty("version").GetGuid() == pendingReceiptVersion, "backfill keeps version");
            var pendingAfter = (await Get("system/exchange-rates")).GetProperty("pendingReceipts").GetInt32();
            Check(pendingAfter == pendingBefore - backfilled.GetProperty("updated").GetInt32(),
                "pending count drops by exactly what backfill wrote");
            var backfilledAgain = await Post("system/exchange-rates/backfill", new { });
            Check(backfilledAgain.GetProperty("updated").GetInt32() == 0, "second backfill has nothing to do");
            // 多層結構：<上級>.<流水> 識別碼、自引用禁止、有下級不能刪
            var siteGroup = (await Post("system/dict-groups", new { name = "Hierarchy Check" })).GetProperty("code").GetString()!;
            var barn = await Post("system/dicts", new { groupName = siteGroup, label = "1" });
            var barnId = barn.GetProperty("id").GetGuid();
            Check(barn.GetProperty("parentId").ValueKind == JsonValueKind.Null, "top-level dict has no parent");
            var floorOne = await Post("system/dicts", new { groupName = siteGroup, label = "1.1", parentId = barnId });
            var floorTwo = await Post("system/dicts", new { groupName = siteGroup, label = "1.2", parentId = barnId });
            Check(floorOne.GetProperty("value").GetString() == "1.1" && floorTwo.GetProperty("value").GetString() == "1.2",
                "child dict values follow parent code");
            Check(floorOne.GetProperty("parentId").GetGuid() == barnId, "child parent persisted");
            var other = await Post("system/dicts", new { groupName = siteGroup, label = "2" });
            var grandChild = await Post("system/dicts", new { groupName = siteGroup, label = "1.1.1", parentId = floorOne.GetProperty("id").GetGuid() });
            Check(grandChild.GetProperty("value").GetString() == "1.1.1", "grandchild dict value nested");
            using (var cycle = await client.PutAsJsonAsync($"system/dicts/{barnId}", new { parentId = floorOne.GetProperty("id").GetGuid() }))
                Check(cycle.StatusCode == HttpStatusCode.BadRequest, "dict cannot become its own descendant");
            using (var deleteParent = await client.DeleteAsync($"system/dicts/{barnId}"))
                Check(deleteParent.StatusCode == HttpStatusCode.Conflict, "dict with children cannot be deleted");
            using (var lockValue = await client.PutAsJsonAsync($"system/dicts/{barnId}", new { value = "9" }))
                Check(lockValue.StatusCode == HttpStatusCode.BadRequest, "dict value is system generated");
            var floorTwoId = floorTwo.GetProperty("id").GetGuid();
            using (var moved = await client.PutAsJsonAsync($"system/dicts/{floorTwoId}", new { parentId = other.GetProperty("id").GetGuid() }))
            {
                Check(moved.StatusCode == HttpStatusCode.OK, "child can be moved to another parent");
                Check((await moved.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("value").GetString() == "2.1",
                    "moved child gets renumbered");
            }
            using (var unparent = await client.PutAsJsonAsync($"system/dicts/{floorTwoId}", new { parentId = (Guid?)null }))
            {
                Check(unparent.StatusCode == HttpStatusCode.OK, "child can be moved to top level");
                Check((await unparent.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("value").GetString() == "3",
                    "unparented dict gets top-level code");
            }
            // 列表篩選一律含下級：選上級地盤要連下級的票據一起算；只有導出才給「包含下級」開關
            var siteParent = await Post("system/dicts", new { groupName = "AccountingSiteCategory", label = "Export Parent" });
            var siteParentId = siteParent.GetProperty("id").GetGuid();
            var siteChild = await Post("system/dicts", new { groupName = "AccountingSiteCategory", label = "Export Child", parentId = siteParentId });
            var nested = await Upload(documentId, png);
            nested = await Save(nested, siteChild.GetProperty("id").GetGuid(), new DateOnly(2026, 4, 1));
            var nestedTotal = await Get($"accounting/receipts?siteCategoryDictId={siteParentId}");
            Check(nestedTotal.GetProperty("total").GetInt32() == 1, "site filter includes descendant categories");
            await using (var nestedZip = await client.GetStreamAsync($"accounting/receipts/export?siteCategoryDictId={siteParentId}"))
            using (var archive = new ZipArchive(nestedZip, ZipArchiveMode.Read))
                Check(archive.Entries.Count == 1, "export includes descendant categories by default");
            using (var exact = await client.GetAsync($"accounting/receipts/export?siteCategoryDictId={siteParentId}&includeDescendants=false"))
                Check(exact.StatusCode == HttpStatusCode.NotFound, "export without descendants only takes the exact category");
            // 上級停用 = 整條分支都不再用：下級不可選，但已存的資料照樣查得到
            using (var disableParent = await client.PutAsJsonAsync($"system/dicts/{siteParentId}", new { enabled = false }))
                disableParent.EnsureSuccessStatusCode();
            var blocked = await Upload(documentId, png);
            using (var blockedSave = await client.PutAsJsonAsync($"accounting/receipts/{blocked.Id}",
                new UpdateReceiptRequest(blocked.Version, documentId, pendingId,
                    siteChild.GetProperty("id").GetGuid(), new DateOnly(2026, 4, 2), 10m, "HKD", null, null, null)))
            {
                Check(blockedSave.StatusCode == HttpStatusCode.BadRequest, "child of a disabled parent cannot be saved");
                Check((await blockedSave.Content.ReadAsStringAsync()).Contains("上級分類"), "disabled ancestor is named in the error");
            }
            var history = await Get($"accounting/receipts?siteCategoryDictId={siteParentId}");
            Check(history.GetProperty("total").GetInt32() == 1, "history under a disabled parent is still listed");
            using (var enableParent = await client.PutAsJsonAsync($"system/dicts/{siteParentId}", new { enabled = true }))
                enableParent.EnsureSuccessStatusCode();
            using (var deleteEmptyGroup = await client.DeleteAsync($"system/dict-groups/{customGroupId}"))
                Check(deleteEmptyGroup.StatusCode == HttpStatusCode.NoContent, "empty group can be deleted");
            // 缺檔不再讓整份導出 500：單張缺失寫進 manifest，全部缺失才失敗
            // 清空整個存儲目錄：去重後多筆票據共用同一個物理文件，之前只刪第一個檔案的寫法在多檔時不成立
            foreach (var storedFile in Directory.GetFiles(temporaryRoot)) File.Delete(storedFile);
            using (var missingImage = await client.GetAsync("accounting/receipts/export"))
            {
                Check(missingImage.StatusCode == HttpStatusCode.BadRequest, "all originals missing fails the archive");
                Check((await missingImage.Content.ReadAsStringAsync()).Contains("全部不存在"), "all-missing error explains the cause");
            }
            // 設定驗證要一個真實的非資產 FileItem：拿票據原圖的檔案 id，才會走到「分類不符」那條分支
            count += await SystemSettingsChecksAsync(client, first.FileItemId!.Value);
            Console.WriteLine($"PASS: {count} isolated PostgreSQL/API/ZIP checks");
        }
        finally
        {
            if (!process.HasExited) process.Kill(true);
            await process.WaitForExitAsync();
            await standardOutput;
            await standardError;
            NpgsqlConnection.ClearAllPools();
            await using var drop = new NpgsqlCommand($"DROP DATABASE {databaseName} WITH (FORCE)", adminConnection);
            await drop.ExecuteNonQueryAsync();
            Directory.Delete(temporaryRoot, true);
        }
    }

    /// <summary>
    /// 共用設定：8 個 key 的 seed、raw 與 effective 的分別、PUT 只改帶來的 key、
    /// 圖片的 key／分類／存在性驗證、換圖後舊檔清理、以及三個端點都只給 Admin。
    /// </summary>
    private static async Task<int> SystemSettingsChecksAsync(HttpClient client, Guid receiptFileId)
    {
        var count = 0;
        void Check(bool condition, string name)
        {
            if (!condition) throw new InvalidOperationException($"API check failed: {name}");
            count++;
        }

        async Task<JsonElement> GetJsonAsync(string path)
        {
            using var response = await client.GetAsync(path);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }

        async Task<JsonElement> PutJsonAsync(string path, object data)
        {
            using var response = await client.PutAsJsonAsync(path, data);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"PUT {path}: {response.StatusCode} {await response.Content.ReadAsStringAsync()}");
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }

        static string? ValueOf(JsonElement settings, string key)
        {
            var value = settings.EnumerateArray().Single(item => item.GetProperty("key").GetString() == key)
                .GetProperty("value");
            return value.ValueKind == JsonValueKind.Null ? null : value.GetString();
        }

        Task<JsonElement> SaveSettingsAsync(string key, string? value) =>
            PutJsonAsync("system/settings", new { values = new Dictionary<string, string?> { [key] = value } });

        var adminToken = client.DefaultRequestHeaders.Authorization?.Parameter
            ?? throw new InvalidOperationException("System settings checks expect an authenticated client");

        var settings = (await GetJsonAsync("system/settings")).GetProperty("settings");
        Check(settings.GetArrayLength() == 8, "8 settings seeded");
        Check(settings.EnumerateArray().All(item => item.GetProperty("label").GetString()!.Length > 0), "labels populated");
        Check(settings.EnumerateArray().Where(item => item.GetProperty("kind").GetString() == "file")
            .All(item => item.GetProperty("fileTypeId").ValueKind != JsonValueKind.Null), "file type ids resolved");

        var effective = (await GetJsonAsync("system/settings/effective")).GetProperty("settings");
        Check(ValueOf(settings, "CompanyNameZh") is null && ValueOf(settings, "VOSignaturePrefix") is null,
            "raw settings start empty");
        Check(ValueOf(effective, "CompanyNameZh") == "銘成工程有限公司"
              && ValueOf(effective, "VOSignatureLabel") == "(Company Chop & Signature)",
            "effective settings fall back to defaults");

        var saved = (await SaveSettingsAsync("CompanyNameZh", "  銘成測試公司  ")).GetProperty("settings");
        Check(ValueOf(saved, "CompanyNameZh") == "銘成測試公司", "PUT returns raw list with the trimmed value");
        Check(ValueOf(saved, "CompanyNameEn") is null, "PUT leaves keys it was not given alone");
        Check(ValueOf((await GetJsonAsync("system/settings")).GetProperty("settings"), "CompanyNameZh") == "銘成測試公司",
            "raw settings keep the stored text");
        Check(ValueOf((await GetJsonAsync("system/settings/effective")).GetProperty("settings"), "CompanyNameZh") == "銘成測試公司",
            "effective settings prefer the stored text");

        await SaveSettingsAsync("CompanyNameZh", "");
        Check(ValueOf((await GetJsonAsync("system/settings")).GetProperty("settings"), "CompanyNameZh") is null,
            "blank text is stored as null");
        Check(ValueOf((await GetJsonAsync("system/settings/effective")).GetProperty("settings"), "CompanyNameZh") == "銘成工程有限公司",
            "cleared text falls back to the default");

        using (var unknownKey = await client.PutAsJsonAsync("system/settings", new { values = new { UnknownSetting = "x" } }))
            Check(unknownKey.StatusCode == HttpStatusCode.BadRequest, "unknown setting key rejected");

        var assets = await GetJsonAsync("system/dicts/group/SystemDocumentAsset");
        var logoTypeId = assets.EnumerateArray().Single(dict => dict.GetProperty("value").GetString() == "logo")
            .GetProperty("id").GetGuid();
        async Task<Guid> UploadAssetAsync(Guid type, byte[] bytes)
        {
            using var form = new MultipartFormDataContent();
            var image = new ByteArrayContent(bytes);
            image.Headers.ContentType = new MediaTypeHeaderValue("image/png");
            form.Add(image, "file", "asset.png");
            using var response = await client.PostAsync($"storage/files?type={type}", form);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"Upload document asset: {response.StatusCode} {await response.Content.ReadAsStringAsync()}");
            return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        }

        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jWZkAAAAASUVORK5CYII=");
        var logoId = await UploadAssetAsync(logoTypeId, png.Concat(new byte[] { 41 }).ToArray());
        await SaveSettingsAsync("LogoFileId", logoId.ToString());
        Check(ValueOf((await GetJsonAsync("system/settings")).GetProperty("settings"), "LogoFileId") == logoId.ToString(),
            "file setting keeps the uploaded file id");

        // 檔案 id 要跟 key 的定義對得上：Logo 的圖不能塞進簽名
        using (var wrongAsset = await client.PutAsJsonAsync("system/settings",
                   new { values = new Dictionary<string, string?> { ["SignatureFileId"] = logoId.ToString() } }))
            Check(wrongAsset.StatusCode == HttpStatusCode.BadRequest, "file id must match its own asset code");
        // 存在但不是系統文件資產（票據原圖的分類）→ 必須走「分類不符」分支，而不是「圖片不存在」
        using (var wrongGroup = await client.PutAsJsonAsync("system/settings",
                   new { values = new Dictionary<string, string?> { ["LogoFileId"] = receiptFileId.ToString() } }))
        {
            var body = await wrongGroup.Content.ReadAsStringAsync();
            Check(wrongGroup.StatusCode == HttpStatusCode.BadRequest && body.Contains("系統文件資產分類"),
                "existing non-asset file id rejected for group mismatch");
        }
        using (var invalidFileId = await client.PutAsJsonAsync("system/settings",
                   new { values = new Dictionary<string, string?> { ["LogoFileId"] = "not-a-guid" } }))
            Check(invalidFileId.StatusCode == HttpStatusCode.BadRequest, "malformed file id rejected");
        using (var missingFile = await client.PutAsJsonAsync("system/settings",
                   new { values = new Dictionary<string, string?> { ["LogoFileId"] = Guid.NewGuid().ToString() } }))
            Check(missingFile.StatusCode == HttpStatusCode.BadRequest, "missing file rejected");
        Check(ValueOf((await GetJsonAsync("system/settings")).GetProperty("settings"), "LogoFileId") == logoId.ToString(),
            "rejected file ids leave the stored value unchanged");

        var secondLogoId = await UploadAssetAsync(logoTypeId, png.Concat(new byte[] { 43 }).ToArray());
        await SaveSettingsAsync("LogoFileId", secondLogoId.ToString());
        Check(ValueOf((await GetJsonAsync("system/settings")).GetProperty("settings"), "LogoFileId") == secondLogoId.ToString(),
            "logo can be replaced");
        using (var oldLogo = await client.GetAsync($"storage/files/{logoId}/download"))
            Check(oldLogo.StatusCode == HttpStatusCode.NotFound, "replaced logo is cleaned up");
        using (var newLogo = await client.GetAsync($"storage/files/{secondLogoId}/download"))
            Check(newLogo.StatusCode == HttpStatusCode.OK, "replacement logo is downloadable");

        // 非 Admin（真的登錄的 Worker）三個端點都 403
        using (var workerLogin = await client.PostAsJsonAsync("identity/login",
                   new { username = "check-worker", password = "Worker@12345" }))
        {
            workerLogin.EnsureSuccessStatusCode();
            var workerToken = (await workerLogin.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString()!;
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", workerToken);
        }
        try
        {
            using (var denied = await client.GetAsync("system/settings"))
                Check(denied.StatusCode == HttpStatusCode.Forbidden, "non-admin cannot read settings");
            using (var deniedEffective = await client.GetAsync("system/settings/effective"))
                Check(deniedEffective.StatusCode == HttpStatusCode.Forbidden, "non-admin cannot read effective settings");
            using (var deniedSave = await client.PutAsJsonAsync("system/settings",
                       new { values = new Dictionary<string, string?> { ["CompanyNameZh"] = "hijack" } }))
                Check(deniedSave.StatusCode == HttpStatusCode.Forbidden, "non-admin cannot save settings");
            using (var deniedRates = await client.GetAsync("system/exchange-rates"))
                Check(deniedRates.StatusCode == HttpStatusCode.Forbidden, "non-admin cannot read exchange rates");
            using (var deniedBackfill = await client.PostAsJsonAsync("system/exchange-rates/backfill", new { }))
                Check(deniedBackfill.StatusCode == HttpStatusCode.Forbidden, "non-admin cannot backfill receipts");
            using (var deniedSync = await client.PostAsJsonAsync("system/exchange-rates/sync", new { from = "2026-12-01", to = "2026-12-02" }))
                Check(deniedSync.StatusCode == HttpStatusCode.Forbidden, "non-admin cannot sync exchange rates");
        }
        finally
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);
        }
        Check(ValueOf((await GetJsonAsync("system/settings")).GetProperty("settings"), "CompanyNameZh") is null,
            "forbidden save did not change anything");

        return count;
    }
}
