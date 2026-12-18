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

Write-Host "发布自包含 Windows 应用…"
dotnet publish $appProject `
    -c $Configuration `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:DebugType=None `
    -p:DebugSymbols=false `
    -o $publishDir
if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed: $LASTEXITCODE"
}
if (-not (Test-Path (Join-Path $publishDir "NoCompress.exe"))) {
    throw "NoCompress.exe was not published."
}

$isccCandidates = @(
    "C:\Program Files (x86)\Inno Setup 6\ISCC.exe",
    "C:\Program Files\Inno Setup 6\ISCC.exe"
)
$iscc = $isccCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) {
    $command = Get-Command ISCC.exe -ErrorAction SilentlyContinue
    if ($command) {
        $iscc = $command.Source
    }
}
if (-not $iscc) {
    Write-Host "安装 Inno Setup 编译器…"
    choco install innosetup -y --no-progress --limit-output
    if ($LASTEXITCODE -ne 0) {
        throw "choco install innosetup failed: $LASTEXITCODE"
    }
    $iscc = $isccCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
}
if (-not $iscc) {
    throw "ISCC.exe not found after installing Inno Setup."
}

Write-Host "编译 EXE 安装包…"
& $iscc $iss
if ($LASTEXITCODE -ne 0) {
    throw "ISCC failed: $LASTEXITCODE"
}
$setup = Join-Path $distDir "NoCompress-Setup-1.0.0.exe"
if (-not (Test-Path $setup)) {
    throw "Installer was not produced: $setup"
}
Get-Item $setup | Format-List FullName, Length, LastWriteTime
