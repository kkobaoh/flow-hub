# 上位との連携（FlowHub.HostLink）

上位システム（MES など）からの搬送の頼みを受け付け、上位システムへ報告するコンテキストです。**今は空の枠です**（docs/plan.md「MES との連携とスタンドアロンの切り替え」の M1）。あるのは、モードの型（`HostLinkMode`、`HostLinkModes`）だけで、頼みの受け付けも報告も、まだ作っていません。2026-12-14 時点のコードから描いています。

- プロジェクト：本体 `FlowHub.HostLink`（今は型がありません）、公開の型 `FlowHub.HostLink.Contracts`
- DB：まだありません（上位へ送る前の報告を残すときに、スキーマを足します）。
- 参照してよい相手：ワークの管理、消耗品の管理、受け渡す相手、配車、マップの Contracts と、BuildingBlocks（搬送計画と同じ「頼み手」の層。決まりのもとは `tests/FlowHub.ArchitectureTests/ContextRules.cs`）。今は、どれも使っていません。
- イベント：今は、公開も購読もしません。
- 仕様は [docs/domain.md](../../docs/domain.md) の「上位システムとの連携のモード（MCS とスタンドアロン）」、作る順番は [docs/plan.md](../../docs/plan.md)、全体の構成は [AGENTS.md](../../AGENTS.md) の「プロジェクトの構成」にあります。ここには書き写しません。

## 主な型と入り口

| 型 | 場所 | 公開 | 役割 |
|---|---|---|---|
| `HostLinkMode` | `FlowHub.HostLink.Contracts/HostLinkMode.cs` | public | 上位システムとの連携のモード。連携しない（`NotLinked`）、段階1（`Stage1`）、段階2（`Stage2`）。 |
| `HostLinkModes` | `FlowHub.HostLink.Contracts/HostLinkMode.cs` | public | 種類ごと（ワークの搬送 `Work`、消耗品の搬送 `Consumable`）のモード。2つは独立です。決めていない値のモードでは作れません。 |

- モードを設定から読むのは、組み立て（[FlowHub.Api](../FlowHub.Api/README.md) の `HostLinkModeSetting`）です。設定のキーは `HostLink:WorkMode` と `HostLink:ConsumableMode` です。読めない値と、まだ作っていない段階（今は段階1と段階2）は、起動を止めて知らせます。
- 本体には、まだ `Domain`、`Application`、`Infrastructure` のフォルダーがありません。

## システム構成

これから作る形です（点線は、まだ作っていないもの）。

```mermaid
flowchart LR
    Host["上位システム<br/>（MES など。役割ごとの口）"]

    subgraph api["FlowHub.Api（組み立て）"]
        Setting["HostLinkModeSetting<br/>（HostLink:WorkMode、HostLink:ConsumableMode を読む）"]
        Compose["FlowHubSystem<br/>（モードが「連携しない」の種類だけ、搬送計画を組み込む）"]
    end

    Gateway["FlowHub.Gateway<br/>（通信の形。まだ作っていない）"]

    subgraph hostlink["FlowHub.HostLink"]
        Contracts["FlowHub.HostLink.Contracts<br/>HostLinkMode、HostLinkModes"]
        Body["本体（まだ空）<br/>頼みの受け付け、報告"]
    end

    Others["Works・Consumables・Equipment・<br/>Dispatching・Map の Contracts"]

    Setting --> Contracts
    Compose --> Contracts
    Host -.->|"搬送の頼み"| Gateway
    Gateway -.-> Body
    Body -.->|"報告"| Gateway
    Gateway -.-> Host
    Body -.-> Others
```

- 今あるのは、実線の部分（モードの型と、組み立てがそれを読むこと）だけです。
- 通信の形（JSON を HTTP で）は、外部との窓口（Gateway）に足す予定です。

## ユースケース

```mermaid
flowchart LR
    Composer["組み立て（起動のとき）"]
    Host["上位システム"]

    subgraph hostlink["FlowHub.HostLink"]
        U1(["種類ごとのモードを表す<br/>（連携しない・段階1・段階2）"])
        U2(["上位からの搬送の頼みを受け付ける<br/>（まだ作っていない）"])
        U3(["上位へ報告する<br/>（まだ作っていない）"])
        U4(["上位の問い合わせに答える<br/>（まだ作っていない）"])
    end

    Composer --> U1
    Host -.-> U2
    Host -.-> U4
    U3 -.-> Host
```

## ドメインモデル

```mermaid
classDiagram
    class HostLinkMode {
        <<enumeration>>
        NotLinked 連携しない
        Stage1 段階1
        Stage2 段階2
    }
    class HostLinkModes {
        HostLinkMode Work ワークの搬送
        HostLinkMode Consumable 消耗品の搬送
    }

    HostLinkModes --> HostLinkMode : 種類ごとに1つ
```

- 頼み（コマンド ID、運ぶものの ID、搬送先）や報告の型は、まだありません。

## オブジェクト

今、起動できるただ1つの組み合わせ（どちらも連携しない）です。

```mermaid
classDiagram
    direction LR

    class modes["モード : HostLinkModes"] {
        Work = NotLinked
        Consumable = NotLinked
    }
```

## テスト

- 場所：`tests/FlowHub.HostLink.Tests`
  - `HostLinkModesTests.cs`：モードの3つの値、種類ごとに別々に持つこと、決めていない値では作れないこと
- 流し方：`dotnet test --project tests/FlowHub.HostLink.Tests`
- 設定を読むことと、起動を止めることのテストは、組み立ての側（`tests/FlowHub.Api.Tests` の `HostLinkModeSettingTests.cs`、`FlowHubSystemHostLinkTests.cs`）にあります。
