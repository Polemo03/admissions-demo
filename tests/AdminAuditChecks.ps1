param([string]$BaseUrl = 'http://localhost:8080')
$ErrorActionPreference = 'Stop'
$address = $BaseUrl.TrimEnd('/')
$account = 'audit-check-' + [guid]::NewGuid().ToString('N')
$seeded = $false
function Database([string]$Sql) {
    $result = $Sql | docker compose -f docker_compose.yml exec -T db psql -qAt -v ON_ERROR_STOP=1 -U admissions -d admissions
    if ($LASTEXITCODE) { throw '稽核驗收資料庫操作失敗。' }
    $result
}
function Token($Page) { [regex]::Match($Page.Content, 'name="__RequestVerificationToken"[^>]*value="([^"]+)"').Groups[1].Value }
function Check($Reply, [int]$Status) {
    if ($Reply.StatusCode -ne $Status) { throw "HTTP 預期 $Status，實得 $($Reply.StatusCode)。" }
}
try {
    # 同一個 8080 測試環境使用固定保留測試編號，碰到既有資料即整筆回滾。
    $hash = 'TEST23456789' | docker compose -f docker_compose.yml exec -T web dotnet Admissions.Web.dll --hash-admin-password
    if ($LASTEXITCODE) { throw '無法建立驗收用雜湊。' }
    $semester = docker compose -f docker_compose.yml exec -T web printenv Admissions__Semester
    if ($LASTEXITCODE -or $semester -notmatch '^[A-Za-z0-9-]{1,20}$') { throw '無法確認測試學期。' }
    $prefix = '1' + (Get-Random -Minimum 0 -Maximum 10000000).ToString('D7')
    $sum = 1
    for ($i=0; $i -lt 8; $i++) { $sum += [int]::Parse($prefix[$i]) * (8-$i) }
    $identity = 'A' + $prefix + ((10-$sum%10)%10)
    $null = Database @"
BEGIN;
INSERT INTO public.admin_accounts(username,password_hash) VALUES ('$account','$hash');
INSERT INTO public.applications(id,smtr,identity_type,identity_number,applicant_name,sex,birth_date,mobile,email,city,district,postal_code,address,emergency_name,emergency_relation,emergency_telephone,emergency_mobile,education_type,qualification_code,resume_mode,query_code_hash)
OVERRIDING SYSTEM VALUE
SELECT id,smtr,'national','A123456789','Audit fixture <script>','male','2000-01-01','0000000000','demo@example.com','桃園市','中壢區','320','示範地址','示範聯絡人','其他','0000000000','0000000000','domestic','08','file','$hash'
FROM (VALUES (9800251,'AUDIT-TEST'),(9800252,'AUDIT-OLD'),(9800254,'$semester')) v(id,smtr);
UPDATE public.applications SET identity_number='$identity' WHERE id=9800254;
INSERT INTO public.application_documents(id,application_id,kind,version,is_current,storage_key,content_type,size_bytes,sha256,uploaded_by)
OVERRIDING SYSTEM VALUE VALUES(9800253,9800251,'id_front',1,false,'98002530000000000000000000000000.bin','image/png',8,repeat('A',64),'applicant');
INSERT INTO public.audit_events(actor_id,action,outcome,document_id,details,occurred_at)
SELECT id,'document_review','succeeded',9800253,'{"before":"pending","after":"approved"}',TIMESTAMPTZ '2026-11-30 00:00:00+00' FROM public.admin_accounts WHERE username='$account';
INSERT INTO public.audit_events(actor_id,action,outcome,application_id,details)
SELECT id,'application_review_note','succeeded',9800251,'{"before":"pending","after":"<script>alert(1)</script>"}' FROM public.admin_accounts WHERE username='$account';
INSERT INTO public.audit_events(actor_id,action,outcome,application_id)
SELECT id,'query_code_reissue','succeeded',9800251 FROM public.admin_accounts CROSS JOIN generate_series(1,28) WHERE username='$account';
INSERT INTO public.audit_events(actor_id,action,outcome,application_id)
SELECT id,'text_resume_review','succeeded',9800252 FROM public.admin_accounts WHERE username='$account';
INSERT INTO public.audit_events(actor_id,action,outcome,details)
SELECT id,'audit_fixture_unknown','failed','{"future_field":{"value":true}}' FROM public.admin_accounts WHERE username='$account';
COMMIT;
"@
    $seeded = $true
    $anonymous = Invoke-WebRequest "$address/Admin/Audit" -MaximumRedirection 0 -SkipHttpErrorCheck -ErrorAction SilentlyContinue
    Check $anonymous 302
    $login = Invoke-WebRequest "$address/Admin/Login" -SessionVariable adminSession
    $null = Invoke-WebRequest "$address/Admin/Login" -WebSession $adminSession -Method Post -Body @{
        username=$account; password='TEST23456789'; __RequestVerificationToken=(Token $login)
    }
    $first = Invoke-WebRequest "$address/Admin/Audit?period=AUDIT-TEST&applicationId=9800251" -WebSession $adminSession
    Check $first 200
    if ($first.Content -notmatch '共 30 筆' -or $first.Content -notmatch '第 1／2 頁' -or $first.Content -match '<script>alert\(1\)</script>') { throw '數量、分頁或 HTML 跳脫失敗。' }
    $last = Invoke-WebRequest "$address/Admin/Audit?period=AUDIT-TEST&applicationId=9800251&pageNumber=999999999999" -WebSession $adminSession
    if ($last.Content -notmatch '第 2／2 頁') { throw '超出頁碼未回到最後一頁。' }
    $document = Invoke-WebRequest "$address/Admin/Audit?period=AUDIT-TEST&applicationId=9800251&actionFilter=document_review" -WebSession $adminSession
    $html = [Net.WebUtility]::HtmlDecode($document.Content)
    foreach ($expected in '證件正面','9800253','第 1 版','2026/11/30 08:00:00','pending（待審）','approved（通過）') {
        if (!$html.Contains($expected)) { throw "文件、期別、時間或詳細內容缺少 $expected" }
    }
    $note = Invoke-WebRequest "$address/Admin/Audit?period=AUDIT-TEST&applicationId=9800251&actionFilter=application_review_note" -WebSession $adminSession
    if ($note.Content -match 'pending（待審）' -or $note.Content -match '<script>alert\(1\)</script>') { throw '備註原文或 HTML 跳脫不符。' }
    $historical = Invoke-WebRequest "$address/Admin/Audit?period=AUDIT-OLD" -WebSession $adminSession
    if ($historical.Content -notmatch '9800252') { throw '歷史期別不能查。' }
    $global = Invoke-WebRequest "$address/Admin/Audit?period=&actionFilter=audit_fixture_unknown" -WebSession $adminSession
    if ($global.Content -notmatch 'future_field' -or $global.Content -notmatch 'audit_fixture_unknown') { throw '全站事件或未知欄位遺失。' }
    $empty = Invoke-WebRequest "$address/Admin/Audit?period=AUDIT-TEST&actionFilter=no_such_action" -WebSession $adminSession
    if (([Net.WebUtility]::HtmlDecode($empty.Content)) -notmatch '查無符合條件') { throw '空結果提示遺失。' }
    Check (Invoke-WebRequest "$address/Admin/Audit?applicationId=-1" -WebSession $adminSession -SkipHttpErrorCheck) 400
    Check (Invoke-WebRequest "$address/Admin/Audit?applicationId=abc" -WebSession $adminSession -SkipHttpErrorCheck) 400
    $landing = Invoke-WebRequest "$address/" -SessionVariable studentSession
    $studentLogin = Invoke-WebRequest "$address/?handler=Login" -WebSession $studentSession -Method Post -Body @{
        identityNumber=$identity;queryCode='TEST23456789';__RequestVerificationToken=(Token $landing)
    } -MaximumRedirection 0 -SkipHttpErrorCheck -ErrorAction SilentlyContinue
    if ($studentLogin.Headers.Location -notmatch '/MyApplication') { throw '學生驗收身分未成功登入。' }
    Check (Invoke-WebRequest "$address/Admin/Audit" -WebSession $studentSession -MaximumRedirection 0 -SkipHttpErrorCheck -ErrorAction SilentlyContinue) 302
    $permissions = Database "SELECT has_column_privilege('admissions_web','public.audit_events','details','SELECT') AND NOT has_table_privilege('admissions_web','public.audit_events','INSERT,UPDATE,DELETE');"
    if ($permissions -ne 't') { throw '稽核讀寫權限不符。' }
    if ((Database "SELECT count(*) FROM public.audit_events WHERE actor_id=(SELECT id FROM public.admin_accounts WHERE username='$account');") -ne '32') { throw '查閱改變了稽核紀錄。' }
    $null = Database "UPDATE public.admin_accounts SET is_active=false WHERE username='$account';"
    Check (Invoke-WebRequest "$address/Admin/Audit" -WebSession $adminSession -MaximumRedirection 0 -SkipHttpErrorCheck -ErrorAction SilentlyContinue) 302
    '操作紀錄 HTTP／SQL 驗收通過，包含授權、歷史與全站事件、舊文件關聯、篩選分頁、時區、原文跳脫及唯讀權限。'
} finally {
    if ($seeded) {
        $null = Database "BEGIN; DELETE FROM public.audit_events WHERE actor_id=(SELECT id FROM public.admin_accounts WHERE username='$account'); DELETE FROM public.application_documents WHERE id=9800253; DELETE FROM public.applications WHERE id IN (9800251,9800252,9800254); DELETE FROM public.admin_accounts WHERE username='$account'; COMMIT;"
        '已清除本次虛構驗收資料與臨時帳號。'
    }
}
