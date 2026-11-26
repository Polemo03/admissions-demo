using System.Globalization;
using System.Security.Claims;
using Admissions.Web.Registration;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Npgsql;

namespace Admissions.Web.Pages;

[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class MyApplicationModel(NpgsqlDataSource database, IConfiguration config, IDataProtectionProvider protection, ILogger<MyApplicationModel> logger) : PageModel
{
    public string ApplicationId { get; private set; } = "";
    public string? QueryCode { get; private set; }
    public string? ReceiptUrl { get; private set; }
    public bool FirstDelivery { get; private set; }
    public DateTime? FirstDeliveryDeadline { get; private set; }
    public List<string> Choices { get; } = [];

    internal static string AccessKey(Guid key) => $"application-access:{key:N}";

    public Task<IActionResult> OnGetAsync(Guid? key, CancellationToken cancellationToken)
        => ReadApplicationAsync(key, downloadReceipt: false, cancellationToken);

    public Task<IActionResult> OnGetReceiptAsync(Guid? key, CancellationToken cancellationToken)
        => ReadApplicationAsync(key, downloadReceipt: true, cancellationToken);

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
                       CASE WHEN $2 THEN a.query_code_visible_until END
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
        }
        catch (NpgsqlException ex)
        {
            logger.LogError(ex, "讀取已建檔的報名志願失敗");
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
