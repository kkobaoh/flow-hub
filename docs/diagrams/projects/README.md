# プロジェクトごとの図

プロジェクトごとに、次の4つの図を置きます。2026-12-06 時点のコードから描いています（Equipment と Works は 2026-12-08 時点、WorkPlanning は 2026-12-09 時点）。コードや仕様を変えて図と合わなくなったら、図も直します。

- **システム構成**：そのプロジェクトの中の層（Contracts、Domain、Application、Infrastructure）と、使う側・使う相手・DB。
- **ユースケース**：そのプロジェクトを使う人や機械、ほかのプロジェクト（アクター）と、受け持つこと。
- **ドメインモデル**：そのプロジェクトの主な型と、つながり。
- **オブジェクト**：ある瞬間の、型の値の例。

| プロジェクト | 役割 | 図 |
|---|---|---|
| `FlowHub.Map` | マップ（コンテキスト） | [map.md](map.md) |
| `FlowHub.Routing` | ルーティング（コンテキスト。計算だけ） | [routing.md](routing.md) |
| `FlowHub.PathPlanning` | 全台の経路の計画（コンテキスト。計算だけ） | [path-planning.md](path-planning.md) |
| `FlowHub.Traffic` | 交通整理（コンテキスト） | [traffic.md](traffic.md) |
| `FlowHub.Dispatching` | 配車（コンテキスト） | [dispatching.md](dispatching.md) |
| `FlowHub.Equipment` | 受け渡す相手（コンテキスト） | [equipment.md](equipment.md) |
| `FlowHub.Consumables` | 消耗品の管理（コンテキスト） | [consumables.md](consumables.md) |
| `FlowHub.ToolPlanning` | 消耗品の搬送計画（コンテキスト） | [tool-planning.md](tool-planning.md) |
| `FlowHub.Works` | ワークの管理（コンテキスト） | [works.md](works.md) |
| `FlowHub.WorkPlanning` | ワークの搬送計画（コンテキスト） | [work-planning.md](work-planning.md) |
| `FlowHub.Identity` | 利用者とロール（コンテキスト） | [identity.md](identity.md) |
| `FlowHub.Notifications` | 画面のメッセージ（コンテキスト） | [notifications.md](notifications.md) |
| `FlowHub.BuildingBlocks` | コンテキストの間のやり取りの部品 | [building-blocks.md](building-blocks.md) |
| `FlowHub.Gateway` | 外部との窓口（つなぎ） | [gateway.md](gateway.md) |
| `FlowHub.Simulator` | 装置・ステーション・上位システムの代わり（つなぎ） | [simulator.md](simulator.md) |
| `FlowHub.Api` | 組み立てとエントリーポイント | [api.md](api.md) |
| `frontend` | 画面 | [frontend.md](frontend.md) |

- 全体の図（コンテキストをまたぐもの）は、ひとつ上の [README.md](../README.md) から開けます。
- Mermaid にはユースケース図がないので、フローチャートで描いています（丸がユースケース）。
- 図が描けるかは、`npm run docs:diagrams`（`frontend/`。`scripts/check.ps1` の中でも流れる）で、文書の図をまとめて描いて確かめます。
