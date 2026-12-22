<#
.SYNOPSIS
    使い捨ての PostgreSQL を作って統合テストを流し、終わったら消す（製品化の P5。社内の CI と手元で同じものを使う）。

.DESCRIPTION
    PostgreSQL は、プログラム（bin フォルダー）だけがあればよい。サービスを動かしておくことも、パスワードを用意することも要らない。
    一時フォルダーに DB を作り、空いているポートで、この機械の中からだけつなげるように起動する。同時に流しても、ぶつからない。
    環境変数 Postgres__ConnectionString があれば、使い捨ては作らず、その DB で流す。
    テストの終了コードを、そのまま返す。Linux の root で流すと、PostgreSQL だけを postgres の利用者で動かす（PostgreSQL が root を断るため）。

.PARAMETER PgBin
    PostgreSQL の bin フォルダー。省けば、環境変数 FLOWHUB_PG_BIN、PATH の順に探す。

.EXAMPLE
    ./scripts/integration-tests.ps1 -PgBin 'C:\Program Files\PostgreSQL\16\bin'
#>
[CmdletBinding()]
param([string] $PgBin = $env:FLOWHUB_PG_BIN)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
Import-Module (Join-Path $PSScriptRoot 'backup/FlowHubBackup.psm1') -Force

function Invoke-IntegrationTests {
    Push-Location $root
    try { dotnet test --project tests/FlowHub.IntegrationTests -p:RunIntegrationTests=true | Out-Host }
    finally { Pop-Location }
}

if ($env:Postgres__ConnectionString) {
    Write-Host '環境変数 Postgres__ConnectionString の DB で流します。'
    Invoke-IntegrationTests
    exit $LASTEXITCODE
}

$asPostgres = -not (Test-FlowHubWindows) -and (& id -u) -eq '0'
function Invoke-Pg([string] $Name, [string[]] $Arguments) {
    $tool = Get-FlowHubPgTool $PgBin $Name
    if ($asPostgres) { & runuser -u postgres -- $tool @Arguments | Out-Null } else { & $tool @Arguments | Out-Null }
    if ($LASTEXITCODE -ne 0) { throw "$Name が終了コード $LASTEXITCODE で失敗しました。" }
}

# 空いているポートを、OS に選ばせる
$listener = New-Object System.Net.Sockets.TcpListener ([System.Net.IPAddress]::Loopback, 0)
$listener.Start()
$port = $listener.LocalEndpoint.Port
$listener.Stop()

$work = Join-Path ([IO.Path]::GetTempPath()) "flowhub-integration-$([guid]::NewGuid().ToString('N'))"
$data = Join-Path $work 'data'
$log = Join-Path $work 'postgres.log'
$started = $false
$code = 1
try {
    New-Item -ItemType Directory -Path $work | Out-Null
    if ($asPostgres) { & chown postgres $work }
    Invoke-Pg 'initdb' @('-D', $data, '-U', 'postgres', '--auth=trust', '-E', 'UTF8', '--no-locale', '--no-sync')
    # 使い捨てなので、ディスクへの書き出しを待たない（速くする）
    $options = "-p $port -c listen_addresses=localhost -c fsync=off"
    if (-not (Test-FlowHubWindows)) { $options += " -c unix_socket_directories=$work" }
    Invoke-Pg 'pg_ctl' @('start', '-w', '-D', $data, '-l', $log, '-o', $options)
    $started = $true
    Invoke-Pg 'createdb' @('-h', 'localhost', '-p', "$port", '-U', 'postgres', 'flowhub_integration_tests')

    $env:Postgres__ConnectionString = "Host=localhost;Port=$port;Database=flowhub_integration_tests;Username=postgres"
    Invoke-IntegrationTests
    $code = $LASTEXITCODE
}
catch {
    Write-Host "統合テストを流せません：$($_.Exception.Message)" -ForegroundColor Red
    if (Test-Path $log) { Get-Content $log -Tail 20 | Write-Host }
}
finally {
    $env:Postgres__ConnectionString = $null
    if ($started) { try { Invoke-Pg 'pg_ctl' @('stop', '-w', '-m', 'immediate', '-D', $data) } catch { Write-Host $_.Exception.Message -ForegroundColor Red } }
    if (Test-Path $work) { Remove-Item -Recurse -Force $work }
}
exit $code
