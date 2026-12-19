$ErrorActionPreference = "Stop"
$setup = Resolve-Path "Windows/dist/NoCompress-Setup-1.1.0.exe"
$install = Start-Process -FilePath $setup `
  -ArgumentList @("/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/SP-") `
  -PassThru -Wait
if ($install.ExitCode -ne 0) {
  Get-Content (Join-Path $env:LOCALAPPDATA 'NoCompress-shell-install.log') -ErrorAction SilentlyContinue
  throw "Silent install failed: $($install.ExitCode)"
}

$installDir = Join-Path $env:LOCALAPPDATA "Programs\NoCompress"
$app = Join-Path $installDir "NoCompress.exe"
if (-not (Test-Path $app)) { throw "Installed NoCompress.exe is missing" }
if ((Get-Item $app).Length -lt 1MB) { throw "Installed app is unexpectedly small" }

$expected = @{
  "*\shell\NoCompressInflateTo" = "膨胀到……"
  "*\shell\NoCompressInflateHere" = "膨胀到当前文件夹"
  "Directory\shell\NoCompressInflateTo" = "膨胀到……"
  "Directory\shell\NoCompressInflateHere" = "膨胀到当前文件夹"
  "SystemFileAssociations\.zip\shell\NoCompressExtractTo" = "解膨到……"
  "SystemFileAssociations\.zip\shell\NoCompressExtractHere" = "解膨到当前文件夹"
}
foreach ($entry in $expected.GetEnumerator()) {
  $key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey("Software\Classes\$($entry.Key)")
  if (-not $key) { throw "Missing registry key: $($entry.Key)" }
  $label = $key.GetValue("MUIVerb")
  if ($label -ne $entry.Value) { throw "Wrong menu label for $($entry.Key): $label" }
  $commandKey = $key.OpenSubKey("command")
  $command = $commandKey.GetValue("")
  if ($command -notlike "*NoCompress.exe*" -or $command -notlike "*%1*") {
    throw "Wrong command for $($entry.Key): $command"
  }
  $key.Dispose()
  $commandKey.Dispose()
}
Write-Host "Installed EXE and six context-menu verbs verified."
if ([Environment]::OSVersion.Version.Build -ge 22000) {
  $package = Get-AppxPackage -Name Benson.NoCompress.Shell
  if (-not $package) { throw "Modern shell package missing" }
  if ($package.Version -ne "1.1.0.0") { throw "Wrong modern shell package version" }
  $manifest = Get-AppxPackageManifest -Package $package.PackageFullName
  $verbs = $manifest.SelectNodes("//*[local-name()='FileExplorerContextMenus']//*[local-name()='Verb']")
  if ($verbs.Count -ne 6) { throw "Expected six modern context registrations" }
  & Windows/artifacts/shell-build/Release/NoCompress.Shell.Test.exe --registered
  if ($LASTEXITCODE) { throw "Packaged COM activation failed" }
  Write-Host "Modern package registration, six verbs and COM activation verified."
}
$shellCert = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2((Join-Path $installDir 'NoCompress.Shell.cer'))

$uninstaller = Join-Path $installDir "unins000.exe"
if (-not (Test-Path $uninstaller)) { throw "Uninstaller missing" }
$uninstall = Start-Process -FilePath $uninstaller `
  -ArgumentList @("/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART") `
  -PassThru -Wait
if ($uninstall.ExitCode -ne 0) { throw "Silent uninstall failed: $($uninstall.ExitCode)" }
Start-Sleep -Seconds 2
if (Test-Path $app) { throw "Installed app remained after uninstall" }
$leftover = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey(
  "Software\Classes\*\shell\NoCompressInflateTo")
if ($leftover) { $leftover.Dispose(); throw "Context menu key remained after uninstall" }
if (Get-AppxPackage -Name Benson.NoCompress.Shell) { throw "Modern shell package remained after uninstall" }
if (Test-Path "Cert:\LocalMachine\TrustedPeople\$($shellCert.Thumbprint)") { throw "Shell trust certificate remained after uninstall" }

