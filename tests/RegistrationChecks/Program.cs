using Admissions.Web.Registration;
using Microsoft.AspNetCore.Http;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using SkiaSharp;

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

if (args.Length > 0)
{
    using var client = new HttpClient(new HttpClientHandler { CookieContainer=new CookieContainer(), AllowAutoRedirect=false }) { BaseAddress=new Uri(args[0]) };
    // 先讓伺服器檢查請求長度，避免大檔在尚未傳完時被斷線而讀不到 413 回應。
    client.DefaultRequestHeaders.ExpectContinue = true;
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
        foreach (var file in files) content.Add(new ByteArrayContent(file.Bytes), file.Name, "demo.png");
        return await client.PostAsync("/Exam?handler=Check", content);
    }
    var valid = await PostImages(("id-front", png), ("id-back", jpeg));
    Check(valid.StatusCode == HttpStatusCode.OK, "有效後端請求失敗："+await valid.Content.ReadAsStringAsync());
    Check((await PostImages(("id-front", png))).StatusCode == HttpStatusCode.UnprocessableEntity, "HTTP 缺反面未拒絕。");
    var invalidImage = await PostImages(("id-front", System.Text.Encoding.UTF8.GetBytes("fake jpg")), ("id-back", png));
    Check(invalidImage.StatusCode == HttpStatusCode.UnprocessableEntity && (await invalidImage.Content.ReadAsStringAsync()).Contains("id-front"), "HTTP 偽裝圖片未回傳欄位錯誤。");
    Check((await PostImages(("id-front", png), ("id-front", png), ("id-back", png))).StatusCode == HttpStatusCode.UnprocessableEntity, "HTTP 正面欄位夾帶兩個檔案未拒絕。");
    Check((await PostImages(("id-front", png), ("id-back", png), ("transcript", png))).StatusCode == HttpStatusCode.BadRequest, "HTTP 非本批附件未拒絕。");
    Check((await PostImages(("id-front", new byte[IdentityImageValidator.MaxFileBytes + 1]), ("id-back", png))).StatusCode == HttpStatusCode.UnprocessableEntity, "HTTP 超過單檔限制未拒絕。");
    var oversizedRequest = await PostImages(("id-front", new byte[22 * 1024 * 1024]), ("id-back", png));
    // Razor Pages 防偽驗證會先讀取表單；超限可能由該層轉成 400，或由伺服器直接回 413。
    Check(oversizedRequest.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.RequestEntityTooLarge, "HTTP 總請求未拒絕，狀態：" + oversizedRequest.StatusCode);
    body["preference-1"]="OTHER";
    Check((await PostImages(("id-front", png), ("id-back", png))).StatusCode == HttpStatusCode.UnprocessableEntity,"偽造系所未拒絕。");
    body["flow"]=Guid.NewGuid().ToString("N");
    Check((await PostImages(("id-front", png), ("id-back", png))).StatusCode == HttpStatusCode.Forbidden,"偽造同意未拒絕。");
    Console.WriteLine("HTTP 驗證通過：同意、防偽、圖片傳送與錯誤回應、大小限制、偽造系所與流程。");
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
