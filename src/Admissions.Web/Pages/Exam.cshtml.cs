using Admissions.Web.Registration;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using System.Text.Json;
using Npgsql;

namespace Admissions.Web.Pages;

[RequestSizeLimit(101 * 1024 * 1024)]
[RequestFormLimits(MultipartBodyLengthLimit = 25 * 1024 * 1024 + 65536, ValueLengthLimit = 262144, ValueCountLimit = 128)]
public class ExamModel(IConfiguration config, IWebHostEnvironment environment, NpgsqlDataSource database, ILogger<ExamModel> logger) : PageModel
{
    public string Flow { get; private set; } = "";
    private string Semester => config["Admissions:Semester"] ?? "DEMO";
    public IActionResult OnGet(string? flow)
    {
        if (!ConsentFlow.IsValid(HttpContext.Session, flow, Semester)) return RedirectToPage("/Agree");
        Flow = flow!;
        return Page();
    }

    public async Task<IActionResult> OnPostCheckAsync(CancellationToken cancellationToken)
    {
        var form = await Request.ReadFormAsync(cancellationToken);
        if (!ConsentFlow.IsValid(HttpContext.Session, form["flow"], Semester))
            return new JsonResult(new { message = "同意狀態已失效，請重新閱讀個資告知後填寫。" }) { StatusCode = 403 };
        if (form.Any(pair => pair.Value.Count != 1)) return BadRequest();
        var attachmentErrors = await AttachmentValidator.ValidateAsync(form, cancellationToken);
        if (attachmentErrors.Count > 0)
            return new JsonResult(new { errors = attachmentErrors, message = "請修正附件後重新檢查。" }) { StatusCode = 422 };
        try
        {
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
            // 完整檢查通過才合併；直接回傳 PDF，這一批不寫入永久儲存或報名資料表。
            var merged = await TranscriptPdfMerger.MergeAsync(form.Files.GetFiles("transcript"), cancellationToken);
            Response.Headers.CacheControl = "no-store";
            Response.Headers["X-Transcript-Pages"] = merged.PageCount.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return File(merged.Content, "application/pdf", "transcript.pdf");
        }
        catch (NpgsqlException ex)
        {
            logger.LogError(ex, "後端報名檢查無法讀取系所");
            return new JsonResult(new { message = "資料庫暫時無法使用，請稍後重試。" }) { StatusCode = 503 };
        }
        catch (InvalidDataException ex)
        {
            return new JsonResult(new { errors = new Dictionary<string, string> { ["transcript"] = ex.Message }, message = "成績單合併未完成，資料未儲存。" }) { StatusCode = 422 };
        }
    }
}
