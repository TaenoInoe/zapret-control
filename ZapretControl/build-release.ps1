#Requires -Version 5.1
<#
    Zapret Control Panel — воспроизводимая сборка.
    Использование:  powershell -NoProfile -ExecutionPolicy Bypass -File .\ZapretControl\build-release.ps1
#>
param(
    [string]$Configuration = "Release",
    [switch]$SkipTests,
    [switch]$NoInstaller,
    [switch]$NoPause
)
$ErrorActionPreference = "Stop"
$projectDir = $PSScriptRoot
$root = Split-Path $projectDir -Parent
$appProj = Join-Path $projectDir "ZapretControl\ZapretControl.csproj"
$cliProj = Join-Path $projectDir "ZapretControl.Cli\ZapretControl.Cli.csproj"
$publishCliDir = Join-Path $root "dist\publish-cli-win-x64"
$testsProj = Join-Path $projectDir "ZapretControl.Tests\ZapretControl.Tests.csproj"
$publishDir = Join-Path $root "dist\publish-win-x64"
$distDir = Join-Path $root "dist"
$installerDir = Join-Path $root "installer_output"
$version = "3.24.1"

function Step([string]$text) { Write-Host "`n=== $text ===" -ForegroundColor Cyan }

try {
    Step "1/5 Проверка .NET SDK"
    dotnet --version
    if ($LASTEXITCODE -ne 0) { throw "Не найден .NET SDK 10." }

    if (-not $SkipTests) {
        Step "2/5 Сборка и тесты ядра (без прав администратора)"
        & dotnet run --project $testsProj -c $Configuration -- args
        if ($LASTEXITCODE -ne 0) { throw "Тесты разбора стратегий не прошли." }
        & dotnet run --project $testsProj -c $Configuration --no-build -- lists-test
        if ($LASTEXITCODE -ne 0) { throw "Тесты редактора списков не прошли." }
        & dotnet run --project $testsProj -c $Configuration --no-build -- core-test
        if ($LASTEXITCODE -ne 0) { throw "Тесты ядра, обновлений и диагностики не прошли." }
        & dotnet run --project $testsProj -c $Configuration --no-build -- assist-test
        if ($LASTEXITCODE -ne 0) { throw "Тесты заметок релиза, QR, резервных копий или сторожа не прошли." }
        & dotnet run --project $testsProj -c $Configuration --no-build -- tgws-test
        if ($LASTEXITCODE -ne 0) { throw "Тесты встроенного Telegram-прокси или контраста не прошли." }
    } else { Step "2/5 Тесты пропущены (-SkipTests)" }

    Step "3/5 Публикация self-contained single-file win-x64"
    if (Test-Path -LiteralPath $publishDir) { Remove-Item -LiteralPath $publishDir -Recurse -Force }
    & dotnet publish $appProj -c $Configuration -r win-x64 --self-contained true `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:EnableCompressionInSingleFile=true -p:DebugType=None -o $publishDir --nologo -v minimal
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish завершился с ошибкой." }
    $builtExe = Join-Path $publishDir "ZapretControl.exe"
    if (-not (Test-Path -LiteralPath $builtExe)) { throw "Не найден опубликованный ZapretControl.exe." }
    New-Item -ItemType Directory -Force -Path $distDir | Out-Null
    Copy-Item -LiteralPath $builtExe -Destination (Join-Path $distDir "ZapretControl.exe") -Force
    $hash = (Get-FileHash -LiteralPath (Join-Path $distDir "ZapretControl.exe") -Algorithm SHA256).Hash.ToLowerInvariant()
    Set-Content -LiteralPath (Join-Path $distDir "ZapretControl.exe.sha256") -Value "$hash  ZapretControl.exe" -Encoding ascii
    $size = [math]::Round((Get-Item -LiteralPath $builtExe).Length / 1MB, 1)
    Write-Host "OK: $builtExe ($size МБ)" -ForegroundColor Green
    Write-Host "SHA256: $hash"

    Write-Host "Публикация ZapretControl.Cli.exe (self-contained single-file win-x64)…"
    if (Test-Path -LiteralPath $publishCliDir) { Remove-Item -LiteralPath $publishCliDir -Recurse -Force }
    & dotnet publish $cliProj -c $Configuration -r win-x64 --self-contained true `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:EnableCompressionInSingleFile=true -p:DebugType=None -o $publishCliDir --nologo -v minimal
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish CLI завершился с ошибкой." }
    $builtCli = Join-Path $publishCliDir "ZapretControl.Cli.exe"
    if (-not (Test-Path -LiteralPath $builtCli)) { throw "Не найден опубликованный ZapretControl.Cli.exe." }
    Copy-Item -LiteralPath $builtCli -Destination (Join-Path $distDir "ZapretControl.Cli.exe") -Force
    $cliHash = (Get-FileHash -LiteralPath (Join-Path $distDir "ZapretControl.Cli.exe") -Algorithm SHA256).Hash.ToLowerInvariant()
    Set-Content -LiteralPath (Join-Path $distDir "ZapretControl.Cli.exe.sha256") -Value "$cliHash  ZapretControl.Cli.exe" -Encoding ascii
    Write-Host "CLI: $(Join-Path $distDir 'ZapretControl.Cli.exe')" -ForegroundColor Green
    Write-Host "SHA256: $cliHash"

    Step "4/5 Поиск Inno Setup 6"
    $iscc = @("${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe") | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    if ($NoInstaller) { Write-Host "Пропуск установщика (-NoInstaller)."; return }
    if (-not $iscc) { throw "Inno Setup 6 не найден. Установите jrsoftware.org/isdl.php или используйте -NoInstaller." }

    Step "5/5 Сборка установщика"
    New-Item -ItemType Directory -Force -Path $installerDir | Out-Null
    & $iscc "/DMyAppVersion=$version" "/O$installerDir" (Join-Path $projectDir "installer.iss")
    if ($LASTEXITCODE -ne 0) { throw "Inno Setup завершился с ошибкой." }
    $setup = Join-Path $installerDir "ZapretControl_Setup_$version.exe"
    if (-not (Test-Path -LiteralPath $setup)) { throw "Установщик не создан: $setup" }
    $setupHash = (Get-FileHash -LiteralPath $setup -Algorithm SHA256).Hash.ToLowerInvariant()
    Set-Content -LiteralPath (Join-Path $installerDir "ZapretControl_Setup_$version.exe.sha256") -Value "$setupHash  ZapretControl_Setup_$version.exe" -Encoding ascii
    Write-Host "`nГОТОВО" -ForegroundColor Green
    Write-Host "  EXE:         $(Join-Path $distDir 'ZapretControl.exe')"
    Write-Host "  Установщик:  $setup ($([math]::Round((Get-Item -LiteralPath $setup).Length / 1MB, 1)) МБ)"
    Write-Host "  SHA256:      $setupHash"
}
catch {
    Write-Host "`nСБОРКА НЕ УДАЛАСЬ: $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
