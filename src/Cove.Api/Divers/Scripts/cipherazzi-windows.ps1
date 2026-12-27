# COVE diver @CODE@: sends the events Cipherazzi publishes on this computer to COVE.
# Made for one diver; the token in it works once and expires.
#
# What it does: reads Cipherazzi's own events (connection, endpoint and health metadata) from the Windows
# Application log and sends them to COVE every 15 minutes, as a scheduled task running as SYSTEM.
# What it does not do: install or configure Cipherazzi, capture traffic, or read anything except those events.
# Needs: Cipherazzi's Collector and its Publisher with "windows-events" enabled. Run in an elevated PowerShell.
# To remove: schtasks /Delete /TN "COVE diver @CODE@" /F ; then delete %ProgramData%\CoveDiver\@CODE@
# Running it again on the same computer replaces the script and the task and keeps the key.
$ErrorActionPreference = 'Stop'
$cove = $env:COVE_URL
if (-not $cove) { throw 'COVE diver: set $env:COVE_URL to the address of COVE, as shown with the install command.' }
$admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $admin) { throw 'COVE diver: run this in an elevated PowerShell window.' }
if (-not (Get-Service Cipherazzi -ErrorAction SilentlyContinue)) { throw 'COVE diver: Cipherazzi is not installed on this computer. Install its Collector and Publisher first.' }
if (-not (Get-Service CipherazziPublisher -ErrorAction SilentlyContinue)) { Write-Warning 'COVE diver: the Cipherazzi Publisher service was not found. Nothing is sent until it publishes to the Windows event log.' }

$root = Join-Path $env:ProgramData 'CoveDiver'
$dir = Join-Path $root '@CODE@'
New-Item -ItemType Directory -Force $dir | Out-Null
# The task runs a script from here as SYSTEM, so nobody else may write here. An ordinary user can create folders
# under ProgramData and would then own them, so both folders are given to Administrators before anything is trusted,
# and only SYSTEM and Administrators may read or change them.
foreach ($folder in $root, $dir) {
    icacls $folder /setowner '*S-1-5-32-544' /Q | Out-Null
    icacls $folder /inheritance:r /grant:r '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' /Q | Out-Null
}
Set-Content (Join-Path $dir 'cove') $cove -Encoding ASCII
if (-not (Test-Path (Join-Path $dir 'key'))) {
    Write-Host "COVE diver: enrolling @CODE@ with $cove"
    $body = @{ token = '@TOKEN@'; hostname = $env:COMPUTERNAME; version = 'cipherazzi-windows 2' } | ConvertTo-Json
    $reply = Invoke-RestMethod -Method Post -Uri "$cove/divers/enrol" -ContentType 'application/json' -Body $body
    if (-not $reply.key) { throw 'COVE diver: enrollment was refused.' }
    Set-Content (Join-Path $dir 'key') $reply.key -Encoding ASCII
}

@'
# COVE diver @CODE@: sends Cipherazzi events newer than the last one sent. Run by a scheduled task.
$ErrorActionPreference = 'Stop'
$dir = Split-Path -Parent $MyInvocation.MyCommand.Path
$cove = (Get-Content (Join-Path $dir 'cove')).Trim()
$key = (Get-Content (Join-Path $dir 'key')).Trim()
$headers = @{ Authorization = "Diver $key"; 'X-Cove-Diver-Version' = 'cipherazzi-windows 2' }
$mark = Join-Path $dir 'last'
# Clearing the Application log restarts its numbering. A marker ahead of the newest event would then hide every
# new event, so it is dropped; anything sent twice is recognised by COVE as a duplicate.
$newest = @(Get-WinEvent -FilterXml "<QueryList><Query Id='0' Path='Application'><Select Path='Application'>*[System[Provider[@Name='Cipherazzi']]]</Select></Query></QueryList>" -MaxEvents 1 -ErrorAction SilentlyContinue)
if ($newest.Count -gt 0 -and (Test-Path $mark) -and $newest[0].RecordId -lt [long](Get-Content $mark)) { Remove-Item $mark }
for ($round = 0; $round -lt 10; $round++) {
    $last = 0; if (Test-Path $mark) { $last = [long](Get-Content $mark) }
    $query = "<QueryList><Query Id='0' Path='Application'><Select Path='Application'>*[System[Provider[@Name='Cipherazzi'] and (EventID=1001 or EventID=1002 or EventID=1003) and EventRecordID &gt; $last]]</Select></Query></QueryList>"
    $events = @(Get-WinEvent -FilterXml $query -Oldest -MaxEvents 1000 -ErrorAction SilentlyContinue)
    if ($events.Count -eq 0) { break }
    $lines = @($events | ForEach-Object { [string]$_.Properties[0].Value } | Where-Object { $_.StartsWith('{"schema":"cipherazzi.event/1"') })
    if ($lines.Count -gt 0) {
        $bytes = [Text.Encoding]::UTF8.GetBytes(($lines -join "`n") + "`n")
        Invoke-RestMethod -Method Post -Uri "$cove/divers/deliveries" -Headers $headers -ContentType 'application/x-ndjson' -Body $bytes | Out-Null
    }
    # Moved only after COVE accepted the delivery, so a failed send is retried next time.
    Set-Content $mark $events[-1].RecordId -Encoding ASCII
    Write-Output "COVE diver: sent $($lines.Count) events"
}
# Says "still here" even when there was nothing new, so COVE can tell a quiet computer from a diver that stopped.
Invoke-RestMethod -Method Post -Uri "$cove/divers/hello" -Headers $headers | Out-Null
'@ | Set-Content (Join-Path $dir 'deliver.ps1') -Encoding ASCII

# The task also runs on battery, so a laptop keeps reporting; a run that hangs is stopped after ten minutes.
$action = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File `"$dir\deliver.ps1`""
$trigger = New-ScheduledTaskTrigger -Once -At (Get-Date) -RepetitionInterval (New-TimeSpan -Minutes 15)
$settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable -ExecutionTimeLimit (New-TimeSpan -Minutes 10)
$principal = New-ScheduledTaskPrincipal -UserId 'SYSTEM' -LogonType ServiceAccount -RunLevel Highest
Register-ScheduledTask -TaskName 'COVE diver @CODE@' -Action $action -Trigger $trigger -Settings $settings -Principal $principal -Force | Out-Null
# Run the same way the task does, so a restrictive script policy on this computer does not block it.
& powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File (Join-Path $dir 'deliver.ps1')
if ($LASTEXITCODE -ne 0) { throw 'COVE diver: the first delivery failed. It is retried every 15 minutes.' }
Write-Host 'COVE diver: installed. Cipherazzi events are sent to COVE every 15 minutes.'
