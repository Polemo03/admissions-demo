using PdfSharp;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using SkiaSharp;

namespace Admissions.Web.Registration;

public static class TranscriptPdfMerger
{
    private const double Margin = 18; // PDF 的單位是 point；18 point 約為 6.35 mm。

    public static async Task<(byte[] Content, int PageCount)> MergeAsync(IReadOnlyList<IFormFile> files, CancellationToken cancellationToken)
    {
        if (files.Count is < 1 or > AttachmentValidator.MaxTranscripts
            || files.Sum(file => file.Length) > AttachmentValidator.MaxTotalBytes)
            throw new InvalidDataException("成績單數量或合計大小超過限制。");
        using var output = new PdfDocument();
        output.Info.Title = "歷年成績單";
        for (var index = 0; index < files.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var file = files[index];
                if (file.Length <= 0 || file.Length > AttachmentValidator.MaxTranscriptBytes)
                    throw new InvalidDataException("成績單不得為空，且單檔不得超過 25 MB。");
                using var uploaded = file.OpenReadStream();
                using var buffer = new MemoryStream();
                await uploaded.CopyToAsync(buffer, cancellationToken);
                var bytes = buffer.ToArray();
                if (bytes.AsSpan().StartsWith("%PDF-"u8))
                {
                    using var stream = new MemoryStream(bytes, false);
                    using var source = PdfReader.Open(stream, PdfDocumentOpenMode.Import);
                    if (source.PageCount is < 1 or > AttachmentValidator.MaxPdfPages)
                        throw new InvalidDataException("每份 PDF 須有 1 至 50 頁。");
                    // 依收到的檔案順序及原 PDF 內頁順序匯入，不截圖、不改紙張尺寸。
                    foreach (var page in source.Pages)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        output.AddPage(page);
                    }
                }
                else AddImagePage(output, bytes);
            }
            catch (Exception ex) when (ex is PdfReaderException or InvalidOperationException or ArgumentException or IOException or NotSupportedException)
            {
                throw new InvalidDataException($"第 {index + 1} 份成績單無法轉換或合併，請重新匯出為 PDF、JPG 或 PNG 後重試。", ex);
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        using var result = new MemoryStream();
        var pageCount = output.PageCount;
        output.Save(result, false);
        return (result.ToArray(), pageCount);
    }

    private static void AddImagePage(PdfDocument output, byte[] bytes)
    {
        // 先讀取實際像素與相機方向；不使用縮圖，也不將像素數直接當成紙張座標。
        var error = IdentityImageValidator.ValidateImage(bytes, 6000);
        if (error is not null) throw new InvalidDataException(error);
        using var data = SKData.CreateCopy(bytes);
        using var codec = SKCodec.Create(data);
        var width = codec.Info.Width;
        var height = codec.Info.Height;
        var origin = codec.EncodedOrigin;
        var swapped = (int)origin >= 5;
        var displayWidth = swapped ? height : width;
        var displayHeight = swapped ? width : height;
        var page = output.AddPage();
        page.Size = PageSize.A4;
        page.Orientation = displayWidth > displayHeight ? PageOrientation.Landscape : PageOrientation.Portrait;

        // 同時滿足可用寬、高，取兩個比例中較小者，整張圖才會落在頁面邊界內。
        // DrawImage 只改放置尺寸；嵌入原檔，不重採樣、不重新做有損 JPEG 壓縮。
        var scale = Math.Min((page.Width.Point - Margin * 2) / displayWidth,
            (page.Height.Point - Margin * 2) / displayHeight);
        var left = (page.Width.Point - displayWidth * scale) / 2;
        var top = (page.Height.Point - displayHeight * scale) / 2;
        using var stream = new MemoryStream(bytes, 0, bytes.Length, false, true);
        using var image = XImage.FromStream(stream);
        using var graphics = XGraphics.FromPdfPage(page);

        // EXIF 的旋轉／鏡射以繪圖矩陣處理，保留原始像素，並以旋正後尺寸計算置中位置。
        var transform = (int)origin switch
        {
            2 => new XMatrix(-scale, 0, 0, scale, left + width * scale, top),
            3 => new XMatrix(-scale, 0, 0, -scale, left + width * scale, top + height * scale),
            4 => new XMatrix(scale, 0, 0, -scale, left, top + height * scale),
            5 => new XMatrix(0, scale, scale, 0, left, top),
            6 => new XMatrix(0, scale, -scale, 0, left + height * scale, top),
            7 => new XMatrix(0, -scale, -scale, 0, left + height * scale, top + width * scale),
            8 => new XMatrix(0, -scale, scale, 0, left, top + width * scale),
            _ => new XMatrix(scale, 0, 0, scale, left, top)
        };
        graphics.MultiplyTransform(transform);
        graphics.DrawImage(image, 0, 0, width, height);
    }
}
