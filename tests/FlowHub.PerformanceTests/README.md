# 応答時間を測るテスト

docs/domain.md の「応答時間」の目標（AGV・装置100台の見本で、AGV の通知 200ms、全台の計画・画面 1秒）を守れているかを測ります。

- 重いので、ふだんの `dotnet test` には含めません。
- 流し方：`dotnet test --project tests/FlowHub.PerformanceTests -c Release -p:RunPerformanceTests=true`
  - 時間を測るので、**Release** で流します。ほかの重い処理を止めてから流します。
- 全台の計画や AGV の処理を変えたとき、push する前に流します。
- 測った時間を見るときは、最後に `-- --report-xunit-trx` を付けます。リポジトリの直下の `TestResults/*.trx` に、テストごとの時間の行（「AGV 100台、…：470ms」など）が残ります。

## 測った結果

| 日付 | テスト | 結果 | 目標 |
|---|---|---|---|
| 2026-12-05 | 全台の計画（AGV 100台、パネル 400枚） | 470ms（100台とも計画できた） | 1秒以内 |
