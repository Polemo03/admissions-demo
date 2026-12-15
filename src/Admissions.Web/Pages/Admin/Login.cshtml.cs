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
    internal const string AdministratorRole = "admin";
    internal const string ChairRole = "chair";
    internal const string DepartmentClaim = "department_id";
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
        string role;
        long? departmentId;
        try
        {
            await using var command = database.CreateCommand("""
                SELECT id, password_hash, role, department_id
                FROM public.admin_accounts WHERE username = $1 AND is_active
                """);
            command.Parameters.AddWithValue(account);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            var found = await reader.ReadAsync(cancellationToken);
            // 帳號不存在或停用時也驗證一份雜湊，並顯示相同提示。
            var result = Hasher.VerifyHashedPassword(string.Empty, found ? reader.GetString(1) : MissingPasswordHash, password);
            if (!found || result == PasswordVerificationResult.Failed)
                return Reject(InvalidLogin);
            id = reader.GetInt64(0);
            role = reader.GetString(2);
            departmentId = reader.IsDBNull(3) ? null : reader.GetInt64(3);
        }
        catch (NpgsqlException ex)
        {
            logger.LogError(ex, "管理員登入暫時無法驗證");
            return Reject("目前無法登入，請稍後重試。", StatusCodes.Status503ServiceUnavailable);
        }

        await HttpContext.SignInAsync(Scheme, CreatePrincipal(id, account, role, departmentId));
        return RedirectToPage(role == ChairRole ? "/Admin/Scoring" : "/Admin/Index");
    }

    public async Task<IActionResult> OnPostLogoutAsync()
    {
        await HttpContext.SignOutAsync(Scheme);
        return RedirectToPage("/Admin/Login");
    }

    private static ClaimsPrincipal CreatePrincipal(long id, string account, string role, long? departmentId)
    {
        var identity = new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, id.ToString(CultureInfo.InvariantCulture)),
             new Claim(ClaimTypes.Name, account), new Claim(ClaimTypes.Role, role)], Scheme);
        if (departmentId is long department)
            identity.AddClaim(new Claim(DepartmentClaim, department.ToString(CultureInfo.InvariantCulture)));
        return new ClaimsPrincipal(identity);
    }

    internal static async Task ValidatePrincipalAsync(CookieValidatePrincipalContext context)
    {
        // 每次以資料庫重建身分，停用、降權或更換系所不會沿用 Cookie 裡的舊權限。
        if (long.TryParse(context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier), out var id))
        {
            var services = context.HttpContext.RequestServices;
            try
            {
                var database = services.GetRequiredService<NpgsqlDataSource>();
                await using var command = database.CreateCommand("""
                    SELECT username, role, department_id FROM public.admin_accounts WHERE id = $1 AND is_active
                    """);
                command.Parameters.AddWithValue(id);
                await using var reader = await command.ExecuteReaderAsync(context.HttpContext.RequestAborted);
                if (await reader.ReadAsync(context.HttpContext.RequestAborted))
                {
                    context.ReplacePrincipal(CreatePrincipal(id, reader.GetString(0), reader.GetString(1),
                        reader.IsDBNull(2) ? null : reader.GetInt64(2)));
                    return;
                }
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
