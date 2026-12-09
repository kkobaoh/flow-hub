# 受け渡す相手（FlowHub.Equipment）

AGV がものを受け渡す相手（装置、ステーション、ローダー）の登録を受け持ちます。シリアルナンバーの型、装置の種類、受け渡しパネルを持ち、受け渡しパネルが装置・ステーション・ローダーの間で重ならないことを、1つのロックの中で守ります。受け渡しのやり取りのうち、通信の口（受け渡しの窓口 `TransferDesk` とポート `ITransferGateway`。許可を相手へ送り、完了を許可を出した要求元へ `TransferReported` で届ける）も受け持ちます（2026-12-09）。2026-12-08 時点のコードから描いています（窓口は図に入っていません）。

- プロジェクト：本体 `FlowHub.Equipment`、公開の型 `FlowHub.Equipment.Contracts`
- DB：スキーマ `equipment`（`devices`、`stations`、`loaders`）。装置を使っている相手（`EquipmentHolder`）は DB に残さず、使う側が起動のたびに付け直します。

## システム構成

```mermaid
flowchart LR
    Consumables["FlowHub.Consumables<br/>（装置・ステーションの窓口。<br/>構成を変えるとき、先に登録へ書く）"]
    Works["FlowHub.Works<br/>（装置を使っている相手になる、<br/>ローダーの登録）"]
    Api["FlowHub.Api<br/>（組み立て、初期データ）"]
    Others["FlowHub.ToolPlanning、FlowHub.Simulator<br/>（シリアルナンバーの型だけ）"]

    subgraph equipment["FlowHub.Equipment"]
        Contracts["FlowHub.Equipment.Contracts<br/>IEquipmentRegistry（IDeviceRegistry、IStationRegistry、<br/>ILoaderRegistry）、IEquipmentDirectory、<br/>シリアルナンバー、DeviceKind、登録、EquipmentHolder"]
        Registry["Application<br/>EquipmentRegistry、EquipmentRegistrations"]
        Repo["Infrastructure<br/>DbEquipmentRepository、EquipmentDatabase"]
        InMemory["InMemoryEquipment<br/>（DB に残さない登録）"]
    end

    Map["FlowHub.Map.Contracts<br/>（PanelId）"]
    DB[("スキーマ equipment<br/>devices、stations、loaders")]

    Consumables -->|"IDeviceRegistry、IStationRegistry、<br/>IEquipmentDirectory"| Contracts
    Works -->|"IEquipmentRegistry"| Contracts
    Api -->|"EquipmentDatabase.OpenAsync"| Repo
    Others --> Contracts
    Registry -.実装.-> Contracts
    InMemory --> Registry
    Contracts --> Map
    Registry --> Repo --> DB
```

- 登録はメモリに持ち、変えるたびに先に保存します。保存に失敗したら、メモリは変えません。
- 装置・ステーション・ローダーを使っているか（消耗品がある、ワークの設定がある、など）は、ここでは確かめません。呼ぶ側（消耗品の管理、ワークの管理）が確かめてから呼びます。ただし、使っている相手（`EquipmentHolder`）がいる装置は、消すのを断ります（`InUse`）。
- 使ってよい受け渡しパネル（公開中のマップの受け渡しパネル）は、呼ぶ側が渡します。

## ユースケース

```mermaid
flowchart LR
    ConsumablesA["消耗品の管理"]
    WorksA["ワークの管理"]
    ApiA["組み立て（起動、初期データ）"]

    subgraph equipment["FlowHub.Equipment"]
        U1(["装置を加える・変える・消す<br/>（受け渡しパネル、装置の種類）"])
        U2(["ステーションを加える・変える・消す"])
        U3(["ローダーを加える・変える・消す"])
        U4(["受け渡しパネルが重ならないか確かめる"])
        U5(["装置を使っている相手として加わる・外れる"])
        U6(["登録を読む（一覧、探す）"])
        U7(["残してある登録を読む"])
    end

    ConsumablesA --> U1
    ConsumablesA --> U2
    ConsumablesA --> U6
    WorksA --> U3
    WorksA --> U5
    WorksA --> U6
    ApiA --> U7
    U1 -.include.-> U4
    U2 -.include.-> U4
    U3 -.include.-> U4
```

