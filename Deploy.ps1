#requires -Version 7.2
param([switch]$Build)
$ErrorActionPreference = 'Stop'
$OutputEncoding = [Text.UTF8Encoding]::new($false)

function Read-Number([string]$Label, [int]$Default, [int]$Min, [int]$Max) {
    while ($true) {
        $s = (Read-Host "$Label [$Default]").Trim()
        if (!$s) { return $Default }
        $n = 0
        if ([int]::TryParse($s, [ref]$n) -and $n -ge $Min -and $n -le $Max) { return $n }
        Write-Host "請輸入 $Min 到 $Max 的整數。"
    }
}

function Read-Password([string]$Label) {
    while ($true) {
        $value = Read-Host "$Label 密碼（12–128 字元）" -MaskInput
        if ($value.Length -lt 12 -or $value.Length -gt 128 -or !$value.Trim()) { continue }
        if ($value -ceq (Read-Host '確認密碼' -MaskInput)) { return $value }
        Write-Host '兩次輸入不同，請重新設定。'
    }
}

function Read-Account([string]$Label, $Department) {
    do {
        $name = (Read-Host "$Label 帳號（小寫英數開頭，可用 . _ -，最長 64 字元）").Trim().ToLowerInvariant()
        if (!$name -and !$Department) { $name = 'admin' }
        $valid = $name -cmatch '^[a-z0-9][a-z0-9._-]{0,63}$' -and $name -notin $accounts.Username
        if (!$valid) { Write-Host '帳號重複或格式不符。' }
    } until ($valid)
    return @{ Username = $name; Password = Read-Password $name; Department = $Department }
}

function Invoke-Compose {
    docker compose @compose @args
    if ($LASTEXITCODE) { throw 'Docker Compose 執行失敗，請查看上方訊息。' }
}

function Wait-Endpoint([string]$Url) {
    for ($attempt = 0; $attempt -lt 90; $attempt++) {
        try {
            $null = Invoke-WebRequest $Url -TimeoutSec 3
            return
        } catch { Start-Sleep -Seconds 1 }
    }
    throw "$Url 尚未就緒，請檢查容器記錄後重跑。"
}

function New-Secret {
    $bytes = [byte[]]::new(32)
    [Security.Cryptography.RandomNumberGenerator]::Fill($bytes)
    return [Convert]::ToHexString($bytes)
}

