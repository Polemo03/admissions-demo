using Admissions.Web.Registration;
using Microsoft.AspNetCore.Http;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using SkiaSharp;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Writer;

void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
var data = new Dictionary<string,string> {
    ["applicant-name"]="示範學生",["identifier"]="A123456789",["sex"]="male",["birth-date"]="2000-01-01",
    ["mobile"]="0000000000",["email"]="demo@example.com",["city"]="桃園市",["district"]="中壢區",["postal-code"]="320",["address"]="示範地址",
    ["emergency-name"]="示範聯絡人",["emergency-relation"]="其他",["emergency-telephone"]="0000000000",["emergency-mobile"]="0000000000",
    ["education-type"]="domestic",["qualification"]="08",["resume-mode"]="file",["preference-1"]="DEMO-CS"
};
var departments = new HashSet<string> { "DEMO-CS", "DEMO-EE" };
var addresses = new Dictionary<string,string> { ["桃園市/中壢區"]="320" };
var today = new DateOnly(2026,11,18);
Check(RegistrationValidator.Validate(data,departments,addresses,today).Count == 0,"有效文字資料未通過。");
foreach (var (key,value) in new[] {("identifier","A123456788"),("sex","female"),("birth-date","2030-01-01"),("postal-code","999"),("preference-1","OTHER"),("applicant-name","   ")})
{
    var changed = new Dictionary<string,string>(data) { [key]=value };
    Check(RegistrationValidator.Validate(changed,departments,addresses,today).Count > 0,"錯誤欄位未拒絕："+key);
}
var duplicate = new Dictionary<string,string>(data) { ["preference-2"]="DEMO-CS" };
Check(RegistrationValidator.Validate(duplicate,departments,addresses,today).ContainsKey("preference-2"),"重複志願未拒絕。");
var gap = new Dictionary<string,string>(data) { ["preference-3"]="DEMO-EE" };
Check(RegistrationValidator.Validate(gap,departments,addresses,today).ContainsKey("preference-3"),"志願跳號未拒絕。");
Check(RegistrationValidator.ClassifyIdentifier("A800000014")?.Type == "resident","新式統號錯誤。");
Check(RegistrationValidator.ClassifyIdentifier("AB00000001")?.Sex == "female","舊式統號錯誤。");
var foreign = new Dictionary<string,string>(data) { ["identifier"]="A800000014",["education-type"]="foreign" };
Check(RegistrationValidator.Validate(foreign,departments,addresses,today).ContainsKey("education-type"),"學歷限制未生效。");
var session = new TestSession();
var first = ConsentFlow.Create(session,"DEMO");
var second = ConsentFlow.Create(session,"DEMO");
Check(ConsentFlow.IsValid(session,first,"DEMO") && ConsentFlow.IsValid(session,second,"DEMO"),"分頁流程互相覆寫。");
Check(!ConsentFlow.IsValid(new TestSession(),first,"DEMO") && !ConsentFlow.IsValid(session,first,"OTHER"),"同意流程未限制工作階段或學期。");
session.SetString("consent:"+first,JsonSerializer.Serialize(new ConsentRecord("DEMO",DateTimeOffset.UtcNow.AddHours(-3),ConsentFlow.Version)));
Check(!ConsentFlow.IsValid(session,first,"DEMO"),"過期同意未拒絕。");
Console.WriteLine("後端規則測試通過。");

// 使用程式產生色塊圖片，不使用真實證件或個資。
byte[] Picture(SKEncodedImageFormat format, int width = 40, int height = 25)
{
    using var bitmap = new SKBitmap(width, height);
    bitmap.Erase(SKColors.SteelBlue);
    using var image = SKImage.FromBitmap(bitmap);
    using var encoded = image.Encode(format, 90);
    return encoded.ToArray();
}
var png = Picture(SKEncodedImageFormat.Png);
var jpeg = Picture(SKEncodedImageFormat.Jpeg);
byte[] SignatureSample(bool signed)
{
    using var bitmap = new SKBitmap(SignatureValidator.Width, SignatureValidator.Height);
    bitmap.Erase(SKColors.Transparent);
    using var canvas = new SKCanvas(bitmap);
    using var ink = new SKPaint { Color = SKColors.Black, StrokeWidth = 3 };
    if (signed) canvas.DrawLine(80, 120, 250, 160, ink);
    using var image = SKImage.FromBitmap(bitmap);
    using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
    return encoded.ToArray();
}
var signedPng = SignatureSample(true);
var blankSignature = SignatureSample(false);
IFormFile File(string name, byte[] bytes, long? length = null) => new FormFile(new MemoryStream(bytes), 0, length ?? bytes.Length, name, "renamed.jpg") { Headers = new HeaderDictionary(), ContentType = "image/jpeg" };
var validSignatureError = await SignatureValidator.ValidateAsync([File("signature", signedPng)], CancellationToken.None);
Check(validSignatureError is null, $"可見的 PNG 簽名未通過：{validSignatureError}");
async Task<Dictionary<string, string>> Images(params IFormFile[] files)
{
    var collection = new FormFileCollection();
    foreach (var file in files) collection.Add(file);
    return await IdentityImageValidator.ValidateAsync(collection, CancellationToken.None);
}
Check((await Images(File("id-front", png), File("id-back", jpeg))).Count == 0, "有效 PNG/JPEG 未通過（應依內容而非檔名判斷）。");
Check((await Images()).Count == 2, "缺少正反面未拒絕。");
Check((await Images(File("id-front", png))).ContainsKey("id-back"), "缺少反面未拒絕。");
Check((await Images(File("id-front", png), File("id-front", png), File("id-back", png))).ContainsKey("id-front"), "正面欄位夾帶兩個檔案未拒絕。");
foreach (var invalid in new[] { Array.Empty<byte>(), System.Text.Encoding.UTF8.GetBytes("not an image"), png[..24], jpeg[..(jpeg.Length / 2)], Picture(SKEncodedImageFormat.Png, 1601, 1), Picture(SKEncodedImageFormat.Webp) })
    Check((await Images(File("id-front", invalid), File("id-back", png))).ContainsKey("id-front"), "無效、截斷、過大尺寸或非 JPG/PNG 未拒絕。");
