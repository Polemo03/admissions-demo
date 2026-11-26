using Admissions.Web.Registration;
using Admissions.Web.Storage;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using System.Text.Json;
using Npgsql;

namespace Admissions.Web.Pages;

[RequestSizeLimit(AttachmentValidator.MaxTotalBytes + AttachmentValidator.BytesPerMegabyte)]
[RequestFormLimits(MultipartBodyLengthLimit = AttachmentValidator.MaxResumeMb * AttachmentValidator.BytesPerMegabyte + 65536, ValueLengthLimit = 262144, ValueCountLimit = 128)]
public class ExamModel(IConfiguration config, IWebHostEnvironment environment,
    NpgsqlDataSource database, PrivateFileStore storage, IDataProtectionProvider protection, ILogger<ExamModel> logger) : PageModel
{
    public string Flow { get; private set; } = "";
    private string Semester => config["Admissions:Semester"] ?? "DEMO";
    public IActionResult OnGet(string? flow)
    {
        if (!ConsentFlow.IsValid(HttpContext.Session, flow, Semester)) return RedirectToPage("/Agree");
        Flow = flow!;
        return Page();
    }

    public Task<IActionResult> OnPostCheckAsync(CancellationToken cancellationToken)
        => CheckApplicationAsync(formalSubmission: false, cancellationToken);

    public Task<IActionResult> OnPostSubmitAsync(CancellationToken cancellationToken)
        => CheckApplicationAsync(formalSubmission: true, cancellationToken);

    // 兩個入口都驗證本次請求，正式送出不沿用先前「檢查資料」的結果。
    private async Task<IActionResult> CheckApplicationAsync(bool formalSubmission, CancellationToken cancellationToken)
    {
        var form = await Request.ReadFormAsync(cancellationToken);
        if (!ConsentFlow.IsValid(HttpContext.Session, form["flow"], Semester))
            return new JsonResult(new { message = "同意狀態已失效，請重新閱讀個資告知後填寫。" }) { StatusCode = 403 };
        if (form.Any(pair => pair.Value.Count != 1)) return BadRequest();
        try
        {
            SubmissionAttempt? attempt = null;
            if (formalSubmission)
            {
                if (!Guid.TryParseExact(form["submission-key"], "D", out var key) || key == Guid.Empty)
                    return BadRequest(new { message = "送出識別碼無效，請返回修改並重新檢查資料。" });
                attempt = await SubmissionAttempt.ReadAsync(Guid.ParseExact(form["flow"]!, "N"), key, form, cancellationToken);
                var existing = await FindReplayAsync(attempt);
                if (existing is not null) return existing;
            }

            var attachmentErrors = await AttachmentValidator.ValidateAsync(form, cancellationToken);
            if (attachmentErrors.Count > 0)
                return new JsonResult(new { errors = attachmentErrors, message = "請修正附件後重新檢查。" }) { StatusCode = 422 };
            var departments = new HashSet<string>();
            await using (var command = database.CreateCommand("SELECT code FROM departments WHERE smtr = $1 AND is_active"))
            {
                command.Parameters.AddWithValue(Semester);
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken)) departments.Add(reader.GetString(0));
            }
            if (departments.Count == 0) return new JsonResult(new { message = "目前沒有可報名系所，請稍後重試。" }) { StatusCode = 503 };
            var json = await System.IO.File.ReadAllTextAsync(Path.Combine(environment.WebRootPath, "data", "postal-codes.json"), cancellationToken);
            using var postal = JsonDocument.Parse(json);
            var addresses = new Dictionary<string, string>();
            foreach (var city in postal.RootElement.EnumerateArray())
                foreach (var district in city.GetProperty("districts").EnumerateArray())
                    addresses.Add(city.GetProperty("city").GetString() + "/" + district.GetProperty("name").GetString(), district.GetProperty("postalCode").GetString()!);
            var data = form.ToDictionary(pair => pair.Key, pair => pair.Value.ToString());
            var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeBySystemTimeZoneId(DateTimeOffset.UtcNow, "Asia/Taipei").DateTime);
            var errors = RegistrationValidator.Validate(data, departments, addresses, today);
            if (errors.Count > 0)
                return new JsonResult(new { errors, message = "請修正後端檢查發現的欄位。" }) { StatusCode = 422 };
            // 合併也是正式送出的一部分；可讀的原檔仍可能無法匯入成品。
            var merged = await TranscriptPdfMerger.MergeAsync(form.Files.GetFiles("transcript"), cancellationToken);
            if (attempt is not null)
            {
                try
                {
                    var id = await ApplicationWriter.SaveAsync(database, storage, protection, logger, Semester, attempt, data,
                        form.Files, merged.Content, cancellationToken);
                    return SubmissionResult(attempt, id, StatusCodes.Status201Created);
                }
                catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation
                    && ex.ConstraintName is "applications_identity_unique" or "applications_submission_unique")
                {
                    // 同時送出的第二筆可能在查詢時看不到結果，等唯一約束擋下寫入後再查一次。
                    return await FindReplayAsync(attempt) ?? new JsonResult(new { message = "此證件號碼在本學期已有報名紀錄。" })
                    { StatusCode = StatusCodes.Status409Conflict };
                }
                catch (Exception ex) when (ex is NpgsqlException or IOException or InvalidOperationException or UnauthorizedAccessException)
                {
                    // 寫入連線已離開交易。若資料庫其實已提交，可用另一個查詢取回同次報名的結果。
                    if (ex is NpgsqlException && !cancellationToken.IsCancellationRequested)
                    {
                        using var verification = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                        verification.CancelAfter(TimeSpan.FromSeconds(3));
                        try
                        {
                            var recovered = await FindReplayAsync(attempt, verification.Token);
                            if (recovered is not null) return recovered;
                        }
                        catch (Exception checkError) when (checkError is NpgsqlException or OperationCanceledException)
                        {
                            logger.LogWarning(checkError, "無法核對本次報名的提交結果");
                        }
                    }
                    logger.LogError(ex, "正式報名寫入未完成或無法確認");
                    return new JsonResult(new { message = "無法確認本次報名結果，可在此視窗重試。若仍無法確認，請聯絡承辦人。" })
                    { StatusCode = StatusCodes.Status503ServiceUnavailable };
                }
            }

            Response.Headers.CacheControl = "no-store";
            Response.Headers["X-Transcript-Pages"] = merged.PageCount.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return File(merged.Content, "application/pdf", "transcript.pdf");
        }
        catch (NpgsqlException ex)
        {
            logger.LogError(ex, "後端報名檢查無法讀取資料庫");
            return new JsonResult(new { message = "資料庫暫時無法使用，請稍後重試。" }) { StatusCode = 503 };
        }
        catch (InvalidDataException ex)
        {
            return new JsonResult(new { errors = new Dictionary<string, string> { ["transcript"] = ex.Message }, message = "成績單合併未完成，資料未儲存。" }) { StatusCode = 422 };
        }

        async Task<IActionResult?> FindReplayAsync(SubmissionAttempt attempt, CancellationToken? verificationToken = null)
        {
            var existing = await ApplicationWriter.FindSubmissionAsync(database, attempt, verificationToken ?? cancellationToken);
            if (existing is not { } saved) return null;
            if (saved.Fingerprint.AsSpan().SequenceEqual(attempt.Fingerprint))
                return SubmissionResult(attempt, saved.Id, StatusCodes.Status200OK);
            return new JsonResult(new { message = "送出內容已變更，請返回修改並重新檢查資料。" })
            { StatusCode = StatusCodes.Status409Conflict };
        }
    }

    private JsonResult SubmissionResult(SubmissionAttempt attempt, long id, int statusCode)
    {
        // 只有已提交或核對成功的送出能取得 Session 內的本人存取權。
        var applicationId = id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        HttpContext.Session.SetString(MyApplicationModel.AccessKey(attempt.Key), applicationId);
        Response.Headers.CacheControl = "no-store";
        return new JsonResult(new { applicationId, redirectUrl = Url.Page("/MyApplication", new { key = attempt.Key }) })
        { StatusCode = statusCode };
    }
}
