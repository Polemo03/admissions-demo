using System.Globalization;
using System.Security.Claims;
using Admissions.Web.Registration;
using Admissions.Web.Storage;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Npgsql;

namespace Admissions.Web.Pages.Admin;

[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ScoringModel(NpgsqlDataSource database, IConfiguration config, PrivateFileStore storage,
    ILogger<ScoringModel> logger) : PageModel
{
    private const int PageSize = 10;
    public string CurrentPeriod { get; } = config["Admissions:Semester"] ?? "DEMO";
    public string Period { get; private set; } = "";
    public bool IsHistorical => Period != CurrentPeriod;
    public List<string> Periods { get; } = [];
    public List<IndexModel.Department> Departments { get; } = [];
    public List<Applicant> Applicants { get; } = [];
    public long DepartmentId { get; private set; }
    public string Keyword { get; private set; } = "";
    public string? SearchError { get; private set; }
    public string? ScoreMessage { get; private set; }
    public bool ScoreSaved { get; private set; }
    public long TotalCount { get; private set; }
    public long TotalStudentCount { get; private set; }
    public long PageNumber { get; private set; } = 1;
    public long PageCount => Math.Max(1, (TotalCount + PageSize - 1) / PageSize);

    // 沿用審核頁的整筆通過判定；簽名仍計入資格，只從評分文件區排除。
    // 名單及直接取檔共用此條件，開頁後被退件的學生也不能再從舊連結取檔。
    internal const string EligibleApplications = """
        SELECT a.id, a.smtr, a.applicant_name, a.identity_number, a.mobile, a.submitted_at,
               a.resume_mode, a.resume_text1, a.resume_text2, a.resume_text3,
               a.identity_type, a.sex, a.birth_date, a.education_type, a.qualification_code,
               a.school_name, a.school_department, a.leaving_month, a.telephone, a.email,
               a.postal_code, a.city, a.district, a.address,
               a.emergency_name, a.emergency_relation, a.emergency_telephone, a.emergency_mobile,
               required.kinds AS required_kinds, c.department_id AS score_department_id,
               department.name AS score_department_name, c.choice_order
        FROM public.applications a
        JOIN public.application_choices c ON c.application_id = a.id AND c.smtr = a.smtr
        JOIN public.departments department ON department.id = c.department_id AND department.smtr = c.smtr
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
        WHERE a.smtr = $1 AND ($2 = 0 OR c.department_id = $2) AND rollup.review_status = 'approved'
        """;

    public Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
        => ReadListAsync(null, 0, "", 1, cancellationToken);

    public Task<IActionResult> OnPostSearchAsync([FromForm] string? period, [FromForm] long departmentId,
        [FromForm] string? keyword, [FromForm] long? pageNumber, CancellationToken cancellationToken)
        => ReadListAsync(period, departmentId, keyword?.Trim() ?? "", Math.Max(1, pageNumber ?? 1), cancellationToken);

    public async Task<IActionResult> OnPostSaveAsync([FromForm] long applicationId, [FromForm] string? period,
        [FromForm] long departmentId, [FromForm] long scoreDepartmentId, [FromForm] string? keyword, [FromForm] long pageNumber,
        [FromForm] long? scoreRevision, [FromForm] string? writtenScore, [FromForm] string? interviewScore,
        CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid || applicationId <= 0 || scoreDepartmentId <= 0 || scoreRevision is null or < 0 || departmentId < 0 ||
            (keyword?.Length ?? 0) > 50 || string.IsNullOrEmpty(period)) return BadRequest("評分資料無效，請重新查詢。");
        if (!TryScore(writtenScore, out var written) || !TryScore(interviewScore, out var interview))
            return BadRequest("成績須為 0–100 的數字，最多一位小數；未評分請留空。");
        if (!long.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var actorId)) return Forbid(LoginModel.Scheme);
        try
        {
            if (await ReadScopeAsync(period, departmentId, cancellationToken) is { } denied) return denied;
            // 查詢篩選與本筆評分對象分開；系主任不能藉由改隱藏欄位填他系分數。
            if (User.IsInRole(LoginModel.ChairRole) && scoreDepartmentId != DepartmentId) return Forbid(LoginModel.Scheme);
            await using var command = database.CreateCommand("SELECT public.save_application_scores($1,$2,$3,$4,$5,$6,$7)");
            command.Parameters.AddWithValue(applicationId);
            command.Parameters.AddWithValue(scoreDepartmentId);
            command.Parameters.AddWithValue(Period);
            command.Parameters.AddWithValue(actorId);
            command.Parameters.AddWithValue(scoreRevision.Value);
            command.Parameters.AddWithValue(NpgsqlTypes.NpgsqlDbType.Numeric, written is decimal w ? (object)w : DBNull.Value);
            command.Parameters.AddWithValue(NpgsqlTypes.NpgsqlDbType.Numeric, interview is decimal i ? (object)i : DBNull.Value);
            ScoreSaved = await command.ExecuteScalarAsync(cancellationToken) is long;
        }
        catch (NpgsqlException ex)
        {
            logger.LogError(ex, "評分儲存結果未能確認");
            return StatusCode(503, "儲存結果未能確認，請重新查詢成績及操作紀錄後再試。");
        }
        ScoreMessage = ScoreSaved ? $"報名編號 {applicationId} 的成績已儲存。"
            : "成績、資格或可操作範圍已變更，請核對重新載入的資料後再儲存。";
        // 查詢方法會重新建立選單，避免回傳頁面累積重複項目。
        Periods.Clear();
        Departments.Clear();
        var result = await ReadListAsync(period, departmentId, keyword?.Trim() ?? "", Math.Max(1, pageNumber), cancellationToken);
        if (!ScoreSaved && SearchError is null) Response.StatusCode = 409;
        return result;
    }

    private static bool TryScore(string? text, out decimal? score)
    {
        score = null;
        if (string.IsNullOrWhiteSpace(text)) return true;
        if (text.Length > 32) return false;
        var raw = text.Trim();
        var point = raw.IndexOf('.');
        // 先檢查原字串，避免超長小數被 decimal 解析成 0 或 100 後誤判為合法。
        if (point >= 0 && raw.Length > point + 2 && raw[(point + 2)..].Any(character => character != '0')) return false;
        if (!decimal.TryParse(raw, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out var value) || value < 0 || value > 100 || value != decimal.Round(value, 1)) return false;
        score = value;
        return true;
    }

    public static string FormatScore(decimal? value) => value?.ToString("0.0", CultureInfo.InvariantCulture) ?? "";

    private async Task<IActionResult?> ReadScopeAsync(string? period, long departmentId, CancellationToken token)
    {
        if (User.IsInRole(LoginModel.ChairRole))
        {
            if (!long.TryParse(User.FindFirstValue(LoginModel.DepartmentClaim), out var assignedId) || assignedId <= 0)
                return Forbid(LoginModel.Scheme);
            await using var command = database.CreateCommand("SELECT smtr, name FROM public.departments WHERE id = $1");
            command.Parameters.AddWithValue(assignedId);
            await using var reader = await command.ExecuteReaderAsync(token);
            if (!await reader.ReadAsync(token)) return Forbid(LoginModel.Scheme);
            Period = reader.GetString(0);
            if ((period is not null && period != Period) || (departmentId != 0 && departmentId != assignedId))
                return Forbid(LoginModel.Scheme);
            Periods.Add(Period);
            DepartmentId = assignedId;
            Departments.Add(new(assignedId, reader.GetString(1)));
            return null;
        }

        Period = period ?? CurrentPeriod;
        Periods.Add(CurrentPeriod);
        await using (var command = database.CreateCommand("""
            SELECT smtr FROM public.departments UNION SELECT smtr FROM public.applications ORDER BY smtr DESC
            """))
        await using (var reader = await command.ExecuteReaderAsync(token))
        {
            while (await reader.ReadAsync(token))
            {
                var available = reader.GetString(0);
                if (available != CurrentPeriod) Periods.Add(available);
            }
        }
        if (!Periods.Contains(Period)) return Reject("查無此招生期別。", StatusCodes.Status400BadRequest);
        await using (var command = database.CreateCommand("SELECT id, name FROM public.departments WHERE smtr = $1 ORDER BY sort_order, code"))
        {
            command.Parameters.AddWithValue(Period);
            await using var reader = await command.ExecuteReaderAsync(token);
            while (await reader.ReadAsync(token)) Departments.Add(new(reader.GetInt64(0), reader.GetString(1)));
        }
        DepartmentId = Departments.Any(department => department.Id == departmentId) ? departmentId : 0;
        return null;
    }

    private async Task<IActionResult> ReadListAsync(string? period, long departmentId, string keyword, long pageNumber,
        CancellationToken cancellationToken)
    {
        try
        {
            if (!ModelState.IsValid || departmentId < 0 || keyword.Length > 50)
                return Reject("查詢條件無效，關鍵字最多 50 個字元。", StatusCodes.Status400BadRequest);
            if (await ReadScopeAsync(period, departmentId, cancellationToken) is { } denied) return denied;
            Keyword = keyword;
            var phone = keyword.All(character => char.IsAsciiDigit(character) || "+() .-".Contains(character))
                ? string.Concat(keyword.Where(char.IsAsciiDigit)) : "";
            // 沿用原名單的同一 SQL 快照計數、分頁及取目前版本，避免文件換版時混用資料。
            await using var list = database.CreateCommand($"""
                WITH eligible AS ({EligibleApplications}), matched AS (
                    SELECT * FROM eligible
                    WHERE ($3 = '' OR strpos(lower(applicant_name), lower($3)) > 0 OR identity_number = upper($3)
                        OR ($4 <> '' AND regexp_replace(mobile, '[^0-9]', '', 'g') = $4))
                )
                SELECT totals.quantity, a.id, a.applicant_name, a.identity_number, a.mobile, a.submitted_at,
                       a.resume_mode, a.resume_text1, a.resume_text2, a.resume_text3,
                       f.kind, f.id, f.content_type,
                       a.identity_type, a.sex, a.birth_date, a.education_type, a.qualification_code,
                       a.school_name, a.school_department, a.leaving_month, a.telephone, a.email,
                       concat(a.postal_code, ' ', a.city, a.district, a.address),
                       a.emergency_name, a.emergency_relation, a.emergency_telephone, a.emergency_mobile,
                       ARRAY(SELECT department.name
                           FROM public.application_choices choice
                           JOIN public.departments department ON department.id = choice.department_id AND department.smtr = choice.smtr
                           WHERE choice.application_id = a.id AND choice.smtr = a.smtr ORDER BY choice.choice_order),
                       scores.written_score, scores.interview_score, coalesce(scores.revision, 0),
                       last_save.username, last_save.occurred_at,
                       a.score_department_id, a.score_department_name, a.choice_order, totals.students
                FROM (SELECT count(*) AS quantity, count(DISTINCT id) AS students FROM matched) totals
                LEFT JOIN LATERAL (
                    SELECT * FROM matched ORDER BY submitted_at DESC, id DESC, choice_order LIMIT $6
                    OFFSET (least($5, greatest(1, (totals.quantity + $6 - 1) / $6)) - 1) * $6
                ) a ON true
                LEFT JOIN public.application_scores scores ON scores.application_id = a.id AND scores.department_id = a.score_department_id
                LEFT JOIN LATERAL (
                    SELECT coalesce(actor.username, '帳號 #' || e.actor_id::text) AS username, e.occurred_at
                    FROM public.audit_events e
                    LEFT JOIN public.admin_accounts actor ON actor.id = e.actor_id
                    WHERE e.application_id = a.id AND e.action = 'application_score' AND e.outcome = 'succeeded'
                        AND coalesce(e.details->>'department_id', (SELECT c.department_id::text FROM public.application_choices c
                            WHERE c.application_id = a.id AND c.choice_order = 1)) = a.score_department_id::text
                    ORDER BY e.occurred_at DESC, e.id DESC LIMIT 1
                ) last_save ON true
                LEFT JOIN public.application_documents f ON f.application_id = a.id AND f.is_current
                    AND f.kind = ANY(a.required_kinds) AND f.kind <> 'statement_signature'
                ORDER BY a.submitted_at DESC, a.id DESC, a.choice_order, f.id
                """);
            list.Parameters.AddWithValue(Period);
            list.Parameters.AddWithValue(DepartmentId);
            list.Parameters.AddWithValue(Keyword);
            list.Parameters.AddWithValue(phone);
            list.Parameters.AddWithValue(pageNumber);
            list.Parameters.AddWithValue(PageSize);
            await using var rows = await list.ExecuteReaderAsync(cancellationToken);
            while (await rows.ReadAsync(cancellationToken))
            {
                TotalCount = rows.GetInt64(0);
                TotalStudentCount = rows.GetInt64(37);
                if (rows.IsDBNull(1)) continue;
                var id = rows.GetInt64(1);
                var scoreDepartment = rows.GetInt64(34);
                // 同一學生的不同志願各成一筆；文件 JOIN 的多列才合回同一筆。
                if (Applicants.LastOrDefault() is not { } last || last.Id != id || last.ScoreDepartmentId != scoreDepartment)
                    Applicants.Add(new(id, rows.GetString(2), rows.GetString(3), rows.GetString(4),
                        rows.GetFieldValue<DateTimeOffset>(5).ToOffset(TimeSpan.FromHours(8)), rows.GetString(6) == "text",
                        [ReadText(rows, 7), ReadText(rows, 8), ReadText(rows, 9)], ReadApplicantDetails(rows),
                        rows.IsDBNull(29) ? null : rows.GetDecimal(29), rows.IsDBNull(30) ? null : rows.GetDecimal(30), rows.GetInt64(31),
                        ReadText(rows, 32), rows.IsDBNull(33) ? null : rows.GetFieldValue<DateTimeOffset>(33).ToOffset(TimeSpan.FromHours(8)),
                        scoreDepartment, rows.GetString(35), rows.GetInt16(36)));
                if (!rows.IsDBNull(10))
                    Applicants[^1].Documents.Add(rows.GetString(10), new(rows.GetInt64(11), rows.GetString(12)));
            }
            PageNumber = Math.Min(pageNumber, PageCount);
            return Page();
        }
        catch (NpgsqlException ex)
        {
            logger.LogError(ex, "評分名單讀取失敗");
            return Reject("目前無法讀取評分名單，請稍後重試。", StatusCodes.Status503ServiceUnavailable);
        }
    }

    public async Task<IActionResult> OnGetDocumentAsync(long applicationId, long documentId, string? period,
        CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid || applicationId <= 0 || documentId <= 0 || string.IsNullOrEmpty(period)) return NotFound();
        try
        {
            if (await ReadScopeAsync(period, 0, cancellationToken) is { } denied) return denied;
            await using var command = database.CreateCommand($"""
                WITH eligible AS ({EligibleApplications})
                SELECT d.storage_key, d.content_type
                FROM eligible a
                JOIN public.application_documents d ON d.application_id = a.id
                WHERE a.id = $3 AND d.id = $4 AND d.is_current
                    AND d.kind = ANY(a.required_kinds) AND d.kind <> 'statement_signature'
                """);
            command.Parameters.AddWithValue(Period);
            command.Parameters.AddWithValue(DepartmentId);
            command.Parameters.AddWithValue(applicationId);
            command.Parameters.AddWithValue(documentId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken)) return NotFound();
            Response.Headers.XContentTypeOptions = "nosniff";
            return new FileStreamResult(storage.OpenRead(reader.GetString(0)), reader.GetString(1)) { EnableRangeProcessing = true };
        }
        catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            logger.LogWarning("評分頁讀取的附件 {DocumentId} 不存在", documentId);
            return NotFound("附件目前無法開啟。");
        }
        catch (NpgsqlException ex)
        {
            logger.LogError(ex, "評分附件讀取失敗");
            return StatusCode(StatusCodes.Status503ServiceUnavailable, "附件暫時無法開啟。");
        }
    }

    private PageResult Reject(string message, int status)
    {
        SearchError = message;
        Response.StatusCode = status;
        return Page();
    }

    private static string? ReadText(NpgsqlDataReader reader, int index) => reader.IsDBNull(index) ? null : reader.GetString(index);

    private static IndexModel.ApplicantDetails ReadApplicantDetails(NpgsqlDataReader rows)
    {
        var qualification = rows.GetString(17);
        return new(rows.GetString(13), rows.GetString(14), rows.GetFieldValue<DateOnly>(15), rows.GetString(16),
            QualificationOptions.Labels.GetValueOrDefault(qualification, qualification), ReadText(rows, 18), ReadText(rows, 19),
            rows.IsDBNull(20) ? null : rows.GetFieldValue<DateOnly>(20), ReadText(rows, 21), rows.GetString(22), rows.GetString(23),
            rows.GetString(24), rows.GetString(25), rows.GetString(26), rows.GetString(27), rows.GetFieldValue<string[]>(28));
    }

    public sealed record Applicant(long Id, string Name, string Identity, string Mobile, DateTimeOffset SubmittedAt,
        bool HasTextResume, string?[] ResumeText, IndexModel.ApplicantDetails Details,
        decimal? WrittenScore, decimal? InterviewScore, long ScoreRevision, string? LastSavedBy, DateTimeOffset? LastSavedAt,
        long ScoreDepartmentId, string ScoreDepartmentName, short ChoiceOrder)
    {
        public Dictionary<string, Document> Documents { get; } = [];
    }

    public sealed record Document(long Id, string ContentType);
}
