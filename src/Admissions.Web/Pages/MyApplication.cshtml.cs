using System.Globalization;
using System.Security.Claims;
using Admissions.Web.Registration;
using Admissions.Web.Storage;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Npgsql;

namespace Admissions.Web.Pages;

[RequestSizeLimit(61L * AttachmentValidator.BytesPerMegabyte)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class MyApplicationModel(NpgsqlDataSource database, IConfiguration config, IDataProtectionProvider protection,
    PrivateFileStore storage, ILogger<MyApplicationModel> logger) : PageModel
{
    public string ApplicationId { get; private set; } = "";
    public string? QueryCode { get; private set; }
    public string? ReceiptUrl { get; private set; }
    public string? ReviewNote { get; private set; }
    public string? ResumeReviewStatus { get; private set; }
    public long ReviewRevision { get; private set; }
    public string[] ResumeText { get; private set; } = ["", "", ""];
    public bool FirstDelivery { get; private set; }
    public DateTime? FirstDeliveryDeadline { get; private set; }
    public List<string> Choices { get; } = [];
    public AttachmentForm? Attachments { get; private set; }
    public long? AdmissionVersion { get; private set; }
    public DateTimeOffset? AdmissionTime { get; private set; }
    public List<AdmissionResult> AdmissionResults { get; } = [];

    internal static string AccessKey(Guid key) => $"application-access:{key:N}";

    public Task<IActionResult> OnGetAsync(Guid? key, CancellationToken cancellationToken)
        => ReadApplicationAsync(key, downloadReceipt: false, cancellationToken);

    public Task<IActionResult> OnGetReceiptAsync(Guid? key, CancellationToken cancellationToken)
        => ReadApplicationAsync(key, downloadReceipt: true, cancellationToken);

    public async Task<IActionResult> OnGetDocumentAsync(long documentId, bool download, CancellationToken cancellationToken)
    {
        if (documentId <= 0 || !long.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var applicationId) || applicationId <= 0)
            return NotFound();

        try
        {
            // 連結只辨識文件版本，報名編號來自登入身分。已被替換的版本一律不可取檔。
            await using var command = database.CreateCommand("""
                SELECT d.storage_key, d.content_type, d.original_name
                FROM application_documents d
                JOIN applications a ON a.id = d.application_id
                WHERE d.id = $1 AND d.application_id = $2 AND a.smtr = $3 AND d.is_current
                  AND d.kind <> 'statement_signature'
                """);
            command.Parameters.AddWithValue(documentId);
            command.Parameters.AddWithValue(applicationId);
            command.Parameters.AddWithValue(config["Admissions:Semester"] ?? "DEMO");
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken)) return NotFound();

            var type = reader.GetString(1);
            var filename = reader.IsDBNull(2) ? null : reader.GetString(2);
            var extension = type switch { "image/jpeg" => "jpg", "image/png" => "png", _ => "pdf" };
            var stream = storage.OpenRead(reader.GetString(0));
            Response.Headers.XContentTypeOptions = "nosniff";
            return new FileStreamResult(stream, type)
            {
                FileDownloadName = download ? (string.IsNullOrWhiteSpace(filename) ? $"附件-{documentId}.{extension}" : filename) : "",
                EnableRangeProcessing = true
            };
        }
        catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            logger.LogWarning("附件 {DocumentId} 的私有檔案不存在", documentId);
            return NotFound("附件目前無法開啟。");
        }
        catch (NpgsqlException ex)
        {
            logger.LogError(ex, "讀取附件資料失敗");
            return StatusCode(StatusCodes.Status503ServiceUnavailable, "附件暫時無法開啟。");
        }
    }

    public async Task<IActionResult> OnPostSupplementAsync(string kind, long? expectedId, CancellationToken cancellationToken)
    {
        if (!long.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var applicationId) || applicationId <= 0)
            return StatusCode(401, "請重新登入後再補件。");

        return await new DocumentSupplement(database, storage, logger).SaveAsync(Request, applicationId,
            config["Admissions:Semester"] ?? "DEMO", kind, expectedId, null, cancellationToken);
    }

    public async Task<IActionResult> OnPostResumeTextAsync([FromForm] long? revision,
        [FromForm] string? resume1, [FromForm] string? resume2, [FromForm] string? resume3, CancellationToken cancellationToken)
    {
        if (!long.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var applicationId) || applicationId <= 0)
            return StatusCode(401, "請重新登入後再補件。");
        if (revision is null or < 0) return BadRequest("補件資料無效，請重新整理。");

        string[] paragraphs = [resume1?.Trim() ?? "", resume2?.Trim() ?? "", resume3?.Trim() ?? ""];
        if (paragraphs.Where((value, index) => !RegistrationValidator.IsValidResumeParagraph(value, index < 2)).Any())
            return StatusCode(422, $"前兩段必填，每段至多 {RegistrationValidator.MaxResumeParagraphLength} 字。");

        try
        {
            await using var command = database.CreateCommand("SELECT public.save_student_resume($1,$2,$3,$4,NULL,NULL,NULL,NULL,NULL)");
            command.Parameters.AddWithValue(applicationId);
            command.Parameters.AddWithValue(config["Admissions:Semester"] ?? "DEMO");
            command.Parameters.AddWithValue(revision.Value);
            command.Parameters.AddWithValue(paragraphs);
            return await command.ExecuteScalarAsync(cancellationToken) is true
                ? new NoContentResult() : StatusCode(409, "履歷已鎖定、版本已更新或已切換為檔案。請重新整理後確認。");
        }
        catch (NpgsqlException ex)
        {
            logger.LogWarning(ex, "文字履歷補正結果未能確認，報名 {ApplicationId}", applicationId);
            return StatusCode(503, "暫時無法確認補件結果，請重新整理後查看履歷。");
        }
    }

    public async Task<IActionResult> OnPostLogoutAsync()
    {
        await HttpContext.SignOutAsync();
        HttpContext.Session.Clear();
        return RedirectToPage("/Index");
    }

    private async Task<IActionResult> ReadApplicationAsync(Guid? key, bool downloadReceipt, CancellationToken cancellationToken)
    {
        // 兩種入口的報名編號都取自伺服器授權，登入資格不會開放首次憑證下載。
        FirstDelivery = Request.Query.ContainsKey("key");
        if (downloadReceipt && !FirstDelivery) return RedirectToPage("/Index");
        var authorizedId = FirstDelivery
            ? key is Guid submissionKey ? HttpContext.Session.GetString(AccessKey(submissionKey)) : null
            : User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!long.TryParse(authorizedId, out var applicationId) || applicationId <= 0)
            return RedirectToPage("/Index");

        try
        {
            // 依正式保存的志願序讀取，保留目前已停用但當時成功選填的系所。
            await using var command = database.CreateCommand("""
                SELECT d.name, CASE WHEN $2 AND a.query_code_visible_until > CURRENT_TIMESTAMP
                                    THEN a.query_code_protected END,
                       CASE WHEN $2 THEN a.query_code_visible_until END,
                       a.identity_type = 'resident', a.education_type = 'foreign', a.resume_mode = 'file',
                       a.review_note, a.resume_review_status, a.review_revision,
                       COALESCE(a.resume_text1, ''), COALESCE(a.resume_text2, ''), COALESCE(a.resume_text3, '')
                FROM application_choices c
                JOIN applications a ON a.id = c.application_id
                JOIN departments d ON d.id = c.department_id AND d.smtr = c.smtr
                WHERE c.application_id = $1 AND a.smtr = $3
                ORDER BY c.choice_order
                """);
            command.Parameters.AddWithValue(applicationId);
            command.Parameters.AddWithValue(FirstDelivery);
            command.Parameters.AddWithValue(config["Admissions:Semester"] ?? "DEMO");
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                if (Choices.Count == 0 && !FirstDelivery)
                {
                    Attachments = new AttachmentForm(false, reader.GetBoolean(3), reader.GetBoolean(4), reader.GetBoolean(5));
                    ReviewNote = reader.GetString(6);
                    if (!Attachments.IsResumeFile)
                    {
                        ResumeReviewStatus = reader.GetString(7);
                        ReviewRevision = reader.GetInt64(8);
                        ResumeText = [reader.GetString(9), reader.GetString(10), reader.GetString(11)];
                    }
                }
                if (Choices.Count == 0 && FirstDelivery)
                {
                    if (reader.IsDBNull(1))
                        return downloadReceipt ? NotFound("報名憑證目前無法下載。") : RedirectToPage("/Index", new { expired = true });
                    FirstDeliveryDeadline = reader.GetFieldValue<DateTime>(2);
                    if (key is Guid receiptKey)
                        QueryCode = ApplicationQueryCode.ReadDisplayValue(protection, receiptKey, reader.GetString(1));
                }
                Choices.Add(reader.GetString(0));
            }
            if (Attachments is { } attachments)
            {
                await reader.CloseAsync();

                // 清單只讀目前版本的顯示資料。查看與下載另行核對授權。
                await using var files = database.CreateCommand("""
                    SELECT kind, id, original_name, review_status, content_type FROM application_documents
                    WHERE application_id = $1 AND is_current
                    """);
                files.Parameters.AddWithValue(applicationId);
                await using var fileReader = await files.ExecuteReaderAsync(cancellationToken);
                while (await fileReader.ReadAsync(cancellationToken))
                    attachments.SubmittedFiles.Add(fileReader.GetString(0),
                        new SubmittedAttachment(fileReader.GetInt64(1), fileReader.IsDBNull(2) ? null : fileReader.GetString(2), fileReader.GetString(3), fileReader.GetString(4)));
            }
            if (!FirstDelivery && !downloadReceipt)
            {
                // 本人編號來自登入授權，不採用網址或表單指定的學生編號；不回傳其他人的結果及籤號。
                await using var results = database.CreateCommand("""
                    SELECT run.version, run.created_at, r.department_name, r.status, r.rank
                    FROM (SELECT version, created_at, result_data FROM public.admission_runs
                        WHERE smtr = $1 ORDER BY version DESC LIMIT 1) run
                    LEFT JOIN LATERAL jsonb_to_recordset(run.result_data)
                        AS r(application_id bigint, department_name text, choice_order integer, status text, rank bigint)
                        ON r.application_id = $2 AND r.status IN ('admitted','waitlisted')
                    ORDER BY r.choice_order
                    """);
                results.Parameters.AddWithValue(config["Admissions:Semester"] ?? "DEMO");
                results.Parameters.AddWithValue(applicationId);
                await using var resultRows = await results.ExecuteReaderAsync(cancellationToken);
                while (await resultRows.ReadAsync(cancellationToken))
                {
                    AdmissionVersion = resultRows.GetInt64(0);
                    AdmissionTime = resultRows.GetFieldValue<DateTimeOffset>(1).ToOffset(TimeSpan.FromHours(8));
                    if (!resultRows.IsDBNull(2)) AdmissionResults.Add(new(resultRows.GetString(2), resultRows.GetString(3), resultRows.GetInt64(4)));
                }
            }
        }
        catch (NpgsqlException ex)
        {
            logger.LogError(ex, "讀取已建檔的報名資料失敗");
            return StatusCode(StatusCodes.Status503ServiceUnavailable, "報名資料暫時無法顯示，請稍後重新整理。");
        }

        if (Choices.Count == 0) return NotFound();
        ApplicationId = applicationId.ToString(CultureInfo.InvariantCulture);
        if (downloadReceipt)
        {
            // 即使直接開啟下載網址，也必須通過相同的 Session 及查詢碼期限檢查。
            if (QueryCode is not string queryCode) return NotFound("報名憑證目前無法下載。");
            return File(ApplicationReceiptPdf.Create(ApplicationId, queryCode), "application/pdf", $"報名憑證-{ApplicationId}.pdf");
        }

        if (QueryCode is not null)
            ReceiptUrl = Url.Page("/MyApplication", "Receipt", new { key });
        return Page();
    }

    public sealed record AdmissionResult(string Department, string Status, long Rank);
}
