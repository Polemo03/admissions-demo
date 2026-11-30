param(
    [Parameter(Mandatory)][string]$BaseUrl,
    [Parameter(Mandatory)][securestring]$Password,
    [Parameter(Mandatory)][string]$IsolatedComposeProject
)

# 隔離資料：本期 1152 報名 101，歷史期 1151 報名 102；同一虛構證號。
$ErrorActionPreference = 'Stop'
$address = $BaseUrl.TrimEnd('/')
$admin = [Microsoft.PowerShell.Commands.WebRequestSession]::new()
$student = [Microsoft.PowerShell.Commands.WebRequestSession]::new()

function Token($Page) {
    $token = [regex]::Match($Page.Content,'name="__RequestVerificationToken"[^>]*value="([^"]+)"').Groups[1].Value
    if (!$token) { throw '缺少表單權杖。' }
    $token
}
function Student-Login($Code, $Expected) {
    $homePage = Invoke-WebRequest "$address/" -WebSession $student
    $reply = Invoke-WebRequest "$address/?handler=Login" -WebSession $student -Method Post -SkipHttpErrorCheck -Body @{
        identityNumber = 'A123456789'; queryCode = $Code; __RequestVerificationToken = Token $homePage
    }
    if ($reply.StatusCode -ne $Expected -or
        ($Expected -eq 200 -and $reply.BaseResponse.RequestMessage.RequestUri.AbsolutePath -ne '/MyApplication')) {
        throw '學生查詢碼驗證結果不符預期。'
    }
}
$login = Invoke-WebRequest "$address/Admin/Login" -WebSession $admin
$list = Invoke-WebRequest "$address/Admin/Login" -WebSession $admin -Method Post -Body @{
    username = 'admin'; password = [Net.NetworkCredential]::new('', $Password).Password; __RequestVerificationToken = Token $login
}
$token = Token $list
function Reissue($Id, $Period, $Revision, $Expected, [bool]$IncludeToken = $true) {
    $fields = @{ applicationId = $Id; period = $Period; expectedRevision = $Revision }
    if ($IncludeToken) { $fields.__RequestVerificationToken = $token }
    $reply = Invoke-WebRequest "$address/Admin?handler=ReissueQueryCode" -WebSession $admin -Method Post -SkipHttpErrorCheck -Body $fields
    if ($reply.StatusCode -ne $Expected) { throw "重發結果應為 $Expected，實得 $($reply.StatusCode)。" }
    if ($Expected -ne 200 -and $reply.Content -match '"code"\s*:') { throw '失敗回應不應交付查詢碼。' }
    $reply
}

Student-Login 'TEST23456789' 200
$null = Reissue 102 '1151' 0 403
$null = Reissue 102 '1152' 0 409
$null = Reissue 101 '1152' 0 400 $false
$result = Reissue 101 '1152' 0 200
$issued = $result.Content | ConvertFrom-Json
if ($result.Headers.'Cache-Control' -notmatch 'no-store' -or $issued.revision -ne '1' -or
    $issued.code -cnotmatch '^[23456789ABCDEFGHJKLMNPQRSTUVWXYZ]{4}(-[23456789ABCDEFGHJKLMNPQRSTUVWXYZ]{4}){2}$') {
    throw '新查詢碼格式、版本或快取標頭不符預期。'
}
$null = Reissue 101 '1152' 0 409
$staleSession = Invoke-WebRequest "$address/MyApplication" -WebSession $student
if ($staleSession.BaseResponse.RequestMessage.RequestUri.AbsolutePath -ne '/') { throw '重發後舊學生登入仍有效。' }
Student-Login 'TEST23456789' 400
Student-Login $issued.code 200
$reloaded = Invoke-WebRequest "$address/Admin" -WebSession $admin
if ($reloaded.Content.Contains($issued.code)) { throw '重新載入後台仍可讀取原始查詢碼。' }
$check = @'
SELECT
    (SELECT query_code_revision=1 AND query_code_protected IS NULL AND query_code_visible_until IS NULL
       FROM public.applications WHERE id=101)
    AND (SELECT query_code_revision=0 FROM public.applications WHERE id=102)
    AND (SELECT count(*)=1 AND bool_and(actor_id=1 AND application_id=101 AND details IS NULL)
         FROM public.audit_events WHERE action='query_code_reissue');
'@ | docker compose -f docker_compose.yml -p $IsolatedComposeProject exec -T db psql -qAt -v ON_ERROR_STOP=1 -U admissions -d admissions
if ($LASTEXITCODE -ne 0 -or $check -ne 't') { throw '憑證交付欄位或重發稽核不符預期。' }
'查詢碼重發、舊登入撤銷與一次性交付驗收通過。'
