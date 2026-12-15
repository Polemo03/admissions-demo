using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Npgsql;

namespace Admissions.Web.Pages.Admin;

[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AuditModel(NpgsqlDataSource database, IConfiguration config, ILogger<AuditModel> logger) : PageModel
{
    private const int PageSize = 25;
    public string Period { get; private set; } = "";
    public long ApplicationId { get; private set; }
    public string ActionFilter { get; private set; } = "";
    public long PageNumber { get; private set; } = 1;
    public long TotalCount { get; private set; }
    public long PageCount => Math.Max(1, (TotalCount + PageSize - 1) / PageSize);
    public List<string> Periods { get; } = [];
    public List<string> Actions { get; } = [];
    public List<AuditEvent> Events { get; } = [];
    public string? SearchError { get; private set; }

    public async Task<IActionResult> OnGetAsync(string? period, long? applicationId, string? actionFilter,
        long? pageNumber, CancellationToken cancellationToken)
    {
        Period = Request.Query.ContainsKey("period") ? period?.Trim() ?? "" : config["Admissions:Semester"] ?? "DEMO";
        ApplicationId = applicationId ?? 0;
        ActionFilter = actionFilter?.Trim() ?? "";
        if (!ModelState.IsValid || ApplicationId < 0 || Period.Length > 20 || ActionFilter.Length > 100)
        {
            SearchError = "查詢條件無效，請確認期別與報名編號。";
            Response.StatusCode = 400;
            return Page();
        }
        try
        {
            await using (var periods = database.CreateCommand("SELECT smtr FROM public.applications UNION SELECT smtr FROM public.departments ORDER BY smtr DESC"))
            await using (var rows = await periods.ExecuteReaderAsync(cancellationToken))
                while (await rows.ReadAsync(cancellationToken)) Periods.Add(rows.GetString(0));
            if (Period != "" && !Periods.Contains(Period)) Periods.Insert(0, Period);
            await using (var actions = database.CreateCommand("SELECT DISTINCT action FROM public.audit_events ORDER BY action"))
            await using (var rows = await actions.ExecuteReaderAsync(cancellationToken))
                while (await rows.ReadAsync(cancellationToken)) Actions.Add(rows.GetString(0));
            if (ActionFilter != "" && !Actions.Contains(ActionFilter)) Actions.Add(ActionFilter);

            // 文件事件指向當時的版本，保留舊版關聯；全站事件也須能在「全部期別」查到。
            const string source = """
                FROM public.audit_events e
                LEFT JOIN public.application_documents d ON d.id = e.document_id
                LEFT JOIN public.applications a ON a.id = COALESCE(e.application_id, d.application_id)
                LEFT JOIN public.admin_accounts actor ON actor.id = e.actor_id
                WHERE ($1 = '' OR coalesce(a.smtr, e.details->>'smtr') = $1) AND ($2 = 0 OR a.id = $2)
                    AND ($3 = '' OR e.action = $3)
                """;
            await using (var count = database.CreateCommand("SELECT count(*) " + source))
            {
                count.Parameters.AddWithValue(Period);
                count.Parameters.AddWithValue(ApplicationId);
                count.Parameters.AddWithValue(ActionFilter);
                TotalCount = (long)(await count.ExecuteScalarAsync(cancellationToken))!;
            }
            PageNumber = Math.Clamp(pageNumber ?? 1, 1, PageCount);
            await using var command = database.CreateCommand("""
                SELECT e.id, e.occurred_at, e.actor_id, actor.username, coalesce(a.smtr, e.details->>'smtr'), a.id, a.applicant_name,
                    e.document_id, d.kind, d.version, e.action, e.outcome, e.details::text
                """ + " " + source + " ORDER BY e.occurred_at DESC, e.id DESC LIMIT 25 OFFSET $4");
            command.Parameters.AddWithValue(Period);
            command.Parameters.AddWithValue(ApplicationId);
            command.Parameters.AddWithValue(ActionFilter);
            command.Parameters.AddWithValue((PageNumber - 1) * PageSize);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                Events.Add(new(reader.GetInt64(0), reader.GetFieldValue<DateTimeOffset>(1).ToOffset(TimeSpan.FromHours(8)),
                    reader.GetInt64(2), reader.IsDBNull(3) ? null : reader.GetString(3),
                    reader.IsDBNull(4) ? null : reader.GetString(4), reader.IsDBNull(5) ? null : reader.GetInt64(5),
                    reader.IsDBNull(6) ? null : reader.GetString(6), reader.IsDBNull(7) ? null : reader.GetInt64(7),
                    reader.IsDBNull(8) ? null : reader.GetString(8), reader.IsDBNull(9) ? null : reader.GetInt32(9),
                    reader.GetString(10), reader.GetString(11), reader.IsDBNull(12) ? null : reader.GetString(12)));
            }
        }
        catch (NpgsqlException ex)
        {
            logger.LogError(ex, "讀取管理員操作紀錄失敗");
            Events.Clear();
            SearchError = "目前無法讀取操作紀錄，請稍後再試。";
            Response.StatusCode = 503;
        }
        return Page();
    }

    public static string ActionLabel(string value) => value switch
    {
        "document_review" => "文件審核", "text_resume_review" => "文字履歷審核",
        "application_review_note" => "修改審核備註", "query_code_reissue" => "重發查詢碼",
        "admin_document_receipt" => "代收補件", "application_score" => "評分異動",
        "admission_settings" => "調整比重與名額", "admission_lottery" => "配發固定籤號",
        "admission_ranking" => "排序正備取", _ => value
    };
    public static string OutcomeLabel(string value) => value switch
    {
        "succeeded" => "成功", "rejected" => "拒絕", "failed" => "失敗", _ => value
    };
    public static string DocumentLabel(string value)
        => IndexModel.DocumentKinds.FirstOrDefault(item => item.Kind == value).Label ?? value;
    public static string DetailLabel(string value) => value switch
    {
        "before" => "修改前", "after" => "修改後", "kind" => "文件種類",
        "smtr" => "招生期別", "department_id" => "系所編號",
        "lottery_number" => "固定籤號",
        "run_id" => "排序紀錄編號", "ranking_version" => "排序版本",
        "admitted_count" => "正取人數", "waitlisted_count" => "備取筆數",
        "previous_document_id" => "舊文件編號", "previous_review_revision" => "原審核序號",
        "previous_written_score" => "修改前書審成績", "written_score" => "修改後書審成績",
        "previous_interview_score" => "修改前面試成績", "interview_score" => "修改後面試成績",
        "actor_role" => "操作身分", "score_revision" => "成績版次", _ => value
    };
    public static string DetailValue(string action, JsonProperty property)
    {
        var value = property.Value.ValueKind == JsonValueKind.String
            ? property.Value.GetString()! : property.Value.ToString();
        if (property.Name == "kind") return DocumentLabel(value);
        if (action == "application_score" && property.Name == "actor_role")
            return value switch { "admin" => "管理員", "chair" => "系主任", _ => value };
        // 備註原文即使剛好等於狀態代碼，也須如實顯示。
        if ((action == "document_review" || action == "text_resume_review") &&
            (property.Name == "before" || property.Name == "after"))
            return value switch { "pending" => "pending（待審）", "approved" => "approved（通過）", "rejected" => "rejected（不通過）", _ => value };
        return property.Value.ValueKind == JsonValueKind.Null ? "無" : value;
    }
    public sealed record AuditEvent(long Id, DateTimeOffset OccurredAt, long ActorId, string? Actor,
        string? Period, long? ApplicationId, string? ApplicantName, long? DocumentId, string? Kind,
        int? Version, string Action, string Outcome, string? Details);
}
