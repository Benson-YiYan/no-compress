param([switch]$Uninstall)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$log = Join-Path $env:LOCALAPPDATA 'NoCompress-shell-install.log'
try {
    if ([Environment]::OSVersion.Version.Build -lt 22000) { exit 0 }
    $cert = Join-Path $root 'NoCompress.Shell.cer'
    $helper = Join-Path $root 'Trust-ShellCertificate.ps1'
    $certificate = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2($cert)
    if ($Uninstall) {
        Get-AppxPackage -Name Benson.NoCompress.Shell | Remove-AppxPackage -ErrorAction Stop
    }
    if ($Uninstall -or -not (Test-Path "Cert:\LocalMachine\TrustedPeople\$($certificate.Thumbprint)")) {
        $arguments = '-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "{0}" -CertificatePath "{1}"' -f $helper, $cert
        if ($Uninstall) { $arguments += ' -Remove' }
        $admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
        if ($admin) {
            $process = Start-Process powershell.exe -ArgumentList $arguments -WindowStyle Hidden -Wait -PassThru
        } else {
            $process = Start-Process powershell.exe -ArgumentList $arguments -Verb RunAs -Wait -PassThru
        }
        if ($process.ExitCode -ne 0) { throw "Certificate trust helper failed: $($process.ExitCode)" }
    }
    if (-not $Uninstall) {
        Add-AppxPackage -Path (Join-Path $root 'NoCompress.Shell.msix') -ExternalLocation $root -ForceUpdateFromAnyVersion -ErrorAction Stop
        $package = Get-AppxPackage -Name Benson.NoCompress.Shell
        if (-not $package -or $package.Version -ne '1.1.0.0') { throw 'Shell package registration missing' }
    }
    Add-Type -TypeDefinition 'using System; using System.Runtime.InteropServices; public static class ShellRefresh { [DllImport("shell32.dll")] public static extern void SHChangeNotify(uint e, uint f, IntPtr a, IntPtr b); }'
    [ShellRefresh]::SHChangeNotify(0x08000000, 0, [IntPtr]::Zero, [IntPtr]::Zero)
    "$(Get-Date -Format o) success uninstall=$Uninstall" | Add-Content -LiteralPath $log
    exit 0
} catch {
    "$(Get-Date -Format o) $($_ | Out-String)" | Add-Content -LiteralPath $log
    exit 1
}
