param(
    [string]$WindowsRoot = (Split-Path $PSScriptRoot -Parent)
)

$ErrorActionPreference = 'Stop'
if ($env:OS -ne 'Windows_NT') { throw 'Font preparation runs only on the Windows build machine.' }
$WindowsRoot = [IO.Path]::GetFullPath($WindowsRoot)
$temporary = if ($env:RUNNER_TEMP) { $env:RUNNER_TEMP } else { [IO.Path]::GetTempPath() }
$cache = Join-Path $temporary 'NoCompress-FontCache'
New-Item -ItemType Directory -Force $cache | Out-Null
$font = Join-Path $cache 'NotoSansSC-VF.ttf'
$license = Join-Path $cache 'LICENSE'
$destination = Join-Path $WindowsRoot 'src\NoCompress.App\Assets\Fonts\NoCompressUI.ttf'

function Get-GitBlobHash([string]$Path) {
    $bytes = [IO.File]::ReadAllBytes($Path)
    $header = [Text.Encoding]::ASCII.GetBytes("blob $($bytes.Length)`0")
    $sha = [Security.Cryptography.SHA1]::Create()
    try {
        [void]$sha.TransformBlock($header, 0, $header.Length, $header, 0)
        [void]$sha.TransformFinalBlock($bytes, 0, $bytes.Length)
        return ([BitConverter]::ToString($sha.Hash)).Replace('-', '').ToLowerInvariant()
    } finally {
        $sha.Dispose()
    }
}

function Get-VerifiedSource([string]$Url, [string]$Path, [string]$BlobHash) {
    if (Test-Path -LiteralPath $Path) {
        if ((Get-GitBlobHash $Path) -eq $BlobHash) { return }
        Remove-Item -LiteralPath $Path -Force
    }
    $pending = $Path + '.download'
    try {
        Invoke-WebRequest -Uri $Url -OutFile $pending -UseBasicParsing
        if ((Get-GitBlobHash $pending) -ne $BlobHash) { throw "Font source integrity check failed: $Url" }
        Move-Item -LiteralPath $pending -Destination $Path -Force
    } finally {
        if (Test-Path -LiteralPath $pending) { Remove-Item -LiteralPath $pending -Force }
    }
}

$base = 'https://raw.githubusercontent.com/notofonts/noto-cjk/Sans2.004'
Write-Host '正在准备离线中文界面字体子集…'
Get-VerifiedSource "$base/Sans/Variable/TTF/Subset/NotoSansSC-VF.ttf" $font '5371a543be5fc670c7cdee9760c03554ee3e9b8e'
Get-VerifiedSource "$base/LICENSE" $license 'd952d62c065f3f35fb83a173496e90b21525aef3'
python -m pip install --disable-pip-version-check fonttools==4.69.1
if ($LASTEXITCODE) { throw 'Installing the pinned font subset build tool failed.' }
# Always re-evaluate source strings: a newly added Chinese UI character must not
# be missed merely because an earlier subset happens to exist.
python (Join-Path $PSScriptRoot 'subset_font.py') --windows-root $WindowsRoot --source-font $font --destination $destination --license $license
if ($LASTEXITCODE) { throw 'Chinese UI font subsetting failed.' }
