<#
.SYNOPSIS
    プルリクエストの前に流す確かめを、まとめて順に流す（社内の CI ができたら、パイプラインからも同じものを呼ぶ）。

.DESCRIPTION
    次を順に流し、1つでも失敗したら、そこで止めて 0 以外の終了コードを返す。
      1. サーバーのビルド（警告はエラー）
      2. サーバーのテスト（アーキテクチャテストを含む。PostgreSQL は使わない）
      3. 画面の型チェック
      4. 画面のテスト（Vitest）
      5. 画面のビルド
      6. サーバーなしの画面の E2E（モック）
      7. 文書の Mermaid の図が描けるか
    -Integration を付けると、最後にローカルの PostgreSQL で統合テストも流す（接続文字列は、ユーザーシークレットか環境変数。
    tests/FlowHub.IntegrationTests/README.md）。
    Windows PowerShell 5.1 と PowerShell 7（Linux の CI）のどちらでも動く。

.PARAMETER Integration
    ローカルの PostgreSQL で統合テストも流す。DB の部分（マイグレーションやテーブル）を変えたときに付ける。

.PARAMETER Install
    先に、道具と部品を入れる（dotnet tool restore、npm ci、Playwright の Chromium）。CI のまっさらな環境で付ける。

.EXAMPLE
    ./scripts/check.ps1
    ./scripts/check.ps1 -Integration
#>
[CmdletBinding()]
param(
    [switch] $Integration,
    [switch] $Install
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
    $results | Format-Table -AutoSize | Out-String | Write-Host
}

if ($Install) {
    Invoke-Step -Name '道具を入れる（dotnet tool restore）' -Directory $root -Command { dotnet tool restore }
    Invoke-Step -Name '画面の部品を入れる（npm ci）' -Directory $frontend -Command { npm ci }
    Invoke-Step -Name 'Playwright の Chromium を入れる' -Directory $frontend -Command { npx playwright install chromium }
}

Invoke-Step -Name 'サーバーのビルド' -Directory $root -Command { dotnet build }
Invoke-Step -Name 'サーバーのテスト' -Directory $root -Command { dotnet test --no-build }
Invoke-Step -Name '画面の型チェック' -Directory $frontend -Command { npm run typecheck }
Invoke-Step -Name '画面のテスト' -Directory $frontend -Command { npm test }
Invoke-Step -Name '画面のビルド' -Directory $frontend -Command { npm run build }
Invoke-Step -Name '画面の E2E（モック）' -Directory $frontend -Command { npm run e2e:mock -- --trace off }
Invoke-Step -Name '文書の図（Mermaid）' -Directory $frontend -Command { npm run docs:diagrams }

if ($Integration) {
    Invoke-Step -Name '統合テスト（ローカルの PostgreSQL）' -Directory $root -Command { dotnet test --project tests/FlowHub.IntegrationTests -p:RunIntegrationTests=true }
}

Write-Summary
Write-Host 'すべて成功しました。' -ForegroundColor Green
exit 0
