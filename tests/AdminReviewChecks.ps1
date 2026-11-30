param(
    [Parameter(Mandatory)][string]$BaseUrl,
    [Parameter(Mandatory)][securestring]$Password,
    [Parameter(Mandatory)][string]$IsolatedComposeProject
)

# 隔離資料組：本期 1152 的報名 101（文件 201–205）、文字履歷報名 103（301–304），
# 歷史 1151 的報名 102（文件 211）。本人登入資料 A123456789／TEST23456789。
$ErrorActionPreference = 'Stop'
$address = $BaseUrl.TrimEnd('/')
$adminSession = [Microsoft.PowerShell.Commands.WebRequestSession]::new()
$studentSession = [Microsoft.PowerShell.Commands.WebRequestSession]::new()

function Token($Html) {
    $value = [regex]::Match($Html, 'name="__RequestVerificationToken"[^>]*value="([^"]+)"').Groups[1].Value
    if (!$value) { throw '缺少表單權杖。' }
    $value
}

function Form-Post($Path, $Session, $Fields, $Expected = 200) {
    $pairs = foreach ($key in $Fields.Keys) {
        foreach ($value in $Fields[$key]) {
            '{0}={1}' -f [uri]::EscapeDataString($key),[uri]::EscapeDataString([string]$value)
        }
    }
    $response = Invoke-WebRequest ($address + $Path) -WebSession $Session -Method Post -ContentType 'application/x-www-form-urlencoded' -Body ($pairs -join '&') -SkipHttpErrorCheck
    if ($response.StatusCode -ne $Expected) {
        throw "表單回應不符預期 $Path，預期 $Expected 實得 $($response.StatusCode)。"
    }
    $response
}

$login = Invoke-WebRequest "$address/Admin/Login" -WebSession $adminSession
$admin = Form-Post '/Admin/Login' $adminSession @{
    username = 'admin'
    password = [Net.NetworkCredential]::new('', $Password).Password
    __RequestVerificationToken = Token $login.Content
}
$adminHtml = [Net.WebUtility]::HtmlDecode($admin.Content)
foreach ($expected in '公立或經立案之私立高職畢業生。','Fixture High School','Fixture Department','2026-06','Fixture Second Choice') {
    if (!$adminHtml.Contains($expected)) { throw "管理端未顯示已提交的資格、學歷或志願：$expected" }
}
$transcriptLink = [regex]::Match($adminHtml, '<a\s+[^>]*href="/pdfjs/web/viewer\.html\?file=[^"]+"[^>]*>歷年成績單</a>')
if (!$transcriptLink.Success -or $transcriptLink.Value -match 'data-document-preview') {
    throw '成績單應連到 PDF.js，且不觸發圖片放大視窗。'
}
$adminToken = Token $admin.Content
function Review($Id, $Period, $Revision, $Ids, $Statuses, $Note, $ResumeStatus = '', $Expected = 200) {
    $reply = Form-Post '/Admin?handler=Review' $adminSession @{
        applicationId = $Id; period = $Period; revision = $Revision; documentIds = $Ids; statuses = $Statuses
        note = $Note; resumeStatus = $ResumeStatus; __RequestVerificationToken = $adminToken
    } $Expected
    [Net.WebUtility]::HtmlDecode($reply.Content)
}

$image = Invoke-WebRequest "$address/Admin?handler=Document&period=1152&applicationId=101&documentId=201" -WebSession $adminSession
if ($image.Headers.'Content-Type' -notcontains 'image/png' -or $image.RawContentLength -lt 8) { throw '圖片讀取失敗。' }
$pdf = Invoke-WebRequest "$address/Admin?handler=Document&period=1152&applicationId=101&documentId=203" -WebSession $adminSession -Headers @{ Range = 'bytes=0-4' }
if ($pdf.StatusCode -ne 206 -or [Text.Encoding]::ASCII.GetString($pdf.Content) -ne '%PDF-') { throw 'PDF 範圍讀取失敗。' }
foreach ($query in 'period=1151&applicationId=101&documentId=201','period=1152&applicationId=103&documentId=201') {
    $wrong = Invoke-WebRequest "$address/Admin?handler=Document&$query" -WebSession $adminSession -SkipHttpErrorCheck
    if ($wrong.StatusCode -ne 404) { throw '錯誤期別或報名編號仍可取檔。' }
}
$historic = Form-Post '/Admin?handler=Search' $adminSession @{ period = '1151'; __RequestVerificationToken = $adminToken }
if (([Net.WebUtility]::HtmlDecode($historic.Content)) -match '儲存審核') { throw '歷史期別仍有儲存按鈕。' }
$null = Review 102 '1151' 0 @(211) @('approved') '拒絕' '' 403
$null = Review 102 '1152' 0 @(211) @('approved') '拒絕' '' 409

