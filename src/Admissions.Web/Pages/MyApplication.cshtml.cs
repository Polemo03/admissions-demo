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
    public bool FirstDelivery { get; private set; }
    public DateTime? FirstDeliveryDeadline { get; private set; }
    public List<string> Choices { get; } = [];
    public AttachmentForm? Attachments { get; private set; }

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

        var field = kind switch
        {
            "id_front" or "id_back" or "entry_exit" or "verified_education" => kind.Replace('_', '-'),
            "resume" => "resume-file",
            "transcript" or "financial" or "chinese" => kind,
            _ => null
        };
        if (field is null || expectedId is null or < 0 || !Request.HasFormContentType)
            return BadRequest("補件資料無效，請重新整理。");

        StoredFile? stored = null;
        try
        {
            var form = await Request.ReadFormAsync(cancellationToken);
            var files = form.Files.GetFiles(field);
            if (files.Count != form.Files.Count) return BadRequest("每次只能補交一個文件欄位。");
            var error = await AttachmentValidator.ValidateFilesAsync(field, files, cancellationToken);
            if (error is not null) return StatusCode(422, error);

            var filename = "transcript.pdf";
            var contentType = "application/pdf";
            if (field != "transcript")
            {
                using var source = files[0].OpenReadStream();
                var header = new byte[5];
                await source.ReadExactlyAsync(header, cancellationToken);
                filename = Path.GetFileName(files[0].FileName.Replace('\\', '/')).Replace("\0", "");
                filename = string.Concat(filename.EnumerateRunes().Take(255));
                contentType = header.AsSpan().StartsWith("%PDF-"u8) ? "application/pdf"
                    : header[0] == 0xff ? "image/jpeg" : "image/png";
            }

            await using (var content = field == "transcript"
                ? new MemoryStream((await TranscriptPdfMerger.MergeAsync(files, cancellationToken)).Content, writable: false)
                : files[0].OpenReadStream())
            {
                stored = await storage.SaveAsync(content, cancellationToken,
                    field == "transcript" ? null : AttachmentValidator.MaxResumeMb * AttachmentValidator.BytesPerMegabyte);
            }

            await using var command = database.CreateCommand(
                "SELECT public.supplement_student_document($1,$2,$3,$4,$5,$6,$7,$8,$9)");
            command.Parameters.AddWithValue(applicationId);
            command.Parameters.AddWithValue(config["Admissions:Semester"] ?? "DEMO");
            command.Parameters.AddWithValue(kind);
            command.Parameters.AddWithValue(expectedId.Value);
            command.Parameters.AddWithValue(stored.Key);
            command.Parameters.AddWithValue(filename);
            command.Parameters.AddWithValue(contentType);
            command.Parameters.AddWithValue(stored.Size);
            command.Parameters.AddWithValue(stored.Sha256);
            if (await command.ExecuteScalarAsync(cancellationToken) is true) return new NoContentResult();

            // 資料庫明確拒絕時，新檔無任何版本引用。
            storage.Delete(stored.Key);
            return StatusCode(409, "附件已鎖定、版本已更新，或欄位不適用。請重新整理後確認。");
        }
        catch (InvalidDataException ex)
        {
            return StatusCode(422, ex.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NpgsqlException or OperationCanceledException)
        {
            // 連線中斷時可能已提交。交由既有未引用附件維護流程核對新檔。
            logger.LogWarning(ex, "補件未能確認結果，報名 {ApplicationId}，檔案 {StorageKey}", applicationId, stored?.Key);
            return StatusCode(503, "暫時無法確認補件結果，請重新整理後查看目前版本。");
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
                       a.identity_type = 'resident', a.education_type = 'foreign', a.resume_mode = 'file'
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
                    Attachments = new AttachmentForm(false, reader.GetBoolean(3), reader.GetBoolean(4), reader.GetBoolean(5));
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
}