Check((await Images(File("id-front", png, IdentityImageValidator.MaxFileBytes + 1), File("id-back", png))).ContainsKey("id-front"), "超過 8 MB 未拒絕。");
Check((await Images(File("id-front", png, IdentityImageValidator.MaxFileBytes), File("id-back", png))).Count == 0, "8 MB 邊界被誤拒。");
Console.WriteLine("證件圖片測試通過：PNG/JPEG、缺件、同欄位多檔、空檔、非圖片內容、檔案資料不完整、尺寸與大小限制。");

byte[] Pdf(int pages)
{
    var builder = new PdfDocumentBuilder();
    for (var i = 0; i < pages; i++) builder.AddPage(PageSize.A4);
    return builder.Build();
}
var pdf = Pdf(2);
async Task<Dictionary<string, string>> Attachments(Dictionary<string, string> values, params IFormFile[] documents)
{
    var files = new FormFileCollection { File("id-front", png), File("id-back", jpeg), File("signature", signedPng) };
    foreach (var file in documents) files.Add(file);
    return await AttachmentValidator.ValidateAsync(new FormCollection(values.ToDictionary(pair => pair.Key, pair => new Microsoft.Extensions.Primitives.StringValues(pair.Value)), files), CancellationToken.None);
}
var textResume = new Dictionary<string, string>(data) { ["resume-mode"] = "text", ["resume-1"] = "Demo strengths", ["resume-2"] = "Demo skills" };
Check((await Attachments(data, File("transcript", pdf), File("transcript", png), File("resume-file", pdf))).Count == 0, "混合 PDF/圖片與檔案自傳未通過。");
Check((await Attachments(textResume, File("transcript", jpeg))).Count == 0, "文字自傳不應要求自傳檔案。");
Check((await Attachments(data, File("transcript", png))).ContainsKey("resume-file"), "檔案自傳缺件未拒絕。");
Check((await Attachments(textResume)).ContainsKey("transcript"), "缺少成績單未拒絕。");
Check((await Attachments(textResume, Enumerable.Range(0, AttachmentValidator.MaxTranscripts + 1).Select(_ => File("transcript", png)).ToArray())).ContainsKey("transcript"), "超過 6 份成績單未拒絕。");
var badSecond = await Attachments(textResume, File("transcript", pdf), File("transcript", "%PDF-1.4 broken"u8.ToArray()));
Check(badSecond.TryGetValue("transcript", out var secondError) && secondError.StartsWith("第 2 份"), "未指出損壞的第二份成績單。");
foreach (var invalid in new[] { Array.Empty<byte>(), "not a PDF or image"u8.ToArray(), Pdf(51), Picture(SKEncodedImageFormat.Png, 6001, 1), Picture(SKEncodedImageFormat.Webp) })
    Check((await Attachments(textResume, File("transcript", invalid))).ContainsKey("transcript"), "空檔、非支援內容、PDF 頁數或圖片尺寸限制未生效。");
