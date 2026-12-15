param([int]$Port = 18083, [switch]$Preview)
$ErrorActionPreference = 'Stop'
$prefix = 'rank-' + [guid]::NewGuid().ToString('N').Substring(0,10)
$period = $prefix
$password = [guid]::NewGuid().ToString('N')
$studentCode = 'ABCD2345EFGH'
$clients = [Collections.Generic.List[Net.Http.HttpClient]]::new()
function Database([string]$Sql) {
    $result = $Sql | docker compose -f docker_compose.yml exec -T db psql -X -qAt -v ON_ERROR_STOP=1 -U admissions -d admissions
    if ($LASTEXITCODE) { throw '正備取設定驗收資料庫操作失敗。' }
    $result
}
function Client {
    $handler = [Net.Http.HttpClientHandler]::new(); $handler.AllowAutoRedirect = $false
    $client = [Net.Http.HttpClient]::new($handler); $client.BaseAddress = [uri]"http://localhost:$Port"
    $clients.Add($client); return $client
}
function Request($Client, [string]$Path, [int]$Status, $Form = $null) {
    if ($null -eq $Form) { $reply = $Client.GetAsync($Path).GetAwaiter().GetResult() }
    else {
        $fields = [Collections.Generic.Dictionary[string,string]]::new()
        foreach ($key in $Form.Keys) { $fields.Add($key, [string]$Form[$key]) }
        $content = [Net.Http.FormUrlEncodedContent]::new($fields)
        try { $reply = $Client.PostAsync($Path, $content).GetAwaiter().GetResult() } finally { $content.Dispose() }
    }
    try {
        if ([int]$reply.StatusCode -ne $Status) { throw "$Path 預期 $Status，實得 $([int]$reply.StatusCode)。" }
        return [Net.WebUtility]::HtmlDecode($reply.Content.ReadAsStringAsync().GetAwaiter().GetResult())
    } finally { $reply.Dispose() }
}
function Token([string]$Html) {
    $value = [regex]::Match($Html, 'name="__RequestVerificationToken"[^>]*value="([^"]+)"').Groups[1].Value
    if (!$value) { throw '缺少防偽權杖。' }; return $value
}
function Login($Client, [string]$Account) {
    $page = Request $Client '/Admin/Login' 200
    $null = Request $Client '/Admin/Login' 302 @{username=$Account; password=$password; __RequestVerificationToken=(Token $page)}
}
function Form {
    $page = Request $admin '/Admin/Admissions' 200
    # 只從儲存表單取得入口及權杖，避免誤用登出表單的權杖而漏掉畫面接線錯誤。
    $saveForm = [regex]::Match($page, '<form[^>]*action="(/Admin/Admissions\?handler=Save)"[^>]*>([\s\S]*?)</form>')
    if (!$saveForm.Success) { throw '儲存表單缺少正確的 action。' }
    $script:saveAction = $saveForm.Groups[1].Value
    $form = @{__RequestVerificationToken=(Token $saveForm.Groups[2].Value)}
    for ($i=0; $i -lt 2; $i++) {
        foreach ($field in 'DepartmentId','Revision') {
            $form["Settings[$i].$field"] = [regex]::Match($page, ('name="Settings\['+$i+'\]\.'+$field+'" value="([^"]*)"')).Groups[1].Value
        }
        $form["Settings[$i].WrittenWeight"]='0.4'; $form["Settings[$i].InterviewWeight"]='0.6'; $form["Settings[$i].AdmissionQuota"]='2'
    }
    return $form
}
function CheckRank([bool]$Enabled) {
    $page = Request $admin '/Admin/Admissions' 200
    $rankForm = [regex]::Match($page, '<form[^>]*action="/Admin/Admissions\?handler=Rank"[^>]*>([\s\S]*?)</form>')
    if (!$rankForm.Success) { throw '排序表單缺少正確的 action。' }
    $null = Token $rankForm.Groups[1].Value
    $button = [regex]::Match($page, '<button[^>]*aria-describedby="ranking-hint"[^>]*>').Value
    if (!$button -or ($button.Contains('disabled') -eq $Enabled)) { throw '排序按鈕狀態錯誤。' }
    if (!$Enabled -and !$page.Contains('全部學生評分完畢後才能排序')) { throw '缺少評分提示。' }
}
function Rank([int]$Status = 200) {
    $page = Request $admin '/Admin/Admissions' 200
    $form = [regex]::Match($page, '<form[^>]*action="(/Admin/Admissions\?handler=Rank)"[^>]*>([\s\S]*?)</form>')
    if (!$form.Success) { throw '查無排序表單。' }
    return Request $admin $form.Groups[1].Value $Status @{__RequestVerificationToken=(Token $form.Groups[2].Value)}
}
function Ticket([long]$Id = 980045001) {
    return Database "SELECT lottery_number::text FROM public.admission_lottery WHERE application_id=$Id;"
}
function StudentResult($Client, [string]$Path = '/MyApplication') {
    $html = Request $Client $Path 200
    $section = [regex]::Match($html, '<section[^>]*id="student-admission-results"[^>]*>[\s\S]*?</section>').Value
    if (!$section) { throw '學生頁缺少錄取結果區塊。' }
    return $section
}
try {
    $hash = $password | docker compose -f docker_compose.yml exec -T web dotnet Admissions.Web.dll --hash-admin-password
    if ($LASTEXITCODE -or $hash -cnotmatch '^[A-Za-z0-9+/]+={0,2}$') { throw '無法建立驗收雜湊。' }
    $studentHash = $studentCode | docker compose -f docker_compose.yml exec -T web dotnet Admissions.Web.dll --hash-admin-password
    if ($LASTEXITCODE -or $studentHash -cnotmatch '^[A-Za-z0-9+/]+={0,2}$') { throw '無法建立學生查詢碼雜湊。' }
    $null = Database @"
BEGIN;
INSERT INTO public.departments(id,smtr,code,name,sort_order) OVERRIDING SYSTEM VALUE VALUES
(9800451,'$period','ONE','排序測試甲系',1),(9800452,'$period','TWO','排序測試乙系',2);
INSERT INTO public.admin_accounts(username,password_hash,role,department_id) VALUES
('$prefix-admin','$hash','admin',NULL),('$prefix-chair','$hash','chair',9800451);
INSERT INTO public.applications(id,smtr,identity_type,identity_number,applicant_name,sex,birth_date,mobile,email,city,district,postal_code,address,emergency_name,emergency_relation,emergency_telephone,emergency_mobile,education_type,qualification_code,resume_mode,resume_text1,resume_text2,resume_review_status)
OVERRIDING SYSTEM VALUE SELECT 980045000+n,'$period','national',CASE WHEN n=1 THEN 'A123456789' ELSE 'A123456770' END,'RankCheck'||n,'male','2000-01-01','0900000000','rank@example.com','桃園市','中壢區','320','示範地址','聯絡人','其他','0300000000','0900000000','domestic','08','text','第一段','第二段','approved' FROM generate_series(1,2) n;
UPDATE public.applications SET query_code_hash='$studentHash' WHERE smtr='$period';
INSERT INTO public.application_choices(application_id,smtr,department_id,choice_order)
SELECT id,smtr,9800451,1 FROM public.applications WHERE smtr='$period';
INSERT INTO public.application_documents(application_id,kind,version,storage_key,content_type,size_bytes,sha256,uploaded_by,review_status)
SELECT a.id,k,1,md5('$prefix'||a.id::text||k)||'.bin','image/png',100,repeat('A',64),'applicant',CASE WHEN a.id=980045002 THEN 'pending' ELSE 'approved' END
FROM public.applications a CROSS JOIN unnest(ARRAY['id_front','id_back','transcript','statement_signature']) k WHERE a.smtr='$period';
COMMIT;
"@
    $container = docker compose -f docker_compose.yml run -d --no-deps --name $prefix -p "127.0.0.1:${Port}:8080" -e "Admissions__Semester=$period" web
    if ($LASTEXITCODE) { throw '無法啟動隔離驗收網站。' }
    $admin=Client; $chair=Client; $anonymous=Client
    for ($attempt=0; $attempt -lt 30; $attempt++) {
        try { $null = Request $anonymous '/Admin/Login' 200; break } catch { if ($attempt -eq 29) { throw }; Start-Sleep -Milliseconds 500 }
    }
    Login $admin "$prefix-admin"; Login $chair "$prefix-chair"
    $student = Client; $secondStudent = Client
    foreach($pair in @(@($student,'A123456789'),@($secondStudent,'A123456770'))) {
        $login = Request $pair[0] '/' 200
        $null = Request $pair[0] '/?handler=Login' 302 @{identityNumber=$pair[1]; queryCode=$studentCode; __RequestVerificationToken=(Token $login)}
    }
    if (!(StudentResult $student).Contains('尚未產生錄取結果')) { throw '排序前學生不應看到結果。' }
    $null = Request $anonymous '/Admin/Admissions' 302
    $null = Request $chair '/Admin/Admissions' 403
    $chairPage = Request $chair '/Admin/Scoring' 200
    $null = Request $chair '/Admin/Admissions?handler=Save' 403 @{__RequestVerificationToken=(Token $chairPage)}
    $null = Request $chair '/Admin/Admissions?handler=Rank' 403 @{__RequestVerificationToken=(Token $chairPage)}
    $null = Request $admin '/Admin/Admissions?handler=Save' 400 @{}
    $form = Form
    foreach ($bad in @(@('WrittenWeight',''),@('WrittenWeight','-0.1'),@('WrittenWeight','1.1'),@('WrittenWeight','NaN'),@('WrittenWeight','<script>'),@('WrittenWeight','0.40000000000000000000000000001'),@('InterviewWeight','0.5'),@('InterviewWeight',''),@('AdmissionQuota',''),@('AdmissionQuota','-1'),@('AdmissionQuota','1.5'),@('AdmissionQuota','2147483648'))) {
        $invalid=$form.Clone(); $invalid["Settings[1].$($bad[0])"]=$bad[1]
        $errorPage = Request $admin $saveAction 400 $invalid
        if (!$errorPage.Contains('每系三個欄位皆必填') -or !$errorPage.Contains('<details open=')) {
            throw '欄位錯誤應呈現頁面訊息並展開設定表。'
        }
        if ($bad[0] -eq 'InterviewWeight' -and $bad[1] -eq '0.5' -and
            !$errorPage.Contains('name="Settings[1].InterviewWeight" value="0.5"')) {
            throw '比重合計不符時應保留輸入。'
        }
    }
    $wrong=$form.Clone(); $wrong['Settings[1].DepartmentId']='9800451'
    $null = Request $admin '/Admin/Admissions?handler=Save' 409 $wrong
    $wrong=$form.Clone(); $wrong['Settings[1].DepartmentId']='1'
    $null = Request $admin '/Admin/Admissions?handler=Save' 409 $wrong
    if ((Database "SELECT count(*) FROM public.admission_settings WHERE department_id IN(9800451,9800452);") -ne '0') { throw '無效整批輸入不應寫入。' }
    $null = Request $admin '/Admin/Admissions?handler=Save' 200 $form
    $null = Request $admin '/Admin/Admissions?handler=Save' 409 $form
    if ((Database "SELECT count(*) FROM public.audit_events WHERE action='admission_settings' AND details->>'smtr'='$period' AND details->'before'='null'::jsonb;") -ne '2') { throw '首次儲存稽核不正確。' }
    $form=Form; $null = Request $admin '/Admin/Admissions?handler=Save' 200 $form
    if ((Database "SELECT count(*) FROM public.audit_events WHERE details->>'smtr'='$period';") -ne '2') { throw '原值不應重複稽核。' }
    $form['Settings[0].WrittenWeight']='0'; $form['Settings[0].InterviewWeight']='1'; $form['Settings[0].AdmissionQuota']='0'
    $null = Request $admin '/Admin/Admissions?handler=Save' 200 $form
    $audit = Request $admin "/Admin/Audit?period=$period&actionFilter=admission_settings" 200
    if (!$audit.Contains('調整比重與名額') -or !$audit.Contains($period) -or !$audit.Contains($prefix+'-admin')) { throw '期別稽核不可見。' }
    CheckRank $false
    $page = Request $admin '/Admin/Admissions' 200
    $null = Request $admin '/Admin/Admissions?handler=Rank' 409 @{__RequestVerificationToken=(Token $page)}
    if (Ticket) { throw '缺分時不應配發籤號。' }
    $null = Database "INSERT INTO public.application_scores(application_id,department_id,written_score,interview_score,revision) VALUES(980045001,9800451,0,NULL,1);"
    CheckRank $false
    $null = Database "UPDATE public.application_scores SET interview_score=0 WHERE application_id=980045001;"
    CheckRank $true
    $null = Database "INSERT INTO public.application_choices(application_id,smtr,department_id,choice_order) VALUES(980045001,'$period',9800452,2);"
    CheckRank $false
    $countsPage = Request $admin '/Admin/Admissions' 200
    if (!$countsPage.Contains('資格通過 1 人，尚缺評分 1 人。')) { throw '同一學生選填兩系不應重複計人數。' }
    $null = Database "INSERT INTO public.application_scores(application_id,department_id,written_score,interview_score,revision) VALUES(980045001,9800452,100,100,1);"
    CheckRank $true
    $page = Request $admin '/Admin/Admissions' 200
    $null = Request $admin '/Admin/Admissions?handler=Rank' 200 @{__RequestVerificationToken=(Token $page)}
    $firstResult = StudentResult $student
    if (!$firstResult.Contains('排序測試甲系：備取 1') -or !$firstResult.Contains('排序測試乙系：正取')) { throw '排序後學生未立即看到正取與較高志願備取。' }
    if (!(StudentResult $secondStudent).Contains('本次未列入正取或備取')) { throw '未參與排序者顯示他人結果。' }
    if ((StudentResult $student '/MyApplication?applicationId=980045002') -ne $firstResult) { throw '網址學生編號可變更查詢對象。' }
    $ticket = Ticket
    if ($ticket -notmatch '^[a-f0-9]{8}-[a-f0-9]{4}-4[a-f0-9]{3}-[89ab][a-f0-9]{3}-[a-f0-9]{12}$') { throw '籤號不是隨機 UUID v4。' }
    if ((Database "SELECT count(*) FROM public.admission_lottery WHERE smtr='$period';") -ne '1') { throw '一位學生跨兩系應只配一個籤號。' }
    $prepared = Rank
    if (!$prepared.Contains('資料未變') -or !$prepared.Contains($ticket.Replace('-',''))) { throw '相同資料未沿用排序或籤號明細錯誤。' }
    if ((Database "SELECT count(*) FROM public.admission_runs WHERE smtr='$period';") -ne '1') { throw '相同輸入不應增加排序版本。' }
    $scorePage = Request $chair '/Admin/Scoring' 200
    if ($scorePage.Contains($ticket.Replace('-','')) -or $scorePage.Contains('籤號明細')) { throw '一般評分頁不應顯示籤號。' }
    $null = Database "UPDATE public.application_scores SET written_score=10,revision=revision+1 WHERE application_id=980045001 AND department_id=9800451;"
    $changed = Form; $changed['Settings[0].AdmissionQuota']='9'
    $null = Request $admin $saveAction 200 $changed
    if ((StudentResult $student) -ne $firstResult) { throw '未重新排序前學生結果被局部變更。' }
    $null = Rank
    if ((Ticket) -ne $ticket) { throw '成績、名額或比重異動後重抽舊籤。' }
    $null = Database "UPDATE public.application_documents SET review_status='approved' WHERE application_id=980045002;"
    CheckRank $false
    $null = Database "UPDATE public.application_documents SET review_status='rejected' WHERE application_id=980045002;"
    CheckRank $true
    # 新增可排序學生時，先驗證稽核失敗整批回滾，再同時送出兩次配號。
    $null = Database "UPDATE public.application_documents SET review_status='approved' WHERE application_id=980045002; INSERT INTO public.application_scores(application_id,department_id,written_score,interview_score,revision) VALUES(980045002,9800451,50,50,1);"
    $actor = Database "SELECT id FROM public.admin_accounts WHERE username='$prefix-admin';"
    $null = Database @"
BEGIN;
ALTER TABLE public.audit_events ADD CONSTRAINT lottery_check_audit_failure CHECK(action <> 'admission_lottery') NOT VALID;
DO `$check`$ BEGIN
  BEGIN PERFORM public.prepare_admission_lottery('$period',$actor);
    RAISE EXCEPTION 'Unexpected lottery audit success'; EXCEPTION WHEN check_violation THEN NULL; END;
  IF EXISTS(SELECT 1 FROM public.admission_lottery WHERE application_id=980045002) THEN RAISE EXCEPTION 'Partial lottery write'; END IF;
END `$check`$;
ROLLBACK;
"@
    $rankPage = Request $admin '/Admin/Admissions' 200
    $rankToken = Token ([regex]::Match($rankPage, '<form[^>]*action="/Admin/Admissions\?handler=Rank"[^>]*>([\s\S]*?)</form>').Groups[1].Value)
    $pending = foreach ($i in 1..2) {
        $fields = [Collections.Generic.Dictionary[string,string]]::new(); $fields.Add('__RequestVerificationToken',$rankToken)
        $content = [Net.Http.FormUrlEncodedContent]::new($fields)
        @{Task=$admin.PostAsync('/Admin/Admissions?handler=Rank',$content); Content=$content}
    }
    $allocated = foreach($request in $pending) {
        $reply=$request.Task.GetAwaiter().GetResult()
        try {
            if([int]$reply.StatusCode -ne 200) { throw '並行配號請求失敗。' }
            $html=[Net.WebUtility]::HtmlDecode($reply.Content.ReadAsStringAsync().GetAwaiter().GetResult())
            [regex]::Match($html,'data-ranking-version="(\d+)"').Groups[1].Value
        } finally { $reply.Dispose(); $request.Content.Dispose() }
    }
    if ($allocated.Count -ne 2 -or !$allocated[0] -or ($allocated | Select-Object -Unique).Count -ne 1) { throw '並行排序應沿用同一版本。' }
    $secondTicket = Ticket 980045002
    if (!$secondTicket -or $secondTicket -eq $ticket -or (Ticket) -ne $ticket) { throw '新生配號重複或舊籤改變。' }
    if ((Database "SELECT count(*) FROM public.audit_events WHERE action='admission_lottery' AND details->>'smtr'='$period';") -ne '2') { throw '重複配號留下額外稽核。' }
    $null = Database "UPDATE public.application_documents SET review_status='rejected' WHERE application_id=980045002;"
    $null = Rank
    $null = Database "UPDATE public.application_documents SET review_status='approved' WHERE application_id=980045002;"
    $null = Rank
    if ((Ticket 980045002) -ne $secondTicket) { throw '資格撤銷後恢復不應重抽。' }
    $null = Database "DELETE FROM public.admission_settings WHERE department_id=9800452;"
    $notReady = Rank 409
    if (!$notReady.Contains('請先完整儲存各系比重與名額')) { throw '缺少系所設定仍可準備排序。' }
    if ((Database "SELECT public.prepare_admission_lottery('$period',$actor) IS NULL;") -ne 't') { throw '資料庫未重查設定完整性。' }
    $restored = Form; $null = Request $admin $saveAction 200 $restored
    $ordered = Rank
    $numbers = @($ticket.Replace('-',''),$secondTicket.Replace('-','')) | Sort-Object
    $lotteryDetails = [regex]::Match($ordered, '(?s)<details>\s*<summary>籤號明細.*?</details>').Value
    if (!$lotteryDetails.Contains($numbers[0]) -or $lotteryDetails.IndexOf($numbers[0]) -ge $lotteryDetails.IndexOf($numbers[1])) { throw '明細的籤號大小順序不一致。' }
    $latestStudent = StudentResult $student
    if (!$latestStudent.Contains('排序測試甲系：正取') -or $latestStudent.Contains('排序測試乙系')) { throw '高志願正取後不應列較低志願備取。' }
    if ($latestStudent.Contains($ticket.Replace('-','')) -or $latestStudent.Contains('RankCheck2')) { throw '學生結果洩漏籤號或他人資料。' }
    $rankingAudit = Request $admin "/Admin/Audit?period=$period&actionFilter=admission_ranking" 200
    if (!$rankingAudit.Contains('排序正備取') -or !$rankingAudit.Contains('排序版本')) { throw '缺少排序稽核。' }
    # 總分同分先比書審；面試比重 0 不額外比較面試；超小分差不得被四捨五入吃掉。
    $null = Database @"
BEGIN;
DO `$check`$ DECLARE payload jsonb; winner bigint; expected bigint; BEGIN
 UPDATE public.admission_settings SET written_weight=0.5,interview_weight=0.5 WHERE department_id=9800451;
 UPDATE public.application_scores SET written_score=CASE WHEN application_id=980045001 THEN 100 ELSE 90 END,
   interview_score=CASE WHEN application_id=980045001 THEN 0 ELSE 10 END WHERE department_id=9800451;
 SELECT (value->>'application_id')::bigint INTO winner FROM jsonb_array_elements(public.admission_ranking_input('$period')->'candidates')
   WHERE value->>'department_id'='9800451' AND value->>'priority_rank'='1';
 IF winner <> 980045001 THEN RAISE EXCEPTION 'Written tiebreak failed'; END IF;
 SELECT application_id INTO expected FROM public.admission_lottery WHERE smtr='$period' ORDER BY lottery_number LIMIT 1;
 UPDATE public.admission_settings SET written_weight=1,interview_weight=0 WHERE department_id=9800451;
 UPDATE public.application_scores SET written_score=90,interview_score=CASE WHEN application_id=expected THEN 0 ELSE 100 END WHERE department_id=9800451;
 SELECT (value->>'application_id')::bigint INTO winner FROM jsonb_array_elements(public.admission_ranking_input('$period')->'candidates')
   WHERE value->>'department_id'='9800451' AND value->>'priority_rank'='1';
 IF winner <> expected THEN RAISE EXCEPTION 'Lottery / zero interview weight failed'; END IF;
 SELECT application_id INTO expected FROM public.admission_lottery WHERE smtr='$period' ORDER BY lottery_number DESC LIMIT 1;
 UPDATE public.admission_settings SET written_weight=0.9999999999999999999999999999,interview_weight=0.0000000000000000000000000001 WHERE department_id=9800451;
 UPDATE public.application_scores SET written_score=50,interview_score=CASE WHEN application_id=expected THEN 0.1 ELSE 0 END WHERE department_id=9800451;
 SELECT (value->>'application_id')::bigint INTO winner FROM jsonb_array_elements(public.admission_ranking_input('$period')->'candidates')
   WHERE value->>'department_id'='9800451' AND value->>'priority_rank'='1';
 IF winner <> expected THEN RAISE EXCEPTION 'Exact weighted score lost precision'; END IF;
END `$check`$;
ROLLBACK;
"@
    # 排序稽核失敗時，最新對外結果仍是上一版；新的排序版本與稽核都不可留下。
    $null = Database @"
BEGIN;
ALTER TABLE public.audit_events ADD CONSTRAINT ranking_check_audit_failure CHECK(action <> 'admission_ranking') NOT VALID;
DO `$check`$ DECLARE previous bigint; BEGIN
 SELECT max(version) INTO previous FROM public.admission_runs WHERE smtr='$period';
 UPDATE public.application_scores SET written_score=99 WHERE application_id=980045001 AND department_id=9800451;
 BEGIN PERFORM public.rank_admissions('$period',$actor); RAISE EXCEPTION 'Unexpected ranking audit success';
 EXCEPTION WHEN check_violation THEN NULL; END;
 IF (SELECT max(version) FROM public.admission_runs WHERE smtr='$period') <> previous THEN RAISE EXCEPTION 'Partial publication'; END IF;
END `$check`$;
ROLLBACK;
"@
    $lotteryAudit = Request $admin "/Admin/Audit?period=$period&actionFilter=admission_lottery" 200
    if (!$lotteryAudit.Contains('配發固定籤號') -or !$lotteryAudit.Contains($ticket)) { throw '查無配號稽核或籤號。' }
    if ((Database "SELECT has_table_privilege('admissions_web','public.admission_lottery','UPDATE') OR has_table_privilege('admissions_web','public.admission_lottery','INSERT') OR has_table_privilege('admissions_web','public.admission_lottery','DELETE');") -ne 'f') { throw '網站不應直接改籤號。' }
    # 直接函式重查角色；稽核寫入失敗時，前面已寫的設定也必須回滾。
    $actor=Database "SELECT id FROM public.admin_accounts WHERE username='$prefix-chair';"
    if ((Database "SELECT public.prepare_admission_lottery('$period',$actor) IS NULL;") -ne 't') { throw '系主任直接函式配號越權。' }
    if ((Database "SELECT public.rank_admissions('$period',$actor) IS NULL;") -ne 't') { throw '系主任直接函式排序越權。' }
    if ((Database "SELECT has_table_privilege('admissions_web','public.admission_runs','INSERT') OR has_table_privilege('admissions_web','public.admission_runs','UPDATE') OR has_table_privilege('admissions_web','public.admission_runs','DELETE');") -ne 'f') { throw '網站不應直接改排序結果。' }
    if ((Database "SELECT public.save_admission_settings('$period',$actor,'[]'::jsonb);") -ne 'f') { throw '系主任直接函式越權。' }
    $null = Database @"
BEGIN;
SET LOCAL ROLE admissions_web;
DO `$check`$ BEGIN
  BEGIN UPDATE public.admission_settings SET admission_quota=99; RAISE EXCEPTION 'Unexpected table write';
  EXCEPTION WHEN insufficient_privilege THEN NULL; END;
END `$check`$;
ROLLBACK;
"@
    $actor=Database "SELECT id FROM public.admin_accounts WHERE username='$prefix-admin';"
    $null = Database @"
BEGIN;
DO `$check`$ DECLARE payload jsonb; bad numeric; BEGIN
  SELECT jsonb_agg(jsonb_build_object('department_id',department_id,'written_weight',written_weight,
    'interview_weight',interview_weight,'admission_quota',admission_quota,'revision',revision))
    INTO payload FROM public.admission_settings WHERE department_id IN(9800451,9800452);
  FOREACH bad IN ARRAY ARRAY[-0.1,1.1,'NaN'::numeric,'Infinity'::numeric] LOOP
    IF public.save_admission_settings('$period',$actor,jsonb_set(payload,'{0,written_weight}',to_jsonb(bad))) THEN
      RAISE EXCEPTION 'Invalid function value accepted'; END IF;
    BEGIN UPDATE public.admission_settings SET written_weight=bad WHERE department_id=9800451;
      RAISE EXCEPTION 'Invalid table value accepted'; EXCEPTION WHEN check_violation THEN NULL; END;
  END LOOP;
  IF public.save_admission_settings('$period',$actor,jsonb_set(payload,'{0,admission_quota}','1.5')) THEN
    RAISE EXCEPTION 'Fractional quota accepted'; END IF;
  IF public.save_admission_settings('$period',$actor,jsonb_set(payload,'{0,interview_weight}','null')) THEN
    RAISE EXCEPTION 'Missing weight accepted'; END IF;
END `$check`$;
ROLLBACK;
"@
    $null = Database @"
BEGIN;
ALTER TABLE public.audit_events ADD CONSTRAINT rank_check_audit_failure CHECK(action <> 'admission_settings') NOT VALID;
DO `$check`$ BEGIN
  BEGIN PERFORM public.save_admission_settings('$period',$actor,
    (SELECT jsonb_agg(jsonb_build_object('department_id',department_id,'written_weight',written_weight,'interview_weight',interview_weight,'admission_quota',88,'revision',revision)) FROM public.admission_settings WHERE department_id IN(9800451,9800452)));
    RAISE EXCEPTION 'Unexpected audit success'; EXCEPTION WHEN check_violation THEN NULL; END;
  IF EXISTS(SELECT 1 FROM public.admission_settings WHERE department_id IN(9800451,9800452) AND admission_quota=88) THEN RAISE EXCEPTION 'Partial settings write'; END IF;
END `$check`$;
ROLLBACK;
"@
    Write-Output '正備取驗收通過：設定、固定籤號、精確同分比較、版本沿用與並行、原子稽核回滾，以及學生本人即時查詢。'
    if ($Preview) { $null = Read-Host "隔離網站 http://localhost:$Port/Admin/Admissions 暫留供目視；完成後按 Enter 清除" }
} finally {
    foreach($client in $clients) { $client.Dispose() }
    $null = docker rm -f $prefix 2>$null
    $null = Database @"
BEGIN;
DELETE FROM public.audit_events WHERE actor_id IN(SELECT id FROM public.admin_accounts WHERE username IN('$prefix-admin','$prefix-chair'));
DELETE FROM public.admission_lottery WHERE smtr='$period';
DELETE FROM public.admission_runs WHERE smtr='$period';
DELETE FROM public.admission_settings WHERE department_id IN(SELECT id FROM public.departments WHERE smtr='$period');
DELETE FROM public.application_scores WHERE application_id IN(SELECT id FROM public.applications WHERE smtr='$period');
DELETE FROM public.application_documents WHERE application_id IN(SELECT id FROM public.applications WHERE smtr='$period');
DELETE FROM public.application_choices WHERE smtr='$period';
DELETE FROM public.applications WHERE smtr='$period';
DELETE FROM public.admin_accounts WHERE username IN('$prefix-admin','$prefix-chair');
DELETE FROM public.departments WHERE smtr='$period';
COMMIT;
"@
}
