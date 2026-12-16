# 図

今の構造から描いた図です（Mermaid）。コードや仕様を変えて図と合わなくなったら、図も直します。ここには **全体の図（大枠）** を置き、プロジェクトの中のくわしい図は、**各プロジェクトの README.md** に置きます（2026-12-09 に分けた）。

| ファイル | 中身 |
|---|---|
| [domain-rules.md](domain-rules.md) | ドメインの決まりの図（登場するもの、消耗品の分け方と運び方、搬送の考え方と優先度、所在、届ける・回収するの判断、プレートの置き場所の移り変わり、プレート搬送のやり取り、ステーションの中、AGV の選び方、段取り替え、ID の照合）。domain.md（目次）と `domain/` のファイルを図にしたもの |
| [system-architecture.md](system-architecture.md) | システム構成図（利用者・現場・サーバー・DB と、サーバーの中のプロジェクトとスキーマ、つなぎが写す先） |

- コンテキストの間の依存の向きは [docs/architecture.md](../architecture.md) の図、開発のときのつながり（Vite、E2E、統合テスト）は docs/development.md の図にあります。
- ユースケース、ドメインモデル、オブジェクトの図は、プロジェクトごとの README に置きます（下の表。全体の図は 2026-12-16 にやめました）。

## プロジェクトごとの図

プロジェクトごとに、そのプロジェクトのフォルダーの README.md に、次の4つの図と、くわしい説明を置きます。

- **システム構成**：そのプロジェクトの中の層（Contracts、Domain、Application、Infrastructure）と、使う側・使う相手・DB。
- **ユースケース**：そのプロジェクトを使う人や機械、ほかのプロジェクト（アクター）と、受け持つこと。
- **ドメインモデル**：そのプロジェクトの主な型と、つながり。
- **オブジェクト**：ある瞬間の、型の値の例。

| プロジェクト | 役割 | README |
|---|---|---|
| `FlowHub.Map` | マップ（コンテキスト） | [src/FlowHub.Map](../../src/FlowHub.Map/README.md) |
| `FlowHub.Routing` | ルーティング（コンテキスト。計算だけ） | [src/FlowHub.Routing](../../src/FlowHub.Routing/README.md) |
| `FlowHub.PathPlanning` | 全台の経路の計画（コンテキスト。計算だけ） | [src/FlowHub.PathPlanning](../../src/FlowHub.PathPlanning/README.md) |
| `FlowHub.Traffic` | 交通整理（コンテキスト） | [src/FlowHub.Traffic](../../src/FlowHub.Traffic/README.md) |
| `FlowHub.Dispatching` | 配車（コンテキスト） | [src/FlowHub.Dispatching](../../src/FlowHub.Dispatching/README.md) |
| `FlowHub.Equipment` | 受け渡す相手（コンテキスト） | [src/FlowHub.Equipment](../../src/FlowHub.Equipment/README.md) |
| `FlowHub.Consumables` | 消耗品の管理（コンテキスト） | [src/FlowHub.Consumables](../../src/FlowHub.Consumables/README.md) |
| `FlowHub.ToolPlanning` | 消耗品の搬送計画（コンテキスト） | [src/FlowHub.ToolPlanning](../../src/FlowHub.ToolPlanning/README.md) |
| `FlowHub.Works` | ワークの管理（コンテキスト） | [src/FlowHub.Works](../../src/FlowHub.Works/README.md) |
| `FlowHub.WorkPlanning` | ワークの搬送計画（コンテキスト） | [src/FlowHub.WorkPlanning](../../src/FlowHub.WorkPlanning/README.md) |
| `FlowHub.HostLink` | 上位との連携（コンテキスト。ワークのスタンダードとコネクテッド、インテグレーテッドで上位とつなぐセルとしての窓口、消耗品のスタンダード） | [src/FlowHub.HostLink](../../src/FlowHub.HostLink/README.md)（セルとしての窓口は [README-cell.md](../../src/FlowHub.HostLink/README-cell.md)、消耗品のスタンダードは [README-consumables.md](../../src/FlowHub.HostLink/README-consumables.md)） |
| `FlowHub.Identity` | 利用者とロール（コンテキスト） | [src/FlowHub.Identity](../../src/FlowHub.Identity/README.md) |
| `FlowHub.Notifications` | 画面のメッセージ（コンテキスト） | [src/FlowHub.Notifications](../../src/FlowHub.Notifications/README.md) |
| `FlowHub.BuildingBlocks` | コンテキストの間のやり取りの部品 | [src/FlowHub.BuildingBlocks](../../src/FlowHub.BuildingBlocks/README.md) |
| `FlowHub.Gateway` | 外部との窓口（つなぎ） | [src/FlowHub.Gateway](../../src/FlowHub.Gateway/README.md) |
| `FlowHub.Simulator` | 装置・ステーション・上位システムの代わり（つなぎ） | [src/FlowHub.Simulator](../../src/FlowHub.Simulator/README.md) |
| `FlowHub.Api` | 組み立てとエントリーポイント | [src/FlowHub.Api](../../src/FlowHub.Api/README.md) |
| `frontend` | 画面 | [frontend](../../frontend/README.md#図システム構成ユースケースドメインモデルオブジェクト) |
| `FlowHub.AgvSimulator` | AGV のシミュレーター（開発の道具） | [tools/FlowHub.AgvSimulator](../../tools/FlowHub.AgvSimulator/README.md) |
| `FlowHub.LayoutSimulator` | 構成を比べるシミュレーション（開発の道具） | [tools/FlowHub.LayoutSimulator](../../tools/FlowHub.LayoutSimulator/README.md) |

- Mermaid にはユースケース図がないので、フローチャートで描いています（丸がユースケース）。
- 図が描けるかは、`npm run docs:diagrams`（`frontend/`。`scripts/check.ps1` の中でも流れる）で、文書の図をまとめて描いて確かめます。
- テストのプロジェクト（`tests/`）と、まだ取り込んでいない `clients/FlowHub.Client` には、図を置きません。