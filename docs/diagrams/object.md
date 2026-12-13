# オブジェクト図

初期データ（`src/FlowHub.Api/InitialData/initial-data.json`）で起動し、消耗品を1回届けているところの、ある瞬間のオブジェクトです（2026-12-06 時点の型の名前）。プロジェクトごとのオブジェクト図は、各プロジェクトの README.md にあります（一覧は [README.md](README.md#プロジェクトごとの図)）。値は例です（搬送や消耗品の ID と位置は、説明のために置いたもの）。

## マップ（公開した版1）

```mermaid
flowchart LR
    SB["SB<br/>待機"] --- P1["P1"] --- P2["P2"] --- P3["P3"] --- P4["P4"] --- SB2["SB2<br/>待機・充電ピン"]
    P1 --- P8["P8"] --- P7["P7"] --- P6["P6"] --- P5["P5"] --- P4
    P2 --- ST["ST<br/>受け渡し<br/>（ステーション ST0001）"]
    P7 --- D2["D2<br/>受け渡し<br/>（装置 BB0001）"]
    P6 --- D1["D1<br/>受け渡し<br/>（装置 AA0001）"]
```

- パネルの一辺は 1000mm、つながりの距離はどれも 1000mm、どれも一方通行ではありません。

## 起動したあとの、ある瞬間

```mermaid
classDiagram
    direction LR

    class map_v1["版1 : MapSnapshot"] {
        パネル = 13枚
        つながり = 13本
    }
    class panel_d1["D1 : Panel"] {
        種類 = Transfer
        外形 = 3050, 2900, 900×2100
    }
    class height_d1["D1 : CarrierHeightSetting"] {
        高さ = 120mm
        出どころ = AGV が測った
    }

    class agv1["AG0001 : AgvOperation"] {
        コントロールステータス = Auto
        位置 = P6, 180度
        状態 = Moving
        キャリア = Raised
        充電残量 = 82%
    }
    class agv2["AG0002 : AgvOperation"] {
        コントロールステータス = Auto
        位置 = SB, 270度
        状態 = Idle
    }
    class reservation["予約 : PanelReservations"] {
        P6, D1 = AG0001
        SB = AG0002
    }

    class transport7["7 : Transport"] {
        段階 = MovingToDestination
        割り当てた AGV = AG0001
    }
    class request7["7 の要求 : TransportRequest"] {
        要求元 = consumables
        運ぶもの = T-0101, T-0102
        搬送元 = ST（station:ST0001）
        搬送先 = D1（device:AA0001）
        キャリアの種類 = tool-carrier
        必要時刻 = 10:30
    }

    class grinderWheel["グラインダーホイール : ConsumableKindSettings"] {
        加工の種類 = drill
        運び方 = キャリア（tool-carrier、4個まで）
    }
    class dr5["DR-5 : 品種（VarietyId）"]
    class dev1["AA0001 : DeviceLayout"] {
        受け渡しパネル = D1
        ストッカー = [10]
    }
    class setting1["AA0001 の設定 : DeviceStockerSetting"] {
        DR-5 = 3
        DR-8 = 2
    }
    class st1["ST0001 : StationLayout"] {
        受け渡しパネル = ST
        扱う種類 = グラインダーホイール
    }
    class c101["T-0101 : ConsumableItem"] {
        品種 = DR-5
        状態 = 新品
        所在 = OnAgv（搬送 7）
        予約 = 届ける（AA0001）
    }
    class c201["T-0201 : ConsumableItem"] {
        品種 = DR-5
        状態 = 中古品
        所在 = InStocker（AA0001、1-3）
        予約 = 回収
    }

    map_v1 *-- panel_d1
    height_d1 --> panel_d1
    agv1 ..> reservation
    agv2 ..> reservation
    transport7 *-- request7
    transport7 --> agv1 : 割り当て（AgvSerialNumber）
    request7 --> st1 : 受け渡しパネル ST
    request7 --> dev1 : 受け渡しパネル D1
    dr5 --> grinderWheel
    dev1 *-- setting1
    setting1 --> dr5
    c101 --> dr5
    c201 --> dr5
    c101 ..> transport7 : 運ばれている
    dev1 --> panel_d1 : PanelId で指す
```

- 配車の搬送（7）は、運ぶものを中身のわからない参照（`T-0101`、`T-0102`）としてだけ持ちます。何を運んでいるかを知っているのは、消耗品の管理と搬送計画です。
- コンテキストの間は ID で指し合います（`AgvSerialNumber`、`PanelId`、`DeviceSerialNumber`）。
