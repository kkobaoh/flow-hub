# ドメインモデル図

コンテキストごとの、主な概念（集約・エンティティ・値）と、そのつながりです。2026-11-30 時点のコードから描いています。メソッドと細かい項目は省いています。

- `<<集約>>` は、1つのロックや1つの保存の単位でまとめて持つものです。
- コンテキストの間では、ID（`AgvId`、`PanelId`、`DeviceId` など）だけで指し合います。相手の内部の型は持ちません。

## マップ（FlowHub.Map）

```mermaid
classDiagram
    class MapSnapshot {
        <<集約：公開した版>>
        版の番号
    }
    class Panel {
        PanelId Id
        PanelType 種類
        bool 充電ピン
        Heading? キャリアを下ろす角度
    }
    class Connection {
        PanelId From
        PanelId To
        int 距離mm
        Heading 向き
        bool 一方通行
    }
    class MapDrawing {
        int パネルの一辺mm
    }
    class PanelPlacement {
        GridPosition 格子の位置
        CrossOffset 十字のずれ
        Outline? 装置・ステーションの外形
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
        出どころ（AGV が測った／手入力）
        設定した日時
    }

    MapSnapshot "1" *-- "*" Panel
    MapSnapshot "1" *-- "*" Connection
    MapSnapshot "1" *-- "0..1" MapDrawing
    MapDrawing "1" *-- "*" PanelPlacement : パネルごと
    Panel --> PanelType
    MapDraft ..> MapSnapshot : 公開するとき検証して作る
    CarrierHeightSetting --> Panel : 受け渡しパネルごと（版とは別）
```

## 交通整理（FlowHub.Traffic）

```mermaid
classDiagram
    class AgvEntry {
        <<集約：AGV>>
        AgvId Id
        ControlStatus コントロールステータス
        MotionProfile 速さ
        bool 特殊消耗品受け渡しパネルを走れる
        int? 充電残量
    }
    class AgvTravel {
        Pose? 位置
        AgvTravelStatus 状態
        CarrierState キャリア
        経路の残り
        コマンドの番号
    }
    class PanelReservations {
        <<集約：パネルの予約>>
        パネル → 予約している AGV
    }
    class ControlStatus {
        <<enumeration>>
        Auto オート
        AssignmentPaused 割り当て停止
        Manual マニュアル
        Locked ロック
        Detached 切り離し
    }
    class AgvCommand {
        <<AGV へ渡すコマンド>>
        番号
    }
    class AgvLink {
        <<公開の入り口：外部との窓口に見せる>>
    }

    AgvEntry "1" *-- "1" AgvTravel
    AgvEntry --> ControlStatus
    AgvTravel "1" --> "*" AgvCommand : 取りに来るまでためる
    AgvTravel ..> PanelReservations : 走る前にパネルを予約する
    AgvLink ..> AgvEntry : コマンド・位置・通知を写す
```

## 配車（FlowHub.Dispatching）

```mermaid
classDiagram
    class Transport {
        <<集約：搬送>>
        TransportId Id
        TransportStage 段階
        AgvId? 割り当てた AGV
        中断した段階
    }
    class TransportRequest {
        要求元
        運ぶものの参照（中身は知らない）
        搬送元・搬送先（TransferPoint）
        必要なキャリアの種類
        必要時刻
    }
    class TransportQueue {
        <<必要時刻の順>>
    }
    class TransportStage {
        <<enumeration>>
        Waiting 待ち
        MovingToSource
        LoweringAtSource / TransferringAtSource / RaisingAtSource
        MovingToDestination
        LoweringAtDestination / TransferringAtDestination / RaisingAtDestination
        Completed / Interrupted / Canceled
    }
    class AgvCharging {
        <<AGV ごとの充電の判断>>
        ChargingPolicy 充電に向かう残量・戻す残量
        ChargingState
    }
    class OperationState {
        <<運転状態>>
        スタート / 停止
    }

    TransportQueue "1" o-- "*" Transport
    Transport "1" *-- "1" TransportRequest
    Transport --> TransportStage
    Transport ..> AgvCharging : 割り当てのとき残量を見る
```

## 消耗品の管理（FlowHub.Consumables）と消耗品の搬送計画（FlowHub.ToolPlanning）

```mermaid
classDiagram
    class Consumable {
        <<消耗品の記録>>
        ConsumableId Id
        VarietyId? 品種
        ConsumableCondition 新品／中古品
        ConsumableLocation 所在
        要確認のわけ
    }
    class ConsumableLocation {
        <<所在>>
        AtStation ステーション
        OnAgv AGV の上（搬送）
        AtTransferUnit 受け渡し部
        InStocker ストッカーのスロット
        InProcessing 加工部
        UnknownLocation 所在不明
    }
    class ProcessTypeSettings {
        <<加工の種類>>
        キャリアの種類
        キャリアに入る個数
    }
    class Variety {
        <<品種>>
        VarietyId
    }
    class ExpectedArrival {
        <<入庫の予定>>
        ConsumableId → 品種
    }
    class DeviceLayout {
        <<装置>>
        DeviceId
        受け渡しパネル（PanelId）
        ストッカーごとのスロットの数
    }
    class StockerSetting {
        <<ストッカーの設定>>
        品種 → 個数
    }
    class StationLayout {
        <<ステーション（1台だけ）>>
        StationId
        受け渡しパネル（PanelId）
    }
    class Reservation {
        <<予約と指名>>
        届ける予約（→ 装置）
        回収の予約
        指名（→ 装置）
        出庫の頼み
    }
    class Trip {
        <<ToolPlanning：1往復>>
        届ける／回収する
        装置
        運ぶ消耗品
        必要時刻
    }

    Variety "*" --> "1" ProcessTypeSettings
    Consumable --> Variety
    Consumable --> ConsumableLocation
    ExpectedArrival --> Variety
    DeviceLayout "1" *-- "0..1" StockerSetting
    StockerSetting --> Variety
    Consumable "1" -- "0..1" Reservation
    Trip ..> Consumable : 不足と回収から作る
    Trip ..> DeviceLayout
```

- 消耗品の管理は、消耗品・装置・ステーション・設定を1つの窓口（`ConsumablesService`）の中にまとめて持ちます（同じロックで、不足と回収を判断するため）。
- 搬送計画（ToolPlanning）は、不足と回収から 1往復（`Trip`）を決め、配車に搬送を頼みます。配車は、運ぶものを知りません。

## 画面のメッセージ（FlowHub.Notifications）と利用者（FlowHub.Identity）

```mermaid
classDiagram
    class Notice {
        <<メッセージ>>
        番号
        題名
        中身
        日時
    }
    class User {
        <<利用者>>
        UserId
        ロール
        パスワードの変更が要るか
        ロックされている期限
    }
    class Role {
        <<ロール>>
        名前
        固定か（管理者）
        デフォルトか
        操作がないままログインしておける時間
    }
    class Permission {
        <<enumeration：パーミッション>>
        画面ごとの見る・操作する
        運転・搬送の取りやめ
        AGV の操作・マニュアル
        在庫の手入力
        マップの編集・検証・公開
        AGV と構成の登録
        ユーザーとロールの管理
    }

    User "*" --> "1" Role
    Role "1" --> "*" Permission
```
