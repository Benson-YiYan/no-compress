param(
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$installerDir = $PSScriptRoot
$windowsRoot = Split-Path -Parent $installerDir
$appProject = Join-Path $windowsRoot "src\NoCompress.App\NoCompress.App.csproj"
$publishDir = Join-Path $windowsRoot "artifacts\win-x64"
$distDir = Join-Path $windowsRoot "dist"
$iss = Join-Path $installerDir "NoCompress.iss"

if (Test-Path $publishDir) {
    Remove-Item -LiteralPath $publishDir -Recurse -Force
}
New-Item -ItemType Directory -Force $publishDir | Out-Null
New-Item -ItemType Directory -Force $distDir | Out-Null

& (Join-Path $installerDir "prepare_fonts.ps1") -WindowsRoot $windowsRoot
if (-not (Test-Path (Join-Path $windowsRoot "src\NoCompress.App\Assets\Fonts\NoCompressUI.ttf"))) {
    throw "The offline UI font subset was not prepared."
}

Write-Host "发布自包含 Windows 应用…"
dotnet publish $appProject `
    -c $Configuration `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=false `
    -p:DebugType=None `
    -p:DebugSymbols=false `
    -o $publishDir
if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed: $LASTEXITCODE"
}
if (-not (Test-Path (Join-Path $publishDir "NoCompress.exe"))) {
    throw "NoCompress.exe was not published."
}

# Verify the published directory before adding package identity or wrapping it.
$publishReport = Join-Path $distDir 'published-ui-selftest.json'
$publishedUi = Start-Process -FilePath (Join-Path $publishDir 'NoCompress.exe') -ArgumentList @('--ui-self-test', ('"{0}"' -f $publishReport)) -PassThru
if (-not $publishedUi.WaitForExit(60000)) {
    Stop-Process -Id $publishedUi.Id -Force
    throw 'Published WinUI app timed out'
}
if (-not (Test-Path $publishReport)) { throw 'Published WinUI app did not write its self-test report' }
$publishJson = Get-Content $publishReport -Raw | ConvertFrom-Json
if (-not $publishJson.ok -or -not $publishJson.roundTripVerified -or $publishedUi.ExitCode -ne 0) {
    throw "Published WinUI self-test failed: $($publishJson.error)"
}
Write-Host 'Published WinUI app and ZIP round trip verified.'

$temporary = if ($env:RUNNER_TEMP) { $env:RUNNER_TEMP } else { [IO.Path]::GetTempPath() }
$toolRoot = Join-Path $temporary "NoCompress-Inno-7.1.0"
$iscc = Join-Path $toolRoot "ISCC.exe"
if (-not (Test-Path $iscc)) {
    Write-Host "下载固定版本的 Inno Setup 7.1.0…"
    $download = Join-Path $temporary "NoCompress-innosetup-7.1.0.exe"
    Invoke-WebRequest "https://github.com/jrsoftware/issrc/releases/download/is-7_1_0/innosetup-7.1.0-x64.exe" -OutFile $download
    $expected = "0362a383ed217d4c4239b5933866dd96d3eb2102737da92f80f6057a4b40df2f"
    if ((Get-FileHash $download -Algorithm SHA256).Hash.ToLowerInvariant() -ne $expected) {
        throw "Inno Setup compiler checksum failed."
    }
    $installation = Start-Process -FilePath $download `
        -ArgumentList @("/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/SP-", "/DIR=`"$toolRoot`"") `
        -Wait -PassThru
    if ($installation.ExitCode -ne 0 -or -not (Test-Path $iscc)) {
        throw "Inno Setup 7.1.0 compiler install failed."
    }
}

& (Join-Path $installerDir "build_shell.ps1") -PublishDir $publishDir

Write-Host "编译 EXE 安装包…"
& $iscc $iss
if ($LASTEXITCODE -ne 0) {
    throw "ISCC failed: $LASTEXITCODE"
}
$setup = Join-Path $distDir "NoCompress-Setup-1.3.0.exe"
if (-not (Test-Path $setup)) {
    throw "Installer was not produced: $setup"
}
$payloadBytes = (Get-ChildItem $publishDir -Recurse -File | Measure-Object Length -Sum).Sum
$setupBytes = (Get-Item $setup).Length
Write-Host ("Offline payload: {0:N2} MiB; EXE installer: {1:N2} MiB" -f ($payloadBytes / 1MB), ($setupBytes / 1MB))
Get-Item $setup | Format-List FullName, Length, LastWriteTime
