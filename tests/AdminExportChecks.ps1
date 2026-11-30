param([string]$BaseUrl = 'http://localhost:8080')
$ErrorActionPreference = 'Stop'
$address = $BaseUrl.TrimEnd('/')
$account = 'export-check-' + [guid]::NewGuid().ToString('N')
$seeded = $false
$output = Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString('N') + '.xlsx')
function Database([string]$Sql) {
    $result = $Sql | docker compose -f docker_compose.yml exec -T db psql -qAt -v ON_ERROR_STOP=1 -U admissions -d admissions
    if ($LASTEXITCODE) { throw '匯出驗收資料庫操作失敗。' }
    $result
}
function Token($Page) { [regex]::Match($Page.Content, 'name="__RequestVerificationToken"[^>]*value="([^"]+)"').Groups[1].Value }
function Check($Reply, [int]$Status) {
    if ($Reply.StatusCode -ne $Status) { throw "HTTP 預期 $Status，實得 $($Reply.StatusCode)。" }
}
function Read-Xml($Zip,[string]$Path) {
    $reader = [IO.StreamReader]::new($Zip.GetEntry($Path).Open())
    try { [xml]$reader.ReadToEnd() } finally { $reader.Dispose() }
}
function Read-Workbook {
    $zip = [IO.Compression.ZipFile]::OpenRead($output)
    try {
        $strings = Read-Xml $zip 'xl/sharedStrings.xml'
        $shared = @($strings.SelectNodes('//*[local-name()="si"]') | ForEach-Object InnerText)
        $sheet = Read-Xml $zip 'xl/worksheets/sheet1.xml'
        if ($sheet.SelectNodes('//*[local-name()="f"]').Count) { throw '考生文字被轉成公式。' }
        if (!$sheet.SelectSingleNode('//*[local-name()="autoFilter"]') -or !$sheet.SelectSingleNode('//*[local-name()="pane"]')) { throw '缺少篩選或凍結設定。' }
        $headers = @{}
        $rows = $sheet.SelectNodes('//*[local-name()="sheetData"]/*[local-name()="row"]')
        foreach ($row in $rows) {
            $values = [ordered]@{}
            foreach ($name in $headers.Values) { $values[$name] = '' }
            foreach ($cell in $row.SelectNodes('*[local-name()="c"]')) {
                $column = $cell.r -replace '\d',''
                $valueNode = $cell.SelectSingleNode('*[local-name()="v"]')
                $value = if ($cell.t -eq 's') { $shared[[int]$valueNode.InnerText] } else { $valueNode.InnerText }
                if ($row.r -eq '1') { $headers[$column] = $value } else { $values[$headers[$column]] = $value }
            }
            if ($row.r -ne '1') { [pscustomobject]$values }
        }
        if ($headers.Count -ne 37) { throw "匯出欄數不符：$($headers.Count)" }
    } finally { $zip.Dispose() }
}
function Export([hashtable]$Fields) {
    $form = @{period='EXPORT-TEST';departmentId='0';keyword='';reviewFilter='';__RequestVerificationToken=$script:token}
    foreach ($key in $Fields.Keys) { $form[$key]=$Fields[$key] }
    $reply = Invoke-WebRequest "$address/Admin?handler=Export" -WebSession $script:adminSession -Method Post -Body $form -OutFile $output -PassThru -SkipHttpErrorCheck
    Check $reply 200
    if ($reply.Headers.'Content-Type' -notcontains 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet') { throw '下載類型不符。' }
    Read-Workbook
}
try {
    $hash = 'TEST23456789' | docker compose -f docker_compose.yml exec -T web dotnet Admissions.Web.dll --hash-admin-password
    if ($LASTEXITCODE) { throw '無法產生驗收密碼雜湊。' }
    $semester = docker compose -f docker_compose.yml exec -T web printenv Admissions__Semester
    if ($LASTEXITCODE -or $semester -notmatch '^[A-Za-z0-9-]{1,20}$') { throw '無法確認測試學期。' }
    $prefix = '1' + (Get-Random -Minimum 0 -Maximum 10000000).ToString('D7')
    $sum = 1
    for ($i=0; $i -lt 8; $i++) { $sum += [int]::Parse($prefix[$i]) * (8-$i) }
    $identity = 'A' + $prefix + ((10-$sum%10)%10)
    $null = Database @"
BEGIN;
INSERT INTO public.admin_accounts(username,password_hash) VALUES ('$account','$hash');
INSERT INTO public.departments(id,smtr,code,name,sort_order) OVERRIDING SYSTEM VALUE VALUES
(9800341,'EXPORT-TEST','ONE','Export First',1),(9800342,'EXPORT-TEST','TWO','Export Second',2),(9800343,'EXPORT-OLD','OLD','Export Historical',1);
INSERT INTO public.applications(id,smtr,identity_type,identity_number,applicant_name,sex,birth_date,mobile,telephone,email,city,district,postal_code,address,emergency_name,emergency_relation,emergency_telephone,emergency_mobile,education_type,qualification_code,school_name,school_department,leaving_month,resume_mode,resume_text1,resume_text2,resume_review_status,review_note,query_code_hash)
OVERRIDING SYSTEM VALUE
SELECT 980034000+n,CASE WHEN n=16 THEN 'EXPORT-OLD' WHEN n=17 THEN '$semester' ELSE 'EXPORT-TEST' END,
CASE WHEN n=15 THEN 'resident' ELSE 'national' END,CASE WHEN n=17 THEN '$identity' ELSE 'A'||lpad(n::text,9,'0') END,'ExportFixture'||n,'male','2000-01-01','0912345678','03-0123456','demo@example.com','桃園市','中壢區','320','測試地址','測試聯絡人','其他','03-0000000','0900000000',
CASE WHEN n=14 THEN 'foreign' ELSE 'domestic' END,'01','Fixture School','Fixture Department','2026-06-01',
CASE WHEN n=13 THEN 'text' ELSE 'file' END,'Text A','Text B','approved',E'=1+1\n第二行','$hash'
FROM generate_series(1,17) n;
INSERT INTO public.application_choices(application_id,smtr,department_id,choice_order)
SELECT id,smtr,CASE WHEN id=980034016 THEN 9800343 WHEN id=980034013 THEN 9800342 ELSE 9800341 END,1 FROM public.applications WHERE id BETWEEN 980034001 AND 980034016;
INSERT INTO public.application_choices(application_id,smtr,department_id,choice_order) VALUES (980034001,'EXPORT-TEST',9800342,2);
INSERT INTO public.application_documents(application_id,kind,version,storage_key,content_type,size_bytes,sha256,uploaded_by,review_status)
SELECT id,'id_front',2,lpad(id::text,32,'0')||'.bin','image/png',8,repeat('A',64),'applicant','approved' FROM public.applications WHERE id BETWEEN 980034001 AND 980034016;
INSERT INTO public.application_documents(application_id,kind,version,is_current,storage_key,content_type,size_bytes,sha256,uploaded_by,review_status)
VALUES(980034002,'id_front',1,false,'98003400000000000000000000000000.bin','image/png',8,repeat('A',64),'applicant','rejected'),
(980034001,'id_back',1,true,'98003400000000000000000000000001.bin','image/png',8,repeat('A',64),'applicant','rejected');
COMMIT;
"@
    $seeded = $true
    Check (Invoke-WebRequest "$address/Admin?handler=Export" -Method Post -Body @{period='EXPORT-TEST'} -MaximumRedirection 0 -SkipHttpErrorCheck -ErrorAction SilentlyContinue) 302
    $login = Invoke-WebRequest "$address/Admin/Login" -SessionVariable adminSession
    $landing = Invoke-WebRequest "$address/Admin/Login" -WebSession $adminSession -Method Post -Body @{username=$account;password='TEST23456789';__RequestVerificationToken=(Token $login)}
    $script:token = Token $landing
    $script:adminSession = $adminSession
    $search = Invoke-WebRequest "$address/Admin?handler=Search" -WebSession $adminSession -Method Post -Body @{period='EXPORT-TEST';__RequestVerificationToken=$script:token}
    if ($search.Content -notmatch '共 15 筆' -or [regex]::Matches($search.Content,'<article class="admin-record"').Count -ne 10) { throw '原名單分頁回歸失敗。' }
    $data = @(Export @{})
    if ($data.Count -ne 15) { throw '匯出未包含跨頁的全部 15 筆資料。' }
    $first = $data | Where-Object 報名編號 -EQ '980034001'
    if ($first.'手機號碼' -ne '0912345678' -or $first.'證件正面審核狀況' -ne '通過' -or $first.'證件反面審核狀況' -ne '不通過' -or $first.'整筆審核狀況' -ne '待補件' -or $first.'歷年成績單審核狀況' -ne '未繳交' -or $first.'財力證明審核狀況' -ne '不適用' -or $first.'第二志願' -ne 'Export Second' -or $first.'審核備註' -ne "=1+1`n第二行") { throw '考生資料、前導零、志願、審核狀況或備註不符。' }
    if ($first.'報考資格' -notmatch '公立或經立案' -or $first.'畢肄業學校' -ne 'Fixture School' -or $first.'離校年月' -ne '2026-06') { throw '資格學歷不符。' }
    $text = $data | Where-Object 報名編號 -EQ '980034013'
    if ($text.'文字履歷審核狀況' -ne '通過' -or $text.'自傳／履歷審核狀況' -ne '不適用') { throw '文字履歷狀態不符。' }
    if (($data | Where-Object 報名編號 -EQ '980034014').'學歷驗證審核狀況' -ne '未繳交' -or ($data | Where-Object 報名編號 -EQ '980034015').'財力證明審核狀況' -ne '未繳交') { throw '國外學歷或居留證適用狀態不符。' }
    if (@(Export @{departmentId='9800342'}).Count -ne 1) { throw '系組篩選未限第一志願。' }
    if (@(Export @{reviewFilter='rejected'}).Count -ne 1 -or @(Export @{keyword='ExportFixture16'}).Count -ne 0) { throw '審核或期別篩選不符。' }
    if (@(Export @{keyword='ExportFixture12'}).Count -ne 1 -or @(Export @{keyword='0912-345-678'}).Count -ne 15 -or @(Export @{keyword='A000000001'}).Count -ne 1) { throw '姓名、手機或證號搜尋不符。' }
    if (@(Export @{period='EXPORT-OLD';departmentId='9800341'}).Count -ne 1) { throw '歷史期別或跨期系組處理不符。' }
    Check (Invoke-WebRequest "$address/Admin?handler=Export" -WebSession $adminSession -Method Post -Body @{period='EXPORT-TEST'} -SkipHttpErrorCheck) 400
    $landing = Invoke-WebRequest "$address/" -SessionVariable studentSession
    $studentLogin = Invoke-WebRequest "$address/?handler=Login" -WebSession $studentSession -Method Post -Body @{identityNumber=$identity;queryCode='TEST23456789';__RequestVerificationToken=(Token $landing)} -MaximumRedirection 0 -SkipHttpErrorCheck -ErrorAction SilentlyContinue
    if ($studentLogin.Headers.Location -notmatch '/MyApplication') { throw '學生驗收身分未成功登入。' }
    Check (Invoke-WebRequest "$address/Admin?handler=Export" -WebSession $studentSession -Method Post -Body @{period='EXPORT-TEST'} -MaximumRedirection 0 -SkipHttpErrorCheck -ErrorAction SilentlyContinue) 302
    if ((Database "SELECT count(*) FROM public.audit_events WHERE actor_id=(SELECT id FROM public.admin_accounts WHERE username='$account');") -ne '0') { throw '匯出產生額外稽核。' }
    $null = Database "UPDATE public.admin_accounts SET is_active=false WHERE username='$account';"
    Check (Invoke-WebRequest "$address/Admin?handler=Export" -WebSession $adminSession -Method Post -Body @{period='EXPORT-TEST';__RequestVerificationToken=$script:token} -MaximumRedirection 0 -SkipHttpErrorCheck -ErrorAction SilentlyContinue) 302
    'Excel 匯出 HTTP／檔案驗收通過，包含跨頁、篩選、歷史期別、37 欄、目前版文件、資格學歷、前導零、文字公式及唯讀授權。'
} finally {
    if ($seeded) {
        $null = Database "BEGIN; DELETE FROM public.application_documents WHERE application_id BETWEEN 980034001 AND 980034016; DELETE FROM public.application_choices WHERE application_id BETWEEN 980034001 AND 980034016; DELETE FROM public.applications WHERE id BETWEEN 980034001 AND 980034017; DELETE FROM public.departments WHERE id IN (9800341,9800342,9800343); DELETE FROM public.admin_accounts WHERE username='$account'; COMMIT;"
        '已清除匯出驗收用虛構資料與臨時帳號。'
    }
    if (Test-Path -LiteralPath $output) { Remove-Item -LiteralPath $output }
}
