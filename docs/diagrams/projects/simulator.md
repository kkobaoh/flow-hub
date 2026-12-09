# シミュレーター（FlowHub.Simulator）

本物の通信ができるまで、装置・ステーション・上位システムのポートを仮に実装します（コンテキストではありません）。頼まれたら、設定の待ち時間のあとに、いつも頼んだとおりに完了を通知します。AGV のシミュレーターではありません（AGV は本物か、別の道具で動かします）。2026-12-06 時点のコードから描いています。

- プロジェクト：`FlowHub.Simulator`
- DB：持ちません（シミュレーターのデータが本番と混ざらないよう、DB の接続先は環境ごとに分けます）。

## システム構成

```mermaid
flowchart LR
    Consumables["FlowHub.Consumables<br/>（ポートを呼ぶ）"]

    subgraph simulator["FlowHub.Simulator"]
        Sim["EquipmentSimulator<br/>ITransferGateway（Equipment）・IStationGateway・IUpstreamGateway を実装"]
        Target["ISimulationTarget<br/>（通知を返す先）"]
        Options["SimulatorOptions<br/>（待ち時間、補充を入れるステーション）"]
    end

    Api["FlowHub.Api<br/>（ConsumablesSimulationTarget で消耗品の管理につなぎ、<br/>通知のあとに後始末を呼ぶ）"]
    Clock["TimeProvider"]

    Consumables -->|"受け渡しの許可、出庫、補充、<br/>プレート、出す ID を頼む"| Sim
    Sim -->|"待ち時間のあと、完了を通知"| Target
    Api -.実装.-> Target
    Target --> Consumables
    Sim --> Options
    Sim --> Clock
```

- 参照するのは組み立て（FlowHub.Api）だけです。本物の通信ができたら、Gateway の実装に差し替えます（組み立てで設定して差し替える）。
- 時刻は `TimeProvider` から取るので、テストでは時間を進めて動かせます。

## ユースケース

```mermaid
flowchart LR
    ConsumablesA["消耗品の管理"]

    subgraph simulator["FlowHub.Simulator"]
        U1(["装置への受け渡しの許可を受け、<br/>待ち時間のあとに受け渡しの完了を知らせる"])
        U2(["ステーションへの受け渡しの許可を受け、<br/>完了を知らせる"])
        U3(["出庫を受け、ステーションから出したと知らせる"])
        U4(["補充を受け、入庫の予定を登録して、<br/>ステーションで読んだと知らせる"])
        U5(["プレートを頼まれ、応答し、作って知らせる。<br/>空のプレートの枚数を知らせる"])
        U6(["装置の置き場所のプレートを使い終えたら、<br/>回収を頼む"])
        U7(["出す消耗品の ID を返す（入庫した順）"])
    end

    ConsumablesA --> U1
    ConsumablesA --> U2
    ConsumablesA --> U3
    ConsumablesA --> U4
    ConsumablesA --> U5
    ConsumablesA --> U7
    U5 -.extend.-> U6
```

## ドメインモデル

```mermaid
classDiagram
    class EquipmentSimulator {
        <<装置・ステーション・上位システムの代わり>>
        予定した通知（時刻つき）
        品種ごとの通し番号
        ステーションごとの空のプレートの知らせの番号
    }
    class SimulatorOptions {
        TimeSpan 装置の受け渡し（既定 10秒）
        TimeSpan ステーションの受け渡し（既定 10秒）
        TimeSpan 出庫（既定 10秒）
        TimeSpan 補充（既定 60秒）
        string? 補充を入れるステーション
        TimeSpan プレートの応答（既定 5秒）
        TimeSpan プレートを作る（既定 30秒）
        TimeSpan プレートを使う時間（既定 5分）
    }
    class ISimulationTarget {
        <<interface：通知を返す先>>
        ReportTransferCompletedAsync
        ReportShippedFromStationAsync
        RegisterExpectedArrival
        ReportReadAtStationAsync
        ReportEmptyPlatesAsync
        ReportPlateAnswerAsync
        ReportPlateMadeAsync
        ReportPlateRecoveryRequestedAsync
    }
    class ITransferGateway {
        <<interface>>
    }
    class IStationGateway {
        <<interface>>
    }
    class IUpstreamGateway {
        <<interface>>
    }

    EquipmentSimulator ..|> ITransferGateway
    EquipmentSimulator ..|> IStationGateway
    EquipmentSimulator ..|> IUpstreamGateway
    EquipmentSimulator --> SimulatorOptions
    EquipmentSimulator --> ISimulationTarget
```

## オブジェクト

搬送 #12 で AA0001 に許可が出て、10秒後に受け渡しの完了を知らせる予定を持っている瞬間です（値は例）。

```mermaid
classDiagram
    direction LR

    class sim["シミュレーター : EquipmentSimulator"]
    class opt["設定 : SimulatorOptions"] {
        装置の受け渡し = 10秒
        補充 = 60秒
        補充を入れるステーション = ST0001
    }
    class plan["予定 : 受け渡しの完了"] {
        搬送 = 12
        出し入れした ID = T-0101
        知らせる時刻 = 10:12:13
    }
    class target["返す先 : ConsumablesSimulationTarget"]

    sim --> opt
    sim *-- plan
    plan ..> target : 時刻が来たら知らせる
```
