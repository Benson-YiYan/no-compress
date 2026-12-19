param([Parameter(Mandatory)][string]$CertificatePath, [switch]$Remove)
$ErrorActionPreference = 'Stop'
$certificate = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2($CertificatePath)
if ($certificate.Subject -ne 'CN=Benson NoCompress Shell') { throw 'Unexpected certificate subject' }
if ($Remove) {
    # Other accounts can share this build; retain trust while their package is installed.
    $packages = @(Get-AppxPackage -AllUsers -Name Benson.NoCompress.Shell -ErrorAction Stop)
    if ($packages.Count -eq 0) {
        Remove-Item "Cert:\LocalMachine\TrustedPeople\$($certificate.Thumbprint)" -ErrorAction SilentlyContinue
    }
} else {
    Import-Certificate -FilePath $CertificatePath -CertStoreLocation Cert:\LocalMachine\TrustedPeople | Out-Null
}
