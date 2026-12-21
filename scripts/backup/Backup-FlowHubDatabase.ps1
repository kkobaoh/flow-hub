<#
.SYNOPSIS
    DB の毎日のフルのバックアップを取り、残す日数より古いバックアップと WAL を消す（製品化の P4。2026-12-21）。

.DESCRIPTION
    Windows のタスク スケジューラーで、毎日1回、管理者として動かす（手順は scripts/backup/README.md）。
      1. pg_basebackup で、<BackupRoot>/base/<日時>.partial にフルを取る（取るあいだの WAL も含める）
      2. pg_verifybackup で確かめてから、<日時> に名前を変える（確かめたものだけが、戻すときに選ばれる）
      3. 残す日数だけ前の時点へ戻すのに要らない、古いフルを消す（その時点より前のフルも、1件は残す）
      4. 残したうちでいちばん古いフルより前の WAL を、pg_archivecleanup で消す
    終わったら Windows のイベントログに書く（成功は情報、失敗はエラー。発生元 FlowHub Backup）。失敗したら終了コード 1。

.PARAMETER BackupRoot
    バックアップの置き場所。DB と別のディスクか、NAS にする。

.PARAMETER RetentionDays
    残す日数（既定 14。ユーザーが決定）。今からこの日数だけ前までの、どの時点にも戻せるように残す。

.PARAMETER PgBin
    PostgreSQL の bin フォルダー。省けば PATH から探す。

.EXAMPLE
    ./Backup-FlowHubDatabase.ps1 -BackupRoot D:\flowhub-backup -PgBin 'C:\Program Files\PostgreSQL\16\bin'
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $BackupRoot,
    [ValidateRange(1, 3650)] [int] $RetentionDays = 14,
    [string] $PgBin,
    [string] $HostName = 'localhost',
    [int] $Port = 5432,
    [string] $UserName = 'postgres'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'FlowHubBackup.psm1') -Force

function Invoke-Tool([string] $Path, [string[]] $Arguments) {
    & $Path @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$([IO.Path]::GetFileName($Path)) が終了コード $LASTEXITCODE で失敗しました。" }
}

try {
    $base = Get-FlowHubBaseDirectory $BackupRoot
    $wal = Get-FlowHubWalDirectory $BackupRoot
    New-Item -ItemType Directory -Force -Path $base, $wal | Out-Null

    $name = (Get-Date).ToString($TimestampFormat)
    $partial = Join-Path $base "$name.partial"
    # 前に失敗したときの取りかけを片付ける
    Get-ChildItem -Path $base -Directory -Filter '*.partial' | Remove-Item -Recurse -Force

    Invoke-Tool (Get-FlowHubPgTool $PgBin 'pg_basebackup') @(
        '-h', $HostName, '-p', "$Port", '-U', $UserName, '-w',
        '-D', $partial, '-Fp', '-X', 'stream', '-c', 'fast', '-l', "flowhub $name")
    Invoke-Tool (Get-FlowHubPgTool $PgBin 'pg_verifybackup') @('-q', $partial)
    Rename-Item -Path $partial -NewName $name

    $expired = @(Select-FlowHubExpiredBackup -Backups @(Get-FlowHubBackup $BackupRoot) -OldestTarget (Get-Date).AddDays(-$RetentionDays))
    foreach ($backup in $expired) { Remove-Item -Recurse -Force $backup.Path }

    # 残したうちでいちばん古いフルより前の WAL を消す
    $kept = @(Get-FlowHubBackup $BackupRoot)
    $startWal = Get-FlowHubBackupStartWal $kept[0].Path
    Invoke-Tool (Get-FlowHubPgTool $PgBin 'pg_archivecleanup') @($wal, $startWal)

    Write-FlowHubBackupEvent -Message "FlowHub の DB のバックアップ $name を取りました（残しているフル $($kept.Count) 件、消したフル $($expired.Count) 件）。" -EventId 1
}
catch {
    Write-FlowHubBackupEvent -Level Error -EventId 2 -Message "FlowHub の DB のバックアップに失敗しました：$($_.Exception.Message)"
    exit 1
}
