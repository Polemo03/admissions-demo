using System.Security.Claims;
using Admissions.Web.Registration;
using Admissions.Web.Storage;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Npgsql;

namespace Admissions.Web.Pages.Admin;

[RequestSizeLimit(61L * AttachmentValidator.BytesPerMegabyte)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ReceiveSupplementModel(NpgsqlDataSource database, IConfiguration config, PrivateFileStore storage,
    ILogger<ReceiveSupplementModel> logger) : PageModel
{
    private string CurrentPeriod => config["Admissions:Semester"] ?? "DEMO";
    public long ApplicationId { get; private set; }
    public string ApplicantName { get; private set; } = "";
    public AttachmentForm Attachments { get; private set; } = null!;
    public string ResumeReviewStatus { get; private set; } = "";
    public long ReviewRevision { get; private set; }

    public async Task<IActionResult> OnGetAsync(long applicationId, CancellationToken cancellationToken)
    {
        if (applicationId <= 0) return NotFound();
        try
        {
            // 只載入本期報名，附件沿用管理員取檔端點及其版本檢查。
            await using var command = database.CreateCommand("""
                SELECT a.applicant_name, a.identity_type = 'resident', a.education_type = 'foreign',
                    a.resume_mode = 'file', d.kind, d.id, d.original_name, d.review_status, d.content_type,
                    a.resume_review_status, a.review_revision
                FROM public.applications a
                LEFT JOIN public.application_documents d
                    ON d.application_id = a.id AND d.is_current AND d.kind <> 'statement_signature'
                WHERE a.id = $1 AND a.smtr = $2
                """);
            command.Parameters.AddWithValue(applicationId);
            command.Parameters.AddWithValue(CurrentPeriod);
            await using var rows = await command.ExecuteReaderAsync(cancellationToken);
            if (!await rows.ReadAsync(cancellationToken)) return NotFound();
            ApplicationId = applicationId;
            ApplicantName = rows.GetString(0);
            ResumeReviewStatus = rows.GetString(9);
            ReviewRevision = rows.GetInt64(10);
            Attachments = new(false, rows.GetBoolean(1), rows.GetBoolean(2), rows.GetBoolean(3))
            {
                DocumentUrl = id => Url.Page("/Admin/Index", "Document",
                    new { applicationId, documentId = id, period = CurrentPeriod })
            };
            do
            {
                if (!rows.IsDBNull(4))
                    Attachments.SubmittedFiles.Add(rows.GetString(4),
                        new(rows.GetInt64(5), rows.IsDBNull(6) ? null : rows.GetString(6), rows.GetString(7), rows.GetString(8)));
            } while (await rows.ReadAsync(cancellationToken));
            return Page();
        }
        catch (NpgsqlException ex)
        {
            logger.LogError(ex, "讀取代收補件資料失敗");
            return StatusCode(503, "目前無法開啟代收補件。");
        }
    }

    public Task<IActionResult> OnPostAsync(long applicationId, string kind, long? expectedId, CancellationToken cancellationToken)
    {
        if (applicationId <= 0 || !long.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var actorId) || actorId <= 0)
            return Task.FromResult<IActionResult>(NotFound());

        return new DocumentSupplement(database, storage, logger).SaveAsync(Request, applicationId, CurrentPeriod,
            kind, expectedId, actorId, cancellationToken);
    }
}
