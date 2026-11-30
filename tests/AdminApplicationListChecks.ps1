param(
    [Parameter(Mandatory)]
    [uri]$BaseUrl,
    [Parameter(Mandatory)]
    [securestring]$Password,
    [Parameter(Mandatory)]
    [long]$CurrentDepartmentId
)

# 在隔離資料庫放入同學年 1151、1152 的虛構報名後執行。
# 1152 有 Current Only、Current Second Choice 及十筆分頁資料。1151 有 Historical Only。
# Current Only 的證號為 A123456789、手機為 0900-000-001，對應指定系組的第一志願。
# Current Second Choice 將該系組填第二志願。相同系組代碼在兩期各有一筆設定。
$ErrorActionPreference = 'Stop'
$baseAddress = $BaseUrl.AbsoluteUri.TrimEnd('/')
$session = [Microsoft.PowerShell.Commands.WebRequestSession]::new()

function Get-Token([string]$Html) {
    $token = [regex]::Match($Html, 'name="__RequestVerificationToken"[^>]*value="([^"]+)"').Groups[1].Value
    if (!$token) { throw '找不到表單權杖。' }
    $token
}

$anonymous = Invoke-WebRequest "$baseAddress/Admin"
if ($anonymous.BaseResponse.RequestMessage.RequestUri.AbsolutePath -ne '/Admin/Login') {
    throw '未登入請求沒有被導回管理員登入頁。'
}
$login = Invoke-WebRequest "$baseAddress/Admin/Login" -WebSession $session
$index = Invoke-WebRequest "$baseAddress/Admin/Login" -WebSession $session -Method Post -Body @{
    username = 'admin'
    password = [Net.NetworkCredential]::new('', $Password).Password
    __RequestVerificationToken = Get-Token $login.Content
}
$html = [Net.WebUtility]::HtmlDecode($index.Content)
if ($html -notmatch '共 12 筆報名' -or $html -notmatch 'Current Only' -or $html -match 'Historical Only') {
    throw '預設本期、分頁或期別隔離不符預期。'
}
$token = Get-Token $index.Content

function Find-Applicants([string]$Period, [string]$Keyword = '', [long]$DepartmentId = 0, [long]$PageNumber = 1) {
    $response = Invoke-WebRequest "$baseAddress/Admin?handler=Search" -WebSession $session -Method Post -Body @{
        period = $Period
        keyword = $Keyword
        departmentId = $DepartmentId
        pageNumber = $PageNumber
        __RequestVerificationToken = $token
    }
    [Net.WebUtility]::HtmlDecode($response.Content)
}

$history = Find-Applicants '1151' -DepartmentId $CurrentDepartmentId
if ($history -notmatch '歷史期別 · 唯讀' -or $history -notmatch 'Historical Only' -or $history -match 'Current Only') {
    throw '切換歷史期別、唯讀提示或跨期系組重設失敗。'
}
$department = Find-Applicants '1152' -DepartmentId $CurrentDepartmentId
if ($department -notmatch 'Current Only' -or $department -match 'Current Second Choice') {
    throw '系組篩選未限定第一志願。'
}
foreach ($query in 'urrent Only','a123456789','0900000001') {
    $match = Find-Applicants '1152' -Keyword $query
    if ($match -notmatch '共 1 筆報名' -or $match -notmatch 'Current Only') { throw '姓名、證號或手機搜尋失敗。' }
}
$empty = Find-Applicants '1152' -Keyword '0900'
if ($empty -notmatch '查無符合條件的報名') { throw '手機號碼應以完整號碼搜尋。' }
$secondPage = Find-Applicants '1152' -PageNumber 999
if ($secondPage -notmatch '第 2／2 頁' -or $secondPage -match 'Current Only') { throw '分頁邊界處理失敗。' }

'管理後台分期報名名單 HTTP 驗收通過。'
