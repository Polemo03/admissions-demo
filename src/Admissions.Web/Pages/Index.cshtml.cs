using System.Globalization;
using System.Security.Claims;
using Admissions.Web.Registration;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;
using Npgsql;

namespace Admissions.Web.Pages;

[EnableRateLimiting("student-login")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class IndexModel(NpgsqlDataSource database, IConfiguration config, ILogger<IndexModel> logger) : PageModel
{
    private const string InvalidLogin = "證件號碼或查詢碼不正確。";
    public string? LoginError { get; private set; }
    public bool AccessExpired { get; private set; }

    public void OnGet(bool expired) => AccessExpired = expired;

    public async Task<IActionResult> OnPostLoginAsync([FromForm] string? identityNumber, [FromForm] string? queryCode,
        CancellationToken cancellationToken)
    {
        var identifier = identityNumber?.Trim().ToUpperInvariant() ?? "";
        if (identifier.Length != 10 || RegistrationValidator.ClassifyIdentifier(identifier) is not { } document
            || queryCode is null || queryCode.Length > 32)
            return Reject(InvalidLogin);

        // 顯示時的連字號可省略；比對的是正式配發的 12 個英數字。
        var code = queryCode.Trim().Replace("-", "").ToUpperInvariant();
        if (code.Length != 12) return Reject(InvalidLogin);

        long id;
        try
        {
            // 用本學期的證件資料查找，登入 Cookie 仍只保存內部報名編號。
            await using var command = database.CreateCommand("""
                SELECT id, query_code_hash FROM applications
                WHERE smtr = $1 AND identity_type = $2 AND identity_number = $3
                """);
            command.Parameters.AddWithValue(config["Admissions:Semester"] ?? "DEMO");
            command.Parameters.AddWithValue(document.Type);
            command.Parameters.AddWithValue(identifier);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            var found = await reader.ReadAsync(cancellationToken);
            var hash = found && !reader.IsDBNull(1) ? reader.GetString(1) : null;
            if (!ApplicationQueryCode.Verify(hash, code)) return Reject(InvalidLogin);
            id = reader.GetInt64(0);
        }
        catch (NpgsqlException ex)
        {
            logger.LogError(ex, "學生登入暫時無法驗證");
            return Reject("目前無法登入，請稍後重試。", StatusCodes.Status503ServiceUnavailable);
        }

        var identity = new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, id.ToString(CultureInfo.InvariantCulture))],
            CookieAuthenticationDefaults.AuthenticationScheme);
        await HttpContext.SignInAsync(new ClaimsPrincipal(identity));
        return RedirectToPage("/MyApplication");
    }

    private PageResult Reject(string message, int status = StatusCodes.Status400BadRequest)
    {
        LoginError = message;
        Response.StatusCode = status;
        return Page();
    }
}
