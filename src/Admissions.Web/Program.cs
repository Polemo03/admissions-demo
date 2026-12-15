using System.Threading.RateLimiting;
using Admissions.Web.Pages.Admin;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.StaticFiles;

if (args is ["--prepare-demo"])
{
    await Admissions.Web.Registration.DemoSetup.PrepareAsync();
    return;
}

if (args is ["--hash-admin-password"])
{
    var password = Console.ReadLine();
    if (password is null || password.Length is < 12 or > 128)
    {
        Console.Error.WriteLine("管理員密碼須為 12 至 128 個字元。");
        Environment.ExitCode = 1;
        return;
    }
    Console.WriteLine(new PasswordHasher<string>().HashPassword(string.Empty, password));
    return;
}

var builder = WebApplication.CreateBuilder(args);
Admissions.Web.Registration.ApplicationReceiptPdf.ConfigureFont(builder.Configuration["Pdf:FontPath"]
    ?? Path.Combine(builder.Environment.ContentRootPath, "fonts", "NotoSansCJKtc-Regular.ttf"));
builder.Services.AddRazorPages(options =>
{
    options.Conventions.AuthorizeFolder("/Admin", LoginModel.Scheme);
    options.Conventions.AllowAnonymousToPage("/Admin/Login");
    // 除評分頁外，既有及後續新增的管理頁預設都只開放管理員。
    options.Conventions.AddFolderApplicationModelConvention("/Admin", model =>
    {
        if (model.ViewEnginePath != "/Admin/Scoring")
            model.Filters.Add(new Microsoft.AspNetCore.Mvc.Authorization.AuthorizeFilter("Administrator"));
    });
});
builder.Services.AddAuthorizationBuilder().AddPolicy(LoginModel.Scheme, policy =>
    policy.AddAuthenticationSchemes(LoginModel.Scheme).RequireAuthenticatedUser()
        .RequireRole(LoginModel.AdministratorRole, LoginModel.ChairRole))
    .AddPolicy("Administrator", policy => policy.AddAuthenticationSchemes(LoginModel.Scheme)
        .RequireAuthenticatedUser().RequireRole(LoginModel.AdministratorRole));
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(options =>
{
    options.Cookie.Name = "Admissions.Student";
    options.Cookie.SameSite = SameSiteMode.Strict;
    options.ExpireTimeSpan = TimeSpan.FromHours(2);
    options.SlidingExpiration = false;
    options.Events.OnValidatePrincipal = Admissions.Web.Pages.IndexModel.ValidateQueryCodeRevisionAsync;
}).AddCookie(LoginModel.Scheme, options =>
{
    options.Cookie.Name = "Admissions.Admin";
    options.Cookie.Path = "/Admin";
    options.Cookie.SameSite = SameSiteMode.Strict;
    options.LoginPath = "/Admin/Login";
    options.ExpireTimeSpan = TimeSpan.FromHours(2);
    options.SlidingExpiration = false;
    options.Events.OnValidatePrincipal = LoginModel.ValidatePrincipalAsync;
    options.Events.OnRedirectToAccessDenied = context =>
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return Task.CompletedTask;
    };
});
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = (context, token) => new ValueTask(
        context.HttpContext.Response.WriteAsync("登入嘗試過於頻繁，請稍後再試。", token));
    options.AddPolicy("student-login", context => LimitLogin(context, "student-login"));
    options.AddPolicy("admin-login", context => LimitLogin(context, "admin-login"));

    static RateLimitPartition<string> LimitLogin(HttpContext context, string policy) => HttpMethods.IsPost(context.Request.Method)
        ? RateLimitPartition.GetFixedWindowLimiter($"{policy}:{context.Connection.RemoteIpAddress}", _ =>
            new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) })
        : RateLimitPartition.GetNoLimiter("read");
});
builder.Services.AddDistributedMemoryCache();
builder.Services.AddSession(options =>
{
    options.IdleTimeout = TimeSpan.FromHours(2);
    options.Cookie.HttpOnly = true;
    options.Cookie.IsEssential = true;
    options.Cookie.SameSite = SameSiteMode.Strict;
});
// 只註冊私有儲存層；下載及上傳端點仍需完成登入授權與內容驗證後才能開放。
builder.Services.AddSingleton<Admissions.Web.Storage.PrivateFileStore>(services =>
{
    var environment = services.GetRequiredService<IWebHostEnvironment>();
    var configured = builder.Configuration["Storage:UploadPath"] ?? Path.Combine(environment.ContentRootPath, "data", "uploads");
    var root = Path.GetFullPath(configured);
    var publicRoot = Path.GetFullPath(environment.WebRootPath ?? Path.Combine(environment.ContentRootPath, "wwwroot"));
    var relative = Path.GetRelativePath(publicRoot, root);
    if (relative == "." || (!Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar)))
        throw new InvalidOperationException("附件儲存位置不得位於 wwwroot 內。");
    return new Admissions.Web.Storage.PrivateFileStore(root);
});
var db = builder.Configuration.GetSection("Database");
// 使用建構器組合設定，避免密碼中的特殊字元破壞連線字串。
var connectionString = new Npgsql.NpgsqlConnectionStringBuilder
{
    Host = db["Host"], Port = int.Parse(db["Port"] ?? "5432"), Database = db["Name"],
    Username = db["Username"], Password = db["Password"]
};
builder.Services.AddSingleton(Npgsql.NpgsqlDataSource.Create(connectionString.ConnectionString));
builder.Services.AddHostedService<Admissions.Web.Registration.QueryCodeDeliveryCleanup>();
builder.Services.AddDataProtection()
    .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(builder.Environment.ContentRootPath, "data", "keys")))
    .SetApplicationName("Personal.Admissions");

var app = builder.Build();
// PDF.js 的中文字碼及標準字型資源須由本機靜態檔案服務提供。
var staticContentTypes = new FileExtensionContentTypeProvider();
staticContentTypes.Mappings[".bcmap"] = "application/octet-stream";
staticContentTypes.Mappings[".pfb"] = "application/octet-stream";
staticContentTypes.Mappings[".ftl"] = "text/plain";
app.UseStaticFiles(new StaticFileOptions { ContentTypeProvider = staticContentTypes });
app.UseRouting();
app.UseRateLimiter();
app.UseSession();
app.UseAuthentication();
app.UseAuthorization();
app.MapRazorPages();
// 只讀取伺服器設定的招生學期；學生不能自行指定其他學期。
app.MapGet("/api/departments", async (Npgsql.NpgsqlDataSource dataSource, IConfiguration config, ILogger<Program> logger, CancellationToken cancellationToken) =>
{
    try
    {
        await using var command = dataSource.CreateCommand("SELECT code, name FROM departments WHERE smtr = $1 AND is_active ORDER BY sort_order, code");
        command.Parameters.AddWithValue(config["Admissions:Semester"] ?? "DEMO");
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var departments = new List<object>();
        while (await reader.ReadAsync(cancellationToken))
            departments.Add(new { id = reader.GetString(0), name = reader.GetString(1) });
        return Results.Ok(departments);
    }
    catch (Npgsql.NpgsqlException ex)
    {
        logger.LogError(ex, "讀取系所資料失敗");
        return Results.Problem("系所資料暫時無法載入。", statusCode: 503);
    }
});
app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
app.Run();
