param(
    [Parameter(Mandatory)][string]$BaseUrl,
    [Parameter(Mandatory)][string]$IsolatedComposeProject
)

# 隔離資料：1152，報名 101（A123456789，簽名 205），103（A123456770，文字履歷）。
$ErrorActionPreference = 'Stop'
$address = $BaseUrl.TrimEnd('/')
function Database-Check([string]$Sql) {
    $result = $Sql | docker compose -f docker_compose.yml -p $IsolatedComposeProject exec -T db psql -qAt -v ON_ERROR_STOP=1 -U admissions -d admissions
    if ($LASTEXITCODE -ne 0) { throw '隔離資料庫驗收失敗。' }
    $result
}
function Token($Page) {
    $token = [regex]::Match($Page.Content, 'name="__RequestVerificationToken"[^>]*value="([^"]+)"').Groups[1].Value
    if (!$token) { throw '找不到表單權杖。' }
    $token
}
function Sign-In($Session, $Identity) {
    $landing = Invoke-WebRequest "$address/" -WebSession $Session
    Invoke-WebRequest "$address/?handler=Login" -WebSession $Session -Method Post -Body @{
        identityNumber = $Identity; queryCode = 'TEST23456789'; __RequestVerificationToken = Token $landing
    }
}
function Submit($Session, [string]$Handler, [hashtable]$Fields, [int]$Expected) {
    $reply = Invoke-WebRequest "$address/MyApplication?handler=$Handler" -WebSession $Session -Method Post -Form $Fields -SkipHttpErrorCheck
    if ($reply.StatusCode -ne $Expected) {
        throw "補正 HTTP 結果不符：$Handler 預期 $Expected 實得 $($reply.StatusCode)。"
    }
}

$tempPng = [IO.Path]::ChangeExtension([IO.Path]::GetTempFileName(), '.png')
$tempStub = [IO.Path]::ChangeExtension($tempPng, '.tmp')
try {
    Add-Type -AssemblyName System.Drawing.Common
    $bitmap = [Drawing.Bitmap]::new(800,240)
    try {
        $graphics = [Drawing.Graphics]::FromImage($bitmap)
        try {
            $graphics.Clear([Drawing.Color]::White)
            $graphics.DrawLine([Drawing.Pens]::Black, 60, 100, 220, 150)
            $bitmap.Save($tempPng, [Drawing.Imaging.ImageFormat]::Png)
        } finally { $graphics.Dispose() }
    } finally { $bitmap.Dispose() }
    $testPng = Get-Item -LiteralPath $tempPng

    $resumeSession = [Microsoft.PowerShell.Commands.WebRequestSession]::new()
    $null = Database-Check "UPDATE public.applications SET resume_review_status='approved' WHERE id=103;"
    $resume = Sign-In $resumeSession 'A123456770'
    $approvedHtml = [Net.WebUtility]::HtmlDecode($resume.Content)
    if ($approvedHtml -match 'id="student-resume-mode"' -or $approvedHtml -notmatch '審核通過，已鎖定') {
        throw '通過的文字履歷未鎖定。'
    }
    $textForm = @{ revision='0'; resume1='新版第一段'; resume2='新版第二段'; resume3='其他'; __RequestVerificationToken=Token $resume }
    Submit $resumeSession 'ResumeText' $textForm 409
    $null = Database-Check "UPDATE public.applications SET resume_review_status='rejected' WHERE id=103;"
    $resume = Invoke-WebRequest "$address/MyApplication" -WebSession $resumeSession
    if ($resume.Content -notmatch 'student-resume-mode' -or $resume.Content -notmatch 'Text A') { throw '退件文字與切換選項未顯示。' }
    $invalidText = $textForm.Clone()
    $invalidText.resume2 = ''
    Submit $resumeSession 'ResumeText' $invalidText 422
    Submit $resumeSession 'ResumeText' $textForm 204
    Submit $resumeSession 'ResumeText' $textForm 409
    if ((Database-Check "SELECT public.review_application(103,'1152',1,0,ARRAY[301,302,303,304]::bigint[],ARRAY['pending','pending','pending','pending'],'approved','');") -ne 'f') {
        throw '承辦舊畫面可通過已改寫的文字履歷。'
    }
    $changed = Invoke-WebRequest "$address/MyApplication" -WebSession $resumeSession
    if (([Net.WebUtility]::HtmlDecode($changed.Content)) -notmatch '新版第一段') { throw '學生端未顯示文字新版。' }
    $fileForm = @{ kind='resume_switch'; expectedId='1'; 'resume-file'=$testPng; __RequestVerificationToken=Token $changed }
    Submit $resumeSession 'Supplement' $fileForm 204
    Submit $resumeSession 'Supplement' $fileForm 409
    $fileOnly = Invoke-WebRequest "$address/MyApplication" -WebSession $resumeSession
    if ($fileOnly.Content -match 'id="student-resume-mode"' -or $fileOnly.Content -notmatch 'data-supplement="resume"') { throw '轉成檔案後未回到一般補件。' }

    $signatureSession = [Microsoft.PowerShell.Commands.WebRequestSession]::new()
    $signature = Sign-In $signatureSession 'A123456789'
    $signForm = @{ kind='statement_signature'; expectedId='205'; signature=$testPng; __RequestVerificationToken=Token $signature }
    if ($signature.Content -match 'id="student-signature-correction"') { throw '待審時不應顯示重簽。' }
    Submit $signatureSession 'Supplement' $signForm 409
    $null = Database-Check "UPDATE public.application_documents SET review_status='rejected' WHERE id=205;"
    $rejected = Invoke-WebRequest "$address/MyApplication" -WebSession $signatureSession
    $markup = [Net.WebUtility]::HtmlDecode($rejected.Content)
    if ($markup -notmatch 'student-signature-correction' -or $markup -notmatch '先考後審制度' -or $markup -notmatch '考生不得異議') {
        throw '退件時未顯示切結書完整內文與重簽入口。'
    }
    $invalidSign = $signForm.Clone()
    $invalidSign.Remove('signature')
    Submit $signatureSession 'Supplement' $invalidSign 422
    Submit $signatureSession 'Supplement' $signForm 204
    Submit $signatureSession 'Supplement' $signForm 409
    $again = Invoke-WebRequest "$address/MyApplication" -WebSession $signatureSession
    if (([Net.WebUtility]::HtmlDecode($again.Content)) -notmatch '切結書簽名：待審核') { throw '重簽後未顯示待審。' }

    $history = Database-Check @'
SELECT
    (SELECT count(*)=2 AND bool_or(resume_text1='Text A' AND review_status='rejected')
     FROM public.application_text_resume_history WHERE application_id=103)
    AND EXISTS(SELECT 1 FROM public.application_documents WHERE application_id=103 AND kind='resume' AND is_current AND review_status='pending')
    AND EXISTS(SELECT 1 FROM public.application_documents WHERE id=205 AND NOT is_current AND review_status='rejected')
    AND EXISTS(SELECT 1 FROM public.application_documents WHERE application_id=101 AND kind='statement_signature' AND version=2 AND is_current AND review_status='pending');
'@
    if ($history -ne 't') { throw '新版狀態或歷史保留不符。' }
    '文字履歷補正、檔案切換、退件重簽及版次驗收通過。'
} finally {
    foreach ($temporaryFile in $tempPng,$tempStub) {
        if (Test-Path -LiteralPath $temporaryFile) { Remove-Item -LiteralPath $temporaryFile }
    }
}