Check((await Attachments(textResume, File("transcript", Picture(SKEncodedImageFormat.Png, 1601, 1)))).Count == 0, "一般附件錯用證件 1600 像素上限。");
Check((await Attachments(data, File("transcript", png), File("resume-file", png), File("resume-file", pdf))).ContainsKey("resume-file"), "單檔欄位夾帶多檔未拒絕。");
Check((await Attachments(textResume, File("transcript", png), File("resume-file", pdf))).ContainsKey("resume-file"), "文字自傳模式夾帶舊自傳檔案未拒絕。");
Check((await Attachments(textResume, File("transcript", png), File("financial", png))).ContainsKey("financial"), "本國籍國內學歷夾帶不需的附件未拒絕。");
Check((await Attachments(textResume, File("transcript", png), File("unknown", png))).ContainsKey("transcript"), "未知附件欄位未拒絕。");
Check((await Attachments(textResume, File("transcript", png, AttachmentValidator.MaxTranscriptBytes))).Count == 0, "成績單 10 MB 邊界被誤拒。");
Check((await Attachments(textResume, File("transcript", png, AttachmentValidator.MaxTranscriptBytes + 1))).ContainsKey("transcript"), "成績單單檔超過 10 MB 未拒絕。");
Check((await Attachments(data, File("transcript", png), File("resume-file", png, 20L * 1024 * 1024))).Count == 0, "自傳／履歷 20 MB 邊界被誤拒。");
Check((await Attachments(data, File("transcript", png), File("resume-file", png, 20L * 1024 * 1024 + 1))).ContainsKey("resume-file"), "自傳／履歷超過 20 MB 未拒絕。");
Check((await Attachments(textResume, File("transcript", png, AttachmentValidator.MaxTotalBytes))).ContainsKey("transcript"), "含證件的附件總大小限制未生效。");
var residentData = new Dictionary<string, string>(textResume) { ["identifier"] = "A800000014" };
var residentMissing = await Attachments(residentData, File("transcript", png));
Check(residentMissing.ContainsKey("financial") && residentMissing.ContainsKey("chinese"), "居留證的財力及 A2 證明缺件未拒絕。");
Check((await Attachments(residentData, File("transcript", pdf), File("financial", png), File("chinese", pdf))).Count == 0, "居留證附件完整仍未通過。");
var foreignData = new Dictionary<string, string>(textResume) { ["education-type"] = "foreign" };
var foreignMissing = await Attachments(foreignData, File("transcript", png));
Check(foreignMissing.ContainsKey("entry-exit") && foreignMissing.ContainsKey("verified-education"), "國外學歷的出入境及學歷驗證缺件未拒絕。");
Check((await Attachments(foreignData, File("transcript", pdf), File("entry-exit", png), File("verified-education", pdf))).Count == 0, "國外學歷附件完整仍未通過。");
Console.WriteLine("其餘附件測試通過：混合格式、必填條件、數量、PDF 解析與頁數、圖片尺寸、單檔與總大小。");
await TranscriptMergeChecks.RunAsync(args.Length == 2 && args[0] == "--preview-fixtures" ? args[1] : null);

