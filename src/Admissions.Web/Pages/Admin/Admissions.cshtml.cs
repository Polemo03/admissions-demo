using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Npgsql;
using NpgsqlTypes;

namespace Admissions.Web.Pages.Admin;

[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AdmissionsModel(NpgsqlDataSource database, IConfiguration config, ILogger<AdmissionsModel> logger) : PageModel
{
    public string Period { get; } = config["Admissions:Semester"] ?? "DEMO";
    [BindProperty] public List<SettingInput> Settings { get; set; } = [];
    public long EligibleCount { get; private set; }
    public long MissingScoreCount { get; private set; }
    public string? Message { get; private set; }
    public bool SettingsOpen { get; private set; }
    public bool HasCompleteSettings => Settings.Count > 0 && Settings.All(row => row.Revision > 0);
    public bool CanRank => EligibleCount > 0 && MissingScoreCount == 0 && HasCompleteSettings;
    public List<LotteryEntry> Lottery { get; } = [];
    public RankingRun? Ranking { get; private set; }
    public List<RankingEntry> Results { get; } = [];

    public Task<IActionResult> OnGetAsync(CancellationToken token) => LoadAsync(token);

    public async Task<IActionResult> OnPostSaveAsync(CancellationToken token)
    {
        SettingsOpen = true;
        // 系所名稱與登入者不接受表單指定；只接受欄位內容及用於防止覆寫的版次。
        if (!ModelState.IsValid || Settings.Count == 0 || Settings.Any(row =>
            !Weight(row.WrittenWeight, out var written) || !Weight(row.InterviewWeight, out var interview)
            || written + interview != 1 || !int.TryParse(row.AdmissionQuota, NumberStyles.None, CultureInfo.InvariantCulture, out _)
            || row.Revision < 0))
        {
            Message = "每系三個欄位皆必填；比重須介於 0–1 且合計為 1，正取名額須為非負整數。";
            Response.StatusCode = 400;
            return await LoadAsync(token, preserveInput: true);
        }
        try
        {
            var rows = Settings.Select(row => new {
                department_id = row.DepartmentId, written_weight = decimal.Parse(row.WrittenWeight!, CultureInfo.InvariantCulture),
                interview_weight = decimal.Parse(row.InterviewWeight!, CultureInfo.InvariantCulture),
                admission_quota = int.Parse(row.AdmissionQuota!, CultureInfo.InvariantCulture), revision = row.Revision
            });
            await using var command = database.CreateCommand("SELECT public.save_admission_settings($1, $2, $3)");
            command.Parameters.AddWithValue(Period);
            command.Parameters.AddWithValue(long.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!, CultureInfo.InvariantCulture));
            command.Parameters.AddWithValue(NpgsqlDbType.Jsonb, JsonSerializer.Serialize(rows));
            if (await command.ExecuteScalarAsync(token) is not true)
            {
                Message = "設定已變更、系所清單不符或權限已失效，請重新載入後再試。";
                Response.StatusCode = 409;
                return await LoadAsync(token, preserveInput: true);
            }
            Message = "比重與名額已儲存。";
        }
        catch (NpgsqlException ex)
        {
            logger.LogError(ex, "儲存正備取設定失敗");
            Message = "目前無法儲存，請稍後重新載入確認。";
            Response.StatusCode = 503;
            return await LoadAsync(token, preserveInput: true);
        }
        return await LoadAsync(token);
    }

    public async Task<IActionResult> OnPostRankAsync(CancellationToken token)
    {
        await LoadAsync(token);
        if (Response.StatusCode >= 400) return Page();
        if (!CanRank)
        {
            Message = MissingScoreCount > 0 ? "全部學生評分完畢後才能排序" : EligibleCount == 0
                ? "目前沒有可排序的學生。" : "請先完整儲存各系比重與名額。";
            Response.StatusCode = 409;
            return Page();
        }
        try
        {
            var previousRun = Ranking?.Id;
            await using var command = database.CreateCommand("SELECT public.rank_admissions($1, $2)");
            command.Parameters.AddWithValue(Period);
            command.Parameters.AddWithValue(long.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!, CultureInfo.InvariantCulture));
            if (await command.ExecuteScalarAsync(token) is long runId)
                Message = runId == previousRun ? "資料未變，沿用既有排序結果。" : "正備取排序已完成，學生現在可查詢結果。";
            else
            {
                Message = "資格、成績、設定或權限已變更，請重新確認後再試。";
                Response.StatusCode = 409;
            }
        }
        catch (NpgsqlException ex)
        {
            logger.LogError(ex, "正備取排序結果未能確認");
            Message = ex.SqlState == "40001" ? "排序期間資料已變更，請重新整理後再試。"
                : "排序結果未能確認，請重新載入結果及操作紀錄後再試。";
            Response.StatusCode = ex.SqlState == "40001" ? 409 : 503;
        }
        return await LoadAsync(token);
    }

    private async Task<IActionResult> LoadAsync(CancellationToken token, bool preserveInput = false)
    {
        try
        {
            await using (var command = database.CreateCommand("""
                SELECT d.id, d.name, s.written_weight, s.interview_weight, s.admission_quota, coalesce(s.revision, 0)
                FROM public.departments d LEFT JOIN public.admission_settings s ON s.department_id = d.id
                WHERE d.smtr = $1 ORDER BY d.sort_order, d.code
                """))
            {
                command.Parameters.AddWithValue(Period);
                var posted = Settings;
                Settings = [];
                await using var reader = await command.ExecuteReaderAsync(token);
                while (await reader.ReadAsync(token))
                {
                    var id = reader.GetInt64(0);
                    var row = preserveInput ? posted.FirstOrDefault(item => item.DepartmentId == id) : null;
                    row ??= new SettingInput {
                        DepartmentId = id, WrittenWeight = reader.IsDBNull(2) ? null : reader.GetDecimal(2).ToString(CultureInfo.InvariantCulture),
                        InterviewWeight = reader.IsDBNull(3) ? null : reader.GetDecimal(3).ToString(CultureInfo.InvariantCulture),
                        AdmissionQuota = reader.IsDBNull(4) ? null : reader.GetInt32(4).ToString(CultureInfo.InvariantCulture),
                        Revision = reader.GetInt64(5)
                    };
                    row.Name = reader.GetString(1);
                    Settings.Add(row);
                }
            }
            // 逐一檢查所有選填系所；學生只計一次，任一系缺分即未完成。0 分不算缺分。
            await using var counts = database.CreateCommand($"""
                WITH eligible AS ({ScoringModel.EligibleApplications})
                SELECT count(DISTINCT a.id), count(DISTINCT a.id) FILTER (WHERE s.written_score IS NULL OR s.interview_score IS NULL)
                FROM eligible a
                LEFT JOIN public.application_scores s ON s.application_id = a.id AND s.department_id = a.score_department_id
                """);
            counts.Parameters.AddWithValue(Period);
            counts.Parameters.AddWithValue(0L);
            await using (var result = await counts.ExecuteReaderAsync(token))
            {
                await result.ReadAsync(token);
                EligibleCount = result.GetInt64(0);
                MissingScoreCount = result.GetInt64(1);
            }
            Lottery.Clear();
            await using var lottery = database.CreateCommand("""
                SELECT l.application_id, a.applicant_name, l.lottery_number, l.created_at,
                    coalesce(actor.username, '帳號 #' || l.actor_id::text)
                FROM public.admission_lottery l JOIN public.applications a ON a.id = l.application_id AND a.smtr = l.smtr
                LEFT JOIN public.admin_accounts actor ON actor.id = l.actor_id
                WHERE l.smtr = $1 ORDER BY l.lottery_number
                """);
            lottery.Parameters.AddWithValue(Period);
            await using var entries = await lottery.ExecuteReaderAsync(token);
            while (await entries.ReadAsync(token))
                Lottery.Add(new(entries.GetInt64(0), entries.GetString(1), entries.GetGuid(2).ToString("N"),
                    entries.GetFieldValue<DateTimeOffset>(3).ToOffset(TimeSpan.FromHours(8)), entries.GetString(4)));
            await ReadRankingAsync(token);
        }
        catch (NpgsqlException ex)
        {
            logger.LogError(ex, "讀取正備取設定失敗");
            Message = "目前無法讀取正備取資料，請稍後再試。";
            EligibleCount = 0;
            Response.StatusCode = 503;
        }
        return Page();
    }

    private async Task ReadRankingAsync(CancellationToken token)
    {
        Results.Clear();
        Ranking = null;
        await using var command = database.CreateCommand("""
            SELECT run.id, run.version, run.created_at, actor.username,
                run.input_data IS DISTINCT FROM public.admission_ranking_input($1),
                r.application_id, r.applicant_name, r.department_id, r.department_name,
                r.choice_order, r.total_score::text, r.written_score, r.interview_score, r.lottery_number, r.status, r.rank
            FROM (SELECT * FROM public.admission_runs WHERE smtr = $1 ORDER BY version DESC LIMIT 1) run
            JOIN public.admin_accounts actor ON actor.id = run.actor_id
            LEFT JOIN LATERAL jsonb_to_recordset(run.result_data) AS r(application_id bigint, applicant_name text,
                department_id bigint, department_name text, choice_order integer, total_score numeric,
                written_score numeric, interview_score numeric, lottery_number uuid, status text, rank bigint)
                ON r.status IN ('admitted', 'waitlisted')
            ORDER BY r.department_id, CASE r.status WHEN 'admitted' THEN 0 ELSE 1 END, r.rank
            """);
        command.Parameters.AddWithValue(Period);
        await using var rows = await command.ExecuteReaderAsync(token);
        while (await rows.ReadAsync(token))
        {
            Ranking ??= new(rows.GetInt64(0), rows.GetInt64(1), rows.GetFieldValue<DateTimeOffset>(2).ToOffset(TimeSpan.FromHours(8)),
                rows.GetString(3), rows.GetBoolean(4));
            if (!rows.IsDBNull(5)) Results.Add(new(rows.GetInt64(5), rows.GetString(6), rows.GetInt64(7), rows.GetString(8),
                rows.GetInt32(9), rows.GetString(10), rows.GetDecimal(11), rows.GetDecimal(12), rows.GetGuid(13).ToString("N"),
                rows.GetString(14), rows.GetInt64(15)));
        }
    }

    private static bool Weight(string? raw, out decimal value)
    {
        raw = raw?.Trim();
        // 避免 decimal 解析超長小數時四捨五入，誤收超出範圍或合計不符的值。
        var fraction = raw?.Split('.').LastOrDefault() ?? "";
        value = 0;
        return raw is { Length: > 0 and <= 100 } && raw.All(c => char.IsAsciiDigit(c) || c == '.')
            && (fraction.Length <= 28 || fraction[28..].All(c => c == '0'))
            && decimal.TryParse(raw, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value) && value is >= 0 and <= 1;
    }

    public sealed class SettingInput
    {
        public long DepartmentId { get; set; }
        public string Name { get; set; } = "";
        public string? WrittenWeight { get; set; }
        public string? InterviewWeight { get; set; }
        public string? AdmissionQuota { get; set; }
        public long Revision { get; set; }
    }

    public sealed record LotteryEntry(long ApplicationId, string Name, string Number, DateTimeOffset CreatedAt, string Actor);
    public sealed record RankingRun(long Id, long Version, DateTimeOffset CreatedAt, string Actor, bool IsStale);
    public sealed record RankingEntry(long ApplicationId, string Name, long DepartmentId, string DepartmentName,
        int ChoiceOrder, string TotalScore, decimal WrittenScore, decimal InterviewScore, string LotteryNumber, string Status, long Rank);
}
