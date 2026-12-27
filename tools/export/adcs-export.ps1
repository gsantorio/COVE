#Requires -Version 5.1
<#
.SYNOPSIS
    Exports metadata of issued and revoked certificates from an AD CS authority as a cove.adcs-export/1 file.

.DESCRIPTION
    STATUS: UNTESTED. This script was written without access to Windows or to a certification authority and has never
    been run. Review it and try it against a lab authority before using it anywhere else.

    Read-only. It opens the CA database through the CertificateAuthority.View interface (the one that "certutil -view"
    uses) and calls nothing that issues, revokes, deletes or configures. It needs Read permission on the authority.

    The database has no SHA-256 fingerprint, so the public certificate is read into memory, hashed and parsed. The
    certificate itself is never written. Request bodies, archived keys and private keys are never read.

    The authority does not know where a certificate is deployed, so the file has no bindings.

.PARAMETER Config
    The authority as "HOST\CA name", as "certutil -dump" prints it.

.PARAMETER OutFile
    The file to create. An existing file is not overwritten.

.PARAMETER Format
    json (default), or csv. For csv, the manifest options of the upload are written next to it as <OutFile>.options.json.

.EXAMPLE
    .\adcs-export.ps1 -Config 'ca01.west.example.test\West Lab Issuing CA (synthetic)' -OutFile .\west-issuing-ca.json
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [Parameter(Mandatory = $true, Position = 0)][ValidatePattern('^[^\\]+\\[^\\]+$')][string]$Config,
    [Parameter(Mandatory = $true, Position = 1)][string]$OutFile,
    [ValidateSet('json', 'csv')][string]$Format = 'json',
    [Parameter(ValueFromRemainingArguments = $true)][object[]]$Rest
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

# Nothing beyond the parameters above is accepted. A verb that changes an authority gets its own message, with or without -WhatIf.
if ($Rest) {
    if ("$Rest" -match '(?i)(revoke|delete|remove|setreg|delreg|import|backup|restore|recover|getkey|shutdown|resubmit|deny|publish|renew|repair|sign)') {
        throw 'This helper only reads. It refuses every operation that changes an authority or touches keys.'
    }
    throw 'Unknown argument. This helper accepts only -Config, -OutFile and -Format.'
}

$schema = 'cove.adcs-export/1'
$maximumRows = 100000   # COVE's default limit for one file.
# Result columns, in the order in which each row returns them. Keep request bodies and archived keys out of this list.
$columns = @('RequestID', 'SerialNumber', 'RawCertificate', 'CertificateTemplate', 'NotBefore', 'Request.RevokedEffectiveWhen', 'Request.RevokedReason')
$dispositions = [ordered]@{ issued = 20; revoked = 21 }
$reasons = @{ 0 = 'unspecified'; 1 = 'keyCompromise'; 2 = 'cACompromise'; 3 = 'affiliationChanged'; 4 = 'superseded'; 5 = 'cessationOfOperation'
    6 = 'certificateHold'; 8 = 'removeFromCRL'; 9 = 'privilegeWithdrawn'; 10 = 'aACompromise' }

