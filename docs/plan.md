# 作業計画

実装をどの順で進めるかの計画です。仕様は [domain.md](domain.md)、未決事項は [open-issues.md](open-issues.md)、仕様が決まっていて未実装のものは [backlog.md](backlog.md) にあります。

- 小ステップを終えたら、ここの「状態」を更新します。
- 計画を変えたときも、ここを更新します。
- 済んだ小ステップの行は、[plan-done.md](plan-done.md)（済んだ作業の記録）へ移します。ここには、これから進める作業だけを置きます。

## プルリクエストの前の確かめ（2026-12-06）

| 小ステップ | やること | 状態 |
|---|---|---|
| CI-2 社内の CI | 社内の CI のパイプラインができたら、プルリクエストのときに `scripts/check.ps1 -Install` を呼ぶ | 社内の CI を待つ |

## ワーク搬送（2026-12-07）

ワーク搬送を対象に加えます（ブランチ `feature/work-transport`）。消耗品の搬送と同じ現場・同じ AGV で一緒に動かします。配車から下（交通整理、ルーティング、マップ）には手を入れず、ワークの管理と搬送計画（`FlowHub.WorkPlanning`）を足す形を目指します（AGENTS.md「プロジェクトの構成」）。

| 小ステップ | やること | 状態 |
|---|---|---|
| WK-1 仕様の聞き取り | 未決事項「ワーク搬送」（#12〜#14。もとの #16 は 2026-12-09 に済み）を聞き取り、domain.md と screens.md に書く。コードは、仕様が決まったところから作る。2026-12-08 から、案が割れないものは推奨の案で決めて進める（覆せるように、文書に「推奨で決定」と書く） | 進行中 |
| WK-PG PostgreSQL の統合テスト | Equipment と Works の統合テスト（`EquipmentAndWorksDatabaseTests`）を足した（2026-12-08。ビルドだけ確かめた）。済んだ小ステップのうち、DB の作りを変えたもの（WK-3d、WK-5、WK-7a、WK-7b、WK-7c、WK-8、WK-9a、WK-9b、WK-9d-1、WK-9c-2a、WK-9e、WK-9d-2、WK-9f、WK-10b）の、ローカルの PostgreSQL の統合テスト（`scripts/check.ps1 -Integration`）。この環境には接続文字列がないので、手元で流す。前に作った開発用の DB は作り直す | 手元での確かめを待つ |

## レビューの指摘を直す（2026-12-10。docs/review-2026-12-09.md の 3 と 4）

変更容易性とテスト容易性のレビューの残りを直します。**振る舞いは変えません**（今あるテストが、そのまま通ること）。振る舞いや公開の型を変える必要が出たら、ユーザーに確認します。

決めたこと（2026-12-10。ユーザーに確認）：テストの時計は公式の `FakeTimeProvider`（`Microsoft.Extensions.TimeProvider.Testing`。.NET 8 以上で使える）、テストの偽物はテストプロジェクトごとに寄せる（共有のプロジェクトは作らない）、パーミッションの名前の定数は Identity の Contracts に置く。

| 小ステップ | やること | 状態 |
|---|---|---|
| RV-11 FakeTimeProvider | パッケージを足し、ライブラリの表に載せる | 済み（2026-12-10。置き換えは RV-13） |
| RV-12 パーミッションの名前の定数 | Identity の Contracts に定数（`PermissionName`）を置き、Api の直書き 149 行を置き換えた。定数がパーミッションの一覧と過不足なく合うことをテストで守る | 済み（2026-12-10） |
| RV-13 テストの偽物を寄せる | テストプロジェクトごとに、偽物と準備を `TestDoubles.cs` と小道具に寄せ、自前の時計を `FakeTimeProvider` に置き換える（Traffic、Dispatching、Consumables、ToolPlanning、Works、WorkPlanning、Equipment、Identity、Map、PathPlanning、Api、Gateway、Simulator、Notifications、BuildingBlocks、AgvSimulator、LayoutSimulator） | 未着手 |
| RV-14 残せなかったときのテスト | 保存に失敗したら手元を変えないことのテスト（Map、Equipment、Notifications、Consumables、Traffic）と、レビューで挙げた分岐のテストの抜け | 未着手 |
| RV-15 交通整理の分割 | `TrafficService` から、全台の計画、待ちの輪の見張り、充電の見張りを協力者に分ける。順番の判断を Domain へ。タイマーの処理を1つの包みに | 未着手 |
| RV-16 配車の分割 | `DispatchingService` から、AGV の台帳、一覧、充電の調整、タイマーを分ける。`AgvDispatch` の書き換えをメソッドに閉じる | 未着手 |
| RV-17 消耗品の管理の分割 | ステーションの内向きの処理を1か所に集める（未決事項 #2・#3 の前に）。`ConsumablesService` を、状態の型と役割ごとのクラスに分ける | 未着手 |
| RV-18 消耗品の搬送計画 | Application に残った判断（プレートの計画、取りやめるかの判断）を Domain の関数に出す | 未着手 |
| RV-19 ワークの管理の分割 | `WorkLedger` の判断を Domain へ、ロックと後始末を1つの包みへ。`WorkAcceptor` の `switch` を減らす（置き場の未決事項 #14 の前に）。`WorkPlanningService.ReplanAsync` の判断を Domain へ | 未着手 |
| RV-20 組み立て | 仮の相手を「相手の組」に切り出して設定で選べるようにする。購読者をコンテキストごとのファイルに分ける。`ScreenFeed` のトピックを一覧で回す | 未着手 |
| RV-21 画面 | 様子の種類の表を1つにする。モックが JSON を作って `parse…` を通す。`ToolSettingsPage` をタブごとに分け、操作の引数を1つにする | 未着手 |
| RV-22 そのほか | Equipment の3種類の書き写し、Identity の窓口の分割、PathPlanning の `Run` の分割、Map の写しの関数、開発の道具の指摘 | 未着手 |
## そのあと

| 項目 | 内容 |
|---|---|
| やることリスト | [backlog.md](backlog.md) の項目（AGV 側の改修、装置の運用の確認、PostgreSQL での統合テスト、段取り替えの指令）。どれも外の作業か、未決事項が決まるのを待っている |
| レビューの指摘 | [review-2026-12-09.md](review-2026-12-09.md)（変更容易性とテスト容易性。プロジェクトごと）。どれを直すかを決めたら、その作業をここに載せる |
| 未決事項 | [open-issues.md](open-issues.md)。ステーション・装置・上位システムの仕様、AGV の改修、現場の運用の答えを待っているものが中心。決まったら、その作業をここに載せる |
