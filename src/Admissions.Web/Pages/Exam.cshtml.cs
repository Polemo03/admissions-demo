using Admissions.Web.Registration;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using System.Text.Json;
using Npgsql;

namespace Admissions.Web.Pages;

[RequestSizeLimit(21 * 1024 * 1024)]
[RequestFormLimits(MultipartBodyLengthLimit = 10 * 1024 * 1024 + 65536, ValueLengthLimit = 262144, ValueCountLimit = 128)]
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
        if (form.Files.Any(file => file.Name is not ("id-front" or "id-back"))) return BadRequest();
        var imageErrors = await IdentityImageValidator.ValidateAsync(form.Files, cancellationToken);
        if (imageErrors.Count > 0)
            return new JsonResult(new { errors = imageErrors, message = "請修正證件圖片後重新檢查。" }) { StatusCode = 422 };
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
            return new JsonResult(new { errors, message = errors.Count == 0 ? "後端文字欄位與證件正反面圖片檢查通過；其餘附件與簽名尚未送至後端驗證，報名資料未儲存。" : "請修正後端檢查發現的欄位。" }) { StatusCode = errors.Count == 0 ? 200 : 422 };
        }
        catch (NpgsqlException ex)
        {
            logger.LogError(ex, "後端報名檢查無法讀取系所");
            return new JsonResult(new { message = "資料庫暫時無法使用，請稍後重試。" }) { StatusCode = 503 };
        }
    }
}
