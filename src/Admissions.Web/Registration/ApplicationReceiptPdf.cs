using PdfSharp;
using PdfSharp.Drawing;
using PdfSharp.Fonts;
using PdfSharp.Pdf;

namespace Admissions.Web.Registration;

internal static class ApplicationReceiptPdf
{
    private const string FontFamily = "Admissions Receipt Sans";

    internal static void ConfigureFont(string fontPath) => GlobalFontSettings.FontResolver = new ReceiptFontResolver(fontPath);

    internal static byte[] Create(string applicationId, string queryCode)
    {
        using var document = new PdfDocument();
        document.Info.Title = "招生報名憑證";
        var page = document.AddPage();
        page.Size = PageSize.A4;

        using (var graphics = XGraphics.FromPdfPage(page))
        {
            var title = new XFont(FontFamily, 28);
            var heading = new XFont(FontFamily, 17);
            var value = new XFont(FontFamily, 23);
            var body = new XFont(FontFamily, 13);
            var ink = new XSolidBrush(XColor.FromArgb(33, 50, 64));
            var accent = new XSolidBrush(XColor.FromArgb(45, 74, 96));
            var panel = new XSolidBrush(XColor.FromArgb(241, 245, 248));
            const double left = 56;
            var width = page.Width.Point - 2 * left;

            graphics.DrawRectangle(accent, left, 59, 42, 4);
            graphics.DrawString("招生報名憑證", title, ink, left, 105);
            graphics.DrawString("報名資料已送出，請等待承辦單位審核。", body, ink, left, 138);
            graphics.DrawRectangle(panel, left, 167, width, 122);
            graphics.DrawString("報名編號", body, accent, left + 22, 204);
            graphics.DrawString(applicationId, value, ink, left + 118, 206);
            graphics.DrawString("查詢碼", body, accent, left + 22, 248);
            graphics.DrawString(queryCode, value, ink, left + 118, 250);

            graphics.DrawString("注意事項", heading, ink, left, 333);
            graphics.DrawString("1. 請妥善保存本憑證與查詢碼，避免轉傳他人。", body, ink, left, 366);
            graphics.DrawString("2. 請由首頁登入「我的報名」，查看審核結果。", body, ink, left, 397);
            graphics.DrawString("3. 如有文件未通過審核，請依頁面提示補件。", body, ink, left, 428);
        }

        // 在記憶體中產生 PDF，正式下載後才由學生端保存檔案。
        using var output = new MemoryStream();
        document.Save(output, closeStream: false);
        return output.ToArray();
    }

    private sealed class ReceiptFontResolver(string fontPath) : IFontResolver
    {
        public FontResolverInfo? ResolveTypeface(string familyName, bool bold, bool italic)
            => familyName == FontFamily && !bold && !italic ? new FontResolverInfo(FontFamily) : null;

        public byte[]? GetFont(string faceName)
        {
            if (faceName != FontFamily) return null;
            // 容器建置時已準備字型，產生 PDF 時直接讀本機檔案。
            return File.ReadAllBytes(fontPath);
        }
    }
}
