# ドメインモデル図（全体の概要）

コンテキストごとの主な集約と、コンテキストの間のつながりです。2026-12-06 時点のコードから描いています（Equipment と Works は 2026-12-08 時点）。コンテキストの中のくわしい型は、各プロジェクトの README.md のドメインモデル図にあります（一覧は [README.md](README.md#プロジェクトごとの図)）。

- `<<集約>>` は、1つのロックや1つの保存の単位でまとめて持つものです。
- コンテキストの間では、ID（`AgvSerialNumber`、`PanelId`、`DeviceSerialNumber`、`TransportId` など）だけで指し合います。相手の内部の型は持ちません。
- ID の型は、その概念を持つコンテキストの Contracts に置きます（`PanelId` はマップ、`AgvSerialNumber` は交通整理、`TransportId` は配車、`DeviceSerialNumber`・`StationSerialNumber`・`LoaderSerialNumber` は Equipment、`ConsumableId` は消耗品の管理、`WorkId` はワークの管理）。

## コンテキストの間のつながり

```mermaid
classDiagram
    namespace Map {
        class MapSnapshot {
            <<集約：公開した版>>
        }
        class Panel {
            PanelId Id
            PanelType 種類
        }
    }
    namespace Traffic {
        class AgvOperation {
            <<集約：AGV 1台>>
            AgvSerialNumber Id
            位置（PanelId と向き）
            ControlStatus
        }
        class PanelReservations {
            <<全台で共有>>
            PanelId → AgvSerialNumber
        }
    }
    namespace Dispatching {
        class Transport {
            <<搬送>>
            TransportId Id
            運ぶものの参照（中身は知らない）
            搬送元・搬送先（PanelId と相手の参照）
            AgvSerialNumber? 割り当てた AGV
        }
        class AgvDispatch {
            AgvSerialNumber Id
            CarrierTypeId キャリアの種類
            充電の様子
        }
    }
    namespace Equipment {
        class EquipmentRegistry {
            <<集約：受け渡す相手の登録>>
            受け渡しパネルが重ならない
        }
        class DeviceRegistration {
            DeviceSerialNumber SerialNumber
            PanelId TransferPanel
            DeviceKind Kind
            使っている相手（DB に残さない）
        }
        class StationRegistration {
            StationSerialNumber SerialNumber
            PanelId TransferPanel
        }
        class LoaderRegistration {
            LoaderSerialNumber SerialNumber
            PanelId TransferPanel
        }
    }
    namespace Consumables {
        class ConsumableLedger {
            <<集約：消耗品の台帳>>
        }
        class ConsumableItem {
            ConsumableId Id
            品種・新品／中古品・所在
        }
        class ConsumablesCatalog {
            <<集約：構成>>
            装置（DeviceSerialNumber、受け渡しパネル PanelId）
            ステーション（StationSerialNumber、受け渡しパネル PanelId）
            消耗品の種類・品種・プレートの種類
        }
    }
    namespace ToolPlanning {
        class TripBook {
            <<頼んだ搬送>>
            TransportId → 往復の中身
        }
    }
    namespace Works {
        class WorkSettings {
            <<集約：ワークの設定>>
            サイズ・フレームの種類
        }
        class DeviceWorkSetting {
            DeviceSerialNumber 装置
            受け取る形・出す形・持てる数
        }
        class LoaderWorkSetting {
            入庫する形・出庫する形・置ける数
        }
        class Recipe {
            RecipeId Id
            工程（DeviceSerialNumber とデバイスデータの名前）
        }
        class WorkLedger {
            <<集約：ワークの記録>>
        }
        class WorkRecord {
            WorkId Id
            WorkEntrySource EntrySource（入庫したローダーか、上位が知らせた装置）
            進み具合（指定を待つ／写したレシピ・サイズ・優先度）
        }
    }
    namespace Identity {
        class User {
            UserId Id
        }
        class Role {
            パーミッション
        }
    }
    namespace Notifications {
        class Notice {
            番号・題・見せる人
        }
    }

    MapSnapshot "1" *-- "*" Panel
    AgvOperation ..> Panel : PanelId
    PanelReservations ..> Panel : PanelId
    PanelReservations ..> AgvOperation : AgvSerialNumber
    AgvDispatch ..> AgvOperation : 同じ AgvSerialNumber
    Transport ..> AgvDispatch : AgvSerialNumber
    Transport ..> Panel : 受け渡しパネル
    ConsumableLedger "1" *-- "*" ConsumableItem
    ConsumableItem ..> Transport : 運ばれているとき TransportId
    ConsumablesCatalog ..> Panel : 受け渡しパネル
    EquipmentRegistry "1" *-- "*" DeviceRegistration
    EquipmentRegistry "1" *-- "*" StationRegistration
    EquipmentRegistry "1" *-- "*" LoaderRegistration
    DeviceRegistration ..> Panel : TransferPanel
    StationRegistration ..> Panel : TransferPanel
    LoaderRegistration ..> Panel : TransferPanel
    ConsumablesCatalog ..> DeviceRegistration : DeviceSerialNumber
    ConsumablesCatalog ..> StationRegistration : StationSerialNumber
    WorkSettings "1" *-- "*" DeviceWorkSetting
    WorkSettings "1" *-- "*" LoaderWorkSetting
    WorkSettings "1" *-- "*" Recipe
    DeviceWorkSetting ..> DeviceRegistration : DeviceSerialNumber（使っている相手になる）
    LoaderWorkSetting ..> LoaderRegistration : LoaderSerialNumber
    Recipe ..> DeviceRegistration : 工程の DeviceSerialNumber
    WorkLedger "1" *-- "*" WorkRecord
    WorkRecord ..> LoaderRegistration : EntrySource（入庫したローダー）
    WorkRecord ..> DeviceRegistration : EntrySource（上位が知らせた装置）
    WorkRecord ..> Recipe : 指定のときに写す
    TripBook ..> Transport : TransportId
    TripBook ..> ConsumableItem : ConsumableId
    User "*" --> "1" Role
```

- 配車は、運ぶもの（消耗品）を知りません。何を運んでいるかを知っているのは、消耗品の管理と搬送計画です。
- 受け渡す相手（装置、ステーション、ローダー）の登録と受け渡しパネルは Equipment が持ち、消耗品の管理とワークの管理は、シリアルナンバーで指します。ワークの搬送（ワークの搬送計画）は、これからです。
- ルーティングと全台の経路の計画は、状態を持たない計算なので、ここには出しません（入力の形は、それぞれのプロジェクトの図にあります）。

## プロジェクトごとのドメインモデル

| コンテキスト | 図 |
|---|---|
| マップ | [src/FlowHub.Map/README.md](../../src/FlowHub.Map/README.md#ドメインモデル) |
| ルーティング | [src/FlowHub.Routing/README.md](../../src/FlowHub.Routing/README.md#ドメインモデル) |
| 全台の経路の計画 | [src/FlowHub.PathPlanning/README.md](../../src/FlowHub.PathPlanning/README.md#ドメインモデル) |
| 交通整理 | [src/FlowHub.Traffic/README.md](../../src/FlowHub.Traffic/README.md#ドメインモデル) |
| 配車 | [src/FlowHub.Dispatching/README.md](../../src/FlowHub.Dispatching/README.md#ドメインモデル) |
| 受け渡す相手 | [src/FlowHub.Equipment/README.md](../../src/FlowHub.Equipment/README.md#ドメインモデル) |
| 消耗品の管理 | [src/FlowHub.Consumables/README.md](../../src/FlowHub.Consumables/README.md#ドメインモデル) |
| 消耗品の搬送計画 | [src/FlowHub.ToolPlanning/README.md](../../src/FlowHub.ToolPlanning/README.md#ドメインモデル) |
| ワークの管理 | [src/FlowHub.Works/README.md](../../src/FlowHub.Works/README.md#ドメインモデル) |
| 利用者とロール | [src/FlowHub.Identity/README.md](../../src/FlowHub.Identity/README.md#ドメインモデル) |
| 画面のメッセージ | [src/FlowHub.Notifications/README.md](../../src/FlowHub.Notifications/README.md#ドメインモデル) |
