<#
.SYNOPSIS
    DB のバックアップと戻しで使う共通の部品（製品化の P4。2026-12-21）。

.DESCRIPTION
    バックアップの置き場所の形：
      <BackupRoot>/base/<yyyyMMdd-HHmmss>/   毎日のフル（pg_basebackup の plain 形式）。取り終えて確かめたものだけが、この名前になる
      <BackupRoot>/wal/                       WAL アーカイブ（PostgreSQL の archive_command が書く）
    Windows PowerShell 5.1 と PowerShell 7 のどちらでも動く。
#>

Set-StrictMode -Version Latest

$script:TimestampFormat = 'yyyyMMdd-HHmmss'
$script:EventSource = 'FlowHub Backup'

# $IsWindows は Windows PowerShell 5.1 にないので、環境変数で見分ける
function Test-FlowHubWindows { return $env:OS -eq 'Windows_NT' }

function Get-FlowHubBaseDirectory([string] $BackupRoot) { [IO.Path]::Combine($BackupRoot, 'base') }

function Get-FlowHubWalDirectory([string] $BackupRoot) { [IO.Path]::Combine($BackupRoot, 'wal') }

function Get-FlowHubPgTool {
    <# PostgreSQL の道具の場所。PgBin を指定しなければ、PATH から探す。 #>
    param([string] $PgBin, [Parameter(Mandatory)] [string] $Name)
    $exe = if (Test-FlowHubWindows) { "$Name.exe" } else { $Name }
    if ($PgBin) {
        $path = Join-Path $PgBin $exe
        if (-not (Test-Path $path)) { throw "PostgreSQL の道具 $path がありません。-PgBin を確かめてください。" }
        return $path
    }
    $found = Get-Command $Name -ErrorAction SilentlyContinue
    if (-not $found) { throw "PostgreSQL の道具 $Name が PATH にありません。-PgBin で PostgreSQL の bin フォルダーを指定してください。" }
    return $found.Source
}

function Get-FlowHubBackup {
    <#
    .SYNOPSIS
        取り終えたフルのバックアップを、古い順に返す（Name、Path、TakenAt）。取りかけ（.partial）は含めない。
    #>
    param([Parameter(Mandatory)] [string] $BackupRoot)
    $base = Get-FlowHubBaseDirectory $BackupRoot
    if (-not (Test-Path $base)) { return @() }
    $result = foreach ($dir in Get-ChildItem -Path $base -Directory) {
        $takenAt = [datetime]::MinValue
        if ([datetime]::TryParseExact($dir.Name, $script:TimestampFormat, [cultureinfo]::InvariantCulture,
                [System.Globalization.DateTimeStyles]::None, [ref] $takenAt)) {
            [pscustomobject]@{ Name = $dir.Name; Path = $dir.FullName; TakenAt = $takenAt }
        }
    }
    return @($result | Sort-Object TakenAt)
}

function Select-FlowHubExpiredBackup {
    <#
    .SYNOPSIS
        消してよいフルを返す。$OldestTarget（戻せるようにしておく、いちばん古い時点）へ戻すには、それ以前に取ったフルが要るので、
        それ以前のフルのうち、いちばん新しい1件は残す。それより古いものだけを返す。
    #>
    param([AllowEmptyCollection()] [object[]] $Backups = @(), [Parameter(Mandatory)] [datetime] $OldestTarget)
    $before = @($Backups | Where-Object { $_.TakenAt -le $OldestTarget } | Sort-Object TakenAt)
    return @($before | Select-Object -SkipLast 1)
}

