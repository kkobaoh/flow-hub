<#
.SYNOPSIS
    DB を、バックアップから戻す用意をする（製品化の P4。2026-12-21）。指定した時刻の時点か、アーカイブにある最後の時点まで戻す。

.DESCRIPTION
    PostgreSQL と FlowHub を止めてから流す（手順は scripts/backup/README.md）。
      1. 戻す時刻より前に取ったフルのうち、いちばん新しいものを選ぶ（時刻を省けば、いちばん新しいフル）
      2. 今のデータのフォルダーを <DataDirectory>.before-restore-<日時> に名前を変えて残す（消さない）
      3. 選んだフルを、データのフォルダーに写す
      4. recovery.signal を置き、postgresql.auto.conf に restore_command（と recovery_target_time）を書く
    このあと PostgreSQL を起動すると、WAL を当てて、その時点まで戻り、ふつうに動き始める（promote）。
    そのあと、FlowHub を起動する前に、Complete-FlowHubRestore.ps1 で番号を進める。

.PARAMETER BackupRoot
    バックアップの置き場所（Backup-FlowHubDatabase.ps1 と同じ）。

.PARAMETER DataDirectory
    PostgreSQL のデータのフォルダー（例：C:\Program Files\PostgreSQL\16\data）。

.PARAMETER TargetTime
    戻す時点（例：'2026-12-21 10:30:00+09'）。省けば、アーカイブにある最後の時点まで戻す。

.EXAMPLE
    ./Restore-FlowHubDatabase.ps1 -BackupRoot D:\flowhub-backup -DataDirectory 'C:\Program Files\PostgreSQL\16\data' -TargetTime '2026-12-21 10:30:00+09'
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $BackupRoot,
    [Parameter(Mandatory)] [string] $DataDirectory,
    [string] $TargetTime
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'FlowHubBackup.psm1') -Force

$windows = Test-FlowHubWindows
$DataDirectory = [IO.Path]::GetFullPath($DataDirectory).TrimEnd([IO.Path]::DirectorySeparatorChar)

if (Test-Path (Join-Path $DataDirectory 'postmaster.pid')) {
    throw "PostgreSQL が動いています（$DataDirectory\postmaster.pid がある）。PostgreSQL と FlowHub を止めてから流してください。"
}

$backups = @(Get-FlowHubBackup $BackupRoot)
if ($backups.Count -eq 0) { throw "$BackupRoot に取り終えたフルのバックアップがありません。" }

$target = $null
if ($TargetTime) {
    $target = [datetimeoffset]::Parse($TargetTime, [cultureinfo]::InvariantCulture)
    $candidates = @($backups | Where-Object { $_.TakenAt -lt $target.LocalDateTime })
    if ($candidates.Count -eq 0) {
        throw "$TargetTime より前に取ったフルがありません（いちばん古いのは $($backups[0].Name)）。"
    }
    $chosen = $candidates[-1]
}
else {
    $chosen = $backups[-1]
}

$kept = $null
if (Test-Path $DataDirectory) {
    $kept = "$DataDirectory.before-restore-$((Get-Date).ToString($TimestampFormat))"
    Rename-Item -Path $DataDirectory -NewName ([IO.Path]::GetFileName($kept))
}
New-Item -ItemType Directory -Path $DataDirectory | Out-Null
# Windows では、サービスの利用者が読み書きできるように、元のフォルダーの権限を引き継ぐ（中身はフォルダーから継ぐ）
if ($windows -and $kept) { Get-Acl -Path $kept | Set-Acl -Path $DataDirectory }
Get-ChildItem -Path $chosen.Path -Force | Copy-Item -Destination $DataDirectory -Recurse -Force

New-Item -ItemType File -Path (Join-Path $DataDirectory 'recovery.signal') | Out-Null
# 時刻は1秒より細かいところまで書く（切り捨てると、直前の記録を失う）。
# 省いたときは空を書く（前に戻したときの時刻が、フルの中の設定に残っていることがあるため）
$targetText = if ($target) { $target.ToString('yyyy-MM-dd HH:mm:ss.ffffffzzz', [cultureinfo]::InvariantCulture) } else { '' }
Add-FlowHubPgSetting -DataDirectory $DataDirectory -Lines @(
    "# FlowHub: restore from $($chosen.Name)",
    "restore_command = $(ConvertTo-FlowHubPgSetting (Get-FlowHubRestoreCommand $BackupRoot -Windows:$windows))",
    "recovery_target_action = 'promote'",
    "recovery_target_time = $(ConvertTo-FlowHubPgSetting $targetText)")

if (-not $windows) {
    # Linux では、データのフォルダーの持ち主と権限を元のものに合わせる（PostgreSQL は 0700 でなければ起動しない）
    if ($kept) { & chown -R --reference=$kept $DataDirectory }
    & chmod 700 $DataDirectory
}

Write-Output "フル $($chosen.Name) を $DataDirectory に写しました。"
if ($kept) { Write-Output "元のデータは $kept に残しました（戻ったことを確かめてから消してください）。" }
Write-Output 'PostgreSQL を起動すると、WAL を当てて戻ります。FlowHub を起動する前に、Complete-FlowHubRestore.ps1 を流してください。'