function Format-Utc([datetime]$Utc) { $Utc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", [Globalization.CultureInfo]::InvariantCulture) }

function Get-Sha256([byte[]]$Bytes) {
    $sha = [Security.Cryptography.SHA256]::Create()
    try { return ([BitConverter]::ToString($sha.ComputeHash($Bytes)) -replace '-', '').ToLowerInvariant() } finally { $sha.Dispose() }
}

function Get-CommonName([Security.Cryptography.X509Certificates.X509Certificate2]$Certificate, [bool]$Issuer) {
    $dn = if ($Issuer) { $Certificate.Issuer } else { $Certificate.Subject }
    if ($dn -notmatch '(^|,\s*)CN=') { return $null }
    return $Certificate.GetNameInfo([Security.Cryptography.X509Certificates.X509NameType]::SimpleName, $Issuer)
}

# DNS and IP names of the subject alternative name extension, read from its DER because the formatted text is localized.
function Get-AlternativeNames([Security.Cryptography.X509Certificates.X509Certificate2]$Certificate) {
    $extension = $Certificate.Extensions | Where-Object { $_.Oid.Value -eq '2.5.29.17' } | Select-Object -First 1
    if (-not $extension) { return }
    $raw = $extension.RawData
    $at = 0
    $first = $true
    while ($at + 1 -lt $raw.Length) {
        $tag = $raw[$at]; $length = [int]$raw[$at + 1]; $at += 2
        if ($length -ge 0x80) {
            $count = $length -band 0x7f; $length = 0
            for ($i = 0; $i -lt $count; $i++) { $length = ($length * 256) + $raw[$at]; $at++ }
        }
        if ($first) { $first = $false; continue }   # The outer SEQUENCE: step into it.
        if ($length -gt 0) {
            [byte[]]$value = $raw[$at..($at + $length - 1)]
            if ($tag -eq 0x82) { [Text.Encoding]::ASCII.GetString($value) }
            elseif ($tag -eq 0x87) { (New-Object Net.IPAddress (, $value)).ToString() }
        }
        $at += $length
    }
}

# Whether the database interface returns UTC or local time was not verified. The certificate states its own NotBefore in
# UTC, so the NotBefore column of the same row shows which one it is. If neither fits, the time is left out.
function Convert-DatabaseTime($Value, $NotBeforeColumn, [datetime]$NotBeforeUtc) {
    if ($null -eq $Value -or $null -eq $NotBeforeColumn) { return $null }
    $close = { param($a, $b) [Math]::Abs(($a - $b).TotalSeconds) -lt 2 }
    if (& $close ([datetime]$NotBeforeColumn) $NotBeforeUtc) { return Format-Utc ([datetime]$Value) }
    if (& $close ([datetime]$NotBeforeColumn) $NotBeforeUtc.ToLocalTime()) {
        return Format-Utc ([datetime]::SpecifyKind([datetime]$Value, [DateTimeKind]::Local).ToUniversalTime())
    }
    return $null
}

function ConvertTo-ExportRow([object[]]$Values, [string]$Status, [string]$CaName) {
    $requestId, $serial, $encoded, $template, $notBeforeColumn, $revokedWhen, $revokedReason = $Values
    $certificate = New-Object Security.Cryptography.X509Certificates.X509Certificate2 (, [Convert]::FromBase64String($encoded))
    $keyBits = $null; $parameters = $null
    $rsa = [Security.Cryptography.X509Certificates.RSACertificateExtensions]::GetRSAPublicKey($certificate)
    if ($rsa) { $keyBits = $rsa.KeySize }
    else {
        $ecdsa = [Security.Cryptography.X509Certificates.ECDsaCertificateExtensions]::GetECDsaPublicKey($certificate)
        if ($ecdsa) { $keyBits = $ecdsa.KeySize; $parameters = $ecdsa.ExportParameters($false).Curve.Oid.FriendlyName }
    }
    $notBeforeUtc = $certificate.NotBefore.ToUniversalTime()
    $row = [ordered]@{
        caName = $CaName; requestId = [long]$requestId; serialNumber = ([string]$serial -replace '\s', ''); sha256 = Get-Sha256 $certificate.RawData
        subjectCommonName = Get-CommonName $certificate $false; subject = $certificate.Subject; subjectAlternativeNames = @(Get-AlternativeNames $certificate)
        issuerCommonName = Get-CommonName $certificate $true; issuer = $certificate.Issuer
        subjectKeyAlgorithm = $(if ($certificate.PublicKey.Oid.FriendlyName) { $certificate.PublicKey.Oid.FriendlyName } else { $certificate.PublicKey.Oid.Value })
        subjectKeyBits = $keyBits; subjectKeyParameters = $parameters
        signatureAlgorithm = $(if ($certificate.SignatureAlgorithm.FriendlyName) { $certificate.SignatureAlgorithm.FriendlyName } else { $certificate.SignatureAlgorithm.Value })
        notBefore = Format-Utc $notBeforeUtc; notAfter = Format-Utc $certificate.NotAfter.ToUniversalTime()
        template = $template; status = $Status; revokedAt = $null; revocationReason = $null
    }
    if ($Status -eq 'revoked') {
        $row.revokedAt = Convert-DatabaseTime $revokedWhen $notBeforeColumn $notBeforeUtc
        if ($null -eq $row.revokedAt) { Write-Warning "Request ${requestId}: the revocation time could not be converted to UTC and was left out." }
        if ($null -ne $revokedReason -and $reasons.ContainsKey([int]$revokedReason)) { $row.revocationReason = $reasons[[int]$revokedReason] }
    }
    return [pscustomobject]$row
}

$target = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutFile)
$optionsTarget = "$target.options.json"
foreach ($path in @($target) + $(if ($Format -eq 'csv') { @($optionsTarget) } else { @() })) {
    if (Test-Path -LiteralPath $path) { throw "The output file already exists: $path" }
}

