# Compose 維護指令。預設只列候選檔案，指定 -Apply 才刪除。
param([switch] $Apply)

$ErrorActionPreference = 'Stop'
Push-Location (Split-Path -Parent $PSScriptRoot)
try {
    $composeArgs = @('compose')
    if (-not $env:COMPOSE_FILE) { $composeArgs += @('-f', 'docker_compose.yml') }

    function Assert-WebStopped {
        $states = docker @composeArgs ps --all --format '{{.State}}' web
        if ($LASTEXITCODE -ne 0) { throw '無法確認網站容器是否已停止。' }
        if ($states | Where-Object { $_ -notin @('exited', 'created', 'dead') }) {
            throw '請先停止網站容器，並在整個維護過程中保持停止。'
        }
    }

    Assert-WebStopped
    # 檢查文件表的所有版本。舊版本只要仍有紀錄，就必須保留檔案。
    $databaseKeys = docker @composeArgs exec -T db psql -X -A -t -v ON_ERROR_STOP=1 -U admissions -d admissions -c 'SELECT storage_key FROM application_documents;'
    if ($LASTEXITCODE -ne 0) { throw '無法讀取文件儲存鍵，清理已停止。' }

    $diskNames = docker @composeArgs run --rm --no-deps -T --entrypoint sh web -c 'find "$Storage__UploadPath" -maxdepth 1 -type f -printf "%f\n"'
    if ($LASTEXITCODE -ne 0) { throw '無法讀取私有附件儲存空間，清理已停止。' }

    $storedKeys = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($name in $diskNames) {
        if ($name -cmatch '\A[a-f0-9]{32}\.bin\z') { [void] $storedKeys.Add($name) }
    }
    $referenced = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($key in $databaseKeys) {
        if (-not $storedKeys.Contains($key)) {
            throw "文件表引用的檔案不在目前的儲存空間：$key。請先核對資料庫與附件 volume。"
        }
        [void] $referenced.Add($key)
    }
    $candidates = @($storedKeys | Where-Object { -not $referenced.Contains($_) } | Sort-Object)
    Write-Host "未被文件紀錄引用的檔案：$($candidates.Count) 份"
    $candidates

    if ($Apply -and $candidates.Count -gt 0) {
        Assert-WebStopped
        $candidates | docker @composeArgs run --rm --no-deps -T --entrypoint sh web -c 'cd "$Storage__UploadPath" && tr -d "\r" | xargs -r rm -fv --'
        if ($LASTEXITCODE -ne 0) { throw '附件清理未全部完成。可重新執行預覽核對剩餘檔案。' }
    }
}
finally {
    Pop-Location
}
