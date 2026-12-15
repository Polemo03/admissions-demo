param([string]$BaseUrl = 'http://localhost:8080')
$ErrorActionPreference = 'Stop'
$prefix = 'role-check-' + [guid]::NewGuid().ToString('N')
$password = [guid]::NewGuid().ToString('N').Substring(0, 12).ToUpperInvariant()
$clients = [Collections.Generic.List[Net.Http.HttpClient]]::new()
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
try {
    $hash = $password | docker compose -f docker_compose.yml exec -T web dotnet Admissions.Web.dll --hash-admin-password
    if ($LASTEXITCODE -or $hash -cnotmatch '^[A-Za-z0-9+/]+={0,2}$') { throw '無法建立驗收密碼雜湊。' }
    $department = Database 'SELECT id FROM public.departments ORDER BY id LIMIT 1;'
    if ($department -notmatch '^\d+$') { throw '驗收需要一筆既有系所。' }
    $semester = docker compose -f docker_compose.yml exec -T web printenv Admissions__Semester
    if ($LASTEXITCODE -or $semester -notmatch '^[A-Za-z0-9-]{1,20}$') { throw '無法確認招生期別。' }
    $identityPrefix = '1' + (Get-Random -Minimum 0 -Maximum 10000000).ToString('D7')
    $sum = 1
    for ($i=0; $i -lt 8; $i++) { $sum += [int]::Parse($identityPrefix[$i]) * (8-$i) }
    $identity = 'A' + $identityPrefix + ((10-$sum%10)%10)
    # 固定測試編號若已有資料，交易整筆回滾，避免覆寫現有學生。
    $null = Database @"
BEGIN;
INSERT INTO public.admin_accounts(username,password_hash,role,department_id) VALUES
('$prefix-admin','$hash','admin',NULL),('$prefix-chair','$hash','chair',$department);
INSERT INTO public.applications(id,smtr,identity_type,identity_number,applicant_name,sex,birth_date,mobile,email,city,district,postal_code,address,emergency_name,emergency_relation,emergency_telephone,emergency_mobile,education_type,qualification_code,resume_mode,query_code_hash)
OVERRIDING SYSTEM VALUE VALUES(9800261,'$semester','national','$identity','角色驗收虛構學生','male','2000-01-01','0000000000','role@example.com','桃園市','中壢區','320','示範地址','示範聯絡人','其他','0000000000','0000000000','domestic','08','file','$hash');
DO `$check`$
BEGIN
    BEGIN
        INSERT INTO public.admin_accounts(username,password_hash,role) VALUES ('$prefix-invalid','$hash','chair');
        RAISE EXCEPTION 'Chair without department accepted';
    EXCEPTION WHEN check_violation THEN NULL;
    END;
    BEGIN
        INSERT INTO public.admin_accounts(username,password_hash,role) VALUES ('$prefix-invalid','$hash','unknown');
        RAISE EXCEPTION 'Unknown role accepted';
    EXCEPTION WHEN check_violation THEN NULL;
    END;
    BEGIN
        INSERT INTO public.admin_accounts(username,password_hash,department_id) VALUES ('$prefix-invalid','$hash',$department);
        RAISE EXCEPTION 'Admin with department accepted';
    EXCEPTION WHEN check_violation THEN NULL;
    END;
    BEGIN
        INSERT INTO public.admin_accounts(username,password_hash,role,department_id) VALUES ('$prefix-invalid','$hash','chair',-9800261);
        RAISE EXCEPTION 'Missing department accepted';
    EXCEPTION WHEN foreign_key_violation THEN NULL;
    END;
END
`$check`$;
COMMIT;
"@
    $seeded = $true
    $anonymous = Client
    $null = Request $anonymous '/Admin/Scoring' 302 -Location '/Admin/Login'
    $student = Client
    $landingPage = Request $student '/' 200
    $null = Request $student '/?handler=Login' 302 @{
        identityNumber=$identity; queryCode=$password; __RequestVerificationToken=(Token $landingPage)
    } '/MyApplication$'
    $null = Request $student '/Admin/Scoring' 302 -Location '/Admin/Login'

    $admin = Client
    Login $admin "$prefix-admin" '/Admin/?$'
    $adminPage = Request $admin '/Admin' 200
    $null = Request $admin '/Admin/Audit' 200
    $adminScore = Request $admin '/Admin/Scoring' 200
    foreach ($link in 'href="/Admin"','href="/Admin/Audit"','href="/Admin/Scoring"') {
        if (!$adminScore.Contains($link)) { throw "管理員缺少選單 $link" }
    }
    $chair = Client
    Login $chair "$prefix-chair" '/Admin/Scoring$'
    $score = Request $chair '/Admin/Scoring' 200
    if (!$score.Contains('href="/Admin/Scoring"') -or $score.Contains('href="/Admin"') -or $score.Contains('href="/Admin/Audit"')) { throw '系主任選單範圍錯誤。' }
    foreach ($path in '/Admin','/Admin/Index','/Admin/Audit','/Admin/ReceiveSupplement?applicationId=9800261','/Admin?handler=Document&applicationId=9800261&documentId=1&period=DEMO') {
        $null = Request $chair $path 403
    }
    foreach ($handler in 'Search','Review','Export','ReissueQueryCode') {
        $null = Request $chair "/Admin?handler=$handler" 403 @{__RequestVerificationToken=(Token $score)}
    }
    $null = Request $chair '/Admin/ReceiveSupplement' 403 @{__RequestVerificationToken=(Token $score)}
    $null = Request $chair '/Admin/Login?handler=Logout' 400 @{}

    # 不重新登入：既有 Cookie 必須立即反映降權、升權與停用。
    $null = Database "UPDATE public.admin_accounts SET role='chair',department_id=$department WHERE username='$prefix-admin';"
    $null = Request $admin '/Admin' 403
    $null = Request $admin '/Admin/Scoring' 200
    $null = Database "UPDATE public.admin_accounts SET role='admin',department_id=NULL WHERE username='$prefix-admin';"
    $null = Request $admin '/Admin' 200
    $null = Database "UPDATE public.admin_accounts SET is_active=false WHERE username='$prefix-chair';"
    $null = Request $chair '/Admin/Scoring' 302 -Location '/Admin/Login'
    $null = Database "UPDATE public.admin_accounts SET is_active=true WHERE username='$prefix-chair';"
    Login $chair "$prefix-chair" '/Admin/Scoring$'
    $score = Request $chair '/Admin/Scoring' 200
    $null = Request $chair '/Admin/Login?handler=Logout' 302 @{__RequestVerificationToken=(Token $score)} '/Admin/Login$'
    $null = Request $chair '/Admin/Scoring' 302 -Location '/Admin/Login'
    $null = Request $admin '/Admin/Login?handler=Logout' 302 @{__RequestVerificationToken=(Token $adminPage)} '/Admin/Login$'
    $null = Request $admin '/Admin' 302 -Location '/Admin/Login'
    '帳號角色、選單、頁面及端點越權、升降權、停用與登出 HTTP／SQL 驗收通過。'
} finally {
    foreach ($client in $clients) { $client.Dispose() }
    if ($seeded) {
        $null = Database "BEGIN; DELETE FROM public.applications WHERE id=9800261; DELETE FROM public.admin_accounts WHERE username IN ('$prefix-admin','$prefix-chair'); COMMIT;"
    }
}
