using System.Security.Cryptography;
using System.Text.Json;

namespace Admissions.Web.Registration;

internal sealed record SubmissionAttempt(Guid Flow, Guid Key, byte[] Fingerprint)
{
    public static async Task<SubmissionAttempt> ReadAsync(Guid flow, Guid key, IFormCollection form,
        CancellationToken cancellationToken)
    {
        // 比對實際欄位與檔案內容，忽略每次 HTTP 傳輸的防偽權杖及 multipart 包裝差異。
        var values = form.Where(pair => pair.Key is not ("__RequestVerificationToken" or "flow" or "submission-key"))
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => new { pair.Key, Value = pair.Value.ToString() }).ToArray();
        var files = new List<(string Field, string Name, string Hash)>();
        foreach (var file in form.Files)
        {
            using var source = file.OpenReadStream();
            var hash = await SHA256.HashDataAsync(source, cancellationToken);
            files.Add((file.Name, file.FileName, Convert.ToHexString(hash)));
        }
        // 以有邊界的 JSON 陣列保留同欄多份成績單的順序，避免串接字串產生歧義。
        var fingerprint = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new { values, files = files.Select(file => new { file.Field, file.Name, file.Hash }) }));
        return new SubmissionAttempt(flow, key, fingerprint);
    }
}
