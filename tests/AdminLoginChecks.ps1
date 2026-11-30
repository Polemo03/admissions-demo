param(
    [uri]$BaseUrl = 'http://127.0.0.1:8080',
    [string]$Username = 'admin',
    [Parameter(Mandatory)]
    [securestring]$Password,
    [string]$StudentIdentity,
    [securestring]$StudentQueryCode
)

$ErrorActionPreference = 'Stop'
if ([bool]$StudentIdentity -ne [bool]$StudentQueryCode) { throw '學生測試需同時提供證件號碼及查詢碼。' }
$handler = [Net.Http.HttpClientHandler]::new()
$handler.AllowAutoRedirect = $false
$client = [Net.Http.HttpClient]::new($handler)
$client.BaseAddress = $BaseUrl

function Send-Request($Path, $Status, $Form, $LocationPattern) {
    if ($null -eq $Form) {
        $response = $client.GetAsync($Path).GetAwaiter().GetResult()
    } else {
        $fields = [Collections.Generic.Dictionary[string,string]]::new()
        foreach ($key in $Form.Keys) { $fields.Add($key, $Form[$key]) }
        $content = [Net.Http.FormUrlEncodedContent]::new($fields)
        try { $response = $client.PostAsync($Path, $content).GetAwaiter().GetResult() }
        finally { $content.Dispose() }
    }
    try {
        if ([int]$response.StatusCode -ne $Status) { throw ('{0} 預期 HTTP {1}，收到 {2}。' -f $Path, $Status, [int]$response.StatusCode) }
        if ($LocationPattern -and $response.Headers.Location.OriginalString -notmatch $LocationPattern) {
            throw "導向網址不符預期：$($response.Headers.Location)"
        }
        $response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
    } finally { $response.Dispose() }
}

function Get-Token([string]$Html) {
    if ($Html -notmatch 'name="__RequestVerificationToken"[^>]*value="([^"]+)"') { throw '頁面缺少表單驗證權杖。' }
    $Matches[1]
}

try {
    $homeHtml = Send-Request '/' 200
    if ($homeHtml -notmatch '<header[\s\S]*?href="/Admin/Login"[^>]*>管理員登入</a>[\s\S]*?</header>') { throw '首頁頁首未找到管理員登入連結。' }
    $null = Send-Request '/Admin' 302 -LocationPattern '/Admin/Login(\?|$)'
    if ($StudentIdentity) {
        $null = Send-Request '/?handler=Login' 302 @{
            identityNumber = $StudentIdentity
            queryCode = [Net.NetworkCredential]::new('', $StudentQueryCode).Password
            __RequestVerificationToken = Get-Token $homeHtml
        } '/MyApplication$'
        $null = Send-Request '/MyApplication' 200
        $null = Send-Request '/Admin' 302 -LocationPattern '/Admin/Login(\?|$)'
    }

    $login = Send-Request '/Admin/Login' 200
    $form = @{ username = $Username; password = [Net.NetworkCredential]::new('', $Password).Password }
    $null = Send-Request '/Admin/Login' 400 $form
    $form.__RequestVerificationToken = Get-Token $login
    $invalidUsername = @{ username = [guid]::NewGuid().ToString('N'); password = $form.password; __RequestVerificationToken = $form.__RequestVerificationToken }
    $invalidPassword = @{ username = $Username; password = [guid]::NewGuid().ToString('N'); __RequestVerificationToken = $form.__RequestVerificationToken }
    foreach ($invalidForm in $invalidUsername, $invalidPassword) {
        $html = Send-Request '/Admin/Login' 400 $invalidForm
        if ([Net.WebUtility]::HtmlDecode($html) -notmatch '帳號或密碼不正確。') { throw '登入失敗訊息不符預期。' }
    }

    $null = Send-Request '/Admin/Login' 302 $form '/Admin/?$'
    $admin = Send-Request '/Admin' 200
    if ($admin -notmatch ('登入帳號：' + [regex]::Escape($Username.ToLowerInvariant()))) { throw '後台未顯示已登入的帳號。' }
    if (!$StudentIdentity) { $null = Send-Request '/MyApplication' 302 -LocationPattern '/(\?.*)?$' }
    $null = Send-Request '/Admin?handler=Logout' 302 @{ __RequestVerificationToken = Get-Token $admin } '/Admin/Login$'
    $null = Send-Request '/Admin' 302 -LocationPattern '/Admin/Login(\?|$)'
    if ($StudentIdentity) { $null = Send-Request '/MyApplication' 200 }
    '管理員登入 HTTP 驗收通過。'
} finally {
    $client.Dispose()
}
