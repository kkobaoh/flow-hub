<#
.SYNOPSIS
    バックアップと戻しの手順を、使い捨ての PostgreSQL で実際に試す（製品化の P4。2026-12-21）。

.DESCRIPTION
    本番の DB には触らない。一時フォルダーに PostgreSQL を1つ作り、次を確かめる。
      1. WAL アーカイブを有効にして起動し、行 A を足す
      2. Backup-FlowHubDatabase.ps1 でフルを取る
      3. 行 B を足し、その時刻を覚え、行 C を足す
      4. 止めて、Restore-FlowHubDatabase.ps1 で覚えた時刻まで戻す
      5. 起動し、A と B があり、C がないことを確かめる。Complete-FlowHubRestore.ps1 が、報告の連番を進めることも確かめる
      6. もう一度フルを取り、行 D を足し、時刻を省いて戻して、A と B と D があることを確かめる
    成功なら終了コード 0、失敗なら 1。PostgreSQL を入れ替えた（版を上げた）ときと、半年に1回、現場のサーバーでも流す。
    Linux では root では動かない（initdb が断る）。postgres の利用者で流す。

.PARAMETER PgBin
    PostgreSQL の bin フォルダー。省けば PATH から探す。

.PARAMETER Port
    使い捨ての PostgreSQL が使うポート。本番と重ならないものにする。

.PARAMETER Keep
    終わっても、一時フォルダーを消さない（調べるため）。

.EXAMPLE
    ./Test-FlowHubRestore.ps1 -PgBin 'C:\Program Files\PostgreSQL\16\bin'
#>
[CmdletBinding()]
param(
    [string] $PgBin,
    [int] $Port = 54329,
    [switch] $Keep
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'FlowHubBackup.psm1') -Force

$windows = Test-FlowHubWindows
$work = Join-Path ([IO.Path]::GetTempPath()) "flowhub-restore-drill-$((Get-Date).ToString($TimestampFormat))"
$data = Join-Path $work 'data'
$backupRoot = Join-Path $work 'backup'
$pgCtl = Get-FlowHubPgTool $PgBin 'pg_ctl'
$psql = Get-FlowHubPgTool $PgBin 'psql'

function Invoke-Tool([string] $Path, [string[]] $Arguments) {
    $output = & $Path @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$([IO.Path]::GetFileName($Path)) が終了コード $LASTEXITCODE で失敗しました。" }
    return $output
}

function Invoke-Sql([string] $Sql) {
    Invoke-Tool $psql @('-h', 'localhost', '-p', "$Port", '-U', 'postgres', '-d', 'postgres', '-At', '-v', 'ON_ERROR_STOP=1', '-c', $Sql)
}

function Start-Server { Invoke-Tool $pgCtl @('start', '-w', '-t', '120', '-D', $data, '-l', (Join-Path $work 'postgres.log')) | Out-Null }

function Stop-Server { Invoke-Tool $pgCtl @('stop', '-w', '-m', 'fast', '-D', $data) | Out-Null }

function Wait-Until([scriptblock] $Condition, [string] $Failure) {
    $deadline = (Get-Date).AddMinutes(1)
    while (-not (& $Condition)) {
        if ((Get-Date) -gt $deadline) { throw $Failure }
        Start-Sleep -Milliseconds 200
    }
}

function Invoke-Backup {
    & (Join-Path $PSScriptRoot 'Backup-FlowHubDatabase.ps1') -BackupRoot $backupRoot -PgBin $PgBin -Port $Port -UserName postgres
    if ($LASTEXITCODE -ne 0) { throw 'バックアップに失敗しました。' }
    Start-Sleep -Seconds 2 # フルの名前（秒まで）より、このあとの時刻が確かにあとになるように
}

function Wait-Archive {
    # 今までの WAL をアーカイブに書き終えるまで待つ
    $last = (Invoke-Sql 'SELECT pg_walfile_name(pg_switch_wal());') | Select-Object -First 1
    Wait-Until { Test-Path (Join-Path (Get-FlowHubWalDirectory $backupRoot) $last) } "WAL $last がアーカイブに届きません（archive_command を確かめてください）。"
}

