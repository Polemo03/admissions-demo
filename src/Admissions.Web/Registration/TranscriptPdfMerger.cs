using PdfSharp;
using System.Buffers.Binary;
using System.Text;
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
                    throw new InvalidDataException($"成績單不得為空，且單檔不得超過 {AttachmentValidator.MaxTranscriptMb} MB。");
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
        if (origin == SKEncodedOrigin.TopLeft && ReadRgbPngStream(bytes) is { } pngStream)
        {
            EmbedRgbPng(output, page, pngStream, width, height, scale, left, top);
            return;
        }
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

    private static byte[]? ReadRgbPngStream(ReadOnlySpan<byte> bytes)
    {
        ReadOnlySpan<byte> signature = [137, 80, 78, 71, 13, 10, 26, 10];
        if (bytes.Length < 33 || !bytes.StartsWith(signature) || !bytes.Slice(12, 4).SequenceEqual("IHDR"u8)
            || !bytes.Slice(24, 5).SequenceEqual(new byte[] { 8, 2, 0, 0, 0 }))
            return null;

        // 圖片已通過解碼驗證。只重用一般 8 位元 RGB PNG，避免忽略透明度、色彩設定或其他變體。
        using var compressed = new MemoryStream();
        bytes = bytes[8..];
        while (bytes.Length >= 12)
        {
            var length = BinaryPrimitives.ReadUInt32BigEndian(bytes);
            if (length > bytes.Length - 12) return null;
            var type = bytes.Slice(4, 4);
            var content = bytes.Slice(8, (int)length);
            if (type.SequenceEqual("IDAT"u8)) compressed.Write(content);
            else if (type.SequenceEqual("IEND"u8)) return compressed.Length > 0 ? compressed.ToArray() : null;
            else if (!type.SequenceEqual("IHDR"u8) && !type.SequenceEqual("pHYs"u8)
                && !(type.SequenceEqual("sBIT"u8) && content.SequenceEqual(new byte[] { 8, 8, 8 })))
                return null;
            bytes = bytes[((int)length + 12)..];
        }
        return null;
    }

    private static void EmbedRgbPng(PdfDocument document, PdfPage page, byte[] compressed,
        int width, int height, double scale, double left, double top)
    {
        // 保留 PNG 的無損預測與壓縮資料。PDF 閱讀器依 Predictor 15 還原每列原像素。
        var parameters = new PdfDictionary(document);
        parameters.Elements.SetInteger("/Predictor", 15);
        parameters.Elements.SetInteger("/Colors", 3);
        parameters.Elements.SetInteger("/BitsPerComponent", 8);
        parameters.Elements.SetInteger("/Columns", width);

        var image = new PdfDictionary(document);
        image.Elements.SetName("/Type", "/XObject");
        image.Elements.SetName("/Subtype", "/Image");
        image.Elements.SetInteger("/Width", width);
        image.Elements.SetInteger("/Height", height);
        image.Elements.SetName("/ColorSpace", "/DeviceRGB");
        image.Elements.SetInteger("/BitsPerComponent", 8);
        image.Elements.SetBoolean("/Interpolate", true);
        image.Elements.SetName("/Filter", "/FlateDecode");
        image.Elements.SetObject("/DecodeParms", parameters);
        image.CreateStream(compressed);
        document.Internals.AddObject(image);

        var images = new PdfDictionary(document);
        images.Elements.SetReference("/TranscriptImage", image);
        var resources = new PdfDictionary(document);
        resources.Elements.SetObject("/XObject", images);
        page.Elements.SetObject("/Resources", resources);

        // PDF 頁面從左下角起算；沿用上方的尺寸與置中位置，只換算 Y 座標。
        var bottom = page.Height.Point - top - height * scale;
        var drawImage = FormattableString.Invariant($"q {width * scale:F8} 0 0 {height * scale:F8} {left:F8} {bottom:F8} cm /TranscriptImage Do Q\n");
        page.Contents.AppendContent().CreateStream(Encoding.ASCII.GetBytes(drawImage));
    }
}
