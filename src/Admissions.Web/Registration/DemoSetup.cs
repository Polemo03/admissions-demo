using System.Text.Json;
using Admissions.Web.Storage;
using Microsoft.AspNetCore.Identity;
using SkiaSharp;

namespace Admissions.Web.Registration;

// 僅供首次部署的命令列使用，不提供網站端點或資料庫管理權限。
internal static class DemoSetup
{
    private record Account(string Username, string Password, string? Department);
    private record Setup(Account[] Accounts, int Count, int Mode);

    internal static async Task PrepareAsync()
    {
        var setup = JsonSerializer.Deserialize<Setup>(await Console.In.ReadToEndAsync())!;
        var hasher = new PasswordHasher<string>();
        var accounts = setup.Accounts.Select(a => new {
            a.Username, a.Department, Hash = hasher.HashPassword("", a.Password)
        }).ToArray();
        var store = new PrivateFileStore(Environment.GetEnvironmentVariable("Storage__UploadPath")!);
        var students = new List<object>();
        var logins = new List<object>();
        var files = new List<string>();
        using var font = SKTypeface.FromFile("/app/fonts/NotoSansCJKtc-Regular.ttf");
        using var text = new SKFont(font, 32);
        using var ink = new SKPaint { Color = SKColors.DarkSlateBlue, IsAntialias = true };
        try
        {
            for (int i = 0; i < setup.Count; i++)
            {
                // 使用正式登入的檢查碼規則，姓名及文件一律標示為示範。
                var prefix = $"{(char)('A' + i / 20000000)}{1 + i % 2}{i / 2 % 10000000:D7}";
                var id = Enumerable.Range(0, 10).Select(n => prefix + n)
                    .Single(value => RegistrationValidator.ClassifyIdentifier(value) != null);
                var (hash, code) = ApplicationQueryCode.Generate();
                var name = $"測試學生{i + 1:D4}";
                var status = setup.Mode switch {
                    1 => "pending", 2 => "approved",
                    _ => (i % 4) switch { 2 => "pending", 3 => "rejected", _ => "approved" }
                };
                var docs = new List<object>();
                foreach (var (kind, label) in new[] { ("id_front", "證件正面"), ("id_back", "證件反面"),
                    ("transcript", "成績單"), ("statement_signature", "切結書簽名") })
                {
                    using var surface = SKSurface.Create(new SKImageInfo(660, 220));
                    surface.Canvas.Clear(SKColors.WhiteSmoke);
                    surface.Canvas.DrawText($"{name}　{label}", 36, 85, SKTextAlign.Left, text, ink);
                    surface.Canvas.DrawText("示範附件，非真實文件", 36, 155, SKTextAlign.Left, text, ink);
                    using var image = surface.Snapshot();
                    using var png = image.Encode(SKEncodedImageFormat.Png, 100);
                    using var stream = png.AsStream();
                    var file = await store.SaveAsync(stream);
                    files.Add(file.Key);
                    docs.Add(new { kind, file.Key, file.Size, file.Sha256 });
                }
                students.Add(new { id, name, hash, status, docs });
                logins.Add(new { 姓名 = name, 證件號碼 = id, 查詢碼 = ApplicationQueryCode.Format(code),
                    初始狀態 = status switch { "approved" => "已評分", "pending" => "待審核", _ => "待補件" } });
            }
            Console.WriteLine(JsonSerializer.Serialize(new { accounts, students, logins }));
        }
        catch
        {
            foreach (var key in files) store.Delete(key);
            throw;
        }
    }
}
