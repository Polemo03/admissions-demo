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
IFormFile File(string name, byte[] bytes, long? length = null) => new FormFile(new MemoryStream(bytes), 0, length ?? bytes.Length, name, "renamed.jpg") { Headers = new HeaderDictionary(), ContentType = "image/jpeg" };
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
Check((await Images(File("id-front", png, IdentityImageValidator.MaxFileBytes + 1), File("id-back", png))).ContainsKey("id-front"), "超過 10 MB 未拒絕。");
Check((await Images(File("id-front", png, IdentityImageValidator.MaxFileBytes), File("id-back", png))).Count == 0, "10 MB 邊界被誤拒。");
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
    var files = new FormFileCollection { File("id-front", png), File("id-back", jpeg) };
    foreach (var file in documents) files.Add(file);
    return await AttachmentValidator.ValidateAsync(new FormCollection(values.ToDictionary(pair => pair.Key, pair => new Microsoft.Extensions.Primitives.StringValues(pair.Value)), files), CancellationToken.None);
}
var textResume = new Dictionary<string, string>(data) { ["resume-mode"] = "text", ["resume-1"] = "Demo strengths", ["resume-2"] = "Demo skills" };
Check((await Attachments(data, File("transcript", pdf), File("transcript", png), File("resume-file", pdf))).Count == 0, "混合 PDF/圖片與檔案自傳未通過。");
Check((await Attachments(textResume, File("transcript", jpeg))).Count == 0, "文字自傳不應要求自傳檔案。");
Check((await Attachments(data, File("transcript", png))).ContainsKey("resume-file"), "檔案自傳缺件未拒絕。");
Check((await Attachments(textResume)).ContainsKey("transcript"), "缺少成績單未拒絕。");
Check((await Attachments(textResume, Enumerable.Range(0, 11).Select(_ => File("transcript", png)).ToArray())).ContainsKey("transcript"), "超過 10 份成績單未拒絕。");
var badSecond = await Attachments(textResume, File("transcript", pdf), File("transcript", "%PDF-1.4 broken"u8.ToArray()));
Check(badSecond.TryGetValue("transcript", out var secondError) && secondError.StartsWith("第 2 份"), "未指出損壞的第二份成績單。");
foreach (var invalid in new[] { Array.Empty<byte>(), "not a PDF or image"u8.ToArray(), Pdf(51), Picture(SKEncodedImageFormat.Png, 6001, 1), Picture(SKEncodedImageFormat.Webp) })
    Check((await Attachments(textResume, File("transcript", invalid))).ContainsKey("transcript"), "空檔、非支援內容、PDF 頁數或圖片尺寸限制未生效。");
Check((await Attachments(textResume, File("transcript", Picture(SKEncodedImageFormat.Png, 1601, 1)))).Count == 0, "一般附件錯用證件 1600 像素上限。");
Check((await Attachments(data, File("transcript", png), File("resume-file", png), File("resume-file", pdf))).ContainsKey("resume-file"), "單檔欄位夾帶多檔未拒絕。");
Check((await Attachments(textResume, File("transcript", png), File("resume-file", pdf))).ContainsKey("resume-file"), "文字自傳模式夾帶舊自傳檔案未拒絕。");
Check((await Attachments(textResume, File("transcript", png), File("financial", png))).ContainsKey("financial"), "本國籍國內學歷夾帶不需的附件未拒絕。");
Check((await Attachments(textResume, File("transcript", png), File("unknown", png))).ContainsKey("transcript"), "未知附件欄位未拒絕。");
Check((await Attachments(textResume, File("transcript", png, AttachmentValidator.MaxTranscriptBytes))).Count == 0, "成績單 25 MB 邊界被誤拒。");
Check((await Attachments(textResume, File("transcript", png, AttachmentValidator.MaxTranscriptBytes + 1))).ContainsKey("transcript"), "成績單單檔超過 25 MB 未拒絕。");
Check((await Attachments(data, File("transcript", png), File("resume-file", png, IdentityImageValidator.MaxFileBytes + 1))).ContainsKey("resume-file"), "其他附件超過 10 MB 未拒絕。");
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
    async Task<HttpResponseMessage> PostImages(params (string Name, byte[] Bytes)[] files)
    {
        using var content = new MultipartFormDataContent();
        foreach (var pair in body) content.Add(new StringContent(pair.Value), pair.Key);
        foreach (var file in files.Concat(new[] { (Name: "transcript", Bytes: pdf), (Name: "resume-file", Bytes: png) }))
            content.Add(new ByteArrayContent(file.Bytes), file.Name, "demo.bin");
        return await client.PostAsync("/Exam?handler=Check", content);
    }
    var valid = await PostImages(("id-front", png), ("id-back", jpeg));
    Check(valid.StatusCode == HttpStatusCode.OK && valid.Content.Headers.ContentType?.MediaType == "application/pdf", "有效請求未回傳合併 PDF。");
    using (var merged = UglyToad.PdfPig.PdfDocument.Open(await valid.Content.ReadAsByteArrayAsync()))
        Check(merged.NumberOfPages == 2 && valid.Headers.GetValues("X-Transcript-Pages").Single() == "2", "HTTP 合併頁數錯誤。");
    var ordered = await PostImages(("id-front", png), ("id-back", png), ("transcript", jpeg));
    using (var merged = UglyToad.PdfPig.PdfDocument.Open(await ordered.Content.ReadAsByteArrayAsync()))
        Check(merged.NumberOfPages == 3 && merged.GetPage(1).GetImages().Count() == 1, "HTTP 未依成績單收到順序合併。");
    var largeTranscript = new byte[11 * 1024 * 1024];
    png.CopyTo(largeTranscript, 0);
    Check((await PostImages(("id-front", png), ("id-back", png), ("transcript", largeTranscript))).StatusCode == HttpStatusCode.OK, "HTTP 成績單超過舊 10 MB 限制仍被拒絕。");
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
    var oversizedRequest = await PostImages(("id-front", new byte[102 * 1024 * 1024]), ("id-back", png));
    // Razor Pages 防偽驗證會先讀取表單；超限可能由該層轉成 400，或由伺服器直接回 413。
    Check(oversizedRequest.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.RequestEntityTooLarge, "HTTP 總請求未拒絕，狀態：" + oversizedRequest.StatusCode);
    body["preference-1"]="OTHER";
    Check((await PostImages(("id-front", png), ("id-back", png))).StatusCode == HttpStatusCode.UnprocessableEntity,"偽造系所未拒絕。");
    body["flow"]=Guid.NewGuid().ToString("N");
    Check((await PostImages(("id-front", png), ("id-back", png))).StatusCode == HttpStatusCode.Forbidden,"偽造同意未拒絕。");
    Console.WriteLine("HTTP 驗證通過：同意、防偽、混合附件、居留證／國外學歷條件、PDF 錯誤、大小限制、偽造系所與流程。");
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
