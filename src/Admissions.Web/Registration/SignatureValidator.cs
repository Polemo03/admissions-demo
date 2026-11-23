using SkiaSharp;

namespace Admissions.Web.Registration;

public static class SignatureValidator
{
    public const int Width = 800;
    public const int Height = 240;
    public const int MaxMb = 1;
    public const string Field = "signature";

    public static async Task<string?> ValidateAsync(IReadOnlyList<IFormFile> files, CancellationToken cancellationToken)
    {
        if (files.Count != 1) return "請提供一份切結書簽名。";
        var file = files[0];
        if (file.Length <= 0 || file.Length > MaxMb * AttachmentValidator.BytesPerMegabyte)
            return $"簽名圖片不得為空或大於 {MaxMb} MB，請清除後重新簽名。";

        using var stream = file.OpenReadStream();
        var bytes = new byte[(int)file.Length];
        if (await stream.ReadAtLeastAsync(bytes, bytes.Length, false, cancellationToken) != bytes.Length)
            return "簽名圖片無法完整讀取，請重新簽名。";

        using var encoded = SKData.CreateCopy(bytes);
        using var codec = SKCodec.Create(encoded);
        if (codec is null || codec.EncodedFormat != SKEncodedImageFormat.Png || codec.FrameCount > 1
            || codec.Info.Width != Width || codec.Info.Height != Height)
            return "簽名圖片格式或尺寸不符，請在切結書簽名區重新簽名。";

        using var pixels = new SKBitmap(new SKImageInfo(Width, Height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        if (codec.GetPixels(pixels.Info, pixels.GetPixels()) != SKCodecResult.Success)
            return "簽名圖片無法完整讀取，請重新簽名。";

        // 畫布用黑色筆跡，顯示在白底上。忽略透明像素與接近白色的像素，避免空白畫布通過。
        foreach (var pixel in pixels.Pixels)
        {
            if (pixel.Alpha * (255 - Math.Max(pixel.Red, Math.Max(pixel.Green, pixel.Blue))) >= 32 * 255)
                return null;
        }
        return "切結書簽名區是空白的，請完成簽名。";
    }
}
