<#
.SYNOPSIS
    バックアップの部品の判断（消してよいフル、設定の値の書き方）のテスト。PostgreSQL は使わない。scripts/check.ps1 が流す。
#>
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'FlowHubBackup.psm1') -Force

function Assert-Equal([string] $Expected, [string] $Actual, [string] $Name) {
    if ($Expected -cne $Actual) { throw "$Name　期待：$Expected　実際：$Actual" }
}

function New-Backup([string] $Name) {
    [pscustomobject]@{ Name = $Name; Path = $Name; TakenAt = [datetime]::ParseExact($Name, $TimestampFormat, [cultureinfo]::InvariantCulture) }
}

$oldestTarget = [datetime] '2026-12-07T12:00:00'
$old = New-Backup '20261205-030000'
$base = New-Backup '20261207-030000'
$new = New-Backup '20261208-030000'

$expired = @(Select-FlowHubExpiredBackup -Backups @($old, $base, $new) -OldestTarget $oldestTarget)
Assert-Equal '20261205-030000' (@($expired | ForEach-Object Name) -join ',') 'いちばん古い時点より前のフルは、新しい1件だけ残す'

$expired = @(Select-FlowHubExpiredBackup -Backups @($old) -OldestTarget $oldestTarget)
Assert-Equal '0' $expired.Count '1件しかなければ、古くても消さない'

$expired = @(Select-FlowHubExpiredBackup -Backups @($new) -OldestTarget $oldestTarget)
Assert-Equal '0' $expired.Count '新しいものは消さない'

$expired = @(Select-FlowHubExpiredBackup -Backups @() -OldestTarget $oldestTarget)
Assert-Equal '0' $expired.Count 'フルがなければ、何も消さない'

Assert-Equal "'copy `"D:\\backup\\wal\\%f`" `"%p`"'" `
    (ConvertTo-FlowHubPgSetting (Get-FlowHubRestoreCommand 'D:\backup' -Windows).Replace('/', '\')) '\ は2つ重ねる'
Assert-Equal "'it''s'" (ConvertTo-FlowHubPgSetting "it's") "' は2つ重ねる"

Write-Output 'バックアップの部品のテスト：すべて成功'
