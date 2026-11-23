using Admissions.Web.Registration;
using Microsoft.AspNetCore.Http;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using SkiaSharp;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;
using Reader = UglyToad.PdfPig.PdfDocument;

static class TranscriptMergeChecks
{
    public static async Task RunAsync(string? artifactDirectory)
    {
        void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
        IFormFile File(byte[] bytes) => new FormFile(new MemoryStream(bytes), 0, bytes.Length, "transcript", "demo.bin");
        UglyToad.PdfPig.Core.PdfRectangle Bounds(IPdfImage image)
        {
            // 旋轉／鏡射後的四角可能反向排列，先取真正的頁面座標包圍範圍再驗證。
            var rectangle = image.BoundingBox;
            var corners = new[] { rectangle.TopLeft, rectangle.TopRight, rectangle.BottomLeft, rectangle.BottomRight };
            return new UglyToad.PdfPig.Core.PdfRectangle(corners.Min(point => point.X), corners.Min(point => point.Y), corners.Max(point => point.X), corners.Max(point => point.Y));
        }

        // 四角用不同顏色標示，可在渲染後直接看出裁切、鏡射或旋轉錯誤。
        byte[] Picture(int width, int height, SKEncodedImageFormat format)
        {
            using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque));
            using var canvas = new SKCanvas(bitmap);
            canvas.Clear(SKColors.White);
            using var paint = new SKPaint { Color = SKColors.LightGray };
            var mark = Math.Min(width, height) / 6;
            for (var y = mark; y < height - mark; y += mark)
                canvas.DrawRect(mark, y, width - mark * 2, Math.Max(1, mark / 12), paint);
            foreach (var (x, y, color) in new[] { (0, 0, SKColors.Red), (width - mark, 0, SKColors.Lime), (0, height - mark, SKColors.Blue), (width - mark, height - mark, SKColors.Yellow) })
            {
                paint.Color = color;
                canvas.DrawRect(x, y, mark, mark, paint);
            }
            using var image = SKImage.FromBitmap(bitmap);
            using var encoded = image.Encode(format, 95);
            return encoded.ToArray();
        }
        byte[] WithExif(byte[] jpeg, int origin)
        {
            // 最小的 EXIF APP1 區塊：TIFF little-endian，只有一個 Orientation 標籤。
            byte[] metadata = [0xFF, 0xE1, 0, 34, 69, 120, 105, 102, 0, 0, 73, 73, 42, 0, 8, 0, 0, 0, 1, 0, 0x12, 1, 3, 0, 1, 0, 0, 0, (byte)origin, 0, 0, 0, 0, 0, 0, 0];
            return [.. jpeg.AsSpan(0, 2), .. metadata, .. jpeg.AsSpan(2)];
        }
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        for (var number = 1; number <= 2; number++)
            builder.AddPage(PageSize.A4).AddText($"SOURCE PAGE {number}", 20, new PdfPoint(40, 750), font);
        using var sourceStream = new MemoryStream(builder.Build());
        using var original = PdfReader.Open(sourceStream, PdfDocumentOpenMode.Modify);
        original.Pages[0].CropBox = new PdfSharp.Pdf.PdfRectangle(new PdfSharp.Drawing.XPoint(18, 18), new PdfSharp.Drawing.XPoint(original.Pages[0].Width.Point - 18, original.Pages[0].Height.Point - 18));
        original.Pages[1].Rotate = 90;
        var expectedCropBox = original.Pages[0].CropBox;
        using var modified = new MemoryStream();
        original.Save(modified, false);
        var sourcePdf = modified.ToArray();
        var portrait = Picture(4800, 6000, SKEncodedImageFormat.Png);
        var landscape = Picture(6000, 2400, SKEncodedImageFormat.Png);
        var tall = Picture(1000, 6000, SKEncodedImageFormat.Png);
        var jpeg = Picture(900, 500, SKEncodedImageFormat.Jpeg);
        var rotatedJpeg = WithExif(jpeg, 6);
        var merged = await TranscriptPdfMerger.MergeAsync([File(portrait), File(sourcePdf), File(landscape), File(tall), File(rotatedJpeg)], CancellationToken.None);
        using var parsed = Reader.Open(merged.Content);
        Check(merged.PageCount == 6 && parsed.NumberOfPages == 6, "混合合併頁數錯誤。");
        Check(parsed.GetPage(2).Text.Contains("SOURCE PAGE 1") && parsed.GetPage(3).Text.Contains("SOURCE PAGE 2"), "檔案或 PDF 內頁順序錯誤。");
        foreach (var (pageNumber, width, height) in new[] { (1, 4800, 6000), (4, 6000, 2400), (5, 1000, 6000), (6, 900, 500) })
        {
            var page = parsed.GetPage(pageNumber);
            var image = page.GetImages().Single();
            var bounds = Bounds(image);
            Check(image.WidthInSamples == width && image.HeightInSamples == height, "圖片原始像素數被降低。");
            Check(bounds.Left >= 17.9 && bounds.Bottom >= 17.9 && bounds.Right <= page.Width - 17.9 && bounds.Top <= page.Height - 17.9, "圖片超出頁面可用範圍，可能被裁切。");
            var expectedRatio = pageNumber == 6 ? (double)height / width : (double)width / height;
            var visibleRatio = bounds.Width / bounds.Height;
            Check(Math.Abs(visibleRatio - expectedRatio) < 0.001, $"第 {pageNumber} 頁圖片比例錯誤：實際 {visibleRatio}，預期 {expectedRatio}。");
        }
        Check(parsed.GetPage(6).GetImages().Single().RawBytes.SequenceEqual(rotatedJpeg), "JPEG 原始壓縮資料被改寫。");
        using var importedStream = new MemoryStream(merged.Content);
        using var imported = PdfReader.Open(importedStream, PdfDocumentOpenMode.Import);
        var directImage = imported.Pages[0].Elements.GetDictionary("/Resources")?.Elements.GetDictionary("/XObject")
            ?.Elements.GetDictionary("/TranscriptImage");
        Check(directImage?.Elements.GetDictionary("/DecodeParms")?.Elements.GetInteger("/Predictor") == 15,
            "符合條件的 RGB PNG 未保留原來的無損壓縮方式。");
        Check(imported.Pages[1].CropBox == expectedCropBox && imported.Pages[2].Rotate == 90, "原 PDF 的 CropBox 或旋轉設定未保留。");

        var orientations = Enumerable.Range(1, 8).Select(origin => File(WithExif(jpeg, origin))).ToArray();
        var orientationBatch = 0;
        foreach (var batch in orientations.Chunk(AttachmentValidator.MaxTranscripts))
        {
            var oriented = await TranscriptPdfMerger.MergeAsync(batch, CancellationToken.None);
            using var orientedPdf = Reader.Open(oriented.Content);
            for (var number = 1; number <= batch.Length; number++)
            {
                var page = orientedPdf.GetPage(number);
                var image = page.GetImages().Single();
                var bounds = Bounds(image);
                Check(bounds.Left >= 17.9 && bounds.Bottom >= 17.9 && bounds.Right <= page.Width - 17.9 && bounds.Top <= page.Height - 17.9, "EXIF 方向導致圖片超出頁面。");
            }
            if (artifactDirectory is not null)
            {
                Directory.CreateDirectory(artifactDirectory);
                System.IO.File.WriteAllBytes(Path.Combine(artifactDirectory, $"merge-orientations-{++orientationBatch}.pdf"), oriented.Content);
            }
        }
        try
        {
            await TranscriptPdfMerger.MergeAsync([File(portrait), File("%PDF-1.4 broken"u8.ToArray())], CancellationToken.None);
            throw new Exception("合併遇損壞 PDF 卻未失敗。");
        }
        catch (InvalidDataException ex) { Check(ex.Message.StartsWith("第 2 份"), "合併失敗未指出檔案順序。"); }
        if (artifactDirectory is not null)
        {
            Directory.CreateDirectory(artifactDirectory);
            System.IO.File.WriteAllBytes(Path.Combine(artifactDirectory, "merge-layout.pdf"), merged.Content);
            System.IO.File.WriteAllBytes(Path.Combine(artifactDirectory, "merge-source.pdf"), sourcePdf);
            System.IO.File.WriteAllBytes(Path.Combine(artifactDirectory, "merge-portrait.png"), portrait);
            System.IO.File.WriteAllBytes(Path.Combine(artifactDirectory, "merge-landscape.png"), landscape);
            System.IO.File.WriteAllBytes(Path.Combine(artifactDirectory, "merge-tall.png"), tall);
        }
        Console.WriteLine("合併測試通過：混合順序、原像素、JPEG 原始資料、頁面邊界、CropBox、旋轉與錯誤回報。");
    }
}
