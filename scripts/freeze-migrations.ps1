<#
.SYNOPSIS
    今あるマイグレーションを「本番に入れたもの」として固める（製品化の P5。docs/update.md）。

.DESCRIPTION
    本番の DB に当てた版を出したときに流し、できた一覧（tests/FlowHub.ArchitectureTests/released-migrations.txt）をコミットする。
    一覧にあるマイグレーションを、あとから直したり消したりすると、アーキテクチャテストが落ちる。
    もう一覧にあるものが変わっていたら、書き直さずに失敗する。
#>
[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$list = Join-Path $root 'tests/FlowHub.ArchitectureTests/released-migrations.txt'
$utf8 = New-Object System.Text.UTF8Encoding($false)

function Get-ContentHash([string] $Path) {
    # テスト（ReleasedMigrationsTests）と同じ数え方：BOM を除き、改行を LF にそろえた中身の SHA-256
    $text = [IO.File]::ReadAllText($Path).Replace("`r`n", "`n").Replace("`r", "`n")
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try { return ([BitConverter]::ToString($sha.ComputeHash($utf8.GetBytes($text))) -replace '-', '').ToLowerInvariant() }
    finally { $sha.Dispose() }
}

$released = @{}
foreach ($line in [IO.File]::ReadAllLines($list)) {
    if ($line -and -not $line.StartsWith('#')) { $hash, $path = $line.Split(' ', 2); $released[$path] = $hash }
}

$current = @{}
Get-ChildItem -Path (Join-Path $root 'src') -Recurse -Filter '*.cs' |
    Where-Object { $_.Directory.Name -eq 'Migrations' -and $_.Name -match '^\d{14}_' } |
    ForEach-Object { $current[$_.FullName.Substring($root.Length + 1).Replace('\', '/')] = Get-ContentHash $_.FullName }

$broken = @($released.Keys | Where-Object { $current[$_] -ne $released[$_] })
if ($broken.Count -gt 0) {
    Write-Host "本番に入れたマイグレーションが変わっています。元に戻してください：$($broken -join '、')" -ForegroundColor Red
    exit 1
}

$lines = @(
    '# 本番に入れたマイグレーション（ハッシュ　場所）。scripts/freeze-migrations.ps1 が書く。手で直さない（docs/update.md）。') +
    @($current.Keys | Sort-Object | ForEach-Object { "$($current[$_]) $_" })
[IO.File]::WriteAllText($list, ($lines -join "`n") + "`n", $utf8)
Write-Host "$($current.Count) 個のファイルを固めました（新しく $($current.Count - $released.Count) 個）。$list をコミットしてください。"
exit 0
