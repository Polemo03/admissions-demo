using SkiaSharp;

namespace Admissions.Web.Registration;

public static class IdentityImageValidator
{
    public const long MaxFileBytes = 10 * 1024 * 1024;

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
                errors[side] = "每張證件圖片不得超過 10 MB。";
                continue;
            }
            // 依實際內容判斷格式；先限制尺寸，再解碼，避免小檔案展開為過大的圖片。
            using var stream = file.OpenReadStream();
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer, cancellationToken);
            using var encoded = SKData.CreateCopy(buffer.GetBuffer().AsSpan(0, (int)buffer.Length));
            using var codec = SKCodec.Create(encoded);
            if (codec is null)
            {
                errors[side] = "證件圖片無法讀取或內容損壞，請重新選擇並裁切。";
                continue;
            }
            if (codec.EncodedFormat is not (SKEncodedImageFormat.Jpeg or SKEncodedImageFormat.Png))
            {
                errors[side] = "證件圖片僅接受 JPG 或 PNG 格式。";
                continue;
            }
            var info = codec.Info;
            if (info.Width <= 0 || info.Height <= 0 || info.Width > 1600 || info.Height > 1600 || codec.FrameCount > 1)
            {
                errors[side] = "請重新確認裁切；圖片長寬不得超過 1600 像素，且須為單張靜態圖片。";
                continue;
            }
            using var pixels = new SKBitmap(new SKImageInfo(info.Width, info.Height, SKColorType.Rgba8888, SKAlphaType.Premul));
            if (codec.GetPixels(pixels.Info, pixels.GetPixels()) != SKCodecResult.Success)
                errors[side] = "證件圖片無法完整讀取或內容損壞，請重新選擇並裁切。";
        }
        return errors;
    }
}