$allApproved = @('approved','approved','approved','approved','approved')
$note = '請備妥正本（測試備註）'
$approved = Review 101 '1152' 0 @(201..205) $allApproved $note
if ($approved -notmatch 'data-status="approved">通過' -or $approved -notmatch [regex]::Escape($note)) { throw '全部通過或備註儲存失敗。' }
$null = Review 101 '1152' 0 @(201..205) $allApproved '舊分頁' '' 409
$studentHome = Invoke-WebRequest "$address/" -WebSession $studentSession
$student = Form-Post '/?handler=Login' $studentSession @{
    identityNumber = 'A123456789'; queryCode = 'TEST23456789'; __RequestVerificationToken = Token $studentHome.Content
}
if ([Net.WebUtility]::HtmlDecode($student.Content) -notmatch [regex]::Escape($note)) { throw '學生查不到已儲存備註。' }
$studentFile = Invoke-WebRequest "$address/Admin?handler=Document&period=1152&applicationId=101&documentId=201" -WebSession $studentSession
if ($studentFile.BaseResponse.RequestMessage.RequestUri.AbsolutePath -ne '/Admin/Login') { throw '學生可存取管理員取檔網址。' }

function Database-Check([string]$Sql) {
    $result = $Sql | docker compose -f docker_compose.yml -p $IsolatedComposeProject exec -T db psql -qAt -v ON_ERROR_STOP=1 -U admissions -d admissions
    if ($LASTEXITCODE -ne 0) { throw '隔離資料庫驗收失敗。' }
    $result
}
$supplement = "SELECT public.supplement_student_document(101,'1152','transcript',203,'000000000000000000000000000000ff.bin','new.pdf','application/pdf',12,repeat('A',64));"
if ((Database-Check $supplement) -ne 'f') { throw '已通過的文件仍能補件。' }
$rejected = Review 101 '1152' 1 @(201..205) @('approved','approved','rejected','approved','approved') $note
if ($rejected -notmatch 'data-status="rejected">待補件') { throw '改判不通過後整筆未變成待補件。' }
if ((Database-Check $supplement) -ne 't') { throw '改判不通過後無法補件。' }
$null = Review 101 '1152' 2 @(201..205) $allApproved '舊版' '' 409
$old = Invoke-WebRequest "$address/Admin?handler=Document&period=1152&applicationId=101&documentId=203" -WebSession $adminSession -SkipHttpErrorCheck
if ($old.StatusCode -ne 404) { throw '已替換的文件仍可讀取。' }
$filtered = Form-Post '/Admin?handler=Search' $adminSession @{ period = '1152'; reviewFilter = 'rejected'; __RequestVerificationToken = $adminToken }
if ([Net.WebUtility]::HtmlDecode($filtered.Content) -notmatch '共 0 筆報名') { throw '新版待審後仍列入待補件。' }

$filesApproved = @('approved','approved','approved','approved')
$textPending = Review 103 '1152' 0 @(301..304) $filesApproved '' 'pending'
$textCard = [regex]::Match($textPending, '<article[^>]*id="applicant-103"[\s\S]*?</article>').Value
if ($textCard -notmatch 'data-status="pending">待審') { throw '文字履歷待審時整筆應待審。' }
$null = Review 103 '1152' 1 @(301..304) $filesApproved '' 'approved'
$audited = Database-Check @'
SELECT count(*) FILTER (WHERE action='document_review') = 10
AND count(*) FILTER (WHERE action='application_review_note' AND details->>'before'='' AND details->>'after'<>'') = 1
AND count(*) FILTER (WHERE action='text_resume_review' AND application_id=103) = 1
FROM public.audit_events;
'@
if ($audited -ne 't') { throw '稽核次數或備註前後值不符。' }
'文件、審核、學生備註及稽核 HTTP／SQL 驗收通過。'
