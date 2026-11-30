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
    private const string QueryCodeRevisionClaim = "query-code-revision";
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
        long revision;
        try
        {
            // 以本期證號確認學生身分，Cookie 記錄報名編號和查詢碼版次。
            await using var command = database.CreateCommand("""
                SELECT id, query_code_hash, query_code_revision FROM applications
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
            revision = reader.GetInt64(2);
        }
        catch (NpgsqlException ex)
        {
            logger.LogError(ex, "學生登入暫時無法驗證");
            return Reject("目前無法登入，請稍後重試。", StatusCodes.Status503ServiceUnavailable);
        }

        var identity = new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, id.ToString(CultureInfo.InvariantCulture)),
             new Claim(QueryCodeRevisionClaim, revision.ToString(CultureInfo.InvariantCulture))],
            CookieAuthenticationDefaults.AuthenticationScheme);
        await HttpContext.SignInAsync(new ClaimsPrincipal(identity));
        return RedirectToPage("/MyApplication");
    }

    internal static async Task ValidateQueryCodeRevisionAsync(CookieValidatePrincipalContext context)
    {
        // 022 前登入的 Cookie 視為第 0 版，重發後也會一起失效。
        if (long.TryParse(context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier), out var id) &&
            long.TryParse(context.Principal?.FindFirstValue(QueryCodeRevisionClaim) ?? "0", out var revision))
        {
            var services = context.HttpContext.RequestServices;
            try
            {
                var database = services.GetRequiredService<NpgsqlDataSource>();
                await using var command = database.CreateCommand("SELECT 1 FROM public.applications WHERE id = $1 AND query_code_revision = $2");
                command.Parameters.AddWithValue(id);
                command.Parameters.AddWithValue(revision);
                if (await command.ExecuteScalarAsync(context.HttpContext.RequestAborted) is not null)
                    return;
            }
            catch (NpgsqlException ex)
            {
                services.GetRequiredService<ILogger<IndexModel>>().LogError(ex, "學生登入狀態暫時無法確認");
            }
        }
        context.RejectPrincipal();
    }

    private PageResult Reject(string message, int status = StatusCodes.Status400BadRequest)
    {
        LoginError = message;
        Response.StatusCode = status;
        return Page();
    }
}
