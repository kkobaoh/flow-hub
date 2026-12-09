# 交通整理（FlowHub.Traffic）

パネルの予約、デッドロックの防止、走行の指示の分割と送信、位置の追跡、緊急停止と復旧、コントロールステータス、AGV の状態（位置、充電残量、エラー）を受け持ちます。2026-12-06 時点のコードから描いています。

- プロジェクト：本体 `FlowHub.Traffic`、公開の型 `FlowHub.Traffic.Contracts`
- DB：スキーマ `traffic`（`agv_types`、`agvs`、`command_numbers`）。AGV の種類、AGV の登録とコントロールステータス、AGV ごとのコマンドの番号を残します。パネルの予約と走行の段階はメモリーにだけ持ちます。

## システム構成

```mermaid
flowchart LR
    AGV["AGV（現場）"]
    Gateway["FlowHub.Gateway<br/>（AGV との HTTP の窓口）"]
    Dispatching["FlowHub.Dispatching<br/>（搬送で AGV を動かす、<br/>キャリアの上げ下げ、止める）"]
    Api["FlowHub.Api<br/>（画面からの AGV の操作、<br/>AGV の登録、画面への様子）"]

    subgraph traffic["FlowHub.Traffic"]
        Contracts["FlowHub.Traffic.Contracts<br/>ITrafficService、IAgvLink、AgvView、<br/>AgvSerialNumber、ControlStatus、イベント"]
        Service["Application<br/>TrafficService、AgvLink、TrafficStore"]
        Domain["Domain<br/>AgvOperation、AgvTravel、PanelReservations、<br/>PassingOrderGate、WaitCycles、ChargingJudge"]
        Repo["Infrastructure<br/>DbTrafficRepository"]
    end

    Map["FlowHub.Map.Contracts<br/>（今の版、キャリアの高さ）"]
    Routing["FlowHub.Routing.Contracts<br/>（1台の経路）"]
    Planning["FlowHub.PathPlanning.Contracts<br/>（全台の計画）"]
    BB["FlowHub.BuildingBlocks<br/>（イベントの公開）"]
    DB[("スキーマ traffic")]

    AGV <-->|"HTTP（ロングポーリング、通知）"| Gateway
    Gateway -->|"IAgvLink"| Contracts
    Dispatching -->|"ITrafficService"| Contracts
    Api --> Contracts
    Service -.実装.-> Contracts
    Service --> Domain
    Service --> Map
    Service --> Routing
    Service --> Planning
    Service --> BB
    Service --> Repo --> DB
    Contracts -.イベント.-> Dispatching
    Contracts -.イベント.-> Api
```

- 走らせてよいのは、区間のパネルを **すべて予約できたとき** だけです（基本の原則1）。経路の探索と全台の計画は、効率にだけ関わります。
- AGV からの知らせは、Gateway が通信の形（JSON）を `AgvReport` に写して渡します。交通整理は、通信の形を知りません。

## ユースケース

```mermaid
flowchart LR
    AGVA["AGV"]
    DispatchingA["配車"]
    Maintainer["保守・運用（画面）"]
    Timer["タイマー"]

    subgraph traffic["FlowHub.Traffic"]
        U1(["コマンドを取りに来る<br/>（渡すコマンドができたら、すぐ返す）"])
        U2(["動作の完了・キャリアの上げ下げ・エラー・<br/>充電残量を知らせる"])
        U3(["位置を問い合わせる（再起動したとき）"])
        U4(["行き先へ動かす<br/>（全台の計画に足す、区間ごとに予約して渡す）"])
        U5(["キャリアを下げる・上げる"])
        U6(["止める（緊急停止）"])
        U7(["コントロールステータスを切り替える"])
        U8(["アラームクリア・位置リセット"])
        U9(["マニュアルで動かす<br/>（行き先、1つずつの動作）"])
        U10(["待ちの輪を見張り、<br/>立て直す・待機パネルへ逃がす"])
        U11(["AGV の様子を読む<br/>（待っているわけを含む）"])
    end

    AGVA --> U1
    AGVA --> U2
    AGVA --> U3
    DispatchingA --> U4
    DispatchingA --> U5
    DispatchingA --> U6
    DispatchingA --> U11
    Maintainer --> U6
    Maintainer --> U7
    Maintainer --> U8
    Maintainer --> U9
    Maintainer --> U11
    Timer --> U10
```

