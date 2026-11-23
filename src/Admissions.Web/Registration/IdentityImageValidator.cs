using SkiaSharp;

namespace Admissions.Web.Registration;

public static class IdentityImageValidator
{
    public const int MaxFileMb = 8;
    public const long MaxFileBytes = MaxFileMb * AttachmentValidator.BytesPerMegabyte;

    public static async Task<Dictionary<string, string>> ValidateAsync(IFormFileCollection files, CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string>();
        foreach (var side in new[] { "id-front", "id-back" })
        {
            var matching = files.GetFiles(side);
            if (matching.Count != 1 || matching[0].Length == 0)
            {
                errors[side] = "請提供一張確認裁切後的證件圖片。";
                continue;
            }
            var file = matching[0];
            if (file.Length > MaxFileBytes)
            {
                errors[side] = $"裁切後的證件圖片不得超過 {MaxFileMb} MB。";
                continue;
            }
            // 依實際內容判斷格式；先限制尺寸，再解碼，避免小檔案展開為過大的圖片。
            using var stream = file.OpenReadStream();
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer, cancellationToken);
            var error = ValidateImage(buffer.GetBuffer().AsSpan(0, (int)buffer.Length), 1600);
            if (error is not null) errors[side] = error;
        }
        return errors;
    }

    // 證件及其他附件共用解碼檢查，依用途傳入不同的尺寸上限。
    internal static string? ValidateImage(ReadOnlySpan<byte> bytes, int maxDimension)
    {
        using var encoded = SKData.CreateCopy(bytes);
        using var codec = SKCodec.Create(encoded);
        if (codec is null) return "圖片無法讀取或內容損壞，請重新選擇。";
        if (codec.EncodedFormat is not (SKEncodedImageFormat.Jpeg or SKEncodedImageFormat.Png))
            return "圖片僅接受 JPG 或 PNG 格式。";
        var info = codec.Info;
        if (info.Width <= 0 || info.Height <= 0 || info.Width > maxDimension || info.Height > maxDimension || codec.FrameCount > 1)
            return $"圖片長寬不得超過 {maxDimension} 像素，且須為單張靜態圖片。";
        using var pixels = new SKBitmap(new SKImageInfo(info.Width, info.Height, SKColorType.Rgba8888, SKAlphaType.Premul));
        return codec.GetPixels(pixels.Info, pixels.GetPixels()) == SKCodecResult.Success
            ? null : "圖片無法完整讀取或內容損壞，請重新選擇。";
    }
}
