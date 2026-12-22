<#
.SYNOPSIS
    FlowHub を Windows サービスとして登録し、現場ごとの設定のフォルダーを用意する（製品化の P6。手順は docs/service.md）。

.DESCRIPTION
    管理者として動かす。もう登録してあれば、同じ中身に直す（何度流してもよい）。サービスは起動しない。
      1. サービス FlowHub を登録する（機械の起動のときに自動で始まる。落ちたら 1分後に起動し直す。利用者は NT SERVICE\FlowHub）
      2. 設定のフォルダーを作り、管理者とサービスだけが読めるようにする。appsettings.json と secrets.json のひな型を置く（あれば触らない）
      3. 設定のフォルダーの場所を、サービスの引数（--settings）と、機械の環境変数 FLOWHUB_SETTINGS_DIRECTORY の両方に書く
         （手で流す --migrate も、サービスと同じ場所を読むように）
      4. イベントログの発生元 FlowHub を作る

.PARAMETER ProgramDirectory
    FlowHub.Api.exe のあるフォルダー（例：C:\FlowHub）。

.PARAMETER SettingsDirectory
    現場ごとの設定のフォルダー。現場に合わせて変えられる（既定 C:\ProgramData\FlowHub）。

.PARAMETER DependsOn
    先に始めるサービス。DB が同じ機械にあるとき、PostgreSQL のサービスの名前（例：postgresql-x64-16）。

.EXAMPLE
    .\Install-FlowHubService.ps1 -ProgramDirectory C:\FlowHub -SettingsDirectory D:\flowhub\config -DependsOn postgresql-x64-16
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $ProgramDirectory,
    [string] $SettingsDirectory = (Join-Path $env:ProgramData 'FlowHub'),
    [string[]] $DependsOn = @()
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$name = 'FlowHub'
$account = "NT SERVICE\$name"

$identity = [Security.Principal.WindowsPrincipal] [Security.Principal.WindowsIdentity]::GetCurrent()
if (-not $identity.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw '管理者の PowerShell で流してください。' }

# 相対の場所は、サービスから見ると別の場所になるので、絶対の場所に直す
$ProgramDirectory = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($ProgramDirectory).TrimEnd('\')
$SettingsDirectory = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($SettingsDirectory).TrimEnd('\')
$exe = Join-Path $ProgramDirectory 'FlowHub.Api.exe'
if (-not (Test-Path $exe)) { throw "$exe がありません。-ProgramDirectory を確かめてください。" }
foreach ($service in $DependsOn) { Get-Service -Name $service | Out-Null } # なければ、ここで止まる

function Invoke-Checked([string] $Tool, [string[]] $Arguments) {
    & $Tool @Arguments | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "$Tool $($Arguments -join ' ') が終了コード $LASTEXITCODE で失敗しました。" }
}

# 1. サービス
$command = "`"$exe`" --settings `"$SettingsDirectory`""
if (-not (Get-Service -Name $name -ErrorAction SilentlyContinue)) {
    New-Service -Name $name -BinaryPathName $command -StartupType Automatic -DisplayName 'FlowHub（AGV の配車）' | Out-Null
}
$change = @{
    PathName            = $command
    StartMode           = 'Automatic'
    StartName           = $account
}
if ($DependsOn.Count -gt 0) { $change.ServiceDependencies = [string[]] $DependsOn }
$result = Get-CimInstance -ClassName Win32_Service -Filter "Name='$name'" | Invoke-CimMethod -MethodName Change -Arguments $change
if ($result.ReturnValue -ne 0) { throw "サービスの設定を変えられません（Win32_Service.Change の答え $($result.ReturnValue)）。" }
# 落ちたら、何度でも 1分後に起動し直す。異常の終了コードで止まったときも同じ（failureflag）
Invoke-Checked 'sc.exe' @('failure', $name, 'reset=', '86400', 'actions=', 'restart/60000/restart/60000/restart/60000')
Invoke-Checked 'sc.exe' @('failureflag', $name, '1')

# 2. 設定のフォルダー
$logs = Join-Path $SettingsDirectory 'logs'
New-Item -ItemType Directory -Force -Path $SettingsDirectory, $logs | Out-Null
# 名前ではなく番号（SID）で書く（日本語の Windows でも同じ）：S-1-5-18 は SYSTEM、S-1-5-32-544 は Administrators
Invoke-Checked 'icacls.exe' @($SettingsDirectory, '/inheritance:r', '/grant:r', '*S-1-5-18:(OI)(CI)F', '*S-1-5-32-544:(OI)(CI)F', "${account}:(OI)(CI)RX")
Invoke-Checked 'icacls.exe' @($logs, '/grant', "${account}:(OI)(CI)M")

$utf8 = New-Object System.Text.UTF8Encoding($false)
$site = Join-Path $SettingsDirectory 'appsettings.json'
if (-not (Test-Path $site)) {
    $template = [ordered] @{
        Kestrel = @{ Endpoints = @{ Http = @{ Url = 'http://0.0.0.0:5020' } } }
        Logging = @{ File = @{ Directory = $logs } }
    }
    [IO.File]::WriteAllText($site, ($template | ConvertTo-Json -Depth 5), $utf8)
}
$secrets = Join-Path $SettingsDirectory 'secrets.json'
if (-not (Test-Path $secrets)) {
    $template = [ordered] @{
        Database = @{ ConnectionString = '' }
        Identity = @{ SetupPassword = '' }
        HostLink = @{ ApiKey = '' }
    }
    [IO.File]::WriteAllText($secrets, ($template | ConvertTo-Json -Depth 5), $utf8)
}

# 3. 手で流す --migrate も、同じ場所を読むように
[Environment]::SetEnvironmentVariable('FLOWHUB_SETTINGS_DIRECTORY', $SettingsDirectory, 'Machine')
$env:FLOWHUB_SETTINGS_DIRECTORY = $SettingsDirectory

# 4. イベントログ
if (-not [System.Diagnostics.EventLog]::SourceExists($name)) { [System.Diagnostics.EventLog]::CreateEventSource($name, 'Application') }

Write-Output "サービス $name を登録しました（まだ起動していません）。"
Write-Output "設定：$site"
Write-Output "秘密：$secrets"
Write-Output '画面のログインには HTTPS が要ります。証明書を用意し、設定に Kestrel:Endpoints:Https を足してください（docs/service.md）。'
Write-Output "2つのファイルを書いてから、新しく開いた PowerShell で `"$exe`" --migrate を流し、Start-Service $name で始めてください。"