function ConvertTo-FlowHubPgSetting {
    <# postgresql.conf に書く、引用符で囲んだ値。\ と ' は2つ重ねる（重ねないと、Windows のフォルダーの名前が崩れる）。 #>
    param([Parameter(Mandatory)] [AllowEmptyString()] [string] $Value)
    return "'" + $Value.Replace('\', '\\').Replace("'", "''") + "'"
}

function Add-FlowHubPgSetting {
    <# postgresql.auto.conf に行を足す（BOM なしの UTF-8）。 #>
    param([Parameter(Mandatory)] [string] $DataDirectory, [Parameter(Mandatory)] [string[]] $Lines)
    $path = Join-Path $DataDirectory 'postgresql.auto.conf'
    [IO.File]::AppendAllText($path, "`n" + ($Lines -join "`n") + "`n", (New-Object System.Text.UTF8Encoding($false)))
}

function Get-FlowHubBackupStartWal {
    <# フルのバックアップが始まった WAL のファイルの名前（backup_label の START WAL LOCATION）。 #>
    param([Parameter(Mandatory)] [string] $BackupPath)
    $label = Join-Path $BackupPath 'backup_label'
    if (-not (Test-Path $label)) { throw "$label がありません（取りかけか、壊れたバックアップです）。" }
    $line = Get-Content $label | Where-Object { $_ -match '^START WAL LOCATION: .*\(file ([0-9A-F]{24})\)' } | Select-Object -First 1
    if (-not $line) { throw "$label に START WAL LOCATION がありません。" }
    $null = $line -match '\(file ([0-9A-F]{24})\)'
    return $Matches[1]
}

function Get-FlowHubArchiveCommand {
    <#
    .SYNOPSIS
        postgresql.conf の archive_command に書く値。同じ名前のファイルがもうあれば、書き換えずに失敗させる（PostgreSQL の推奨）。
    #>
    param([Parameter(Mandatory)] [string] $BackupRoot, [switch] $Windows)
    $wal = Get-FlowHubWalDirectory $BackupRoot
    if ($Windows) {
        return "if exist `"$wal\%f`" (exit 1) else (copy `"%p`" `"$wal\%f`")"
    }
    return "test ! -f '$wal/%f' && cp '%p' '$wal/%f'"
}

function Get-FlowHubRestoreCommand {
    <# 戻すときの restore_command に書く値。 #>
    param([Parameter(Mandatory)] [string] $BackupRoot, [switch] $Windows)
    $wal = Get-FlowHubWalDirectory $BackupRoot
    if ($Windows) {
        return "copy `"$wal\%f`" `"%p`""
    }
    return "cp '$wal/%f' '%p'"
}

function Write-FlowHubBackupEvent {
    <#
    .SYNOPSIS
        Windows のイベントログ（Application、発生元 FlowHub Backup）に書く。Windows でなければ、標準出力か標準エラーに書くだけ。
        発生元を作るには管理者の権限が要る（タスク スケジューラーで管理者として動かす前提）。作れなければ、標準エラーにそのわけを書く。
    #>
    param(
        [Parameter(Mandatory)] [string] $Message,
        [ValidateSet('Information', 'Error')] [string] $Level = 'Information',
        [int] $EventId = 1
    )
    if ($Level -eq 'Error') { [Console]::Error.WriteLine($Message) } else { Write-Output $Message }
    if (-not (Test-FlowHubWindows)) { return }
    try {
        if (-not [System.Diagnostics.EventLog]::SourceExists($script:EventSource)) {
            [System.Diagnostics.EventLog]::CreateEventSource($script:EventSource, 'Application')
        }
        $type = [System.Diagnostics.EventLogEntryType]::$Level
        [System.Diagnostics.EventLog]::WriteEntry($script:EventSource, $Message, $type, $EventId)
    }
    catch {
        [Console]::Error.WriteLine("イベントログに書けません：$($_.Exception.Message)")
    }
}

Export-ModuleMember -Function Test-FlowHubWindows, Select-FlowHubExpiredBackup, ConvertTo-FlowHubPgSetting, Add-FlowHubPgSetting,
    Get-FlowHubBaseDirectory, Get-FlowHubWalDirectory, Get-FlowHubPgTool, Get-FlowHubBackup,
    Get-FlowHubBackupStartWal, Get-FlowHubArchiveCommand, Get-FlowHubRestoreCommand, Write-FlowHubBackupEvent
Export-ModuleMember -Variable TimestampFormat
