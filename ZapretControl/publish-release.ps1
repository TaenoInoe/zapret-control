#Requires -Version 5.1
<#
    Zapret Control Panel — публикация подписанного релиза в GitHub Releases.

    Подготовить манифест без сети:
      .\publish-release.ps1 -Version 3.24.3 -Repo "TaenoInoe/zapret-control-panel" -NotesFile notes.md -PrivateKeyPath <путь-вне-репозитория>

    Опубликовать (нужен токен владельца с Contents: Read and write):
      $env:GITHUB_TOKEN = "<токен владельца с правом Contents: Read and write>"
      .\publish-release.ps1 -Version 3.24.3 -Repo "TaenoInoe/zapret-control-panel" -NotesFile notes.md -PrivateKeyPath <путь-вне-репозитория> -Publish

    -Build сначала запускает build-release.ps1. Приватный ключ подписи НЕ хранится
    в публичном репозитории и в установщик никогда не попадает. Передайте его через
    -PrivateKeyPath или переменную окружения ZAPRET_SIGNING_KEY.
    GITHUB_TOKEN нужен только для публикации; в приложение он не встраивается.
#>
param(
    [Parameter(Mandatory = $true)][string]$Version,
    [Parameter(Mandatory = $true)][string]$Repo,
    [string]$NotesFile = "",
    [string]$Notes = "",
    [string]$Token = $env:GITHUB_TOKEN,
    [string]$PrivateKeyPath = "",
    [switch]$Prerelease,
    [switch]$Publish,
    [switch]$Build
)
$ErrorActionPreference = "Stop"
$projectDir = $PSScriptRoot
$root = Split-Path $projectDir -Parent
$releaseDir = Join-Path $projectDir "release"
if ([string]::IsNullOrWhiteSpace($PrivateKeyPath)) {
    $PrivateKeyPath = $env:ZAPRET_SIGNING_KEY
}
if ([string]::IsNullOrWhiteSpace($PrivateKeyPath)) { throw "Укажите -PrivateKeyPath или ZAPRET_SIGNING_KEY. Приватный ключ подписи хранится только вне публичного репозитория." }
if ($Version -notmatch '^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$') { throw "Версия должна быть SemVer, например 3.24.3 или 3.24.3-beta.1" }
if ($Repo -notmatch '^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$') { throw "Репозиторий укажите как owner/repo (без https://github.com/)." }
$installer = Join-Path $root "installer_output\ZapretControl_Setup_$Version.exe"
if ($Build) { & (Join-Path $projectDir "build-release.ps1"); if ($LASTEXITCODE -ne 0) { throw "Сборка завершилась с ошибкой." } }
if (-not (Test-Path -LiteralPath $installer)) { throw "Нет установщика $installer. Сначала соберите релиз этой версии." }
if (-not (Test-Path -LiteralPath $PrivateKeyPath)) { throw "Не найден приватный ключ подписи: $PrivateKeyPath. Восстановите его из защищённой резервной копии." }
if ([string]::IsNullOrWhiteSpace($Notes) -and $NotesFile) {
    if (-not (Test-Path -LiteralPath $NotesFile)) { throw "Не найден файл описания изменений: $NotesFile" }
    $Notes = [IO.File]::ReadAllText((Resolve-Path -LiteralPath $NotesFile).Path, [Text.Encoding]::UTF8)
}
if ([string]::IsNullOrWhiteSpace($Notes)) { $Notes = "Zapret Control Panel $Version — подписанное обновление." }

$licenseText = Join-Path $root "LICENSE"
$noticeText = Join-Path $root "THIRD_PARTY_NOTICES.md"
$licenseDir = Join-Path $root "LICENSES"
foreach ($required in @($licenseText, $noticeText, $licenseDir)) {
    if (-not (Test-Path -LiteralPath $required)) { throw "Не найден обязательный элемент лицензионного комплекта: $required" }
}

New-Item -ItemType Directory -Path $releaseDir -Force | Out-Null
$payloadPath = Join-Path $releaseDir "v$Version.payload.json"
$manifestPath = Join-Path $releaseDir "v$Version.zapret-update.json"
$licensesZip = Join-Path $releaseDir "ZapretControl_${Version}_LICENSES.zip"
if (Test-Path -LiteralPath $licensesZip) { Remove-Item -LiteralPath $licensesZip -Force }
Compress-Archive -Path (Join-Path $licenseDir "*") -DestinationPath $licensesZip -CompressionLevel Optimal
$distManifest = Join-Path $root "dist\zapret-update.json"
$installerInfo = Get-Item -LiteralPath $installer
$installerHash = (Get-FileHash -LiteralPath $installer -Algorithm SHA256).Hash.ToLowerInvariant()
$payload = [ordered]@{
    schema = 1
    version = $Version
    publishedAt = (Get-Date).ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ")
    notes = $Notes.Trim()
    installer = [ordered]@{
        assetName = [IO.Path]::GetFileName($installer)
        sha256 = $installerHash
        size = [long]$installerInfo.Length
    }
}
$payloadJson = $payload | ConvertTo-Json -Depth 6 -Compress
[IO.File]::WriteAllText($payloadPath, $payloadJson, [Text.UTF8Encoding]::new($false))