function Assert-Rows([string] $Expected) {
    Wait-Until { ((Invoke-Sql 'SELECT pg_is_in_recovery();') | Select-Object -First 1) -eq 'f' } '戻し（WAL を当てること）が終わりません。'
    $actual = @(Invoke-Sql 'SELECT value FROM drill ORDER BY value;') -join ','
    if ($actual -ne $Expected) { throw "戻したあとの行が違います。期待：$Expected　実際：$actual" }
}

$started = $false
$succeeded = $false
try {
    New-Item -ItemType Directory -Force -Path (Get-FlowHubWalDirectory $backupRoot) | Out-Null
    Invoke-Tool (Get-FlowHubPgTool $PgBin 'initdb') @('-D', $data, '-U', 'postgres', '--auth=trust', '-E', 'UTF8', '--no-locale') | Out-Null

    $settings = @(
        "port = $Port",
        "listen_addresses = 'localhost'",
        'wal_level = replica',
        'archive_mode = on',
        "archive_command = $(ConvertTo-FlowHubPgSetting (Get-FlowHubArchiveCommand $backupRoot -Windows:$windows))")
    if (-not $windows) { $settings += "unix_socket_directories = '$work'" }
    Add-FlowHubPgSetting -DataDirectory $data -Lines $settings

    Start-Server
    $started = $true
    Invoke-Sql "CREATE TABLE drill (value text NOT NULL); INSERT INTO drill VALUES ('A');" | Out-Null
    # 上位への報告の連番の表（FlowHub の本物と同じ形）。今は 100 まで付けたことにする
    Invoke-Sql 'CREATE SCHEMA hostlink; CREATE TABLE hostlink.report_counters ("Id" integer PRIMARY KEY, "LastSequence" bigint NOT NULL); INSERT INTO hostlink.report_counters VALUES (1, 100);' | Out-Null

    Invoke-Backup
    Invoke-Sql "INSERT INTO drill VALUES ('B');" | Out-Null
    Start-Sleep -Milliseconds 500
    $target = (Invoke-Sql "SELECT to_char(now() AT TIME ZONE 'UTC', 'YYYY-MM-DD`"T`"HH24:MI:SS.US`"Z`"');") | Select-Object -First 1
    Start-Sleep -Milliseconds 500
    Invoke-Sql "INSERT INTO drill VALUES ('C');" | Out-Null

    Wait-Archive

    Stop-Server
    $started = $false
    & (Join-Path $PSScriptRoot 'Restore-FlowHubDatabase.ps1') -BackupRoot $backupRoot -DataDirectory $data -TargetTime $target
    Start-Server
    $started = $true
    Assert-Rows 'A,B'
    & (Join-Path $PSScriptRoot 'Complete-FlowHubRestore.ps1') -Database postgres -PgBin $PgBin -Port $Port
    if ($LASTEXITCODE -ne 0) { throw '戻しの仕上げに失敗しました。' }
    $sequence = (Invoke-Sql 'SELECT "LastSequence" FROM hostlink.report_counters;') | Select-Object -First 1
    if ($sequence -ne '1000100') { throw "報告の連番が進んでいません。期待：1000100　実際：$sequence" }
    Write-Output "時刻を指定した戻しを確かめました：$target の時点に戻りました（A と B があり、C がない）。"

    # 戻したあとの DB からも、バックアップを取り、アーカイブの最後まで戻せる
    Invoke-Backup
    Invoke-Sql "INSERT INTO drill VALUES ('D');" | Out-Null
    Wait-Archive
    Stop-Server
    $started = $false
    & (Join-Path $PSScriptRoot 'Restore-FlowHubDatabase.ps1') -BackupRoot $backupRoot -DataDirectory $data
    Start-Server
    $started = $true
    Assert-Rows 'A,B,D'
    Write-Output '時刻を省いた戻しを確かめました：アーカイブの最後まで戻りました（D もある）。'
    $succeeded = $true
}
catch {
    [Console]::Error.WriteLine("戻す手順の試しに失敗しました：$($_.Exception.Message)（一時フォルダー：$work）")
}
finally {
    if ($started) { try { Stop-Server } catch { [Console]::Error.WriteLine("止められません：$($_.Exception.Message)") } }
    if ($succeeded -and -not $Keep) { Remove-Item -Recurse -Force $work }
}

if (-not $succeeded) { exit 1 }
