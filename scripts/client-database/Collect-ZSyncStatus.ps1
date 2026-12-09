#requires -Version 5.1
[CmdletBinding()]
param([string]$AppDataDirectory, [string]$OutputDirectory)
$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($AppDataDirectory)) { $AppDataDirectory = Join-Path $env:LOCALAPPDATA 'Hisab Kitab' }
if ([string]::IsNullOrWhiteSpace($OutputDirectory)) { $OutputDirectory = [Environment]::GetFolderPath('Desktop') }
if ([string]::IsNullOrWhiteSpace($OutputDirectory)) { throw 'Windows Desktop could not be located.' }
Add-Type -AssemblyName System.Security
$secrets = [Collections.Generic.List[string]]::new()
function SafeText([string]$Text) {
    foreach ($secret in ($secrets | Sort-Object Length -Descending)) {
        if (-not [string]::IsNullOrEmpty($secret)) { $Text = $Text.Replace($secret, '[REDACTED]') }
    }
    return [regex]::Replace($Text, '(?i)((?:password|pwd|token|secret)\s*[=:]\s*)[^\s;]+', '$1[REDACTED]')
}
$result = [ordered]@{
    CollectedUtc = [DateTime]::UtcNow.ToString('o')
    Computer = $env:COMPUTERNAME
    WindowsUser = $env:USERNAME
    AppVersion = $null
    SettingsRead = 'Missing'
    Stores = @()
    RecentLog = @()
    LogStatus = 'Missing'
    AppProcesses = @()
}
$dllPath = Join-Path $env:LOCALAPPDATA 'Programs\HISAB KITAB WORKS\HISAB KITAB.dll'
if (Test-Path -LiteralPath $dllPath) { $result.AppVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo($dllPath).FileVersion }
$settingsPath = Join-Path $AppDataDirectory 'pos-portal-sync.protected'
$clearBytes = $null
try {
    if (Test-Path -LiteralPath $settingsPath) {
        $clearBytes = [Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes($settingsPath), [Text.Encoding]::UTF8.GetBytes('HISAB-KITAB-WORKS-POS-PORTAL-SYNC-V1'), [Security.Cryptography.DataProtectionScope]::CurrentUser)
        $settings = [Text.Encoding]::UTF8.GetString($clearBytes) | ConvertFrom-Json
        foreach ($store in $settings.Stores) {
            foreach ($name in @('PortalPassword','StorePassword','PortalEmail','StoreUserName')) {
                if (-not [string]::IsNullOrEmpty([string]$store.$name)) { $secrets.Add([string]$store.$name) }
            }
        }
        $result.Stores = @($settings.Stores | ForEach-Object {
            [ordered]@{
                ConfigurationId=$_.Id; BusinessName=$_.BusinessName; DatabaseName=$_.DatabaseName; PortalStoreName=$_.PortalStoreName
                CashEnabled=$_.CashSalesSummaryEnabled; ZEnabled=$_.ZReportsEnabled
                LastCashAttemptUtc=$_.LastCashSummaryAttemptUtc; LastCashSuccessUtc=$_.LastCashSummarySuccessUtc; LastCashDate=$_.LastCashSummaryReportDate
                LastZAttemptUtc=$_.LastZReportAttemptUtc; LastZSuccessUtc=$_.LastZReportSuccessUtc; LastZDate=$_.LastZReportDate
                LastCashStatus=(SafeText $_.LastCashSummaryStatus); LastZStatus=(SafeText $_.LastZReportStatus)
            }
        })
        $result.SettingsRead = 'Readable'
    }
} catch { $result.SettingsRead = 'Unreadable: ' + $_.Exception.GetType().Name }
finally { if ($null -ne $clearBytes) { [Array]::Clear($clearBytes,0,$clearBytes.Length) }; $settings=$null }
$logPath = Join-Path $AppDataDirectory 'Logs\pos-portal-sync.log'
if (Test-Path -LiteralPath $logPath) {
    # Only collect free-text logs when saved credentials were available for redaction.
    if ($result.SettingsRead -eq 'Readable') {
        try {
            $result.RecentLog = @(Get-Content -LiteralPath $logPath -Tail 1500 | ForEach-Object { SafeText $_ })
            $result.LogStatus = 'Collected last 1500 lines, saved credentials redacted'
        } catch { $result.LogStatus = 'Unreadable: ' + $_.Exception.GetType().Name }
    } else { $result.LogStatus = 'Not collected because settings could not be read for credential redaction' }
}
$result.AppProcesses = @(Get-Process -Name 'HISAB KITAB' -ErrorAction SilentlyContinue | ForEach-Object {
    $started = $null
    try { $started = $_.StartTime.ToUniversalTime().ToString('o') } catch { }
    [ordered]@{ Id=$_.Id; SessionId=$_.SessionId; StartedUtc=$started }
})
$result['ScheduledSyncTasks'] = @()
try {
    $result.ScheduledSyncTasks = @(Get-ScheduledTask -ErrorAction Stop | Where-Object { $_.TaskName -like '*Hisab*' } | ForEach-Object {
        $task = $_
        $info = $null
        try { $info = $task | Get-ScheduledTaskInfo -ErrorAction Stop } catch { }
        foreach ($action in $task.Actions) {
            $executable = [Environment]::ExpandEnvironmentVariables([string]$action.Execute).Trim('"')
            $version = $null
            if (Test-Path -LiteralPath $executable -PathType Leaf) { $version = [Diagnostics.FileVersionInfo]::GetVersionInfo($executable).FileVersion }
            [ordered]@{ Name=$task.TaskName; State=[string]$task.State; WindowsUser=$task.Principal.UserId; Executable=$executable; Version=$version; LastRun=$info.LastRunTime; Result=$info.LastTaskResult; NextRun=$info.NextRunTime }
        }
    })
} catch { $result['ScheduledTaskStatus'] = 'Unavailable: ' + $_.Exception.GetType().Name }
$result['Backfills'] = @()
$backfillDirectory = Join-Path $AppDataDirectory 'Backfill Results'
if ($result.SettingsRead -eq 'Readable' -and (Test-Path -LiteralPath $backfillDirectory)) {
    $result.Backfills = @(Get-ChildItem -LiteralPath $backfillDirectory -Filter '*.result.json' -File | Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 30 | ForEach-Object {
        try { [ordered]@{ File=$_.Name; UpdatedUtc=$_.LastWriteTimeUtc; Result=(SafeText ([IO.File]::ReadAllText($_.FullName))) } } catch { }
    })
}
[void][IO.Directory]::CreateDirectory($OutputDirectory)
$outputPath = Join-Path $OutputDirectory ('HisabKitab-ZSync-Status-' + [DateTime]::Now.ToString('yyyyMMdd-HHmmss') + '.json')
$result | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $outputPath -Encoding UTF8
$secrets.Clear()
Write-Output "Diagnostic saved: $outputPath"
Write-Output 'Send this JSON file to support. No database records or sync settings were changed.'
