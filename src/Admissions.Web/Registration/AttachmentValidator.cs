using UglyToad.PdfPig;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Exceptions;

namespace Admissions.Web.Registration;

public static class AttachmentValidator
{
    public const int BytesPerMegabyte = 1024 * 1024;
    public const int MaxTranscripts = 6;
    public const int MaxTranscriptMb = 10;
    public const int MaxResumeMb = 20;
    public const int MaxProofMb = 5;
    public const int MaxVerifiedEducationMb = 10;
    public const long MaxTranscriptBytes = MaxTranscriptMb * BytesPerMegabyte;
    // 國外學歷和居留證證明互斥。取額度較大的國外學歷組合，加上簽名上限。
    public const int MaxTotalMb = 2 * IdentityImageValidator.MaxFileMb + MaxTranscripts * MaxTranscriptMb
        + MaxResumeMb + MaxProofMb + MaxVerifiedEducationMb + SignatureValidator.MaxMb;
    public const long MaxTotalBytes = MaxTotalMb * BytesPerMegabyte;
    public const int MaxPdfPages = 50;

    public static async Task<Dictionary<string, string>> ValidateAsync(IFormCollection form, CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string>();
        if (form.Files.Sum(file => file.Length) > MaxTotalBytes)
        {
            errors["transcript"] = $"所有附件合計不得超過 {MaxTotalMb} MB。";
            return errors;
        }

        // 必填規則由後端依證號及學歷判斷，不採信前端欄位是否隱藏或停用。
        var identity = RegistrationValidator.ClassifyIdentifier(form["identifier"].ToString());
        var resident = identity?.Type == "resident";
        var foreign = identity?.Type == "national" && form["education-type"] == "foreign";
        var limits = new Dictionary<string, int>
        {
            ["transcript"] = MaxTranscripts,
            ["resume-file"] = form["resume-mode"] == "file" ? 1 : 0,
            ["financial"] = resident ? 1 : 0,
            ["chinese"] = resident ? 1 : 0,
            ["entry-exit"] = foreign ? 1 : 0,
            ["verified-education"] = foreign ? 1 : 0
        };
        if (form.Files.Any(file => file.Name is not ("id-front" or "id-back" or SignatureValidator.Field) && !limits.ContainsKey(file.Name)))
        {
            errors["transcript"] = "收到不支援的附件欄位，請重新整理後重試。";
            return errors;
        }
        var signatureError = await SignatureValidator.ValidateAsync(form.Files.GetFiles(SignatureValidator.Field), cancellationToken);
        if (signatureError is not null) errors[SignatureValidator.Field] = signatureError;
        foreach (var pair in await IdentityImageValidator.ValidateAsync(form.Files, cancellationToken)) errors.Add(pair.Key, pair.Value);
        foreach (var (field, maximum) in limits)
        {
            var files = form.Files.GetFiles(field);
            if (maximum == 0)
            {
                if (files.Count > 0) errors[field] = "目前的身分、學歷或自傳填寫方式不需上傳此附件。";
                continue;
            }
            if (files.Count == 0 || files.Count > maximum)
            {
                errors[field] = maximum == 1 ? "請提供一個附件檔案。" : $"請提供 1 至 {MaxTranscripts} 份歷年成績單。";
                continue;
            }
            var error = await ValidateFilesAsync(field, files, cancellationToken);
            if (error is not null) errors[field] = error;
        }
        return errors;
    }

    internal static async Task<string?> ValidateFilesAsync(string field, IReadOnlyList<IFormFile> files, CancellationToken cancellationToken)
    {
        var maximum = field == "transcript" ? MaxTranscripts : 1;
        if (files.Count == 0 || files.Count > maximum)
            return maximum == 1 ? "請提供一個附件檔案。" : $"請提供 1 至 {MaxTranscripts} 份歷年成績單。";

        var identity = field is "id-front" or "id-back";
        var maximumMb = field switch
        {
            "id-front" or "id-back" => IdentityImageValidator.MaxFileMb,
            "transcript" => MaxTranscriptMb,
            "resume-file" => MaxResumeMb,
            "verified-education" => MaxVerifiedEducationMb,
            _ => MaxProofMb
        };
        for (var index = 0; index < files.Count; index++)
        {
            var file = files[index];
            string? error;
            if (file.Length == 0 || file.Length > maximumMb * BytesPerMegabyte)
                error = $"檔案不得為空，且單檔不得超過 {maximumMb} MB。";
            else
            {
                using var stream = file.OpenReadStream();
                using var buffer = new MemoryStream();
                await stream.CopyToAsync(buffer, cancellationToken);
                var bytes = buffer.GetBuffer().AsSpan(0, (int)buffer.Length);
                // 證件只接受圖片，其他附件依實際內容選擇 PDF 或圖片檢查。
                error = !identity && bytes.StartsWith("%PDF-"u8) ? ValidatePdf(bytes.ToArray(), cancellationToken)
                    : IdentityImageValidator.ValidateImage(bytes, identity ? 1600 : 6000);
            }
            if (error is not null) return field == "transcript" ? $"第 {index + 1} 份成績單：{error}" : error;
        }
        return null;
    }


    private static string? ValidatePdf(byte[] bytes, CancellationToken cancellationToken)
    {
        try
        {
            // 嚴格解析文件結構並逐頁讀取；這不等於畫面渲染或報考資格審核。
            using var document = PdfDocument.Open(bytes, new ParsingOptions { UseLenientParsing = false, MaxStackDepth = 64 });
            if (document.NumberOfPages is < 1 or > MaxPdfPages) return "PDF 須有 1 至 50 頁。";
            for (var number = 1; number <= document.NumberOfPages; number++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var page = document.GetPage(number);
                if (page.Width <= 0 || page.Height <= 0) return "PDF 頁面尺寸無效。";
            }
            return null;
        }
        catch (Exception ex) when (ex is PdfDocumentEncryptedException or PdfDocumentFormatException or ArgumentException or InvalidOperationException or IOException or NotSupportedException)
        {
            return "PDF 結構或頁面無法讀取；請提供可直接開啟、不需輸入密碼的 PDF。";
        }
    }
}