- 画面から装置・ステーションを編集するときは、消耗品の管理を通ります。ローダーは、ワークの管理を通ります。

## ドメインモデル

```mermaid
classDiagram
    class SerialNumber {
        string 値
        SerialForm 形
    }
    class SerialForm {
        <<StandardSerialForm か NonStandardSerialForm>>
    }
    class StandardSerialForm {
        string 先頭の2文字
        int 通し番号
    }
    class DeviceSerialNumber
    class StationSerialNumber
    class LoaderSerialNumber
    class DeviceKind {
        string 値
        DefaultFor(装置) 既定の値
    }
    class DeviceRegistration {
        DeviceSerialNumber SerialNumber
        PanelId TransferPanel
        DeviceKind Kind
    }
    class StationRegistration {
        StationSerialNumber SerialNumber
        PanelId TransferPanel
    }
    class LoaderRegistration {
        LoaderSerialNumber SerialNumber
        PanelId TransferPanel
    }
    class EquipmentHolder {
        string 名前（例：works）
    }
    class EquipmentRegistry {
        <<集約：受け渡す相手の登録>>
        1つのロック
    }
    class EquipmentRegistrations {
        装置・ステーション・ローダー
        装置ごとの使っている相手
        IsPanelFree(パネル)
    }
    class RegistrationResult {
        <<enum>>
        Saved
        AlreadyRegistered
        NotFound
        PanelUnavailable
        InUse
    }
    class IEquipmentRepository {
        <<interface>>
    }

    DeviceSerialNumber --> SerialNumber
    StationSerialNumber --> SerialNumber
    LoaderSerialNumber --> SerialNumber
    SerialNumber --> SerialForm
    SerialForm <|-- StandardSerialForm
    DeviceKind ..> StandardSerialForm : 先頭の2文字が既定の値
    DeviceRegistration --> DeviceSerialNumber
    DeviceRegistration --> DeviceKind
    StationRegistration --> StationSerialNumber
    LoaderRegistration --> LoaderSerialNumber
    EquipmentRegistry --> EquipmentRegistrations
    EquipmentRegistrations "1" *-- "*" DeviceRegistration
    EquipmentRegistrations "1" *-- "*" StationRegistration
    EquipmentRegistrations "1" *-- "*" LoaderRegistration
    EquipmentRegistrations "1" o-- "*" EquipmentHolder : 装置ごと（DB に残さない）
    EquipmentRegistry ..> RegistrationResult : 返す
    EquipmentRegistry --> IEquipmentRepository
```

- 探した結果は、`RegisteredDevice`／`UnknownDevice`（ステーション、ローダーも同じ形）で返し、「ない」を `null` で表しません。
- 装置の種類の既定の値は、決まった形のシリアルナンバー（大文字2文字と数字4桁）なら先頭の2文字です。形が違えば既定の値はなく（`NoDefaultDeviceKind`）、種類を入れてもらいます。

## オブジェクト

装置 AA0001 にワークの設定があり、ステーション ST0001 とローダー LD0001 を登録している瞬間です（値は例）。

```mermaid
classDiagram
    direction LR

    class reg["登録 : EquipmentRegistrations"]
    class dev1["AA0001 : DeviceRegistration"] {
        受け渡しパネル = D1
        装置の種類 = AA
    }
    class holder["works : EquipmentHolder"]
    class st1["ST0001 : StationRegistration"] {
        受け渡しパネル = ST
    }
    class ld1["LD0001 : LoaderRegistration"] {
        受け渡しパネル = L1
    }

    reg o-- dev1
    reg o-- st1
    reg o-- ld1
    dev1 ..> holder : 使っている相手（消せない）
```