$caName = $Config.Split('\')[1]
$exportedAt = Format-Utc ([datetime]::UtcNow)
$rows = New-Object Collections.Generic.List[object]
$failed = 0
foreach ($status in $dispositions.Keys) {
    $view = New-Object -ComObject CertificateAuthority.View
    try {
        $view.OpenConnection($Config)
        $view.SetResultColumnCount($columns.Count)
        foreach ($name in $columns) { $view.SetResultColumn($view.GetColumnIndex($false, $name)) }
        # CVR_SEEK_EQ = 1, CVR_SORT_NONE = 0
        $view.SetRestriction($view.GetColumnIndex($false, 'Request.Disposition'), 1, 0, [int]$dispositions[$status])
        $record = $view.OpenView()
        while ($record.Next() -ne -1) {
            $values = New-Object object[] $columns.Count
            $cell = $record.EnumCertViewColumn()
            for ($i = 0; $i -lt $columns.Count -and $cell.Next() -ne -1; $i++) { $values[$i] = $cell.GetValue(1) }   # CV_OUT_BASE64 = 1
            try { $rows.Add((ConvertTo-ExportRow $values $status $caName)) }
            catch { $failed++; Write-Warning "Request $($values[0]) was left out: $($_.Exception.Message)" }
        }
    }
    finally { [void][Runtime.InteropServices.Marshal]::ReleaseComObject($view) }
}
if ($rows.Count -gt $maximumRows) { Write-Warning "The export has $($rows.Count) rows. COVE accepts $maximumRows per file by default." }

$text = if ($Format -eq 'json') {
    ConvertTo-Json -Depth 5 -InputObject ([ordered]@{ schema = $schema; exportedAt = $exportedAt; certificates = $rows.ToArray() })
}
else {
    $flat = foreach ($row in $rows) { $row.subjectAlternativeNames = $row.subjectAlternativeNames -join ';'; $row }
    (@($flat) | ConvertTo-Csv -NoTypeInformation) -join "`r`n"
}
if ($PSCmdlet.ShouldProcess($target, "Write metadata of $($rows.Count) certificates")) {
    $utf8 = New-Object Text.UTF8Encoding $false
    [IO.File]::WriteAllText($target, $text + "`r`n", $utf8)
    if ($Format -eq 'csv') {
        [IO.File]::WriteAllText($optionsTarget, (ConvertTo-Json ([ordered]@{ schema = $schema; exportedAt = $exportedAt; table = 'certificates' })) + "`r`n", $utf8)
    }
    Write-Output "Wrote $($rows.Count) certificates to $target. $failed left out."
}
if ($failed -gt 0) { Write-Error "$failed certificates could not be exported. The file is incomplete." }