- 知らせたことは、イベント（`AgvArrived`、`CarrierLowered`、`CarrierRaised`、`AgvStopped`、`AgvResumed`、`AgvFaulted`、`AgvPositionResetCompleted`、`AgvBatteryChanged`、`ChargingPortReleased`、`AgvChargingFailed`、`ManualStepsDropped`、`AgvAutoRegistered`、`AgvReportIgnored`、`WaitCycleDetected`、`AgvEscaped`、`AgvDetoured`、`EscapeImpossible`）で、配車と組み立て（画面の知らせ）に届けます。

## ドメインモデル

```mermaid
classDiagram
    class AgvOperation {
        <<集約：AGV 1台の交通整理での扱い>>
        MotionProfile 速さ
        ControlStatus コントロールステータス
        bool 特殊消耗品受け渡しパネルを走れる
        int? 充電残量
        AgvChargingReport 充電しているかの知らせ
        PanelId? 行き先
        PlanStatus? 計画の結果
        PanelId? 逃がしている先
    }
    class AgvTravel {
        <<走行：区間と指示と位置>>
        AgvSerialNumber Id
        Pose? 位置
        CarrierState キャリア
        long 累計の走行距離
        AgvTravelStatus 状態
    }
    class TravelSection {
        <<区間：回転で区切ったまっすぐの並び>>
        PanelId[] パネル
        Pose 終わりの姿勢
    }
    class TravelCommand {
        <<前進・後退・回転・自由な回転・特殊な回転>>
    }
    class AgvCommand {
        <<AGV に渡すコマンド：番号つき>>
        long Number
    }
    class PanelReservations {
        <<全台で共有：パネルごとの予約>>
    }
    class PassingOrderGate {
        <<パネルごとの通る順番を守らせる>>
    }
    class WaitCycles {
        <<待ちの輪の見張り>>
    }
    class AgvTravelStatus {
        <<enumeration>>
        Unregistered
        ResettingPosition
        Idle
        Moving
        EmergencyStopped
        Error
    }
    class ControlStatus {
        <<enumeration>>
        Auto
        AssignmentPaused
        Manual
        Locked
        Detached
    }
    class AgvView {
        <<公開する様子>>
        AgvPosition 位置
        AgvState 状態
        BatteryLevel 充電残量
        AgvChargingStatus 充電しているか
        PanelId[] 予約しているパネル
        PanelId[] 走る予定の経路
        AgvWaiting 待っているわけ
    }

    AgvOperation "1" *-- "1" AgvTravel
    AgvOperation --> ControlStatus
    AgvTravel --> AgvTravelStatus
    AgvTravel "1" *-- "*" TravelSection : まだ渡していない区間
    AgvTravel "1" *-- "0..1" AgvCommand : 渡した区間
    AgvCommand ..> TravelCommand
    AgvTravel ..> PanelReservations : 区間を予約して渡す
    AgvTravel ..> PassingOrderGate : 自分の番か
    WaitCycles ..> AgvOperation : 待ちのグラフ
    AgvOperation ..> AgvView : 様子にする
```

## オブジェクト

AG0001 が D1 へ向かって区間を1つ走っていて、AG0002 が順番待ちをしている瞬間です（値は例）。

```mermaid
classDiagram
    direction LR

    class op1["AG0001 : AgvOperation"] {
        コントロールステータス = Auto
        充電残量 = 72
        行き先 = D1
        計画の結果 = Planned
    }
    class tr1["AG0001 : AgvTravel"] {
        位置 = P2, 90
        キャリア = Raised
        状態 = Moving
    }
    class cmd["コマンド12 : MotionCommand"] {
        前進 P3、前進 P4、回転 180
    }
    class sec["残りの区間 : TravelSection"] {
        P4 → P5 → D1
    }
    class op2["AG0002 : AgvOperation"] {
        コントロールステータス = Auto
        行き先 = ST
    }
    class tr2["AG0002 : AgvTravel"] {
        位置 = P5, 270
        状態 = Idle
    }
    class res["予約 : PanelReservations"] {
        AG0001 = P2, P3, P4
        AG0002 = P5
    }
    class view2["AG0002 の様子 : AgvView"] {
        待っているわけ = 順番待ち（AG0001 が P4）
    }

    op1 *-- tr1
    tr1 *-- cmd
    tr1 *-- sec
    op2 *-- tr2
    tr1 ..> res
    tr2 ..> res
    op2 ..> view2
```
