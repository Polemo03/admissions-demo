using System.Globalization;
using System.Security.Claims;
using Admissions.Web.Registration;
using Admissions.Web.Reporting;
using Admissions.Web.Storage;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Npgsql;

namespace Admissions.Web.Pages.Admin;

[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class IndexModel(NpgsqlDataSource database, IConfiguration config, PrivateFileStore storage, ILogger<IndexModel> logger) : PageModel
{
    private const int PageSize = 10;
    public string CurrentPeriod { get; } = config["Admissions:Semester"] ?? "DEMO";
    public string Period { get; private set; } = "";
    public bool IsHistorical => Period != CurrentPeriod;
    public List<string> Periods { get; } = [];
    public List<Department> Departments { get; } = [];
    public List<Applicant> Applicants { get; } = [];
    public long DepartmentId { get; private set; }
    public string Keyword { get; private set; } = "";
    public string ReviewFilter { get; private set; } = "";
    public string? ReviewMessage { get; private set; }
    public bool ReviewSaved { get; private set; }
    public string? SearchError { get; private set; }
    public long TotalCount { get; private set; }
    public long PageNumber { get; private set; } = 1;
    public long PageCount => Math.Max(1, (TotalCount + PageSize - 1) / PageSize);

    public Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
        => ReadListAsync(CurrentPeriod, 0, "", "", 1, cancellationToken);

    public Task<IActionResult> OnPostSearchAsync([FromForm] string? period, [FromForm] long? departmentId,
        [FromForm] string? keyword, [FromForm] string? reviewFilter, [FromForm] long? pageNumber, CancellationToken cancellationToken)
        => ReadListAsync(period ?? CurrentPeriod, departmentId ?? 0, keyword?.Trim() ?? "", reviewFilter ?? "",
            Math.Max(1, pageNumber ?? 1), cancellationToken);

    public async Task<IActionResult> OnPostExportAsync([FromForm] string? period, [FromForm] long? departmentId,
        [FromForm] string? keyword, [FromForm] string? reviewFilter, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid) return BadRequest("匯出條件無效，請重新查詢。");
        var result = await ReadListAsync(period ?? CurrentPeriod, departmentId ?? 0, keyword?.Trim() ?? "",
            reviewFilter ?? "", 1, cancellationToken, exportAll: true);
        if (SearchError is not null) return result;
        if (TotalCount > 1048575) return BadRequest("名單超過 Excel 可容納筆數，請縮小篩選範圍。");
        Response.Headers.CacheControl = "no-store";
        return File(ApplicationListWorkbook.Create(Period, Applicants),
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            $"報名名單_{DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)):yyyyMMdd_HHmmss}.xlsx");
    }

    public async Task<IActionResult> OnGetDocumentAsync(long applicationId, long documentId, string? period,
        CancellationToken cancellationToken)
    {
        if (applicationId <= 0 || documentId <= 0 || string.IsNullOrEmpty(period)) return NotFound();

        try
        {
            // 直接開檔案網址也必須通過管理員授權，並核對期別、報名與目前版本。
            await using var command = database.CreateCommand("""
                SELECT d.storage_key, d.content_type
                FROM public.application_documents d
                JOIN public.applications a ON a.id = d.application_id
                WHERE d.id = $1 AND a.id = $2 AND a.smtr = $3 AND d.is_current
                """);
            command.Parameters.AddWithValue(documentId);
            command.Parameters.AddWithValue(applicationId);
            command.Parameters.AddWithValue(period);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken)) return NotFound();

            Response.Headers.XContentTypeOptions = "nosniff";
            return new FileStreamResult(storage.OpenRead(reader.GetString(0)), reader.GetString(1)) { EnableRangeProcessing = true };
        }
        catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            logger.LogWarning("管理端讀取的附件 {DocumentId} 不存在", documentId);
            return NotFound("附件目前無法開啟。");
        }
        catch (NpgsqlException ex)
        {
            logger.LogError(ex, "管理端讀取附件失敗");
            return StatusCode(StatusCodes.Status503ServiceUnavailable, "附件暫時無法開啟。");
        }
    }

    public async Task<IActionResult> OnPostReissueQueryCodeAsync([FromForm] long applicationId, [FromForm] string? period,
        [FromForm] long? expectedRevision, CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        if (period != CurrentPeriod) return StatusCode(403, "只有本期報名可重發查詢碼。");
        if (applicationId <= 0 || expectedRevision is null or < 0) return BadRequest("重發資料有誤，請重新整理。");
        if (!long.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var actorId)) return Forbid();

        var (hash, code) = ApplicationQueryCode.Generate();
        try
        {
            await using var command = database.CreateCommand("SELECT public.reissue_application_query_code($1,$2,$3,$4,$5)");
            command.Parameters.AddWithValue(applicationId);
            command.Parameters.AddWithValue(CurrentPeriod);
            command.Parameters.AddWithValue(actorId);
            command.Parameters.AddWithValue(expectedRevision.Value);
            command.Parameters.AddWithValue(hash);
            if (await command.ExecuteScalarAsync(cancellationToken) is not long revision)
                return StatusCode(409, "查詢碼已更新，或該筆報名不屬於本期。請重新查詢。");

            // 原碼僅在更新成功的這次回應交付。
            return new JsonResult(new { code = ApplicationQueryCode.Format(code), revision = revision.ToString(CultureInfo.InvariantCulture) });
        }
        catch (NpgsqlException ex)
        {
            logger.LogError(ex, "管理員重發查詢碼結果未能確認");
            return StatusCode(503, "重發結果未能確認。請重新查詢後再重發。");
        }
    }

    public async Task<IActionResult> OnPostReviewAsync([FromForm] ReviewInput review, CancellationToken cancellationToken)
    {
        // 可修改的期別以系統設定為準，不能由表單決定。
        if (review.Period != CurrentPeriod) return StatusCode(403, "只有本期報名可修改審核。");
        if (!long.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var actorId)) return Forbid();
        var note = review.Note?.Trim() ?? "";
        if (!ModelState.IsValid || review.ApplicationId <= 0 || note.Length > 1000 ||
            review.DocumentIds.Length > DocumentKinds.Count || review.DocumentIds.Length != review.Statuses.Length)
            return BadRequest("審核資料有誤，請重新整理後再試。");

        try
        {
            await using var command = database.CreateCommand("SELECT public.review_application($1,$2,$3,$4,$5,$6,$7,$8)");
            command.Parameters.AddWithValue(review.ApplicationId);
            command.Parameters.AddWithValue(CurrentPeriod);
            command.Parameters.AddWithValue(actorId);
            command.Parameters.AddWithValue(review.Revision);
            command.Parameters.AddWithValue(review.DocumentIds);
            command.Parameters.AddWithValue(review.Statuses);
            command.Parameters.AddWithValue(review.ResumeStatus ?? "");
            command.Parameters.AddWithValue(note);
            ReviewSaved = (bool)(await command.ExecuteScalarAsync(cancellationToken))!;
        }
        catch (NpgsqlException ex)
        {
            logger.LogError(ex, "儲存管理員審核失敗");
            return StatusCode(StatusCodes.Status503ServiceUnavailable, "目前無法儲存審核，請重新查詢確認結果。");
        }

        ReviewMessage = ReviewSaved ? $"報名編號 {review.ApplicationId} 的審核已儲存。"
            : "這筆報名的文件或審核已更新，或不屬於本期。請核對重新載入的資料後再審。";
        var page = await ReadListAsync(CurrentPeriod, review.DepartmentId, review.Keyword?.Trim() ?? "",
            review.ReviewFilter ?? "", Math.Max(1, review.PageNumber), cancellationToken);
        if (!ReviewSaved && SearchError is null) Response.StatusCode = StatusCodes.Status409Conflict;
        return page;
    }

    public async Task<IActionResult> OnPostLogoutAsync()
    {
        await HttpContext.SignOutAsync(LoginModel.Scheme);
        return RedirectToPage("/Admin/Login");
    }

    private async Task<IActionResult> ReadListAsync(string period, long departmentId, string keyword, string reviewFilter, long pageNumber,
        CancellationToken cancellationToken, bool exportAll = false)
    {
        Period = CurrentPeriod;
        Periods.Add(CurrentPeriod);
        try
        {
            // 期別是完整代碼，1151 與 1152 的報名及系組不可合併。
            await using (var command = database.CreateCommand("""
                SELECT smtr FROM public.departments
                UNION
                SELECT smtr FROM public.applications
                ORDER BY smtr DESC
                """))
            await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
            {
                while (await reader.ReadAsync(cancellationToken))
                {
                    var available = reader.GetString(0);
                    if (available != CurrentPeriod) Periods.Add(available);
                }
            }

            if (!Periods.Contains(period))
                return Reject("查無此招生期別。", StatusCodes.Status400BadRequest);

            Period = period;
            await using (var command = database.CreateCommand("""
                SELECT id, name FROM public.departments WHERE smtr = $1 ORDER BY sort_order, code
                """))
            {
                command.Parameters.AddWithValue(Period);
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                    Departments.Add(new(reader.GetInt64(0), reader.GetString(1)));
            }

            // 切換期別會送出上一期的系組選項，重設為所選期別的全部系組。
            DepartmentId = Departments.Any(department => department.Id == departmentId) ? departmentId : 0;
            if (keyword.Length > 50)
                return Reject("關鍵字最多 50 個字元。", StatusCodes.Status400BadRequest);
            Keyword = keyword;
            ReviewFilter = reviewFilter is "pending" or "rejected" or "approved" ? reviewFilter : "";
            var phone = keyword.All(character => char.IsAsciiDigit(character) || "+() .-".Contains(character))
                ? string.Concat(keyword.Where(char.IsAsciiDigit)) : "";

            // 同一個 SQL 快照算整筆狀態、分頁與目前文件，避免學生換版時畫面混用兩個版本。
            // 缺項維持待審，只有既有項目被退件才會列待補件。
            await using var list = database.CreateCommand("""
                WITH matched AS (
                    SELECT a.id, a.applicant_name, a.identity_number, a.mobile, a.submitted_at,
                           a.review_note, a.review_revision, a.resume_mode, a.resume_review_status,
                           a.resume_text1, a.resume_text2, a.resume_text3, rollup.review_status
                    FROM public.applications a
                    LEFT JOIN public.application_choices c ON c.application_id = a.id AND c.smtr = a.smtr AND c.choice_order = 1
                    CROSS JOIN LATERAL (
                        SELECT ARRAY['id_front','id_back','transcript','statement_signature']
                            || CASE WHEN a.resume_mode = 'file' THEN ARRAY['resume'] ELSE ARRAY[]::text[] END
                            || CASE WHEN a.identity_type = 'resident' THEN ARRAY['financial','chinese'] ELSE ARRAY[]::text[] END
                            || CASE WHEN a.education_type = 'foreign' THEN ARRAY['entry_exit','verified_education'] ELSE ARRAY[]::text[] END AS kinds
                    ) required
                    CROSS JOIN LATERAL (
                        SELECT CASE
                            WHEN bool_or(doc.review_status = 'rejected')
                              OR (a.resume_mode = 'text' AND a.resume_review_status = 'rejected') THEN 'rejected'
                            WHEN count(*) FILTER (WHERE doc.kind = ANY(required.kinds) AND doc.review_status = 'approved') = cardinality(required.kinds)
                              AND (a.resume_mode = 'file' OR a.resume_review_status = 'approved') THEN 'approved'
                            ELSE 'pending' END AS review_status
                        FROM public.application_documents doc
                        WHERE doc.application_id = a.id AND doc.is_current
                    ) rollup
                    WHERE a.smtr = $1 AND ($2 = 0 OR c.department_id = $2)
                      AND ($7 = '' OR rollup.review_status = $7)
                      AND ($3 = '' OR strpos(lower(a.applicant_name), lower($3)) > 0
                           OR a.identity_number = upper($3)
                           OR ($4 <> '' AND regexp_replace(a.mobile, '[^0-9]', '', 'g') = $4))
                )
                SELECT totals.quantity, result.id, result.applicant_name, result.identity_number, result.mobile,
                       result.submitted_at, result.review_note, result.review_revision,
                       result.resume_mode, result.resume_review_status, result.resume_text1, result.resume_text2, result.resume_text3,
                       result.review_status, f.kind, f.id, f.original_name, f.review_status, f.content_type,
                       a.identity_type, a.sex, a.birth_date, a.education_type, a.qualification_code,
                       a.school_name, a.school_department, a.leaving_month, a.telephone, a.email,
                       concat(a.postal_code, ' ', a.city, a.district, a.address),
                       a.emergency_name, a.emergency_relation, a.emergency_telephone, a.emergency_mobile,
                       ARRAY(SELECT department.name
                           FROM public.application_choices choice
                           JOIN public.departments department ON department.id = choice.department_id AND department.smtr = choice.smtr
                           WHERE choice.application_id = a.id AND choice.smtr = a.smtr ORDER BY choice.choice_order), a.query_code_revision
                FROM (SELECT count(*) AS quantity FROM matched) totals
                LEFT JOIN LATERAL (
                    SELECT * FROM matched ORDER BY submitted_at DESC, id DESC
                    LIMIT CASE WHEN $8 THEN NULL ELSE $6 END
                    OFFSET CASE WHEN $8 THEN 0 ELSE (least($5, greatest(1, (totals.quantity + $6 - 1) / $6)) - 1) * $6 END
                ) result ON true
                LEFT JOIN public.applications a ON a.id = result.id
                LEFT JOIN public.application_documents f ON f.application_id = result.id AND f.is_current
                ORDER BY result.submitted_at DESC, result.id DESC, f.id
                """);
            list.Parameters.AddWithValue(Period);
            list.Parameters.AddWithValue(DepartmentId);
            list.Parameters.AddWithValue(Keyword);
            list.Parameters.AddWithValue(phone);
            list.Parameters.AddWithValue(pageNumber);
            list.Parameters.AddWithValue(PageSize);
            list.Parameters.AddWithValue(ReviewFilter);
            list.Parameters.AddWithValue(exportAll);
            await using var rows = await list.ExecuteReaderAsync(cancellationToken);
            while (await rows.ReadAsync(cancellationToken))
            {
                TotalCount = rows.GetInt64(0);
                if (rows.IsDBNull(1)) continue;
                var id = rows.GetInt64(1);
                if (Applicants.LastOrDefault()?.Id != id)
                    Applicants.Add(new(id, rows.GetString(2), rows.GetString(3), rows.GetString(4),
                        rows.GetFieldValue<DateTimeOffset>(5).ToOffset(TimeSpan.FromHours(8)),
                        rows.GetString(6), rows.GetInt64(7), rows.GetString(8) == "text",
                        rows.GetString(9), [ReadText(rows, 10), ReadText(rows, 11), ReadText(rows, 12)], rows.GetString(13),
                        ReadApplicantDetails(rows), rows.GetInt64(35)));
                if (!rows.IsDBNull(14))
                    Applicants[^1].Documents.Add(rows.GetString(14),
                        new(rows.GetInt64(15), ReadText(rows, 16), rows.GetString(17), rows.GetString(18)));
            }
            PageNumber = Math.Min(pageNumber, PageCount);
            return Page();
        }
        catch (NpgsqlException ex)
        {
            logger.LogError(ex, "後台報名名單讀取失敗");
            return Reject("目前無法讀取報名名單，請稍後重試。", StatusCodes.Status503ServiceUnavailable);
        }
    }

    private PageResult Reject(string message, int status)
    {
        SearchError = message;
        Response.StatusCode = status;
        return Page();
    }

    private static string? ReadText(NpgsqlDataReader reader, int index) => reader.IsDBNull(index) ? null : reader.GetString(index);

    private static ApplicantDetails ReadApplicantDetails(NpgsqlDataReader rows)
    {
        var qualification = rows.GetString(23);
        return new(rows.GetString(19), rows.GetString(20), rows.GetFieldValue<DateOnly>(21), rows.GetString(22),
            QualificationOptions.Labels.GetValueOrDefault(qualification, qualification), ReadText(rows, 24), ReadText(rows, 25),
            rows.IsDBNull(26) ? null : rows.GetFieldValue<DateOnly>(26), ReadText(rows, 27), rows.GetString(28), rows.GetString(29),
            rows.GetString(30), rows.GetString(31), rows.GetString(32), rows.GetString(33), rows.GetFieldValue<string[]>(34));
    }

    public static IReadOnlyList<(string Kind, string Label)> DocumentKinds { get; } =
    [
        ("id_front", "證件正面"), ("id_back", "證件反面"), ("transcript", "歷年成績單"), ("resume", "自傳／履歷"),
        ("financial", "財力證明"), ("chinese", "華語能力證明"), ("entry_exit", "出入境紀錄"),
        ("verified_education", "學歷驗證"), ("statement_signature", "切結書簽名")
    ];
    public static IReadOnlyList<(string Value, string Label)> ReviewStates { get; } =
        [("pending", "待審"), ("approved", "通過"), ("rejected", "不通過")];
    public static string DocumentStatus(string value) => value switch { "approved" => "通過", "rejected" => "不通過", _ => "待審" };
    public static string ApplicationStatus(string value) => value == "rejected" ? "待補件" : DocumentStatus(value);

    public sealed record Department(long Id, string Name);
    public sealed record Applicant(long Id, string Name, string Identity, string Mobile, DateTimeOffset SubmittedAt,
        string Note, long Revision, bool HasTextResume, string ResumeStatus, string?[] ResumeText,
        string ReviewStatus, ApplicantDetails Details, long QueryCodeRevision)
    {
        public Dictionary<string, SubmittedAttachment> Documents { get; } = [];
    }

    public sealed record ApplicantDetails(string IdentityType, string Sex, DateOnly BirthDate, string EducationType,
        string Qualification, string? School, string? SchoolDepartment, DateOnly? LeavingMonth, string? Telephone,
        string Email, string Address, string EmergencyName, string EmergencyRelation, string EmergencyTelephone,
        string EmergencyMobile, string[] Preferences);

    public sealed class ReviewInput
    {
        public string? Period { get; set; }
        public long ApplicationId { get; set; }
        public long Revision { get; set; }
        public long[] DocumentIds { get; set; } = [];
        public string[] Statuses { get; set; } = [];
        public string? ResumeStatus { get; set; }
        public string? Note { get; set; }
        public long DepartmentId { get; set; }
        public string? Keyword { get; set; }
        public string? ReviewFilter { get; set; }
        public long PageNumber { get; set; }
    }
}
