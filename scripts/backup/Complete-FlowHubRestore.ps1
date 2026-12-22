<#
.SYNOPSIS
    DB の戻しを仕上げる（2026-12-21）。戻し終わるのを待ち、外へ出す番号を大きく進める。

.DESCRIPTION
    Restore-FlowHubDatabase.ps1 のあと、PostgreSQL を起動してから、FlowHub を起動する前に流す（手順は scripts/backup/README.md）。
      1. PostgreSQL が WAL を当て終わる（ふつうに動き始める）のを待つ
      2. FlowHub の DB に、ほかのつなぎ（FlowHub など）がないことを確かめる。あれば何もせずに断る
      3. step-numbers.sql で、上位への報告の連番、搬送の番号、ワークの仮の ID の番号を進める
    これを飛ばすと、上位は戻したあとの報告を「もう受けた」として捨てる。失敗したら終了コード 1（番号は変えない）。

.PARAMETER Database
    FlowHub の DB の名前（接続文字列の Database と同じ）。

.PARAMETER PgBin
    PostgreSQL の bin フォルダー。省けば PATH から探す。

.EXAMPLE
    ./Complete-FlowHubRestore.ps1 -Database flowhub -PgBin 'C:\Program Files\PostgreSQL\16\bin'
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Database,
    [string] $PgBin,
    [string] $HostName = 'localhost',
    [int] $Port = 5432,
    [string] $UserName = 'postgres',
    [ValidateRange(1, 1440)] [int] $TimeoutMinutes = 60
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'FlowHubBackup.psm1') -Force

$psql = Get-FlowHubPgTool $PgBin 'psql'
$connection = @('-h', $HostName, '-p', "$Port", '-U', $UserName, '-w', '-d', $Database, '-X', '-v', 'ON_ERROR_STOP=1')

function Invoke-Query([string] $Sql) {
    $result = & $psql @connection -At -c $Sql
    if ($LASTEXITCODE -ne 0) { throw "psql が終了コード $LASTEXITCODE で失敗しました。" }
    return $result | Select-Object -First 1
}

$env:PGCLIENTENCODING = 'UTF8'
try {
    $deadline = (Get-Date).AddMinutes($TimeoutMinutes)
    while ((Invoke-Query 'SELECT pg_is_in_recovery();') -ne 'f') {
        if ((Get-Date) -gt $deadline) { throw "戻し（WAL を当てること）が $TimeoutMinutes 分で終わりません。PostgreSQL のログを見てください。" }
        Start-Sleep -Seconds 1
    }

    $others = Invoke-Query "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND backend_type = 'client backend' AND pid <> pg_backend_pid();"
    if ($others -ne '0') {
        throw "DB $Database に、ほかのつなぎが $others 件あります。FlowHub を止めてから流してください（動いたままだと、進めた番号が元に戻る）。"
    }

    & $psql @connection -q --single-transaction -f (Join-Path $PSScriptRoot 'step-numbers.sql')
    if ($LASTEXITCODE -ne 0) { throw "番号を進められません（psql の終了コード $LASTEXITCODE）。" }

    Write-Output '戻しを仕上げました（外へ出す番号を進めた）。現物と合わせる用意ができたら、FlowHub を起動してください。'
}
catch {
    [Console]::Error.WriteLine("戻しの仕上げに失敗しました：$($_.Exception.Message)")
    exit 1
}