Push-Location $PSScriptRoot
try {
    $compose = @('-f','docker_compose.yml')
    $state = '.deployment'
    $pending = "$state/pending.json"
    $csv = "$state/students.csv"
    $fresh = !(Test-Path .env)
    # Shell 環境變數比 .env 優先，避免密碼、學期或連接埠被靜默替換。
    foreach ($key in 'POSTGRES_PASSWORD','APP_DB_PASSWORD','ADMISSIONS_SMTR','WEB_PORT','PGADMIN_PORT','PGADMIN_EMAIL','PGADMIN_PASSWORD') {
        if (Test-Path "Env:$key") { throw "請先在此終端機取消 $key 環境變數，以免覆蓋 .env。" }
    }
    if (!$fresh -and !(Test-Path "$state/pgpass")) {
        if (Test-Path $state) { throw '部署目錄缺少 pgpass，請檢查原設定。' }
        Write-Host '偵測到既有 .env，沿用既有部署，不初始化或更動帳號。'
        if ($Build) { Invoke-Compose build web }
        Invoke-Compose up -d --wait web
        Write-Host '網站已啟動，連接埠依既有 .env 設定。'
        return
    }
    $compose += @('-f','deploy.compose.yml','--profile','tools')
    if ($fresh) {
        if ((Test-Path $state) -or (Test-Path .env.setup)) { throw '已有部署紀錄但缺少 .env，請先確認原設定。' }
        $project = if ($env:COMPOSE_PROJECT_NAME) { $env:COMPOSE_PROJECT_NAME } else { 'personal-admissions' }
        $volumes = docker volume ls -q --filter "label=com.docker.compose.project=$project"
        if ($LASTEXITCODE -or $volumes) { throw '無法確認為空環境或已有資料卷，請確認 Docker 與原 .env。' }
        $web = Read-Number '網站連接埠' 8080 1 65535
        do { $pg = Read-Number 'pgAdmin 連接埠（不可與網站相同）' 5050 1 65535 } while ($web -eq $pg)
        do {
            $email = (Read-Host 'pgAdmin Email（例如 admin@demo.com）').Trim().ToLowerInvariant()
        } until ($email -cmatch '^[a-z0-9_+-]+(\.[a-z0-9_+-]+)*@([a-z0-9]+(-[a-z0-9]+)*\.)+[a-z]{2,}$')
        $pgPassword = Read-Password 'pgAdmin'
        $accounts = @()
        $accounts += Read-Account '招生系統管理員 [admin]' $null
        $chairs = Read-Number '系主任人數' 0 0 ([int]::MaxValue)
        $codes = 'DEMO-CS','DEMO-EE','DEMO-BA','DEMO-DESIGN'
        for ($i = 0; $i -lt $chairs; $i++) {
            Write-Host '1 資訊工程學系　2 電機工程學系　3 企業管理學系　4 數位設計學系'
            $choice = Read-Number "第 $($i+1) 位系主任的系所" 1 1 4
            $accounts += Read-Account '系主任' $codes[$choice-1]
        }
        $count = Read-Number '測試學生人數' 0 0 520000000
        $mode = if ($count) { Read-Number '1 待審核　2 已完成評分　3 混合狀態' 2 1 3 } else { 0 }
        Write-Host "網站 $web、pgAdmin $pg（$email）、測試學生 $count 人、模式 $mode"
        foreach ($a in $accounts) { Write-Host "$($a.Username) $($a.Department)" }
        if ((Read-Host '確認部署？[y/N]') -notin 'y','yes') { return }
        $db = New-Secret
        $app = New-Secret
        $settings = @(
            "POSTGRES_PASSWORD=$db", "APP_DB_PASSWORD=$app", 'ADMISSIONS_SMTR=DEMO',
            "WEB_PORT=$web", "PGADMIN_PORT=$pg", "PGADMIN_EMAIL=$email",
            ('PGADMIN_PASSWORD="' + $pgPassword.Replace('\','\\').Replace('"','\"').Replace('$','$$') + '"')
        )
        # 先建置與產生雜湊。若建置失敗，不留下會被誤認成已完成的 .env。
        $settings | Set-Content .env.setup -Encoding utf8NoBOM
        try {
            $setupArgs = @('--env-file','.env.setup','-f','docker_compose.yml')
            docker compose @setupArgs build web
            if ($LASTEXITCODE) { throw '網站建置失敗。' }
            $null = New-Item -ItemType Directory $state
            "db:5432:*:admissions:$db" | Set-Content "$state/pgpass" -Encoding utf8NoBOM
            $inputJson = @{ Accounts=$accounts; Count=$count; Mode=$mode } | ConvertTo-Json -Depth 4 -Compress
            $outputJson = $inputJson | docker compose @setupArgs run --rm -T --no-deps web --prepare-demo
            if ($LASTEXITCODE) { throw '無法建立示範附件與帳號資料。' }
            $data = $outputJson | ConvertFrom-Json -Depth 10
            if ($data.students.Count -ne $count -or $data.accounts.Count -ne $accounts.Count) { throw '產生筆數不符。' }
            if ($count) { $data.logins | Export-Csv $csv -Encoding utf8BOM }
            $data.PSObject.Properties.Remove('logins')
            $data | ConvertTo-Json -Depth 10 -Compress | Set-Content $pending -Encoding utf8NoBOM
            Move-Item -LiteralPath .env.setup -Destination .env
        } finally {
            if (Test-Path .env.setup) { Remove-Item -LiteralPath .env.setup }
        }
    } elseif ($Build) {
        Invoke-Compose build web
    }
    if (Test-Path $pending) {
        Invoke-Compose up -d --wait db
        $psql = @('exec','-T','db','psql','-XqAt','-v','ON_ERROR_STOP=1','-U','admissions','-d','admissions')
        # 把帳號、學生與初始化放在同一筆交易；SQL 失敗時保留原本產生的附件與雜湊供重試。
        $init = (Get-Content database/initialize.sql -Raw -Encoding Unicode).TrimEnd()
        if (!$init.EndsWith('COMMIT;')) { throw '初始化腳本結尾不符。' }
        $payload = [Convert]::ToBase64String([IO.File]::ReadAllBytes((Resolve-Path $pending)))
        $seed = Get-Content database/demo_setup.sql -Raw -Encoding Unicode
        $sql = $init.Substring(0,$init.Length-7) + "\set payload $payload`n$seed`nCOMMIT;"
        $sql | docker compose @compose @psql
        if ($LASTEXITCODE) { throw '資料庫初始化失敗，請確認錯誤後重跑。' }
        Remove-Item -LiteralPath $pending
    }
    Invoke-Compose up -d --wait web pgadmin
    $check = "SELECT count(*) FROM public.admin_accounts WHERE role='admin';" |
        docker compose @compose exec -T db psql -XqAt -v ON_ERROR_STOP=1 -U admissions -d admissions
    if ($LASTEXITCODE -or [int]$check -lt 1) { throw '找不到已初始化的管理員，請確認資料卷。' }
    $webUrl = 'http://127.0.0.1:' + (Invoke-Compose port web 8080).Split(':')[-1]
    $pgUrl = 'http://127.0.0.1:' + (Invoke-Compose port pgadmin 80).Split(':')[-1]
    Wait-Endpoint $webUrl
    Wait-Endpoint "$pgUrl/misc/ping"
    Write-Host "部署完成！網站 $webUrl　管理後台 $webUrl/Admin/Login　pgAdmin $pgUrl"
    if ($fresh) {
        Write-Host "pgAdmin 帳號：$email"
        foreach ($a in $accounts) { Write-Host "後台帳號：$($a.Username) $($a.Department)" }
    }
    if (Test-Path $csv) { Write-Host "測試學生登入清單：$(Resolve-Path $csv)" }
} finally {
    Pop-Location
}
