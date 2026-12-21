# 受け渡す相手（FlowHub.Equipment）

AGV がものを受け渡す相手（装置、ステーション、ローダー）について、次の2つを受け持ちます。2026-12-09 時点のコードから描いています。

1. **登録**：シリアルナンバー、装置の種類、受け渡しパネルを持ちます。受け渡しパネルが装置・ステーション・ローダーの間で重ならないことを、1つのロックの中で守ります。
2. **受け渡しの窓口（通信の口）**：受け渡しの許可を相手へ送り、完了を受けて、許可を出した要求元へイベントで届けます。何を許可するかの判断と、完了で所在を変えることは、使う側（消耗品の管理、ワークの管理）が受け持ちます。

- プロジェクト：本体 `FlowHub.Equipment`、公開の型 `FlowHub.Equipment.Contracts`
- DB：スキーマ `equipment`（`devices`、`stations`、`loaders`）。装置を使っている相手（`EquipmentHolder`）、同じ種類でなければならない装置の組（`DeviceKindGroup`）、窓口が出した許可は、DB に残しません。
- 全体の話は、ここには書き写しません。コンテキストの間の依存は [AGENTS.md](../../AGENTS.md) の「プロジェクトの構成」、仕様は [docs/domain/works.md](../../docs/domain/works.md) の「シリアルナンバー（装置、ステーション、ローダー、AGV）」と [docs/domain/traffic.md](../../docs/domain/traffic.md) の「受け渡しの手順」、全体の図は [docs/diagrams/](../../docs/diagrams/README.md) にあります。

## システム構成

```mermaid
flowchart LR
    Consumables["FlowHub.Consumables<br/>（装置・ステーションの窓口。<br/>構成を変えるとき、先に登録へ書く。<br/>消耗品の受け渡しの許可を出す）"]
    Works["FlowHub.Works<br/>（装置を使っている相手になる、<br/>ローダーの登録、装置の種類の組、<br/>ワークの受け渡しの許可を出す）"]
    Api["FlowHub.Api<br/>（組み立て、初期データ、<br/>ITransferGateway の実装を渡す）"]
    Others["FlowHub.WorkPlanning、FlowHub.ToolPlanning、<br/>FlowHub.Simulator<br/>（登録を読む、シリアルナンバーの型）"]
    Partner["受け渡しの相手<br/>（装置、ステーション、ローダー。<br/>今はシミュレーターと仮の相手）"]

    subgraph equipment["FlowHub.Equipment"]
        Contracts["FlowHub.Equipment.Contracts<br/>IEquipmentRegistry（IDeviceRegistry、IStationRegistry、<br/>ILoaderRegistry）、IEquipmentDirectory、<br/>ITransferDesk、ITransferGateway、TransferReported、<br/>シリアルナンバー、DeviceKind、登録、EquipmentHolder、<br/>DeviceKindGroup、TransferPartner、TransferPartnerReference"]
        Registry["Application<br/>EquipmentRegistry、PartnerKind"]
        Rules["Domain<br/>EquipmentRegistrations<br/>（登録のまとまりと、純粋な決まり）"]
        Desk["Application<br/>TransferDesk、EquipmentSubscriptions"]
        Repo["Infrastructure<br/>DbEquipmentRepository、EquipmentDatabase"]
        InMemory["InMemoryEquipment<br/>（DB に残さない登録と、窓口を作る）"]
    end

    Map["FlowHub.Map.Contracts<br/>（PanelId）"]
    Dispatching["FlowHub.Dispatching.Contracts<br/>（TransportId、TransferSide、TransportCanceled、<br/>ITransportEndpoints）"]
    BB["FlowHub.BuildingBlocks<br/>（IEventPublisher、IEventSubscriber）"]
    DB[("スキーマ equipment<br/>devices、stations、loaders")]

    Consumables -->|"IDeviceRegistry、IStationRegistry、<br/>IEquipmentDirectory、ITransferDesk"| Contracts
    Works -->|"IEquipmentRegistry、ITransferDesk"| Contracts
    Api -->|"EquipmentDatabase.OpenAsync、<br/>InMemoryEquipment.CreateTransferDesk"| Repo
    Others --> Contracts
    Registry -.実装.-> Contracts
    Desk -.実装.-> Contracts
    InMemory --> Registry
    Registry --> Rules
    InMemory --> Desk
    Contracts --> Map
    Contracts --> Dispatching
    Registry --> Repo --> DB
    Desk -->|"ITransferGateway（許可を送る）"| Partner
    Partner -.完了を知らせる（ITransferDesk）.-> Desk
    Desk --> BB
    Dispatching -.イベント（TransportCanceled）.-> Desk
    Contracts -.イベント（TransferReported）.-> Consumables
    Contracts -.イベント（TransferReported）.-> Works
```

