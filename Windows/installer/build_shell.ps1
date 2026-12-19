param([Parameter(Mandatory)][string]$PublishDir)
$ErrorActionPreference = 'Stop'
$windowsRoot = Split-Path $PSScriptRoot -Parent
$build = Join-Path $windowsRoot 'artifacts\shell-build'
cmake -S (Join-Path $windowsRoot 'shell') -B $build -A x64
if ($LASTEXITCODE) { throw 'Shell CMake configuration failed' }
cmake --build $build --config Release
if ($LASTEXITCODE) { throw 'Shell C++ build failed' }
& (Join-Path $build 'Release\NoCompress.Shell.Test.exe') (Join-Path $build 'Release\NoCompress.Shell.dll')
if ($LASTEXITCODE) { throw 'Shell COM tests failed' }
Copy-Item (Join-Path $build 'Release\NoCompress.Shell.dll') $PublishDir
Copy-Item (Join-Path $PSScriptRoot 'Register-Shell.ps1'), (Join-Path $PSScriptRoot 'Trust-ShellCertificate.ps1') $PublishDir
$stage = Join-Path $windowsRoot 'artifacts\shell-package'
New-Item -ItemType Directory -Force (Join-Path $stage 'Assets'), (Join-Path $PublishDir 'Assets') | Out-Null
Copy-Item (Join-Path $windowsRoot 'package\AppxManifest.xml') $stage
Add-Type -AssemblyName System.Drawing
$icon = New-Object System.Drawing.Icon((Join-Path $windowsRoot 'assets\NoCompress.ico'), 256, 256)
$bitmap = $icon.ToBitmap()
$bitmap.Save((Join-Path $stage 'Assets\Logo.png'), [System.Drawing.Imaging.ImageFormat]::Png)
$bitmap.Dispose(); $icon.Dispose()
Copy-Item (Join-Path $stage 'Assets\Logo.png') (Join-Path $PublishDir 'Assets\Logo.png')
$sdk = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin" -Directory |
    Where-Object { Test-Path (Join-Path $_.FullName 'x64\makeappx.exe') } | Sort-Object Name -Descending | Select-Object -First 1
if (-not $sdk) { throw 'Windows SDK MakeAppx not found' }
$msix = Join-Path $PublishDir 'NoCompress.Shell.msix'
& (Join-Path $sdk.FullName 'x64\makeappx.exe') pack /d $stage /p $msix /nv /o
if ($LASTEXITCODE) { throw 'Sparse package build failed' }
$certificate = New-SelfSignedCertificate -Type Custom -Subject 'CN=Benson NoCompress Shell' -KeyUsage DigitalSignature -KeyAlgorithm RSA -KeyLength 3072 -HashAlgorithm SHA256 -CertStoreLocation Cert:\CurrentUser\My -NotAfter (Get-Date).AddYears(5) -TextExtension @('2.5.29.37={text}1.3.6.1.5.5.7.3.3','2.5.29.19={text}')
try {
    Export-Certificate -Cert $certificate -FilePath (Join-Path $PublishDir 'NoCompress.Shell.cer') | Out-Null
    & (Join-Path $sdk.FullName 'x64\signtool.exe') sign /fd SHA256 /sha1 $certificate.Thumbprint $msix
    if ($LASTEXITCODE) { throw 'Sparse package signing failed' }
} finally {
    Remove-Item "Cert:\CurrentUser\My\$($certificate.Thumbprint)" -DeleteKey
}
