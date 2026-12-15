#requires -Version 7.2
# Run from an independently checked-out, approved source. No private keys or release rights.
param(
    [Parameter(Mandatory)][string]$Directory,
    [Parameter(Mandatory)][string]$Version,
    [Parameter(Mandatory)][string]$Previous,
    [Parameter(Mandatory)][string]$Commit,
    [ValidatePattern('^[a-fA-F0-9]{64}$')][string]$PublisherSha256,
    [switch]$UnsignedCandidate
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (-not $IsWindows) { throw 'Windows trust verification is required.' }
$root = (Resolve-Path -LiteralPath $Directory).ProviderPath
& python -B "$PSScriptRoot/package.py" check $root $Version $Commit $Previous
if ($LASTEXITCODE -ne 0) { throw 'Candidate inventory verification failed.' }
$exe = Join-Path $root 'ATCX-Setup.exe'
$info = [Diagnostics.FileVersionInfo]::GetVersionInfo($exe)
$actual = "$($info.FileMajorPart).$($info.FileMinorPart).$($info.FileBuildPart).$($info.FilePrivatePart)"
if ($actual -cne "$Version.0") { throw 'Installer file version mismatch.' }
$sig = Get-AuthenticodeSignature -LiteralPath $exe
if ($UnsignedCandidate) {
    if ($PublisherSha256 -or $sig.Status -ne 'NotSigned') { throw 'Not an unsigned CI candidate.' }
    Write-Output 'Unsigned test artifact checked; not an approved release.'
    return
}
if (-not $PublisherSha256 -or $sig.Status -ne 'Valid' -or -not $sig.SignerCertificate -or
    -not $sig.TimeStamperCertificate -or $sig.SignatureType -ne 'Authenticode') {
    throw 'Require a pinned publisher and trusted timestamped Authenticode signature.'
}
function Confirm-Identity($certificate) {
    if (-not $certificate -or $certificate.GetCertHashString([Security.Cryptography.HashAlgorithmName]::SHA256) -ine $PublisherSha256) {
        throw 'Publisher certificate fingerprint mismatch.'
    }
}
Confirm-Identity $sig.SignerCertificate
Add-Type -AssemblyName System.Security.Cryptography.Pkcs
$manifest = Join-Path $root 'ATCX-manifest.json'
$sidecar = "$manifest.p7s"
if (-not (Test-Path -LiteralPath $sidecar -PathType Leaf) -or (Get-Item -LiteralPath $sidecar).Length -gt 1048576) {
    throw 'Missing or oversized detached manifest signature.'
}
$content = [Security.Cryptography.Pkcs.ContentInfo]::new([IO.File]::ReadAllBytes($manifest))
$cms = [Security.Cryptography.Pkcs.SignedCms]::new($content, $true)
$cms.Decode([IO.File]::ReadAllBytes($sidecar))
if (-not $cms.Detached -or $cms.SignerInfos.Count -ne 1 -or
    $cms.SignerInfos[0].DigestAlgorithm.Value -ne '2.16.840.1.101.3.4.2.1') {
    throw 'A single detached CMS/SHA-256 signer is required.'
}
$cms.CheckSignature($false)
Confirm-Identity $cms.SignerInfos[0].Certificate
Write-Output 'Release inventory, timestamped installer and pinned manifest signer verified. Approval remains manual.'
