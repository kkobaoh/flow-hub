<#
.SYNOPSIS
    現場に置く形（プログラム、画面、運用のスクリプト）を、1つのフォルダーに作る（製品化の P6）。

.DESCRIPTION
    画面をビルドして wwwroot に入れ、.NET も一緒に入れる（現場のサーバーに .NET を入れなくてよい）。
    現場ごとの設定と秘密は入れない（別のフォルダーに置く。docs/service.md）。

.PARAMETER Output
    出す先のフォルダー。中身があれば断る。

.PARAMETER Runtime
    動かす機械（既定 win-x64）。

.EXAMPLE
    ./scripts/publish.ps1 -Output C:\work\FlowHub
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Output,
    [string] $Runtime = 'win-x64'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$frontend = Join-Path $root 'frontend'
$Output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Output)

function Invoke-Checked([scriptblock] $Command) {
    & $Command
    if ($LASTEXITCODE -ne 0) { throw "失敗しました（終了コード $LASTEXITCODE）：$Command" }
}

if ((Test-Path $Output) -and (Get-ChildItem $Output -Force | Select-Object -First 1)) { throw "$Output に、もう中身があります。空のフォルダーを指定してください。" }

Push-Location $frontend
try { Invoke-Checked { npm run build } } finally { Pop-Location }
Invoke-Checked { dotnet publish (Join-Path $root 'src/FlowHub.Api') -c Release -r $Runtime --self-contained true -o $Output }

Copy-Item -Path (Join-Path $frontend 'dist') -Destination (Join-Path $Output 'wwwroot') -Recurse
foreach ($name in 'backup', 'service') { Copy-Item -Path (Join-Path $root "scripts/$name") -Destination (Join-Path $Output "scripts/$name") -Recurse }
# 開発のときだけの設定は、現場に置かない
Remove-Item -Force (Join-Path $Output 'appsettings.Development.json') -ErrorAction SilentlyContinue

Write-Host "$Output に作りました。現場への置き方は docs/service.md にあります。"