- 登録はメモリに持ち、変えるたびに先に保存します。保存に失敗したら、メモリは変えません。
- 装置・ステーション・ローダーを使っているか（消耗品がある、ワークの設定がある、など）は、ここでは確かめません。呼ぶ側（消耗品の管理、ワークの管理）が確かめてから呼びます。ただし、使っている相手（`EquipmentHolder`）がいる装置は、消すのを断ります（`InUse`）。装置の種類を変えると、同じ種類でなければならない組（`DeviceKindGroup`）でずれるときも、断ります（`KindConflict`）。
- 配車にある、まだ終わっていない搬送が、その相手を搬送元か搬送先にしているあいだは、受け渡しパネルを変えるのを断ります（`TransferInProgress`。2026-12-17）。登録は、配車の `ITransportEndpoints` に聞きます（ロックを取る順番は Equipment → 配車）。組み立ては、配車を作る前に登録を開くので、あとでつなぐ形（`LateTransportEndpoints`）を渡します。配車とつながない開き方（`EquipmentDatabase.OpenAsync` の引数なし、`InMemoryEquipment.Create()`）は、搬送がないものとして扱います（初期データの投入、テストの下ごしらえ）。
- 使ってよい受け渡しパネル（公開中のマップの受け渡しパネル）は、呼ぶ側が渡します。
- 窓口のポート `ITransferGateway` の実装は、Equipment は持ちません。組み立て（`FlowHub.Api`）が渡します（今はシミュレーターと、ワークの仮の相手）。相手との通信の形は、まだ決まっていません（[docs/open-issues.md](../../docs/open-issues.md)）。

### 公開しているもの（Contracts）

| 種類 | 型 | 中身 |
|---|---|---|
| 窓口（登録） | `IDeviceRegistry`、`IStationRegistry`、`ILoaderRegistry`、まとめた `IEquipmentRegistry` | 加える・変える・消す。装置は、使っている相手として加わる・外れる（`HoldAsync`、`ReleaseAsync`）、装置の種類の組を置き換える（`SetKindGroupsAsync`）、種類がずれる組を読む（`KindConflicts`） |
| 窓口（読むだけ） | `IDeviceDirectory`、`IStationDirectory`、`ILoaderDirectory`、まとめた `IEquipmentDirectory` | 一覧と、探す |
| 窓口（受け渡し） | `ITransferDesk` | 許可を出す（`GrantAsync`）、完了を受ける（`ReportTransferCompletedAsync`） |
| ポート | `ITransferGateway` | 相手へ許可を送る（`GrantTransferAsync`） |
| イベント | `TransferReported` | 受け渡しの完了が届いた（許可を出した要求元、相手、向き、出し入れしたもの） |
| 値の型 | `SerialNumber`、`DeviceSerialNumber`、`StationSerialNumber`、`LoaderSerialNumber`、`DeviceKind`、`EquipmentHolder` | 作るときに検証します（空は断る） |
| 登録の形 | `DeviceRegistration`、`StationRegistration`、`LoaderRegistration`、`DeviceKindGroup` | |
| 受け渡しの形 | `TransferPartner`（装置、ステーション、ローダー）、`TransferContents`、`TransferredItems` | 中身の型は、使う側が継いで決めます |
| 結果 | `RegistrationResult`（`Saved`、`AlreadyRegistered`、`NotFound`、`PanelUnavailable`、`InUse`、`KindConflict`、`TransferInProgress`）、`TransferReportResult`（`Delivered`、`Redelivered`、`NotGranted`）、`DeviceLookup`・`StationLookup`・`LoaderLookup` | 業務上の断りは、結果の型で返します |
| 文字列の約束事 | `TransferPartnerReference` | 配車に渡す「受け渡しの相手」の参照（`device:…`、`station:…`、`loader:…`）の書き方と読み方。ここにだけ置きます。シリアルナンバーからも、受け渡しの相手（`TransferPartner`）からも作れ（`Of`）、相手として読み戻せます（`TryParse`） |