Write-Host "Подпись манифеста $Version приватним ключом RSA-3072…" -ForegroundColor Cyan
$toolProj = Join-Path $projectDir "ZapretControl.ReleaseTool\ZapretControl.ReleaseTool.csproj"
& dotnet run --project $toolProj -c Release -- sign $PrivateKeyPath $payloadPath $manifestPath
if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $manifestPath)) { throw "Не удалось подписать манифест." }
Copy-Item -LiteralPath $manifestPath -Destination $distManifest -Force
Write-Host "Подписанный манифест: $manifestPath" -ForegroundColor Green
Write-Host "Установщик: $installer ($([Math]::Round($installerInfo.Length / 1MB, 2)) МБ, SHA-256 $installerHash)" -ForegroundColor Green
if (-not $Publish) {
    Write-Host "`nРежим подготовки: в GitHub ничего не отправлено. Для публикации добавьте -Publish и GITHUB_TOKEN владельца." -ForegroundColor Yellow
    exit 0
}
if ([string]::IsNullOrWhiteSpace($Token)) { throw "Для -Publish нужен GITHUB_TOKEN владельца репозитория (Contents: Read and write)." }

$headers = @{
    Authorization = "Bearer $Token"
    Accept = "application/vnd.github+json"
    "X-GitHub-Api-Version" = "2022-11-28"
    "User-Agent" = "ZapretControl-Release"
}
$api = "https://api.github.com/repos/$Repo"
Write-Host "Проверяю репозиторий $Repo…" -ForegroundColor Cyan
$repoInfo = Invoke-RestMethod -Uri $api -Headers $headers -Method Get -TimeoutSec 40
if ($repoInfo.permissions -and -not $repoInfo.permissions.push) { throw "У токена нет права записи релизов в $Repo. Для публикации нужно Contents: Read and write." }
$tag = "v$Version"
$create = [ordered]@{ tag_name = $tag; name = "Zapret Control Panel $Version"; body = $Notes.Trim(); draft = $true; prerelease = [bool]$Prerelease } | ConvertTo-Json -Depth 4 -Compress
$existing = @(Invoke-RestMethod -Uri "$api/releases?per_page=100" -Headers $headers -Method Get -TimeoutSec 60)
$published = $existing | Where-Object { $_.tag_name -eq $tag -and -not $_.draft } | Select-Object -First 1
if ($published) { throw "Релиз $tag уже опубликован. Для нового релиза измените версию и соберите её." }
$draft = $existing | Where-Object { $_.tag_name -eq $tag -and $_.draft } | Select-Object -First 1
if ($draft) {
    $release = $draft
    Write-Host "Найден существующий черновик релиза $($release.id) ($tag). Обновляю описание и повторно загружаю вложения…" -ForegroundColor Yellow
    # A previous attempt may have uploaded only part of the assets. Remove them and upload both again.
    $oldAssets = @(Invoke-RestMethod -Uri "$api/releases/$($release.id)/assets" -Headers $headers -Method Get -TimeoutSec 60)
    foreach ($asset in $oldAssets) {
        if ($asset.id) { $null = Invoke-RestMethod -Uri "$api/releases/assets/$($asset.id)" -Headers $headers -Method Delete -TimeoutSec 60 }
    }
    $release = Invoke-RestMethod -Uri "$api/releases/$($release.id)" -Headers $headers -Method Patch -ContentType "application/json; charset=utf-8" -Body ([Text.Encoding]::UTF8.GetBytes($create)) -TimeoutSec 60
} else {
    $release = Invoke-RestMethod -Uri "$api/releases" -Headers $headers -Method Post -ContentType "application/json; charset=utf-8" -Body ([Text.Encoding]::UTF8.GetBytes($create)) -TimeoutSec 60
    Write-Host "Создан черновик релиза $($release.id) ($tag). Загружаю вложения…" -ForegroundColor Cyan
}
$uploadTemplate = $release.upload_url -replace '\{.*$', ''

function Send-ReleaseAsset([string]$name, [string]$path) {
    # Braces are required: in Windows PowerShell "$uploadTemplate?name" is parsed as one variable name.
    $uri = "${uploadTemplate}?name=$([Uri]::EscapeDataString($name))"
    Write-Host "  ↑ $name ($([Math]::Round((Get-Item -LiteralPath $path).Length / 1MB, 2)) МБ)" -ForegroundColor DarkGray
    $r = Invoke-WebRequest -Uri $uri -Method Post -Headers $headers -ContentType "application/octet-stream" -InFile $path -UseBasicParsing -TimeoutSec 900
    if ($r.StatusCode -lt 200 -or $r.StatusCode -ge 300) { throw "GitHub вернул HTTP $($r.StatusCode) при загрузке $name." }
    return ($r.Content | ConvertFrom-Json)
}
try {
    $null = Send-ReleaseAsset ([IO.Path]::GetFileName($installer)) $installer
    $null = Send-ReleaseAsset ([IO.Path]::GetFileName($distManifest)) $distManifest
    $null = Send-ReleaseAsset "LICENSE" $licenseText
    $null = Send-ReleaseAsset "THIRD_PARTY_NOTICES.md" $noticeText
    $null = Send-ReleaseAsset ([IO.Path]::GetFileName($licensesZip)) $licensesZip
    $finish = @{ draft = $false; prerelease = [bool]$Prerelease } | ConvertTo-Json -Compress
    $done = Invoke-RestMethod -Uri "$api/releases/$($release.id)" -Headers $headers -Method Patch -ContentType "application/json; charset=utf-8" -Body $finish -TimeoutSec 60
    Write-Host "`nОпубликовано: $($done.html_url)" -ForegroundColor Green
    if ($repoInfo.private) { Write-Host "Релиз опубликован в приватном репозитории. Его увидят только пользователи с доступом; для публичной раздачи включите видимость после проверки." -ForegroundColor Yellow }
    else { Write-Host "Обновление доступно в публичном канале без токена и аккаунта GitHub." -ForegroundColor Green }
}
catch {
    Write-Host "`nЗагрузка не завершена. Релиз остался ЧЕРНОВИКОМ (draft), пользователи его не видят. Исправьте причину и просто запустите скрипт ещё раз: он найдёт этот черновик и повторит загрузку вложений." -ForegroundColor Red
    throw
}
