using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;
using Npgsql;

namespace Admissions.Web.Pages.Admin;

[EnableRateLimiting("admin-login")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class LoginModel(NpgsqlDataSource database, ILogger<LoginModel> logger) : PageModel
{
    internal const string Scheme = "Admin";
    private const string InvalidLogin = "帳號或密碼不正確。";
    private static readonly PasswordHasher<string> Hasher = new();
    private static readonly string MissingPasswordHash = Hasher.HashPassword(string.Empty, Guid.NewGuid().ToString("N"));

    public string? Username { get; private set; }
    public string? LoginError { get; private set; }

    public async Task<IActionResult> OnPostAsync([FromForm] string? username, [FromForm] string? password,
        CancellationToken cancellationToken)
    {
        var account = username?.Trim().ToLowerInvariant() ?? "";
        if (account.Length is < 1 or > 64 || password is null || password.Length is < 12 or > 128)
            return Reject(InvalidLogin);
        Username = account;

        long id;
        try
        {
            await using var command = database.CreateCommand("""
                SELECT id, password_hash FROM public.admin_accounts WHERE username = $1 AND is_active
                """);
            command.Parameters.AddWithValue(account);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            var found = await reader.ReadAsync(cancellationToken);
            // 帳號不存在或停用時也驗證一份雜湊，並顯示相同提示。
            var result = Hasher.VerifyHashedPassword(string.Empty, found ? reader.GetString(1) : MissingPasswordHash, password);
            if (!found || result == PasswordVerificationResult.Failed)
                return Reject(InvalidLogin);
            id = reader.GetInt64(0);
        }
        catch (NpgsqlException ex)
        {
            logger.LogError(ex, "管理員登入暫時無法驗證");
            return Reject("目前無法登入，請稍後重試。", StatusCodes.Status503ServiceUnavailable);
        }

        var identity = new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, id.ToString(CultureInfo.InvariantCulture)),
             new Claim(ClaimTypes.Name, account)], Scheme);
        await HttpContext.SignInAsync(Scheme, new ClaimsPrincipal(identity));
        return RedirectToPage("/Admin/Index");
    }

    internal static async Task ValidatePrincipalAsync(CookieValidatePrincipalContext context)
    {
        // 每次進後台都確認帳號仍啟用，停用後既有 Cookie 也不能繼續使用。
        if (long.TryParse(context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier), out var id))
        {
            var services = context.HttpContext.RequestServices;
            try
            {
                var database = services.GetRequiredService<NpgsqlDataSource>();
                await using var command = database.CreateCommand("SELECT 1 FROM public.admin_accounts WHERE id = $1 AND is_active");
                command.Parameters.AddWithValue(id);
                if (await command.ExecuteScalarAsync(context.HttpContext.RequestAborted) is not null)
                    return;
            }
            catch (NpgsqlException ex)
            {
                services.GetRequiredService<ILogger<LoginModel>>().LogError(ex, "暫時無法驗證管理員帳號");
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