購読するイベントは、配車の `TransportCanceled` だけです（`Application/Subscriptions.cs` に明示）。

## ユースケース

```mermaid
flowchart LR
    ConsumablesA["消耗品の管理"]
    WorksA["ワークの管理"]
    ApiA["組み立て（起動、初期データ）"]
    PartnerA["受け渡しの相手<br/>（装置、ステーション、ローダー）"]
    DispatchingA["配車（イベント）"]

    subgraph equipment["FlowHub.Equipment"]
        U1(["装置を加える・変える・消す<br/>（受け渡しパネル、装置の種類）"])
        U2(["ステーションを加える・変える・消す"])
        U3(["ローダーを加える・変える・消す"])
        U4(["受け渡しパネルが重ならないか確かめる"])
        U5(["装置を使っている相手として加わる・外れる"])
        U6(["登録を読む（一覧、探す）"])
        U7(["残してある登録を読む"])
        U8(["同じ種類でなければならない<br/>装置の組を置き換える"])
        U9(["装置の種類が組の中でずれないか確かめる"])
        U10(["受け渡しの許可を相手へ送る"])
        U11(["受け渡しの完了を受けて、<br/>許可を出した要求元へ届ける"])
        U12(["取りやめた搬送の許可を忘れる"])
    end

    ConsumablesA --> U1
    ConsumablesA --> U2
    ConsumablesA --> U6
    ConsumablesA --> U10
    WorksA --> U3
    WorksA --> U5
    WorksA --> U6
    WorksA --> U8
    WorksA --> U10
    ApiA --> U7
    PartnerA --> U11
    DispatchingA --> U12
    U1 -.include.-> U4
    U2 -.include.-> U4
    U3 -.include.-> U4
    U1 -.include.-> U9
```