// 產生不含個資的固定樣本，供瀏覽器重現縮圖、分次選檔及排序操作。
if (args.Length == 2 && args[0] == "--preview-fixtures")
{
    Directory.CreateDirectory(args[1]);
    var builder = new PdfDocumentBuilder();
    var font = builder.AddStandard14Font(UglyToad.PdfPig.Fonts.Standard14Fonts.Standard14Font.Helvetica);
    for (var i = 1; i <= 2; i++)
        builder.AddPage(PageSize.A4).AddText($"DEMO TRANSCRIPT - PAGE {i}", 20, new UglyToad.PdfPig.Core.PdfPoint(40, 760), font);
    System.IO.File.WriteAllBytes(Path.Combine(args[1], "demo-transcript.pdf"), builder.Build());
    System.IO.File.WriteAllBytes(Path.Combine(args[1], "demo-transcript.png"), Picture(SKEncodedImageFormat.Png, 600, 850));
    Console.WriteLine("預覽樣本已產生。");
}
else if (args.Length > 0)
{
    using var client = new HttpClient(new HttpClientHandler { CookieContainer=new CookieContainer(), AllowAutoRedirect=false }) { BaseAddress=new Uri(args[0]) };
    // 先讓伺服器檢查請求長度，避免大檔在尚未傳完時被斷線而讀不到 413 回應。
    client.DefaultRequestHeaders.ExpectContinue = true;
    foreach (var asset in new[] { "/vendor/pdfjs/pdf.mjs", "/vendor/pdfjs/pdf.worker.mjs", "/vendor/pdfjs/cmaps/78-EUC-H.bcmap", "/vendor/pdfjs/standard_fonts/FoxitDingbats.pfb" })
        Check((await client.GetAsync(asset)).StatusCode == HttpStatusCode.OK, "PDF 縮圖的本機資源無法讀取：" + asset);
    Check((await client.GetAsync("/Exam")).StatusCode == HttpStatusCode.Redirect,"可略過同意進入 Exam。");
    string Token(string html) => WebUtility.HtmlDecode(Regex.Match(html,"name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value);
    var agree = await client.GetStringAsync("/Agree");
    var csrf = Token(agree);
    Check(csrf.Length > 0,"未產生防偽權杖。");
    Check((await client.PostAsync("/Agree",new FormUrlEncodedContent(new Dictionary<string,string>{{"consent","true"}}))).StatusCode == HttpStatusCode.BadRequest,"缺防偽權杖未拒絕。");
    var rejected = await client.PostAsync("/Agree",new FormUrlEncodedContent(new Dictionary<string,string>{{"__RequestVerificationToken",csrf}}));
    Check(rejected.StatusCode == HttpStatusCode.OK && rejected.Headers.Location is null,"未勾選也建立流程。");
    var accepted = await client.PostAsync("/Agree",new FormUrlEncodedContent(new Dictionary<string,string>{{"consent","true"},{"__RequestVerificationToken",csrf}}));
    Check(accepted.StatusCode == HttpStatusCode.Redirect,"同意未建立流程。");
    var target = accepted.Headers.Location!.ToString();
    var flow = target.Split("flow=")[1];
    var exam = await client.GetStringAsync(target);
    var body = new Dictionary<string,string>(data) { ["flow"]=flow,["__RequestVerificationToken"]=Token(exam) };
    Task<HttpResponseMessage> PostImages(params (string Name, byte[] Bytes)[] files)
        => PostWithSignature(signedPng, files);
    Task<HttpResponseMessage> PostWithSignature(byte[]? signature, params (string Name, byte[] Bytes)[] files)
        => PostApplication("Check", signature, files);
    async Task<HttpResponseMessage> PostApplication(string handler, byte[]? signature, params (string Name, byte[] Bytes)[] files)
    {
        using var content = new MultipartFormDataContent();
        foreach (var pair in body) content.Add(new StringContent(pair.Value), pair.Key);
        foreach (var file in files.Append((Name: "transcript", Bytes: pdf)))
            content.Add(new ByteArrayContent(file.Bytes), file.Name, "demo.bin");
        if (signature is not null)
            content.Add(new ByteArrayContent(signature), "signature", "signature.png");
        if (!files.Any(file => file.Name == "resume-file"))
            content.Add(new ByteArrayContent(png), "resume-file", "demo.bin");
        return await client.PostAsync($"/Exam?handler={handler}", content);
    }
    var valid = await PostImages(("id-front", png), ("id-back", jpeg));
    Check(valid.StatusCode == HttpStatusCode.OK && valid.Content.Headers.ContentType?.MediaType == "application/pdf", "有效請求未回傳合併 PDF。");
    using (var merged = UglyToad.PdfPig.PdfDocument.Open(await valid.Content.ReadAsByteArrayAsync()))
        Check(merged.NumberOfPages == 2 && valid.Headers.GetValues("X-Transcript-Pages").Single() == "2", "HTTP 合併頁數錯誤。");
    foreach (var invalid in new byte[]?[] { null, blankSignature, signedPng[..24], jpeg, new byte[1024 * 1024 + 1] })
    {
        using var result = await PostWithSignature(invalid, ("id-front", png), ("id-back", jpeg));
        using var json = JsonDocument.Parse(await result.Content.ReadAsStringAsync());
        Check(result.StatusCode == HttpStatusCode.UnprocessableEntity
            && json.RootElement.GetProperty("errors").TryGetProperty("signature", out _),
            "HTTP 缺簽名、空白、破損、非 PNG 或超過 1 MB 未回傳簽名欄位錯誤。");
    }
    Check((await PostImages(("id-front", png), ("id-back", jpeg), ("signature", signedPng))).StatusCode
        == HttpStatusCode.UnprocessableEntity, "HTTP 多份簽名未拒絕。");
    var ordered = await PostImages(("id-front", png), ("id-back", png), ("transcript", jpeg));
    using (var merged = UglyToad.PdfPig.PdfDocument.Open(await ordered.Content.ReadAsByteArrayAsync()))
        Check(merged.NumberOfPages == 3 && merged.GetPage(1).GetImages().Count() == 1, "HTTP 未依成績單收到順序合併。");
    var largeTranscript = new byte[11 * 1024 * 1024];
    png.CopyTo(largeTranscript, 0);
    Check((await PostImages(("id-front", png), ("id-back", png), ("transcript", largeTranscript))).StatusCode == HttpStatusCode.UnprocessableEntity, "HTTP 成績單超過 10 MB 未拒絕。");
    var fullSizeResume = new byte[20 * 1024 * 1024];
    png.CopyTo(fullSizeResume, 0);
    Check((await PostImages(("id-front", png), ("id-back", png), ("resume-file", fullSizeResume))).StatusCode == HttpStatusCode.OK, "HTTP 自傳／履歷 20 MB 邊界被誤拒。");
    Check((await PostImages(("id-front", png))).StatusCode == HttpStatusCode.UnprocessableEntity, "HTTP 缺反面未拒絕。");
    var invalidImage = await PostImages(("id-front", System.Text.Encoding.UTF8.GetBytes("fake jpg")), ("id-back", png));
    Check(invalidImage.StatusCode == HttpStatusCode.UnprocessableEntity && (await invalidImage.Content.ReadAsStringAsync()).Contains("id-front"), "HTTP 偽裝圖片未回傳欄位錯誤。");
    Check((await PostImages(("id-front", png), ("id-front", png), ("id-back", png))).StatusCode == HttpStatusCode.UnprocessableEntity, "HTTP 正面欄位夾帶兩個檔案未拒絕。");
    Check((await PostImages(("id-front", png), ("id-back", png), ("unknown", png))).StatusCode == HttpStatusCode.UnprocessableEntity, "HTTP 未知附件欄位未拒絕。");
    var badTranscript = await PostImages(("id-front", png), ("id-back", png), ("transcript", png), ("transcript", "%PDF-1.4 broken"u8.ToArray()));
    using var badTranscriptResult = JsonDocument.Parse(await badTranscript.Content.ReadAsStringAsync());
    Check(badTranscript.StatusCode == HttpStatusCode.UnprocessableEntity && badTranscriptResult.RootElement.GetProperty("errors").GetProperty("transcript").GetString()!.StartsWith("第 2 份"), "HTTP 成績單未依收到的順序檢查或未指出第二份錯誤。");
    body["identifier"] = "A800000014";
    var missingResidentProof = await PostImages(("id-front", png), ("id-back", png));
    Check(missingResidentProof.StatusCode == HttpStatusCode.UnprocessableEntity && (await missingResidentProof.Content.ReadAsStringAsync()).Contains("financial"), "HTTP 居留證缺件未回傳欄位錯誤。");
    Check((await PostImages(("id-front", png), ("id-back", png), ("financial", pdf), ("chinese", png))).StatusCode == HttpStatusCode.OK, "HTTP 居留證完整附件未通過。");
    body["identifier"] = data["identifier"];
    body["education-type"] = "foreign";
    Check((await PostImages(("id-front", png), ("id-back", png))).StatusCode == HttpStatusCode.UnprocessableEntity, "HTTP 國外學歷缺件未拒絕。");
    Check((await PostImages(("id-front", png), ("id-back", png), ("entry-exit", pdf), ("verified-education", png))).StatusCode == HttpStatusCode.OK, "HTTP 國外學歷完整附件未通過。");
    body["education-type"] = "domestic";
    Check((await PostImages(("id-front", new byte[IdentityImageValidator.MaxFileBytes + 1]), ("id-back", png))).StatusCode == HttpStatusCode.UnprocessableEntity, "HTTP 超過單檔限制未拒絕。");
    var oversizedRequest = await PostImages(("id-front", new byte[(int)AttachmentValidator.MaxTotalBytes + 2 * AttachmentValidator.BytesPerMegabyte]), ("id-back", png));
    // Razor Pages 防偽驗證會先讀取表單；超限可能由該層轉成 400，或由伺服器直接回 413。
    Check(oversizedRequest.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.RequestEntityTooLarge, "HTTP 總請求未拒絕，狀態：" + oversizedRequest.StatusCode);
    body["preference-1"]="OTHER";
    Check((await PostImages(("id-front", png), ("id-back", png))).StatusCode == HttpStatusCode.UnprocessableEntity,"偽造系所未拒絕。");
    body["flow"]=Guid.NewGuid().ToString("N");
    Check((await PostImages(("id-front", png), ("id-back", png))).StatusCode == HttpStatusCode.Forbidden,"偽造同意未拒絕。");
    Console.WriteLine("HTTP 驗證通過：同意、防偽、混合附件、居留證／國外學歷條件、PDF 錯誤、大小限制、偽造系所與流程。");

    var submissionIds = new[] { ("id-front", png), ("id-back", jpeg) };
    Check((await PostApplication("Submit", signedPng, submissionIds)).StatusCode == HttpStatusCode.Forbidden,
        "正式送出未拒絕無效同意流程。");
    body["flow"] = flow;
    var submissionToken = body["__RequestVerificationToken"];
    body.Remove("__RequestVerificationToken");
    Check((await PostApplication("Submit", signedPng, submissionIds)).StatusCode == HttpStatusCode.BadRequest,
        "正式送出未拒絕缺少防偽權杖。");
    body["__RequestVerificationToken"] = submissionToken;
    body["preference-1"] = data["preference-1"];
    Check((await PostApplication("Submit", signedPng, submissionIds)).StatusCode == HttpStatusCode.BadRequest,
        "正式送出未拒絕缺少送出識別碼。");
    body["submission-key"] = Guid.NewGuid().ToString("D");
    using var submitWithoutSignature = await PostApplication("Submit", null, submissionIds);
    using var submitSignatureJson = JsonDocument.Parse(await submitWithoutSignature.Content.ReadAsStringAsync());
    Check(submitWithoutSignature.StatusCode == HttpStatusCode.UnprocessableEntity
        && submitSignatureJson.RootElement.GetProperty("errors").TryGetProperty("signature", out _),
        "正式送出未重驗本次簽名。");
    body["preference-1"] = "OTHER";
    using var submitInvalidChoice = await PostApplication("Submit", signedPng, submissionIds);
    using var submitChoiceJson = JsonDocument.Parse(await submitInvalidChoice.Content.ReadAsStringAsync());
    Check(submitInvalidChoice.StatusCode == HttpStatusCode.UnprocessableEntity
        && submitChoiceJson.RootElement.GetProperty("errors").TryGetProperty("preference-1", out _),
        "正式送出未重驗本次系所志願。");
    Console.WriteLine("正式送出 HTTP 驗證通過：流程、防偽、當次簽名與志願。");
    // 此選項會真的建立報名，只對隔離的驗收資料庫使用。
    if (args.Contains("--verify-write"))
    {
        body["preference-1"] = data["preference-1"];
        body["preference-2"] = "DEMO-EE";
        var documents = new[] { ("id-front", png), ("id-back", jpeg), ("resume-file", fullSizeResume), ("transcript", jpeg) };
        if (args.Contains("--verify-commit-recovery"))
        {
            // 測試連線只中斷 PostgreSQL 的首次成功提交回覆。
            using var recovery = await PostApplication("Submit", signedPng, documents);
            using var recoveredJson = JsonDocument.Parse(await recovery.Content.ReadAsStringAsync());
            Check(recovery.StatusCode == HttpStatusCode.OK
                && long.TryParse(recoveredJson.RootElement.GetProperty("applicationId").GetString(), out var recoveredId)
                && recoveredId > 0, "提交回覆遺失時，原請求應取得已建檔的報名編號。");
            Console.WriteLine("資料庫提交回覆遺失後，原請求已取回報名編號。");
            return;
        }
        // 隔離驗收資料庫只讓首次成績單寫入失敗，下一次沿用原識別碼。
        if (args.Contains("--verify-rollback"))
        {
            using var failed = await PostApplication("Submit", signedPng, documents);
            using var failureJson = JsonDocument.Parse(await failed.Content.ReadAsStringAsync());
            Check(failed.StatusCode == HttpStatusCode.ServiceUnavailable && failureJson.RootElement.GetProperty("message").GetString()?.Contains("可在此視窗重試") == true,
                "提交前故障應回報重試提示。");
        }
        var submitted = await Task.WhenAll(PostApplication("Submit", signedPng, documents),
            PostApplication("Submit", signedPng, documents));
        using var firstSubmission = submitted[0];
        using var secondSubmission = submitted[1];
        Check(submitted.Count(response => response.StatusCode == HttpStatusCode.Created) == 1
           && submitted.Count(response => response.StatusCode == HttpStatusCode.OK) == 1,
            $"同一識別碼並行送出應只建檔一次：{firstSubmission.StatusCode}, {secondSubmission.StatusCode}");
        async Task<(string? Number, string? Url)> Submission(HttpResponseMessage response)
        {
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            return (json.RootElement.GetProperty("applicationId").GetString(), json.RootElement.GetProperty("redirectUrl").GetString());
        }
        var result = await Submission(firstSubmission);
        var applicationId = result.Number;
        Check(long.TryParse(applicationId, out var id) && id > 0, "正式送出未回傳報名編號。");
        Check(result.Url?.StartsWith("/MyApplication?key=") == true, "正式送出未回傳本人頁網址。");
        Check(await Submission(secondSubmission) == result, "並行重送未回傳同一報名結果。");
        string QueryCode(string page) => Regex.Match(page, "id=\"application-query-code\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
        using var initialPage = await client.GetAsync(result.Url);
        if (args.Contains("--expect-expired-query-code"))
        {
            using var expiredReceipt = await client.GetAsync(result.Url + "&handler=Receipt");
            Check(initialPage.StatusCode == HttpStatusCode.Redirect
                && initialPage.Headers.Location?.ToString().Contains("expired=true", StringComparison.OrdinalIgnoreCase) == true
                && expiredReceipt.StatusCode == HttpStatusCode.NotFound, "首次交付到期後仍可直接查看或下載。");
            return;
        }
        var initialPageHtml = await initialPage.Content.ReadAsStringAsync();
        var initialCode = QueryCode(initialPageHtml);
        Check(initialPage.StatusCode == HttpStatusCode.OK
            && Regex.IsMatch(initialCode, @"\A[2-9A-HJ-NP-Z]{4}(-[2-9A-HJ-NP-Z]{4}){2}\z"), "首次查詢碼格式不符。");
        using var initialJson = JsonDocument.Parse(await firstSubmission.Content.ReadAsStringAsync());
        Check(!initialJson.RootElement.TryGetProperty("queryCode", out _),
            "送出 JSON 不應包含查詢碼。");
        using var retry = await PostApplication("Submit", signedPng, documents);
        Check(retry.StatusCode == HttpStatusCode.OK && await Submission(retry) == result,
            "回覆遺失後重送未取得原報名編號。");

        using var owned = await client.GetAsync(result.Url);
        var html = WebUtility.HtmlDecode(await owned.Content.ReadAsStringAsync());
        Check(QueryCode(html) == initialCode, "同次重送後的查詢碼狀態或內容改變。");
        var firstChoice = html.IndexOf("資訊工程學系（示範）", StringComparison.Ordinal);
        var secondChoice = html.IndexOf("電機工程學系（示範）", StringComparison.Ordinal);
        Check(owned.StatusCode == HttpStatusCode.OK && owned.Headers.CacheControl?.NoStore == true
            && html.Contains("id=\"main-content\"") && html.Contains($"<strong>{applicationId}</strong>")
            && firstChoice >= 0 && secondChoice > firstChoice,
            "本人頁未顯示正確編號、志願順序或禁止快取。");

        var receiptLink = Regex.Match(html, "href=\"([^\"]+)\">下載報名憑證</a>");
        Check(receiptLink.Success, "首次交付期間應提供報名憑證連結。");
        var receiptUrl = receiptLink.Groups[1].Value;
        using var receipt = await client.GetAsync(receiptUrl);
        {
            var receiptBytes = await receipt.Content.ReadAsByteArrayAsync();
            Check(receiptLink.Success && receipt.StatusCode == HttpStatusCode.OK
                && receipt.Headers.CacheControl?.NoStore == true
                && receipt.Content.Headers.ContentType?.MediaType == "application/pdf"
                && receipt.Content.Headers.ContentDisposition?.DispositionType == "attachment"
                && receipt.Content.Headers.ContentDisposition.FileNameStar == $"報名憑證-{applicationId}.pdf",
                "報名憑證的檔名、格式或快取規則不符。");
            using var receiptPdf = UglyToad.PdfPig.PdfDocument.Open(receiptBytes);
            Check(receiptPdf.NumberOfPages == 1 && receiptPdf.Information.Title == "招生報名憑證", "報名憑證頁數或標題不符。");
            var receiptText = receiptPdf.GetPage(1).Text;
            Check(receiptText.Contains("報名編號" + applicationId) && receiptText.Contains("查詢碼" + initialCode)
                && receiptText.Contains("請等待承辦單位審核") && receiptText.Contains("由首頁登入")
                && receiptText.Contains("未通過審核，請依頁面提示補件")
                && !receiptText.Contains(data["identifier"]) && !receiptText.Contains(data["birth-date"]),
                "報名憑證文字缺漏、查詢碼無法擷取或包含多餘個資。");
            if (Environment.GetEnvironmentVariable("ADMISSIONS_RECEIPT_PREVIEW_PATH") is string previewPath)
                System.IO.File.WriteAllBytes(previewPath, receiptBytes);
        }

        using var anonymous = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = client.BaseAddress };
        using var sharedUrl = await anonymous.GetAsync(result.Url);
        using var sharedReceipt = await anonymous.GetAsync(receiptUrl);
        using var unknownKey = await client.GetAsync($"/MyApplication?key={Guid.NewGuid():D}");
        Check(sharedUrl.StatusCode == HttpStatusCode.Redirect && unknownKey.StatusCode == HttpStatusCode.Redirect
            && sharedReceipt.StatusCode == HttpStatusCode.Redirect && sharedReceipt.Content.Headers.ContentDisposition is null,
            "沒有本次 Session 授權時不可檢視報名或下載憑證。");
        Check(!((await sharedUrl.Content.ReadAsStringAsync()).Contains("application-query-code")
            || (await unknownKey.Content.ReadAsStringAsync()).Contains("application-query-code")),
            "無權限的回應不應帶有查詢碼欄位。");
        var changedDocuments = documents.ToArray();
        changedDocuments[^1] = ("transcript", png);
        using var changed = await PostApplication("Submit", signedPng, changedDocuments);
        Check(changed.StatusCode == HttpStatusCode.Conflict, "同一識別碼帶不同成績單未拒絕。");
        var originalSubmissionKey = body["submission-key"];
        body["submission-key"] = Guid.NewGuid().ToString("D");
        using var duplicateSubmission = await PostApplication("Submit", signedPng, documents);
        Check(duplicateSubmission.StatusCode == HttpStatusCode.Conflict, "既有證號唯一限制未拒絕第二筆報名。");
        body["submission-key"] = originalSubmissionKey;

        if (args.Contains("--verify-delivery-expiry"))
        {
            // 隔離資料庫會縮短此筆交付期限；等待背景掃過，此期間學生沒有開啟頁面。
            var deadlineValue = Regex.Match(initialPageHtml, "data-first-delivery-until=\"([^\"]+)\"").Groups[1].Value;
            Check(DateTimeOffset.TryParse(deadlineValue, out var deadline) && deadline <= DateTimeOffset.UtcNow.AddSeconds(30),
                "逾期驗收需在隔離資料庫將首次交付期限設得較短。");
            var wait = deadline.AddSeconds(65) - DateTimeOffset.UtcNow;
            if (wait > TimeSpan.Zero) await Task.Delay(wait);
            using var expiredPage = await client.GetAsync(result.Url);
            using var expiredReceipt = await client.GetAsync(receiptUrl);
            using var expiredRetry = await PostApplication("Submit", signedPng, documents);
            Check(expiredPage.StatusCode == HttpStatusCode.Redirect
                && expiredPage.Headers.Location?.ToString().Contains("expired=true", StringComparison.OrdinalIgnoreCase) == true
                && expiredReceipt.StatusCode == HttpStatusCode.NotFound
                && expiredRetry.StatusCode == HttpStatusCode.OK && await Submission(expiredRetry) == result,
                $"到期後應關閉原頁及憑證入口，重送仍只回原報名結果：頁面 {expiredPage.StatusCode} → {expiredPage.Headers.Location}、憑證 {expiredReceipt.StatusCode}、重送 {expiredRetry.StatusCode}。");
            using var retryPage = await client.GetAsync(result.Url);
            Check(retryPage.StatusCode == HttpStatusCode.Redirect, "重送後不可續期。");
        }

        var homeToken = Token(await anonymous.GetStringAsync("/"));
        Task<HttpResponseMessage> Login(string identifier, string code, string csrf)
            => anonymous.PostAsync("/?handler=Login", new FormUrlEncodedContent(new Dictionary<string, string>
                { ["identityNumber"] = identifier, ["queryCode"] = code, ["__RequestVerificationToken"] = csrf }));
        var loginIdentifier = data["identifier"].ToLowerInvariant();
        using var noCsrf = await Login(loginIdentifier, initialCode, "");
        Check(noCsrf.StatusCode == HttpStatusCode.BadRequest && !noCsrf.Headers.Contains("Set-Cookie"), "登入防偽驗證失效。");
        using var wrongCode = await Login(loginIdentifier, new string('A', 12) == initialCode.Replace("-", "")
            ? new string('B', 12) : new string('A', 12), homeToken);
        using var missingApplication = await Login("A800000014", initialCode, homeToken);
        Check(wrongCode.StatusCode == HttpStatusCode.BadRequest && missingApplication.StatusCode == HttpStatusCode.BadRequest
            && WebUtility.HtmlDecode(await wrongCode.Content.ReadAsStringAsync()).Contains("證件號碼或查詢碼不正確")
            && WebUtility.HtmlDecode(await missingApplication.Content.ReadAsStringAsync()).Contains("證件號碼或查詢碼不正確"),
            "登入失敗應使用相同的錯誤訊息。");
        using var login = await Login(loginIdentifier, initialCode.ToLowerInvariant().Replace("-", ""), homeToken);
        Check(login.StatusCode == HttpStatusCode.Redirect && login.Headers.Location?.ToString() == "/MyApplication", "正確查詢碼未登入。");
        var signedInPage = await anonymous.GetStringAsync("/MyApplication?applicationId=999999");
        Check(signedInPage.Contains($"<strong>{applicationId}</strong>") && QueryCode(signedInPage).Length == 0
            && !signedInPage.Contains("下載報名憑證"), "登入後應只看到該筆報名，不再交付查詢碼。");
        using var signedInReceipt = await anonymous.GetAsync(receiptUrl);
        Check(signedInReceipt.StatusCode == HttpStatusCode.Redirect, "只有登入 Cookie 不可使用原交付網址下載。");
        using var logout = await anonymous.PostAsync("/MyApplication?handler=Logout",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = Token(signedInPage) }));
        using var afterLogout = await anonymous.GetAsync("/MyApplication");
        Check(logout.StatusCode == HttpStatusCode.Redirect && afterLogout.StatusCode == HttpStatusCode.Redirect,
            "登出後仍可看報名。");
        Console.WriteLine($"正式送出及首頁登入通過：原編號 {applicationId}，本人資料隔離、重送與登出均符合。");
    }
}

sealed class TestSession : ISession
{
    private readonly Dictionary<string,byte[]> values = new();
    public bool IsAvailable => true;
    public string Id => "test";
    public IEnumerable<string> Keys => values.Keys;
    public void Clear() => values.Clear();
    public Task CommitAsync(CancellationToken cancellationToken=default) => Task.CompletedTask;
    public Task LoadAsync(CancellationToken cancellationToken=default) => Task.CompletedTask;
    public void Remove(string key) => values.Remove(key);
    public void Set(string key,byte[] value) => values[key]=value;
    public bool TryGetValue(string key,out byte[] value) => values.TryGetValue(key,out value!);
}
