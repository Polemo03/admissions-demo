param([string]$BaseUrl = 'http://localhost:8080', [switch]$Preview)
$ErrorActionPreference = 'Stop'
$prefix = 'score-save-' + [guid]::NewGuid().ToString('N')
$password = [guid]::NewGuid().ToString('N')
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
function ScoreForm($Client, [long]$Id = 980043001, [long]$Department = 0) {
    $page = Request $Client '/Admin/Scoring' 200
    $page = Request $Client '/Admin/Scoring?handler=Search' 200 @{
        period='SCORE-SAVE'; keyword=('ScoreSave'+($Id-980043000)); __RequestVerificationToken=(Token $page)
    }
    $forms = [regex]::Matches($page,'(?s)<form[^>]+handler=Save.*?</form>') | ForEach-Object { $_.Value }
    $form = $forms | Where-Object { !$Department -or $_.Contains('name="scoreDepartmentId" value="'+$Department+'"') } | Select-Object -First 1
    if (!$form) { throw '查無可操作的評分表單。' }
    return @{
        applicationId=[string]$Id; period='SCORE-SAVE'; departmentId='0'; keyword=('ScoreSave'+($Id-980043000)); pageNumber='1'
        scoreDepartmentId=[regex]::Match($form,'name="scoreDepartmentId" value="(\d+)"').Groups[1].Value
        scoreRevision=[regex]::Match($form,'name="scoreRevision" value="(\d+)"').Groups[1].Value
        writtenScore=[regex]::Match($form,'name="writtenScore"[^>]*value="([^"]*)"').Groups[1].Value
        interviewScore=[regex]::Match($form,'name="interviewScore"[^>]*value="([^"]*)"').Groups[1].Value
        __RequestVerificationToken=(Token $form)
    }
}
function Save($Client, [hashtable]$Form, [int]$Status = 200) {
    $null = Request $Client '/Admin/Scoring?handler=Save' $Status $Form
}
function State([long]$Id = 980043001) {
    return Database "SELECT coalesce(written_score::text,'null')||'|'||coalesce(interview_score::text,'null')||'|'||revision FROM public.application_scores WHERE application_id=$Id AND department_id=(SELECT department_id FROM public.application_choices WHERE application_id=$Id AND choice_order=1);"
}
function CheckLastSave([string]$Actor, [long]$Department = 9800431) {
    $page = Request $admin '/Admin/Scoring' 200
    $page = Request $admin '/Admin/Scoring?handler=Search' 200 @{
        period='SCORE-SAVE'; keyword='ScoreSave1'; __RequestVerificationToken=(Token $page)
    }
    $page = [regex]::Match($page, '(?s)<article[^>]*id="applicant-980043001-'+$Department+'".*?</article>').Value
    if (!$page) { throw '查無指定系所的評分資料。' }
    $stamp = Database "SELECT to_char(occurred_at AT TIME ZONE 'Asia/Taipei','YYYY/MM/DD HH24:MI:SS') FROM public.audit_events WHERE application_id=980043001 AND action='application_score' AND outcome='succeeded' AND details->>'department_id'='$Department' ORDER BY occurred_at DESC,id DESC LIMIT 1;"
    $expected = if ($Actor) { "最後儲存：$Actor $stamp" } else { '最後儲存：尚無紀錄' }
    if (!$page.Contains($expected) -or $page.Contains('未評分請留空；清空後儲存可取消該項成績。')) {
        $actual = [regex]::Match($page, '最後儲存：[^<]*').Value
        throw "最後儲存資訊或舊提示不符（系所 $Department）：預期 $expected；實際 $actual。"
    }
}
try {
    $hash = $password | docker compose -f docker_compose.yml exec -T web dotnet Admissions.Web.dll --hash-admin-password
    if ($LASTEXITCODE -or $hash -cnotmatch '^[A-Za-z0-9+/]+={0,2}$') { throw '無法建立驗收雜湊。' }
    $null = Database @"
BEGIN;
INSERT INTO public.departments(id,smtr,code,name,sort_order) OVERRIDING SYSTEM VALUE VALUES
(9800431,'SCORE-SAVE','ONE','填分測試甲系',1),(9800432,'SCORE-SAVE','TWO','填分測試乙系',2);
INSERT INTO public.admin_accounts(username,password_hash,role,department_id) VALUES
('$prefix-admin','$hash','admin',NULL),('$prefix-one','$hash','chair',9800431),('$prefix-two','$hash','chair',9800432);
INSERT INTO public.applications(id,smtr,identity_type,identity_number,applicant_name,sex,birth_date,mobile,email,city,district,postal_code,address,emergency_name,emergency_relation,emergency_telephone,emergency_mobile,education_type,qualification_code,resume_mode,resume_text1,resume_text2,resume_review_status)
OVERRIDING SYSTEM VALUE
SELECT 980043000+n,'SCORE-SAVE',CASE WHEN n=2 THEN 'resident' ELSE 'national' END,'A'||lpad(n::text,9,'0'),'ScoreSave'||n,'male','2000-01-01','0900000000','score@example.com','桃園市','中壢區','320','示範地址','聯絡人','其他','0300000000','0900000000',
CASE WHEN n=3 THEN 'foreign' ELSE 'domestic' END,'08',CASE WHEN n=4 THEN 'text' ELSE 'file' END,'履歷第一段','履歷第二段','approved'
FROM generate_series(1,4) n;
INSERT INTO public.application_choices(application_id,smtr,department_id,choice_order)
SELECT id,smtr,CASE WHEN id=980043002 THEN 9800432 ELSE 9800431 END,1 FROM public.applications WHERE id BETWEEN 980043001 AND 980043004;
INSERT INTO public.application_choices(application_id,smtr,department_id,choice_order) VALUES(980043001,'SCORE-SAVE',9800432,2);
INSERT INTO public.application_documents(application_id,kind,version,storage_key,content_type,size_bytes,sha256,uploaded_by,review_status)
SELECT a.id,k.kind,1,md5('$prefix'||a.id::text||k.kind)||'.bin','image/png',100,repeat('A',64),'applicant','approved'
FROM public.applications a CROSS JOIN LATERAL unnest(
ARRAY['id_front','id_back','transcript','statement_signature']
|| CASE WHEN a.resume_mode='file' THEN ARRAY['resume'] ELSE ARRAY[]::text[] END
|| CASE WHEN a.identity_type='resident' THEN ARRAY['financial','chinese'] ELSE ARRAY[]::text[] END
|| CASE WHEN a.education_type='foreign' THEN ARRAY['entry_exit','verified_education'] ELSE ARRAY[]::text[] END) k(kind)
WHERE a.id BETWEEN 980043001 AND 980043004;
COMMIT;
"@
    $seeded = $true
    $admin = Client
    Login $admin "$prefix-admin" '/Admin/?$'
    $chair = Client
    Login $chair "$prefix-one" '/Admin/Scoring$'
    $other = Client
    Login $other "$prefix-two" '/Admin/Scoring$'
    $blank = ScoreForm $admin
    Save $admin $blank
    if (State) { throw '初次全空不應建立成績或稽核。' }
    CheckLastSave ''
    foreach ($invalid in '-0.1','100.1','abc','NaN','Infinity','1e2','88.25','0.00000000000000000000000000001','99.99999999999999999999999999999',"0; DROP TABLE public.applications;--",('9'*100)) {
        $bad = $blank.Clone(); $bad.writtenScore=$invalid; Save $admin $bad 400
        $bad = $blank.Clone(); $bad.interviewScore=$invalid; Save $admin $bad 400
    }
    $first = $blank.Clone(); $first.writtenScore='0.0'; Save $admin $first
    if ((State) -ne '0.0|null|1') { throw '書審單項或 0 分保存錯誤。' }
    CheckLastSave "$prefix-admin"
    $stale = $first.Clone(); $stale.writtenScore='99'; Save $admin $stale 409
    $form = ScoreForm $chair; $form.interviewScore='100.0'; Save $chair $form
    if ((State) -ne '0.0|100.0|2') { throw '系主任未沿用同一組分數。' }
    CheckLastSave "$prefix-one"
    $form = ScoreForm $admin; $form.writtenScore='88.1'; Save $admin $form
    if ((State) -ne '88.1|100.0|3') { throw '小數或保留另一項成績失敗。' }
    Save $admin $form 409
    $form = ScoreForm $chair; $form.writtenScore=''; Save $chair $form
    if ((State) -ne 'null|100.0|4') { throw '單項清空失敗。' }
    $form = ScoreForm $admin; $form.interviewScore=''; Save $admin $form
    if ((State) -ne 'null|null|5') { throw '全部清空未保留版次。' }
    $same = ScoreForm $chair; Save $chair $same
    if ((State) -ne 'null|null|5') { throw '無異動儲存不應增加版次。' }
    CheckLastSave "$prefix-admin"
    $own = ScoreForm $other 980043002; $own.interviewScore='75.5'; Save $other $own
    if ((State 980043002) -ne 'null|75.5|1') { throw '先填面試失敗。' }
    $wrong = $same.Clone(); $wrong.applicationId='980043002'; $wrong.writtenScore='10'; Save $chair $wrong 409
    $wrong = $same.Clone(); $wrong.departmentId='9800432'; Save $chair $wrong 403
    $missingToken = $same.Clone(); $missingToken.Remove('__RequestVerificationToken'); Save $chair $missingToken 400
    $anonymous = Client
    Save $anonymous $same 302
    $note = Request $admin '/Admin/Audit?period=SCORE-SAVE&applicationId=980043001&actionFilter=application_score' 200
    foreach ($expected in '評分異動','修改前書審成績','修改後面試成績',"$prefix-admin","$prefix-one",'系主任') {
        if (!$note.Contains($expected)) { throw "稽核缺少 $expected" }
    }
    $null = Database "UPDATE public.application_documents SET review_status='rejected' WHERE application_id=980043001 AND kind='id_front';"
    $denied = $same.Clone(); $denied.writtenScore='10'; Save $chair $denied 409
    $null = Database "UPDATE public.application_documents SET review_status='approved' WHERE application_id=980043001 AND kind='id_front';"
    foreach ($id in 980043003,980043004) {
        $form = ScoreForm $chair $id; $form.writtenScore='80.5'; Save $chair $form
    }
    # 同一版次同時送出，只能有一個成功；不要求哪個帳號先取得資料庫鎖。
    $raceOne = ScoreForm $admin; $raceTwo = ScoreForm $chair
    $raceOne.writtenScore='61.1'; $raceTwo.writtenScore='72.2'
    $pending = foreach ($pair in @(@($admin,$raceOne),@($chair,$raceTwo))) {
        $fields = [Collections.Generic.Dictionary[string,string]]::new()
        foreach ($key in $pair[1].Keys) { $fields.Add($key,[string]$pair[1][$key]) }
        $content = [Net.Http.FormUrlEncodedContent]::new($fields)
        @{Task=$pair[0].PostAsync('/Admin/Scoring?handler=Save',$content); Content=$content}
    }
    $statuses = foreach ($request in $pending) {
        $reply = $request.Task.GetAwaiter().GetResult()
        try { [int]$reply.StatusCode } finally { $reply.Dispose(); $request.Content.Dispose() }
    }
    if (($statuses | Sort-Object) -join ',' -ne '200,409') { throw '同時儲存未做到一成功、一衝突。' }
    if ((State) -notmatch '^(61.1|72.2)\|null\|6$') { throw '同時儲存最終結果錯誤。' }

    # 繞過網頁也必須拒絕不合規數字，且表格約束不得自動四捨五入。
    $actor = Database "SELECT id FROM public.admin_accounts WHERE username='$prefix-admin';"
    $null = Database @"
BEGIN;
DO 'DECLARE val numeric; result bigint; BEGIN FOREACH val IN ARRAY ARRAY[-0.1,100.1,88.25,''NaN''::numeric,''Infinity''::numeric] LOOP result:=public.save_application_scores(980043001,''SCORE-SAVE'',$actor,6,val,NULL); IF result IS NOT NULL THEN RAISE EXCEPTION ''Database accepted invalid score''; END IF; BEGIN UPDATE public.application_scores SET written_score=val WHERE application_id=980043001; RAISE EXCEPTION ''Table accepted invalid score''; EXCEPTION WHEN check_violation THEN NULL; END; END LOOP; END';
ROLLBACK;
"@
    # 在交易內暫時讓稽核失敗，確認成績寫入一起回滾；最後移除測試觸發器。
    $actor = Database "SELECT id FROM public.admin_accounts WHERE username='$prefix-admin';"
    $null = Database @"
BEGIN;
CREATE FUNCTION pg_temp.fail_score_audit() RETURNS trigger LANGUAGE plpgsql AS 'BEGIN IF NEW.action=''application_score'' AND NEW.application_id=980043001 THEN RAISE EXCEPTION ''fixture audit failure'' USING ERRCODE=''P9999''; END IF; RETURN NEW; END';
CREATE TRIGGER score_save_fixture_failure BEFORE INSERT ON public.audit_events FOR EACH ROW EXECUTE FUNCTION pg_temp.fail_score_audit();
DO 'BEGIN BEGIN PERFORM public.save_application_scores(980043001,''SCORE-SAVE'',$actor,6,91.2,NULL); RAISE EXCEPTION ''Expected audit failure''; EXCEPTION WHEN SQLSTATE ''P9999'' THEN NULL; END; IF (SELECT revision FROM public.application_scores WHERE application_id=980043001) <> 6 THEN RAISE EXCEPTION ''Score did not roll back''; END IF; END';
ROLLBACK;
"@
    if ((Database "SELECT count(*) FROM public.audit_events WHERE application_id=980043001 AND action='application_score';") -ne '6') { throw '失敗、原值儲存或並行請求留下額外稽核。' }
    if ((Database "SELECT has_table_privilege('admissions_web','public.application_scores','UPDATE') OR has_table_privilege('admissions_web','public.application_scores','INSERT') OR has_table_privilege('admissions_web','public.application_scores','DELETE');") -ne 'f') { throw '網站不應直接改成績表。' }
    $firstState = State
    $firstActor = if ($firstState.StartsWith('61.1|')) { "$prefix-admin" } else { "$prefix-one" }
    # 第二志願系的寫入先驗證資料庫入口；本批畫面仍只操作第一志願系。
    $null = Database @"
BEGIN;
SET LOCAL ROLE admissions_web;
DO `$check`$
DECLARE admin_id bigint; first_id bigint; second_id bigint; result bigint;
BEGIN
 SELECT id INTO admin_id FROM public.admin_accounts WHERE username='$prefix-admin';
 SELECT id INTO first_id FROM public.admin_accounts WHERE username='$prefix-one';
 SELECT id INTO second_id FROM public.admin_accounts WHERE username='$prefix-two';
 result := public.save_application_scores(980043001,9800432,'SCORE-SAVE',first_id,0,70,80);
 IF result IS NOT NULL THEN RAISE EXCEPTION 'Chair wrote another department'; END IF;
 result := public.save_application_scores(980043002,9800431,'SCORE-SAVE',admin_id,0,70,80);
 IF result IS NOT NULL THEN RAISE EXCEPTION 'Unselected department accepted'; END IF;
 result := public.save_application_scores(980043001,9800432,'SCORE-SAVE',second_id,0,70,80);
 IF result IS DISTINCT FROM 1 THEN RAISE EXCEPTION 'Second choice chair save failed'; END IF;
 result := public.save_application_scores(980043001,9800432,'SCORE-SAVE',admin_id,0,90,90);
 IF result IS NOT NULL THEN RAISE EXCEPTION 'Stale department revision accepted'; END IF;
 result := public.save_application_scores(980043001,9800432,'SCORE-SAVE',admin_id,1,75,85);
 IF result IS DISTINCT FROM 2 THEN RAISE EXCEPTION 'Admin department save failed'; END IF;
 result := public.save_application_scores(980043001,9800432,'SCORE-SAVE',admin_id,2,75,85);
 IF result IS DISTINCT FROM 2 THEN RAISE EXCEPTION 'No-op changed department revision'; END IF;
END `$check`$;
COMMIT;
"@
    if ((State) -ne $firstState) { throw '第二志願成績覆寫第一志願。' }
    if ((Database "SELECT count(*) FROM public.audit_events WHERE application_id=980043001 AND details->>'department_id'='9800432';") -ne '2') { throw '各系稽核歸屬或無異動判定錯誤。' }
    CheckLastSave $firstActor
    # 從頁面上各筆表單取得實際目標與版次，驗證第二志願也能經 HTTP 保存。
    $secondForm = ScoreForm $other 980043001 9800432
    $secondForm.writtenScore='66.6'; Save $other $secondForm
    CheckLastSave "$prefix-two" 9800432
    $adminSecond = ScoreForm $admin 980043001 9800432
    if ($adminSecond.writtenScore -ne '66.6') { throw '管理員未讀到第二系自己的分數。' }
    $adminSecond.writtenScore='77.7'; Save $admin $adminSecond
    Save $other $secondForm 409
    if ((State) -ne $firstState) { throw '第二系 HTTP 保存影響第一系成績。' }
    $wrongDepartment = (ScoreForm $chair).Clone(); $wrongDepartment.scoreDepartmentId='9800432'
    Save $chair $wrongDepartment 403
    $missingDepartment = (ScoreForm $admin).Clone(); $missingDepartment.Remove('scoreDepartmentId')
    Save $admin $missingDepartment 400
    CheckLastSave $firstActor
    CheckLastSave "$prefix-admin" 9800432
    '成績儲存 HTTP／SQL 驗收通過：各志願表單保存、各系隔離、第二志願系主任、越權、版次與稽核。'
    if ($Preview) { $null = Read-Host '虛構成績暫留供目視；完成後按 Enter 清除' }
} finally {
    foreach ($client in $clients) { $client.Dispose() }
    if ($seeded) {
        $null = Database "BEGIN; DELETE FROM public.audit_events WHERE application_id BETWEEN 980043001 AND 980043004; DELETE FROM public.application_scores WHERE application_id BETWEEN 980043001 AND 980043004; DELETE FROM public.application_documents WHERE application_id BETWEEN 980043001 AND 980043004; DELETE FROM public.application_choices WHERE application_id BETWEEN 980043001 AND 980043004; DELETE FROM public.applications WHERE id BETWEEN 980043001 AND 980043004; DELETE FROM public.admin_accounts WHERE username IN ('$prefix-admin','$prefix-one','$prefix-two'); DELETE FROM public.departments WHERE id IN (9800431,9800432); COMMIT;"
    }
}