- 画面から装置・ステーションを編集するときは、消耗品の管理を通ります。ローダーは、ワークの管理を通ります。
- 受け渡しパネルは、変えるときだけ確かめます（変えなければ、使えるパネルの一覧になくても、ほかの項目を変えられます）。
- 窓口は、許可を覚えてから送ります。送れなかったら、例外をそのまま伝え、覚えた許可は残します（送り直しません）。あとで完了が届けば、そのまま届けます。
- 同じ完了がもう一度届いたら、許可を出した要求元へ届け直します（`Redelivered`。届け先の消耗品の管理・ワークの管理が、搬送と向きで重なりを捨てるので、済んだものには何も起きません。所在を残せずに戻したものは、はじめから扱われます。2026-12-11 に決定）。届けた完了は 1000 件まで覚えます。許可していない完了は、届けません（`NotGranted`）。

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
    class DeviceKindGroup {
        string 組の名前
        DeviceSerialNumber[] 装置
    }
    class EquipmentRegistry {
        <<集約：受け渡す相手の登録>>
        1つのロック
    }
    class EquipmentRegistrations {
        装置・ステーション・ローダー
        装置ごとの使っている相手
        使っている相手ごとの装置の種類の組
        IsPanelFree(パネル)
        KindConflicts(装置、種類)
    }
    class PartnerKind {
        <<種類ごとの違い：装置・ステーション・ローダー>>
        並びの読み書き
        シリアルナンバー、受け渡しパネル
        残し方（保存、削除）
        ConflictsOnUpdate（装置だけ：種類の組がずれる）
        InUse（装置だけ：使っている相手がいる）
    }
    class RegistrationResult {
        <<enumeration>>
        Saved
        AlreadyRegistered
        NotFound
        PanelUnavailable
        InUse
        KindConflict
        TransferInProgress
    }
    class IEquipmentRepository {
        <<interface>>
    }
    class TransferDesk {
        <<受け渡しの窓口>>
        出した許可（搬送と向きごと）
        届けた完了（搬送と向きごと）
        GrantAsync(要求元、相手、搬送、向き、中身)
        ReportTransferCompletedAsync(搬送、向き、出し入れしたもの)
    }
    class TransferPartner {
        <<装置・ステーション・ローダー>>
    }
    class ITransferGateway {
        <<interface>>
        GrantTransferAsync(相手、搬送、向き、中身)
    }
    class TransferReported {
        <<イベント>>
        TransportId 搬送
        string 要求元
        TransferPartner 相手
        TransferSide 向き
        TransferredItems 出し入れしたもの
    }
    class TransferReportResult {
        <<enumeration>>
        Delivered
        Redelivered
        NotGranted
    }
    class TransferPartnerReference {
        <<配車に渡す参照の書き方>>
        Of(シリアルナンバー)
        Of(受け渡しの相手)
        TryParse(参照)
        TryParseDevice(参照)
        DisplayName(参照)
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
    EquipmentRegistrations "1" o-- "*" DeviceKindGroup : 使っている相手ごと（DB に残さない）
    DeviceKindGroup --> DeviceSerialNumber
    EquipmentRegistry ..> RegistrationResult : 返す
    EquipmentRegistry --> IEquipmentRepository
    EquipmentRegistry "1" *-- "3" PartnerKind : 加える・変える・消すの流れは共通
    TransferDesk --> ITransferGateway : 許可を送る
    TransferDesk ..> TransferReported : 公開する
    TransferDesk ..> TransferReportResult : 返す
    TransferDesk --> TransferPartner
    TransferReported --> TransferPartner
    TransferPartnerReference ..> DeviceSerialNumber
```

- 探した結果は、`RegisteredDevice`／`UnknownDevice`（ステーション、ローダーも同じ形）で返し、「ない」を `null` で表しません。
- 装置の種類の既定の値は、決まった形のシリアルナンバー（大文字2文字と数字4桁）なら先頭の2文字です。形が違えば既定の値はなく（`NoDefaultDeviceKind`）、種類を入れてもらいます。
- 装置の種類の組（`DeviceKindGroup`）は、使っている相手（ワークの管理）が、起動のたびと変えるたびに、まるごと置き換えます（例：レシピの1つの工程に並んだ装置）。

### ロックと後始末

- **登録（`EquipmentRegistry`）**：書き換えは、1つの `SemaphoreSlim` を取る `ChangeAsync` だけを通ります。ロックの中で、今の登録（`EquipmentRegistrations`。変えられないまとまり）から次の登録を作り、DB に保存できたときだけ、まとまりごと入れ替えます。読む側はロックを取らず、入れ替わったまとまりをそのまま読みます。
- 装置・ステーション・ローダーを1つの集約にしているので、受け渡しパネルの重なりを、1つのロックの中で確かめられます。
- 加える・変える・消すの流れ（ある・ないの確かめ → 受け渡しパネルの確かめ → 種類ごとの断る決まり → 保存 → 入れ替え）は、3種類で1つの汎用のメソッドにまとめています。種類ごとに違うところ（どの並びか、シリアルナンバーと受け渡しパネルの読み方、保存のしかた、装置だけにある「種類の組がずれる」「使っている相手がいる」の断り）は、`PartnerKind` に持たせます。相手の種類や共通の項目を足すときは、`PartnerKind` を1つ足すか、共通の流れを1か所直します。
- DB の行（`DeviceRow`、`StationRow`、`LoaderRow`）も、共通の項目（シリアルナンバー、受け渡しパネル）を `IPartnerRow` にそろえ、加える・書き換える・消すを1つずつの汎用のメソッドにしています。
- **窓口（`TransferDesk`）**：ロックの中では、出した許可（`_granted`）と届けた完了（`_reported`）を書き換えるだけです。届けた完了は、決めた件数（既定 1000 件）まで覚え、古いものから忘れます（忘れた受け渡しの完了がまた届いたら、許可していない完了と同じに扱います）。許可を出し直した受け渡しは、届けた完了の覚えと一緒に、届けた順の並び（`_reportedOrder`）からも外すので、古い並びが新しい覚えを先に消すことはありません（RX-23）。相手との通信（`ITransferGateway`）と、イベントの公開は、ロックを外してから行います。
- 窓口の許可は、搬送と向き（積む、降ろす）の組で覚えます。1つの搬送に、積むと降ろすの2回の受け渡しがあるためです。
- 再起動すると、窓口の許可はなくなります（搬送もメモリーにだけあるので、使う側が起動のときに扱います）。使っている相手と装置の種類の組は、使う側が起動のたびに付け直します。
- タイマーは持ちません（受け渡しが終わらないと知らせるのは、配車です）。

### DB

| テーブル | 中身 |
|---|---|
| `devices` | 装置のシリアルナンバー（キー）、受け渡しパネル、装置の種類 |
| `stations` | ステーションのシリアルナンバー（キー）、受け渡しパネル |
| `loaders` | ローダーのシリアルナンバー（キー）、受け渡しパネル |

- 入り口は `EquipmentDatabase.OpenAsync`（`Infrastructure`）です。DB を使える状態にしてから、残してある登録を読みます。
- DB を使わない登録と、窓口は、`InMemoryEquipment`（本体の直下）で作ります。窓口は、DB を使う組み立てでも `InMemoryEquipment.CreateTransferDesk` で作ります。
- マイグレーションは `Infrastructure/Migrations` にあります（作り方は [AGENTS.md](../../AGENTS.md)）。

## オブジェクト

装置 AA0001 にワークの設定があり、ステーション ST0001 とローダー LD0001 を登録しています。搬送 #12 の降ろしの許可を AA0001 へ出して、完了を待っている瞬間です（値は例）。

```mermaid
classDiagram
    direction LR

    class reg["登録 : EquipmentRegistrations"]
    class dev1["AA0001 : DeviceRegistration"] {
        受け渡しパネル = D1
        装置の種類 = AA
    }
    class dev2["AA0002 : DeviceRegistration"] {
        受け渡しパネル = D2
        装置の種類 = AA
    }
    class holder["works : EquipmentHolder"]
    class kg1["レシピ R1 の工程2 : DeviceKindGroup"] {
        装置 = AA0001、AA0002
    }
    class st1["ST0001 : StationRegistration"] {
        受け渡しパネル = ST
    }
    class ld1["LD0001 : LoaderRegistration"] {
        受け渡しパネル = L1
    }
    class desk["窓口 : TransferDesk"]
    class grant["出した許可"] {
        搬送 = 12
        向き = Unload
        要求元 = works
    }
    class partner["AA0001 : DeviceTransferPartner"]

    reg o-- dev1
    reg o-- dev2
    reg o-- st1
    reg o-- ld1
    dev1 ..> holder : 使っている相手（消せない）
    holder ..> kg1 : 同じ種類でなければならない組
    kg1 ..> dev1
    kg1 ..> dev2
    desk o-- grant
    grant --> partner
```

- AA0001 の装置の種類だけを変えようとすると、組の中で AA0002 とずれるので、断ります（`KindConflict`）。
- AA0001 から完了が届くと、窓口は許可を消して、`TransferReported` を要求元 works へ届けます。配車に渡す参照は `device:AA0001` です（`TransferPartnerReference`）。

## テスト

テストは `tests/FlowHub.Equipment.Tests` にあります。流し方は、次のとおりです。

```powershell
dotnet test --project tests/FlowHub.Equipment.Tests
```

| ファイル | 確かめること |
|---|---|
| `SerialNumberTests`、`DeviceSerialNumberTests`、`StationSerialNumberTests`、`LoaderSerialNumberTests`、`DeviceKindTests` | 値の型の検証と、シリアルナンバーの形 |
| `DeviceRegistryTests`、`StationRegistryTests`、`LoaderRegistryTests` | 加える・変える・消す、受け渡しパネルの重なり（DB に残さない登録を使う） |
| `DeviceHoldTests` | 使っている相手がいる装置は消せない |
| `TransferDeskTests` | 窓口（許可を覚えて送る、完了を届ける、重なった完了、送れなかったとき、取りやめ） |
| `TransferPartnerReferenceTests` | 配車に渡す参照の書き方と読み方 |
| `EquipmentDatabaseTests` | DB に残す登録（メモリ上の SQLite） |

- 登録のテストは `InMemoryEquipment.Create()` で作り、偽物を使いません。窓口のテストは、`ITransferGateway` と `IEventPublisher` の偽物を使います。
- 装置の種類の組（`KindConflict`）は、使う側のテスト（`tests/FlowHub.Works.Tests`、`tests/FlowHub.Consumables.Tests`）で確かめています。
- PostgreSQL での確かめは `tests/FlowHub.IntegrationTests` です。
