param([string]$BaseUrl = 'http://localhost:8080', [switch]$Preview)
$ErrorActionPreference = 'Stop'
$prefix = 'scoring-check-' + [guid]::NewGuid().ToString('N')
$password = [guid]::NewGuid().ToString('N')
$clients = [Collections.Generic.List[Net.Http.HttpClient]]::new()
$storedKeys = [Collections.Generic.List[string]]::new()
$seeded = $false
function Database([string]$Sql) {
    $result = $Sql | docker compose -f docker_compose.yml exec -T db psql -X -qAt -v ON_ERROR_STOP=1 -U admissions -d admissions
    if ($LASTEXITCODE) { throw '角色驗收資料庫操作失敗。' }
    $result
}
function Client {
    $handler = [Net.Http.HttpClientHandler]::new()
    $handler.AllowAutoRedirect = $false
    $client = [Net.Http.HttpClient]::new($handler)
    $client.BaseAddress = [uri]$BaseUrl
    $clients.Add($client)
    return $client
}
function Request($Client, [string]$Path, [int]$Status, $Form = $null, [string]$Location = '') {
    if ($null -eq $Form) { $reply = $Client.GetAsync($Path).GetAwaiter().GetResult() }
    else {
        $fields = [Collections.Generic.Dictionary[string,string]]::new()
        foreach ($key in $Form.Keys) { $fields.Add($key, [string]$Form[$key]) }
        $content = [Net.Http.FormUrlEncodedContent]::new($fields)
        try { $reply = $Client.PostAsync($Path, $content).GetAwaiter().GetResult() }
        finally { $content.Dispose() }
    }
    try {
        if ([int]$reply.StatusCode -ne $Status) { throw "$Path 預期 $Status，實得 $([int]$reply.StatusCode)。" }
        if ($Location -and $reply.Headers.Location.OriginalString -notmatch $Location) { throw "$Path 導向錯誤。" }
        return [Net.WebUtility]::HtmlDecode($reply.Content.ReadAsStringAsync().GetAwaiter().GetResult())
    } finally { $reply.Dispose() }
}
function Token([string]$Html) {
    $token = [regex]::Match($Html, 'name="__RequestVerificationToken"[^>]*value="([^"]+)"').Groups[1].Value
    if (!$token) { throw '頁面缺少防偽權杖。' }
    return $token
}
function Login($Client, [string]$Account, [string]$Location) {
    $page = Request $Client '/Admin/Login' 200
    $null = Request $Client '/Admin/Login' 302 @{
        username=$Account; password=$password; __RequestVerificationToken=(Token $page)
    } $Location
}
function Search($Client, [hashtable]$Fields = @{}) {
    $page = Request $Client '/Admin/Scoring' 200
    $form = @{ period='SCORE-TEST'; departmentId='0'; keyword=''; __RequestVerificationToken=(Token $page) }
    foreach ($key in $Fields.Keys) { $form[$key] = $Fields[$key] }
    return Request $Client '/Admin/Scoring?handler=Search' 200 $form
}
try {
    $hash = $password | docker compose -f docker_compose.yml exec -T web dotnet Admissions.Web.dll --hash-admin-password
    if ($LASTEXITCODE -or $hash -cnotmatch '^[A-Za-z0-9+/]+={0,2}$') { throw '無法建立驗收密碼雜湊。' }
    # 使用保留測試編號；若已有同號資料，交易失敗，不覆寫。
    $null = Database @"
BEGIN;
INSERT INTO public.departments(id,smtr,code,name,sort_order) OVERRIDING SYSTEM VALUE VALUES
(9800421,'SCORE-TEST','ONE','評分測試甲系',1),(9800422,'SCORE-TEST','TWO','評分測試乙系',2),(9800423,'SCORE-OLD','OLD','評分歷史系所',1);
INSERT INTO public.admin_accounts(username,password_hash,role,department_id) VALUES
('$prefix-admin','$hash','admin',NULL),('$prefix-one','$hash','chair',9800421),('$prefix-two','$hash','chair',9800422);
INSERT INTO public.applications(id,smtr,identity_type,identity_number,applicant_name,sex,birth_date,mobile,email,city,district,postal_code,address,emergency_name,emergency_relation,emergency_telephone,emergency_mobile,education_type,qualification_code,school_name,school_department,leaving_month,resume_mode,resume_text1,resume_text2,resume_review_status)
OVERRIDING SYSTEM VALUE
SELECT 980042000+n,CASE WHEN n=19 THEN 'SCORE-OLD' ELSE 'SCORE-TEST' END,
CASE WHEN n=12 THEN 'resident' ELSE 'national' END,'A'||lpad(n::text,9,'0'),'ScoringFixture'||n,'male','2000-01-01','0912345678','demo@example.com','桃園市','中壢區','320','示範地址','示範聯絡人','其他','0300000000','0900000000',
CASE WHEN n=13 THEN 'foreign' ELSE 'domestic' END,'01','測試學校','測試科系','2026-06-01',
CASE WHEN n=14 THEN 'text' ELSE 'file' END,'文字履歷第一段','文字履歷第二段','approved' FROM generate_series(1,20) n;
INSERT INTO public.application_choices(application_id,smtr,department_id,choice_order)
SELECT id,smtr,CASE WHEN id=980042015 THEN 9800422 WHEN id=980042019 THEN 9800423 ELSE 9800421 END,1
FROM public.applications WHERE id BETWEEN 980042001 AND 980042019;
INSERT INTO public.application_choices(application_id,smtr,department_id,choice_order) VALUES
(980042001,'SCORE-TEST',9800422,2),(980042006,'SCORE-TEST',9800422,2);
INSERT INTO public.application_documents(application_id,kind,version,storage_key,content_type,size_bytes,sha256,uploaded_by,review_status)
SELECT a.id,k.kind,1,md5('$prefix'||a.id::text||k.kind)||'.bin',CASE WHEN k.kind='transcript' THEN 'application/pdf' ELSE 'image/png' END,
100,repeat('A',64),'applicant',CASE WHEN a.id=980042016 AND k.kind='id_front' THEN 'pending' WHEN a.id=980042017 AND k.kind='id_front' THEN 'rejected' ELSE 'approved' END
FROM public.applications a CROSS JOIN LATERAL unnest(
ARRAY['id_front','id_back','transcript','statement_signature']
|| CASE WHEN a.resume_mode='file' THEN ARRAY['resume'] ELSE ARRAY[]::text[] END
|| CASE WHEN a.identity_type='resident' THEN ARRAY['financial','chinese'] ELSE ARRAY[]::text[] END
|| CASE WHEN a.education_type='foreign' THEN ARRAY['entry_exit','verified_education'] ELSE ARRAY[]::text[] END) k(kind)
WHERE a.id BETWEEN 980042001 AND 980042020 AND NOT (a.id=980042018 AND k.kind='statement_signature');
COMMIT;
"@
    $seeded = $true
    # 建立可實際預覽的無個資 PNG 與一頁 PDF；每份文件各自使用唯一儲存鍵。
    $png = 'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+aD1sAAAAASUVORK5CYII='
    $stream = "BT /F1 18 Tf 40 150 Td (Scoring preview fixture) Tj ET"
    $objects = @('<< /Type /Catalog /Pages 2 0 R >>','<< /Type /Pages /Kids [3 0 R] /Count 1 >>',
        '<< /Type /Page /Parent 2 0 R /MediaBox [0 0 320 200] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>',
        '<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>',"<< /Length $($stream.Length) >>`nstream`n$stream`nendstream")
    $pdf = "%PDF-1.4`n"
    $offsets = [Collections.Generic.List[int]]::new()
    for ($i=0; $i -lt $objects.Count; $i++) { $offsets.Add($pdf.Length); $pdf += "$($i+1) 0 obj`n$($objects[$i])`nendobj`n" }
    $xref = $pdf.Length
    $pdf += "xref`n0 6`n0000000000 65535 f `n"
    foreach ($offset in $offsets) { $pdf += $offset.ToString('D10') + " 00000 n `n" }
    $pdf += "trailer`n<< /Size 6 /Root 1 0 R >>`nstartxref`n$xref`n%%EOF`n"
    $pdfBase64 = [Convert]::ToBase64String([Text.Encoding]::ASCII.GetBytes($pdf))
    $shell = "set -eu`n"
    foreach ($file in (Database "SELECT storage_key||'|'||content_type FROM public.application_documents WHERE application_id BETWEEN 980042001 AND 980042020;")) {
        $key,$type = $file.Split('|')
        if ($key -notmatch '^[a-f0-9]{32}[.]bin$') { throw '測試儲存鍵格式錯誤。' }
        $storedKeys.Add($key)
        $base64 = if ($type -eq 'application/pdf') { $pdfBase64 } else { $png }
        $shell += "test ! -e '/app/data/uploads/$key'`nprintf '%s' '$base64' | base64 -d > '/app/data/uploads/$key'`n"
    }
    [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($shell)) |
        docker compose -f docker_compose.yml exec -T web sh -c 'base64 -di | sh'
    if ($LASTEXITCODE) { throw '無法建立預覽測試檔。' }

    $admin = Client
    Login $admin "$prefix-admin" '/Admin/?$'
    $first = Search $admin
    if ($first -notmatch '共 17 筆評分，涉及 15 位學生' -or [regex]::Matches($first,'<article class="admin-record"').Count -ne 10) { throw '評分組合計數、學生去重或分頁錯誤。' }
    foreach ($forbidden in '逐份審核','審核備註','整筆資格結果','代收補件','重發查詢碼','切結書簽名','handler=Review','handler=Export') {
        if ($first.Contains($forbidden)) { throw "評分頁仍有排除內容：$forbidden" }
    }
    $last = Search $admin @{pageNumber='999999999999'}
    if ($last -notmatch '第 2／2 頁') { throw '分頁邊界未回到最後一頁。' }
    if (!$first.Contains('id="applicant-980042006-9800421"') -or !$last.Contains('id="applicant-980042006-9800422"')) {
        throw '同一學生跨頁的不同志願遺漏或順序不固定。'
    }
    $recordIds = [regex]::Matches(($first+$last), '<article[^>]*id="([^"]+)"') | ForEach-Object { $_.Groups[1].Value }
    if (($recordIds | Select-Object -Unique).Count -ne 17) { throw '學生與志願的畫面 ID 重複。' }
    $resident = Search $admin @{keyword='ScoringFixture12'}
    foreach ($label in '華語能力證明','財力證明') { if (!$resident.Contains($label)) { throw "居留證身分缺少 $label" } }
    $foreign = Search $admin @{keyword='ScoringFixture13'}
    foreach ($label in '出入境紀錄','學歷驗證') { if (!$foreign.Contains($label)) { throw "國外學歷缺少 $label" } }
    $textResume = Search $admin @{keyword='ScoringFixture14'}
    if (!$textResume.Contains('文字履歷第一段') -or !$textResume.Contains('文字履歷第二段')) { throw '文字履歷未顯示。' }
    $normal = Search $admin @{keyword='A000000001'}
    if ($normal -notmatch '共 2 筆評分，涉及 1 位學生' -or $normal.Contains('華語能力證明') -or $normal.Contains('出入境紀錄')) { throw '完整證號搜尋或文件適用條件錯誤。' }
    if (!$normal.Contains('第 1 志願') -or !$normal.Contains('第 2 志願') -or !$normal.Contains('name="scoreDepartmentId" value="9800422"')) { throw '缺少各筆評分系所或志願序。' }
    if ((Search $admin @{keyword='0912-345-678'}) -notmatch '共 17 筆') { throw '格式化手機搜尋錯誤。' }
    if ((Search $admin @{departmentId='9800422'}) -notmatch '共 3 筆評分，涉及 3 位學生') { throw '評分系所篩選未涵蓋第二志願。' }
    if ((Search $admin @{period='SCORE-OLD'}) -notmatch '共 1 筆') { throw '管理員歷史期別查詢錯誤。' }
    foreach ($n in 16,17,18,20) {
        if ((Search $admin @{keyword="ScoringFixture$n"}) -notmatch '查無符合條件') { throw "未符合資格或無第一志願學生 $n 不應列出。" }
    }

    $chair = Client
    Login $chair "$prefix-one" '/Admin/Scoring$'
    $chairPage = Request $chair '/Admin/Scoring' 200
    if ($chairPage -notmatch '共 14 筆' -or $chairPage.Contains('評分測試乙系</option>')) { throw '甲系主任名單或系所選單洩漏其他系所。' }
    $chairTwo = Client
    Login $chairTwo "$prefix-two" '/Admin/Scoring$'
    if ((Request $chairTwo '/Admin/Scoring' 200) -notmatch '共 3 筆評分，涉及 3 位學生') { throw '乙系主任名單未涵蓋本系各志願學生。' }
    foreach ($fields in @{departmentId='9800422'},@{period='SCORE-OLD'}) {
        $fields.__RequestVerificationToken = Token $chairPage
        $null = Request $chair '/Admin/Scoring?handler=Search' 403 $fields
    }
    $doc = Database "SELECT id FROM public.application_documents WHERE application_id=980042001 AND kind='id_front';"
    $signature = Database "SELECT id FROM public.application_documents WHERE application_id=980042001 AND kind='statement_signature';"
    $pdfId = Database "SELECT id FROM public.application_documents WHERE application_id=980042001 AND kind='transcript';"
    $url = "/Admin/Scoring?handler=Document&applicationId=980042001&documentId=$doc&period=SCORE-TEST"
    $reply = $chair.GetAsync($url).GetAwaiter().GetResult()
    try {
        if ([int]$reply.StatusCode -ne 200 -or $reply.Content.Headers.ContentType.MediaType -ne 'image/png' -or
            [Convert]::ToBase64String($reply.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult()) -ne $png) { throw '目前版圖片下載不符。' }
    } finally { $reply.Dispose() }
    if (!$normal.Contains('/pdfjs/web/viewer.html?file=') -or !([uri]::UnescapeDataString($normal)).Contains("documentId=$pdfId")) { throw 'PDF Viewer 連結錯誤。' }
    $reply = $chair.GetAsync("/Admin/Scoring?handler=Document&applicationId=980042001&documentId=$pdfId&period=SCORE-TEST").GetAwaiter().GetResult()
    try {
        if ([int]$reply.StatusCode -ne 200 -or $reply.Content.Headers.ContentType.MediaType -ne 'application/pdf' -or
            [Convert]::ToBase64String($reply.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult()) -ne $pdfBase64) { throw 'PDF 下載不符。' }
    } finally { $reply.Dispose() }
    $null = Request $chairTwo $url 200
    $otherDoc = Database "SELECT id FROM public.application_documents WHERE application_id=980042002 AND kind='id_front';"
    $null = Request $chairTwo "/Admin/Scoring?handler=Document&applicationId=980042002&documentId=$otherDoc&period=SCORE-TEST" 404
    $null = Request $chair ($url -replace 'applicationId=980042001','applicationId=980042015') 404
    $null = Request $chair ($url -replace "documentId=$doc","documentId=$signature") 404
    $null = Request $admin ($url -replace "documentId=$doc","documentId=$signature") 404
    $anonymous = Client
    $null = Request $anonymous $url 302 -Location '/Admin/Login'
    $null = Request $chair '/Admin/Scoring?handler=Search' 400 @{period='SCORE-TEST'}
    $null = Request $chair '/Admin?handler=Document&applicationId=980042001&documentId=1&period=SCORE-TEST' 403
    $null = Database "UPDATE public.application_documents SET review_status='rejected' WHERE id=$doc;"
    $null = Request $chair $url 404
    if ((Search $admin @{keyword='A000000001'}) -notmatch '查無符合條件') { throw '開頁後資格被撤銷仍可列出。' }
    $null = Database "BEGIN; UPDATE public.application_documents SET review_status='approved',is_current=false WHERE id=$doc; INSERT INTO public.application_documents(application_id,kind,version,storage_key,content_type,size_bytes,sha256,uploaded_by,review_status) SELECT application_id,kind,2,md5('$prefix-version2')||'.bin',content_type,size_bytes,sha256,uploaded_by,'approved' FROM public.application_documents WHERE id=$doc; COMMIT;"
    $null = Request $chair $url 404
    $null = Database "BEGIN; DELETE FROM public.application_documents WHERE application_id=980042001 AND kind='id_front' AND version=2; UPDATE public.application_documents SET is_current=true WHERE id=$doc; COMMIT;"
    if ((Database "SELECT count(*) FROM public.audit_events e JOIN public.admin_accounts a ON a.id=e.actor_id WHERE a.username LIKE '$prefix%';") -ne '0') { throw '唯讀評分頁產生稽核。' }
    '評分名單 HTTP／檔案驗收通過：學生志願逐筆、跨頁、各系主任範圍、條件文件、共用文件與取檔保護。'
    if ($Preview) { $null = Read-Host '測試資料暫留供瀏覽器目視；完成後按 Enter 清除' }
} finally {
    foreach ($client in $clients) { $client.Dispose() }
    if ($seeded) {
        $null = Database "BEGIN; DELETE FROM public.application_documents WHERE application_id BETWEEN 980042001 AND 980042020; DELETE FROM public.application_choices WHERE application_id BETWEEN 980042001 AND 980042020; DELETE FROM public.applications WHERE id BETWEEN 980042001 AND 980042020; DELETE FROM public.admin_accounts WHERE username IN ('$prefix-admin','$prefix-one','$prefix-two'); DELETE FROM public.departments WHERE id IN (9800421,9800422,9800423); COMMIT;"
    }
    if ($storedKeys.Count) {
        $cleanup = "set -eu`n" + (($storedKeys | ForEach-Object { "rm -f -- '/app/data/uploads/$_'" }) -join "`n")
        [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($cleanup)) |
            docker compose -f docker_compose.yml exec -T web sh -c 'base64 -di | sh'
        if ($LASTEXITCODE) { throw '測試檔清除失敗。' }
    }
}
