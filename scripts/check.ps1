<#
.SYNOPSIS
    プルリクエストの前に流す確かめを、まとめて順に流す（社内の CI ができたら、パイプラインからも同じものを呼ぶ）。

.DESCRIPTION
    次を順に流し、1つでも失敗したら、そこで止めて 0 以外の終了コードを返す。
      1. サーバーのビルド（警告はエラー）
      2. サーバーのテスト（アーキテクチャテストを含む。PostgreSQL は使わない）
      3. バックアップの部品のテスト（PostgreSQL は使わない）
      4. 画面の型チェック
      5. 画面のテスト（Vitest）
      6. 画面のビルド
      7. サーバーなしの画面の E2E（モック）
      8. 文書の Mermaid の図が描けるか
    -Integration を付けると、最後に、使い捨ての PostgreSQL を作って統合テストも流す（scripts/integration-tests.ps1）。
    社内の CI では、必ず -Install -Integration を付ける。
    Windows PowerShell 5.1 と PowerShell 7（Linux の CI）のどちらでも動く。

.PARAMETER Integration
    使い捨ての PostgreSQL で統合テストも流す。DB の部分（マイグレーションやテーブル）を変えたときに付ける。

.PARAMETER PgBin
    PostgreSQL の bin フォルダー（-Integration のとき）。省けば、環境変数 FLOWHUB_PG_BIN、PATH の順に探す。

.PARAMETER Install
    先に、道具と部品を入れる（dotnet tool restore、npm ci、Playwright の Chromium）。CI のまっさらな環境で付ける。

.EXAMPLE
    ./scripts/check.ps1
    ./scripts/check.ps1 -Integration
#>
[CmdletBinding()]
param(
    [switch] $Integration,
    [switch] $Install,
    [string] $PgBin = $env:FLOWHUB_PG_BIN
)

$ErrorActionPreference = 'Stop'

# Vitest は、ドライブ文字が小文字の場所（c:\…）から流すと、テストを見つけられない。大文字にそろえる
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if ($root -match '^[a-z]:') {
    $root = $root.Substring(0, 1).ToUpperInvariant() + $root.Substring(1)
}
$frontend = Join-Path $root 'frontend'

$results = New-Object System.Collections.Generic.List[object]

function Invoke-Step {
    param(
        [Parameter(Mandatory)] [string] $Name,
        [Parameter(Mandatory)] [string] $Directory,
        [Parameter(Mandatory)] [scriptblock] $Command
    )

    Write-Host ''
    Write-Host "=== $Name ===" -ForegroundColor Cyan
    $watch = [System.Diagnostics.Stopwatch]::StartNew()
    Push-Location $Directory
    try {
        & $Command
        $code = $LASTEXITCODE
    }
    finally {
        Pop-Location
    }
    $watch.Stop()
    $results.Add([pscustomobject]@{ 確かめ = $Name; 結果 = $(if ($code -eq 0) { '成功' } else { "失敗（$code）" }); 時間 = $watch.Elapsed.ToString('mm\:ss') })
    if ($code -ne 0) {
        Write-Summary
        Write-Host ''
        Write-Host "「$Name」が失敗したので、ここで止めます。" -ForegroundColor Red
        exit $code
    }
}

function Write-Summary {
    Write-Host ''
    Write-Host '=== まとめ ===' -ForegroundColor Cyan
    # 画面のない端末（Linux の CI など）では、幅が 0 とみなされて表が空になるので、幅を決めておく
    $results | Format-Table -AutoSize | Out-String -Width 200 | Write-Host
}

# Node の版を確かめる。Windows の v24.15.0 は、ときどきネイティブの異常（0xC0000409）で落ち、E2E の途中で Vite や
# Playwright のワーカーが止まる（docs/development.md「Node の版」）。決めた版は frontend/.nvmrc
$expectedNode = (Get-Content (Join-Path $frontend '.nvmrc') -TotalCount 1).Trim()
$actualNode = (node --version).Trim().TrimStart('v')
if ($actualNode -eq '24.15.0') {
    Write-Host "Node v$actualNode は、E2E の途中で落ちることがあるので使えません。Node v$expectedNode を入れてください（frontend/.nvmrc）。" -ForegroundColor Red
    exit 1
}
if ($actualNode -ne $expectedNode) {
    Write-Host "Node v$actualNode で流します（決めた版は v$expectedNode。frontend/.nvmrc）。" -ForegroundColor Yellow
}

if ($Install) {
    Invoke-Step -Name '道具を入れる（dotnet tool restore）' -Directory $root -Command { dotnet tool restore }
    Invoke-Step -Name '画面の部品を入れる（npm ci）' -Directory $frontend -Command { npm ci }
    Invoke-Step -Name 'Playwright の Chromium を入れる' -Directory $frontend -Command { npx playwright install chromium }
}

Invoke-Step -Name 'サーバーのビルド' -Directory $root -Command { dotnet build }
Invoke-Step -Name 'サーバーのテスト' -Directory $root -Command { dotnet test --no-build }
Invoke-Step -Name 'バックアップの部品のテスト' -Directory $root -Command { & (Join-Path $root 'scripts/backup/Test-FlowHubBackupModule.ps1') }
Invoke-Step -Name '画面の型チェック' -Directory $frontend -Command { npm run typecheck }
Invoke-Step -Name '画面のテスト' -Directory $frontend -Command { npm test }
Invoke-Step -Name '画面のビルド' -Directory $frontend -Command { npm run build }
Invoke-Step -Name '画面の E2E（モック）' -Directory $frontend -Command { npm run e2e:mock -- --trace off }
Invoke-Step -Name '文書の図（Mermaid）' -Directory $frontend -Command { npm run docs:diagrams }

if ($Integration) {
    Invoke-Step -Name '統合テスト（使い捨ての PostgreSQL）' -Directory $root -Command { & (Join-Path $root 'scripts/integration-tests.ps1') -PgBin $PgBin }
}

Write-Summary
Write-Host 'すべて成功しました。' -ForegroundColor Green
exit 0
