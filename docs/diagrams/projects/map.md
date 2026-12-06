# マップ（FlowHub.Map）

マップの編集（下書き）、検証、版の管理（スナップショット）、有効な版の公開と、受け渡しパネルのキャリアを下げる高さを受け持ちます。2026-12-06 時点のコードから描いています。

- プロジェクト：本体 `FlowHub.Map`、公開の型 `FlowHub.Map.Contracts`
- DB：スキーマ `map`（本番は PostgreSQL、テストとデバッグは SQLite の `map.db`）

## システム構成

```mermaid
flowchart LR
    subgraph callers["使う側"]
        Api["FlowHub.Api<br/>（MapPublisher、マップの編集の窓口）"]
        Traffic["FlowHub.Traffic"]
        Dispatching["FlowHub.Dispatching"]
        Consumables["FlowHub.Consumables"]
        ToolPlanning["FlowHub.ToolPlanning"]
        Gateway["FlowHub.Gateway"]
    end

    subgraph map["FlowHub.Map"]
        Contracts["FlowHub.Map.Contracts<br/>IMapStore、IMapEditor、MapSnapshot、<br/>PanelId、Heading、MapValidator"]
        Service["Application<br/>MapService"]
        Repo["Infrastructure<br/>DbMapRepository / InMemoryMapRepository"]
    end

    DB[("スキーマ map<br/>versions、panels、connections、<br/>drafts、carrier_heights")]
    BB["FlowHub.BuildingBlocks"]

    Api -->|"IMapEditor：下書き、公開、手入力の高さ"| Contracts
    Traffic -->|"IMapStore：今の版、AGV が測った高さ"| Contracts
    Dispatching -->|"IMapStore：今の版"| Contracts
    Consumables --> Contracts
    ToolPlanning --> Contracts
    Gateway --> Contracts
    Service -.実装.-> Contracts
    Service --> Repo --> DB
    map --> BB
```

- ほかのコンテキストは、公開された版（変更できないスナップショット）だけを読みます。走行中にマップが書き換わって、予約の前提が崩れないようにするためです。
- どの版で動くか（版の切り替えのタイミング）は、交通整理が受け持ちます。公開してよいか（AGV がいるパネルを消していないか、停止中か）は、組み立て（FlowHub.Api の MapPublisher）が確かめます。

## ユースケース

```mermaid
flowchart LR
    Maintainer["保守（画面）"]
    TrafficA["交通整理"]
    Others["配車・消耗品の管理・<br/>搬送計画・Gateway"]

    subgraph map["FlowHub.Map"]
        U1(["下書きを読む・保存する・消す<br/>（版の番号で、同時の保存を見分ける）"])
        U2(["マップを検証する<br/>（パネル、つながり、行き止まり、十字の間隔）"])
        U3(["版を公開する<br/>（次の番号の版として残し、今の版にする）"])
        U4(["受け渡しパネルのキャリアの高さを、手入力で決める・消す"])
        U5(["AGV が測ったキャリアの高さを残す"])
        U6(["今の版を読む"])
        U7(["キャリアの高さを読む"])
    end

    Maintainer --> U1
    Maintainer --> U3
    Maintainer --> U4
    U3 -.include.-> U2
    TrafficA --> U5
    TrafficA --> U6
    TrafficA --> U7
    Others --> U6
```

## ドメインモデル

```mermaid
classDiagram
    class MapSnapshot {
        <<公開した版：変更できない>>
        版の番号
    }
    class Panel {
        PanelId Id
        PanelType 種類
        bool 充電ピン
        LoweringHeading キャリアを下ろす角度
    }
    class Connection {
        PanelId From
        PanelId To
        int 距離mm
        Heading 向き
        bool 一方通行
    }
    class MapDrawingState {
        <<Undrawn か Drawn>>
    }
    class MapDrawing {
        int パネルの一辺mm
    }
    class PanelPlacement {
        GridPosition 格子の位置
        CrossOffset 十字のずれ
        PanelOutline 装置・ステーションの外形
    }
    class PanelType {
        <<enumeration>>
        Normal 通常
        Transfer 受け渡し
        Standby 待機
        SpecialTransfer 特殊消耗品受け渡し
    }
    class MapDraft {
        <<下書き：1つだけ。検証しない>>
        番号
        保存した日時
    }
    class CarrierHeightSetting {
        int 高さmm
        CarrierHeightSource 出どころ（AGV が測った／手入力）
        設定した日時
    }
    class MapValidator {
        <<検証>>
        MapValidationOptions 十字の最小の間隔
    }
    class CurrentMap {
        <<NoPublishedMap か PublishedMap>>
    }

    MapSnapshot "1" *-- "*" Panel
    MapSnapshot "1" *-- "*" Connection
    MapSnapshot "1" *-- "1" MapDrawingState
    MapDrawingState <|-- MapDrawing : Drawn
    MapDrawing "1" *-- "*" PanelPlacement : パネルごと
    Panel --> PanelType
    MapDraft ..> MapValidator : 公開するとき検証する
    MapValidator ..> MapSnapshot : 違反がなければ作る
    CurrentMap ..> MapSnapshot : 公開中なら持つ
    CarrierHeightSetting ..> Panel : 受け渡しパネルごと
```

- 公開した版で受け渡しパネルでなくなったパネルの高さは、公開のときに消します（あとで同じ ID の受け渡しパネルを置き直したときに、前の高さを使わないため）。
- AGV が測った高さと手入力の高さは、新しく設定されたほうを使います。

## オブジェクト

公開した版3と、下書きを保存したあとの、ある瞬間です（値は例）。

```mermaid
classDiagram
    direction LR

    class current["今の版 : PublishedMap"]
    class v3["版3 : MapSnapshot"] {
        パネル = 13枚
        つながり = 13本
    }
    class p6["P6 : Panel"] {
        種類 = Normal
        充電ピン = false
    }
    class d1["D1 : Panel"] {
        種類 = Transfer
        キャリアを下ろす角度 = 指定なし
    }
    class sb2["SB2 : Panel"] {
        種類 = Standby
        充電ピン = true
    }
    class c1["P6-D1 : Connection"] {
        距離mm = 1000
        向き = 180
        一方通行 = false
    }
    class h1["D1 の高さ : CarrierHeightSetting"] {
        高さmm = 320
        出どころ = AGV が測った
        設定した日時 = 2026-12-05 09:12
    }
    class draft["下書き : MapDraft"] {
        番号 = 7
        保存した日時 = 2026-12-06 10:30
    }

    current --> v3
    v3 *-- p6
    v3 *-- d1
    v3 *-- sb2
    v3 *-- c1
    c1 --> p6 : From
    c1 --> d1 : To
    h1 ..> d1
```
