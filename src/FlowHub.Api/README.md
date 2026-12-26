# 組み立て（FlowHub.Api）

各コンテキストを組み立てて起動し、画面の HTTP の窓口と、画面とつなぐハブ（SignalR）を開くエントリーポイントです。イベントを文にしてログと画面で知らせる購読者、初期データ、設定、画面へ送る様子の形も受け持ちます。業務の判断はしません。2026-12-16 時点のコードから描いています。

- プロジェクト：`FlowHub.Api`（すべてのプロジェクトを参照する。ほかのプロジェクトからは参照されない）
- DB：どのサーバーが主かの1行だけを持ちます（スキーマ `server`。PostgreSQL のときだけ）。各コンテキストの DB を、設定（`Database`）で PostgreSQL（スキーマを分ける）か SQLite（コンテキストごとのファイル）にして開きます。
- コンテキストの間の依存の向きと、全体の構成は、[AGENTS.md](../../AGENTS.md) の「プロジェクトの構成」と [docs/diagrams/](../../docs/diagrams/README.md) にあります。ここには、このプロジェクトの中身だけを書きます。

## システム構成

```mermaid
flowchart TB
    Browser["画面（ブラウザー）"]
    AGV["AGV"]
    Host["上位システム<br/>（上位と連携するモードのときと、<br/>インテグレーテッドで上位とつなぐとき）"]

    subgraph api["FlowHub.Api"]
        Program["Program.cs"]
        Primary["Redundancy/<br/>PrimaryHosting・PrimaryServer・PrimaryFence・<br/>ServingGate・StandbyServer"]
        System["FlowHubSystem<br/>（組み立て、後始末、画面へ送る様子を読む）"]
        Endpoints["HTTP の窓口<br/>System・Transport・AgvOperation・AgvRegistration・<br/>Fleet・Consumable・Container・MapDraft・Configuration・<br/>Work・WorkSettings・UserLogin・Setup"]
        Hub["ScreenHub・ScreenFeed・ScreenTopics・ScreenAccess<br/>（様子の種類の一覧を回し、パーミッションで絞って SignalR で送る）"]
        Subs["ApiSubscriptions（登録）・Subscribers/（購読者）<br/>（イベントを文にして、ログと画面で知らせる）"]
        Settings["FlowHubSettings・TimeoutSetting・HostLinkModeSetting・WorkHostSetting・<br/>HostConnectionSetting・PlanningParts・WorkHostLinkPart・<br/>ConsumableHostLinkPart・HostReporting・<br/>DispatchingOperationSwitch・Databases・InitialDataSeeder"]
        Helpers["FleetCatalog・MapPublisher・HistoryPurger・<br/>GatewayAlerts・AfterWorkFailures"]
        Stand["外の相手の組（IExternalPartners）<br/>今は仮の相手の組 SimulatedPartners：<br/>WorkEquipmentSimulator・TransferGatewayRouter・<br/>ConsumablesSimulationTarget"]
    end

    Contexts["Map・Routing・PathPlanning・Traffic・Dispatching・<br/>Equipment・Consumables・ToolPlanning・Works・WorkPlanning・HostLink・<br/>Identity・Notifications・BuildingBlocks"]
    Gateway["FlowHub.Gateway<br/>（AGV との通信の窓口、上位システムとの通信の窓口と、<br/>上位へ報告を送る本物のポート）"]
    Simulator["FlowHub.Simulator<br/>（消耗品の装置・ステーション・上位システムの代わりと、仮の上位）"]
    DB[("PostgreSQL（スキーマごと）<br/>または SQLite（ファイルごと）")]
    Config["appsettings・環境変数・<br/>initial-data.json"]

    Browser -->|"HTTP"| Endpoints
    Browser <-->|"SignalR"| Hub
    AGV <-->|"HTTP"| Gateway
    Host <-->|"HTTP（頼み・指定・問い合わせはキーつき。<br/>報告と確かめは、上位の URL へ）"| Gateway
    Program -->|"主になるまで待つ（PostgreSQL のとき）"| Primary
    Primary --> DB
    Program -->|"--diagnostics のとき"| Diagnostics["Diagnostics/<br/>DiagnosticsBundle（ZIP にまとめて終わる）"]
    Program --> System
    System --> Contexts
    System --> Gateway
    System --> Simulator
    System --> Endpoints
    System --> Hub
    System --> Subs
    System --> Settings
    System --> Helpers
    System --> Stand
    Stand -->|"ConsumablePartnersSimulator を持つ。受け渡しの許可を振り分ける、通知を渡す"| Simulator
    Stand -->|"完了と知らせを渡す"| Contexts
    Settings --> Config
    Contexts --> DB
```

- リクエストを処理したら、後始末（ためたイベントを届けて、画面へ変わった様子を送る）を、すべて `AfterWorkAsync` で行います。画面からの操作（状態を変える頼み）は、結果を先に返してから後始末をします（docs/domain/system.md「応答時間」）。後始末が失敗したら、ログと画面で知らせます（`AfterWorkFailures`）。イベントを受けた処理（ハンドラー）の失敗（`EventDeliveryException`）は、どの流れの、どのイベントを、どのハンドラーが処理しそこねたかを、1つずつ知らせます。自動ではやり直しません。交通整理と配車と消耗品の管理のタイマーの処理の失敗も、同じに扱います（組み立てが `AttachTimerFailures` で `AfterWorkFailures.ReportTimerFailureAsync` をつなぎ、どの処理が失敗したかを知らせます）。
- シミュレーターの通知、ワークの仮の相手の知らせ、交通整理のタイマー、配車のタイマー（受け渡しが終わらないかの確かめ）、消耗品の管理のタイマー（プレートの応答待ち、補充の待ち）、古い記録を消すタイマーのあとも、同じ後始末を通します（交通整理、配車、消耗品の管理、上位との連携には、組み立ての最後に `BackgroundWork` がまとめてつなぎます。失敗の知らせも、ここでつなぎます。交通整理のタイマーの処理が失敗したときも、失敗を知らせたあとに呼ばれます）。
- 起動のとき、装置の登録（`EquipmentDatabase`）を先に開き、消耗品の管理（`ConsumablesDatabase`）とワークの管理（`WorksDatabase`。設定と、ワークの記録）に渡します。
- 外の相手（装置・ステーション・上位システム・ワークの装置とローダー）のポートの実装は、組み立てが「外の相手の組」（`IExternalPartners`）からだけ受け取ります（下の「仮の相手」）。
- 受け渡しの許可は、Equipment の受け渡しの窓口（`TransferDesk`）が出します。組み立ては、窓口に組の `Transfers` を渡します。今の組（`SimulatedPartners`）では `TransferGatewayRouter` で、中身がワーク（`WorkTransferContents`）ならワークの仮の相手（`WorkEquipmentSimulator`）へ、ほかは消耗品のシミュレーター（`ConsumablePartnersSimulator`）へ振り分けます。
- ワークを扱う装置とローダーの仮の相手（`WorkEquipmentSimulator`）は、このプロジェクトの中にあります。ワークの記録と設定に知らせを渡すので、組み立ての側に置いています（FlowHub.Simulator がワークの管理から使うのは、仮の上位の頼みの中の値の型だけです）。

## ユースケース

```mermaid
flowchart LR
    Ops["運用者（サーバーを起こす人）"]
    Browser["画面"]
    EventsA["各コンテキストのイベント"]
    Timer["タイマー"]
    Contexts["配車・Equipment・ワークの管理"]

    subgraph api["FlowHub.Api"]
        U1(["起動する（設定を読む、DB を開く、<br/>初期データを入れる、コンテキストを組み立てる）"])
        U2(["設定の誤りを、既定で動かしてログと画面で知らせる"])
        U3(["再起動で戻した結果を知らせる<br/>（AGV の中にあった消耗品を所在不明に）"])
        U4(["画面の窓口で操作を受ける<br/>（ログイン、CSRF、パーミッションを確かめる）"])
        U5(["画面へ様子を送る<br/>（運転状態、AGV、メッセージ、マップ、装置、<br/>搬送、消耗品、AGV の登録、構成、ワーク）"])
        U6(["イベントを文にして、ログと画面で知らせる"])
        U7(["マップを公開してよいか確かめる<br/>（停止中、AGV がいるパネルを消さない）"])
        U8(["AGV と種類を、交通整理と配車にそろえて登録する"])
        U9(["古いこれまでの動きを1日に1回消す"])
        U10(["ワークの操作を受ける（入庫の指定、優先度の変更、<br/>仮の ID を直す、取り除いた、所在の手直し、<br/>加工のリクエストの出し直し）"])
        U11(["ワークの設定の編集を受ける（サイズ、フレームの種類、<br/>装置のワークの設定、ローダー、レシピ、キャリアの種類）"])
        U12(["後始末の失敗を、ハンドラーごとに<br/>ログと画面で知らせる"])
        U13(["受け渡しの許可を、中身で<br/>消耗品とワークの仮の相手へ振り分ける"])
        U14(["ワークの装置とローダーの代わりをする<br/>（受け渡しの完了、受け入れできる、加工が終わった、<br/>取り出された、間隔ごとの入庫）"])
        U15(["最初の管理者を作る（初期設定）"])
        U16(["画面からの入庫の指定を、受けるか断る<br/>（入庫の指定をするもとと、上位との通信の様子で。<br/>上位とつないでいれば、指定と停止を上位との連携へ伝える）"])
        U17(["上位とつながないのに、入庫の指定をするもとが<br/>「上位」なら、起動のときに知らせる"])
        U18(["消耗品のスタンダードなら、消耗品の搬送計画の代わりに<br/>入れ物の記録と上位との連携（消耗品）を組み込み、<br/>報告の帳面を1つ開いて分け合う"])
        U19(["入れ物の操作を受ける（所在を直す、取り除いた）。<br/>入れ物の一覧を画面へ送る"])
    end

    U1 -.extend.-> U18
    Browser --> U19

    Ops --> U1
    U1 -.include.-> U2
    U1 -.include.-> U3
    Ops --> U15
    Browser --> U4
    U4 -.include.-> U5
    Browser --> U7
    Browser --> U8
    Browser --> U10
    U10 -.include.-> U16
    U1 -.extend.-> U17
    Browser --> U11
    U4 -.include.-> U12
    EventsA --> U6
    Timer --> U9
    Timer --> U14
    Contexts --> U13
    U13 -.include.-> U14
```

## ドメインモデル

組み立ての部品と、画面へ送る様子の形です。

```mermaid
classDiagram
    class FlowHubSystem {
        <<組み立て>>
        Traffic・Dispatching・Consumables
        ToolPlanningPart 消耗品の搬送計画（インテグレーテッドのときだけ組み込む）
        WorkPlanningPart ワークの搬送計画（インテグレーテッドのときだけ組み込む）
        WorkHostLinkPart 上位との連携（搬送の頼みの窓口か、セルとしての窓口。上位とつながないインテグレーテッドでは組み込まない）
        ConsumableHostLinkPart 上位との連携（消耗品のスタンダードだけ。入れ物の記録も）
        HostReporting 報告の帳面（上位と連携するとき1つだけ開く）
        WorkSettings・WorkLedger・WorkTransfers
        Notices・Events・Fleet・MapPublisher
        StartAsync(settings, subscribe)$
        StartAsync(settings, createPartners, subscribe)$
        AddScreenServices(services, database, timeProvider)$
        MapEndpoints(app)
        AfterWorkAsync()
        Delivery
        WhenSimulatorIdleAsync()
    }
    class FlowHubSettings {
        DatabaseOptions DB
        TrafficPlanningOptions 全台の計画
        AgvEndpointOptions AGV の窓口
        SimulatorOptions シミュレーター
        string? 初期データ
        bool 起動したらスタートにするか
        TimeoutSetting 外部の通信・出す ID・受け渡しの遅れ
        HostLinkModeSetting 上位との連携のモード（ワーク、消耗品）
        WorkHostSetting ワークのインテグレーテッドで、上位とつなぐか
        HostReportSettings 上位への報告の帳面（上限、送り直す間隔、確かめの間隔）
        HostConnectionSetting 上位との通信（上位の URL、窓口のキー）
        int 残すメッセージの件数
        int これまでの動きを残す日数
    }
    class ScreenFeed {
        <<様子の種類ごとに番号を進めて送る>>
        Attach(sources)
        Current()
        PublishIfChangedAsync()
    }
    class ScreenTopics {
        <<様子の種類の一覧>>
        From(sources)$
    }
    class ScreenTopic~TState~ {
        <<送る名前・読み元・送る形・比べ方>>
        Read()
        Current
    }
    class ScreenSources {
        運転状態・AGV・メッセージ・マップ・装置・
        搬送・消耗品・AGV の登録・構成・ワーク・入れ物
    }
    class ContainersSnapshot {
        <<SignalR の containers で送る>>
        入れ物の一覧（ID・種類・所在）
    }
    class ScreenAccess {
        <<送る前に、パーミッションで絞る>>
        Project(message, permissions)$
    }
    class IExternalPartners {
        <<外の相手の組>>
        Transfers・Stations・Upstream・WorkProcessing
        Attach(targets)
        StartAsync()
        WhenIdleAsync()
    }
    class SimulatedPartners {
        <<仮の相手の組>>
        UseWorkEquipmentTimings()
    }
    class ApiSubscriptions {
        <<イベント → ログと画面のメッセージ>>
        Register(subscriptions, loggerFactory, notices, reloadFleet)$
    }
    class FleetCatalog {
        <<AGV と種類を、交通整理と配車にそろえる>>
    }
    class MapPublisher {
        <<マップを公開してよいかを確かめて公開する>>
    }
    class TransferGatewayRouter {
        <<ITransferGateway。中身で振り分ける>>
    }
    class WorkEquipmentSimulator {
        <<ITransferGateway・IWorkProcessingGateway>>
        ワークの装置とローダーの仮の相手
    }
    class ConsumablesSimulationTarget {
        <<ISimulationTarget>>
        シミュレーターの通知を消耗品の管理へ渡す
    }
    class AgvSnapshot {
        位置・状態・コントロールステータス・
        充電残量・予約・経路・搬送・待っているわけ
    }
    class TransportSnapshot {
        番号・搬送元と搬送先・必要時刻・種類と方式・
        段階・AGV・許可を断ったわけ・運んでいるワーク・運んでいる入れ物
    }
    class WorksSnapshot {
        <<SignalR の works で送る>>
        ワークの一覧（ID・仮の ID か・所在・形・
        入庫のもと・段階・レシピ・サイズ・優先度）
        指定に使えるレシピとサイズ
        screenDesignation 画面から指定できるか
    }
    class ConfigurationSnapshot {
        消耗品の構成
        workSizes・frameTypes・deviceWorkSettings・
        loaders・recipes
    }
    class BackgroundWork {
        <<裏で動く処理に、あとからつなぐもの>>
        AfterWork・TimerFailed・AssignmentFailed
        AttachTo(裏で動く部品すべて)
    }
    class AfterWorkFailures {
        <<後始末とタイマーの処理の失敗を、ログと画面で知らせる>>
        RunAsync(後始末)
        ReportTimerFailureAsync(処理, 例外)
    }
    class WorkHostLinkPart {
        <<abstract。上位との連携（ワーク）を組み込むか>>
        NotLinked 組み込まない（上位とつながないインテグレーテッド）
        Linked 搬送の頼みの窓口（スタンダード・コネクテッド）
        CellLinked セルとしての窓口（インテグレーテッドで上位とつなぐ）
        OpenAsync(workMode, workHost, createReports, open, openCell)$
        Window・CellWindow 上位からの HTTP の窓口へ渡す形
        ScreenDesignation(source) 画面からの指定を、どう扱うか
        DesignateOnScreenAsync(…) 画面からの入庫の指定
        OperationHold(running) だれが止めたか
        NoticeOperationStoppedAsync(wasRunning) 画面の停止を伝える
        NoticeStoppedOnLaunchAsync() 起動のときの停止を伝える
    }
    class ConsumableHostLinkPart {
        <<abstract。上位との連携（消耗品）を組み込むか>>
        NotLinked 組み込まない（インテグレーテッド）
        Linked 消耗品のスタンダード（入れ物の記録と窓口）
        Window 上位からの HTTP の窓口へ渡す形
        Containers 入れ物の記録
    }
    class HostReporting {
        <<報告の帳面の持ち主>>
        報告を送るポートを作り、帳面を1つ開いて、
        ワークと消耗品の窓口に渡す
    }
    class WorkEntriesToldToCell {
        <<IWorkSignals の包み>>
        入庫を、ワークの記録へ渡したあとで、セルとしての窓口に伝える
    }
    class DispatchingOperationSwitch {
        <<IHostOperationSwitch>>
        上位からのスタートと停止を、配車の運転状態の窓口につなぐ
    }
    class HostLinkSnapshot {
        <<SignalR の hostLink で送る>>
        workMode・consumableMode・hostConnection・
        workHost・stoppedBy・
        連携の判定（workLinked・consumableLinked・
        workCellLinked・sendsReports）
    }

    FlowHubSystem --> FlowHubSettings
    FlowHubSystem --> ScreenFeed
    ScreenFeed --> ScreenTopics
    ScreenTopics --> ScreenTopic~TState~
    ScreenTopics ..> ScreenSources
    ScreenFeed ..> ScreenAccess : ハブが送るときに絞る
    FlowHubSystem --> ApiSubscriptions
    FlowHubSystem --> FleetCatalog
    FlowHubSystem --> MapPublisher
    FlowHubSystem --> IExternalPartners
    SimulatedPartners ..|> IExternalPartners
    SimulatedPartners --> TransferGatewayRouter
    SimulatedPartners --> WorkEquipmentSimulator
    SimulatedPartners --> ConsumablesSimulationTarget
    TransferGatewayRouter --> WorkEquipmentSimulator
    ScreenSources ..> AgvSnapshot
    ScreenSources ..> TransportSnapshot
    ScreenSources ..> WorksSnapshot
    ScreenSources ..> ConfigurationSnapshot
    FlowHubSystem --> AfterWorkFailures
    FlowHubSystem --> BackgroundWork
    BackgroundWork --> AfterWorkFailures : 失敗の知らせ方
    BackgroundWork ..> WorkHostLinkPart : Attach
    FlowHubSystem --> WorkHostLinkPart
    WorkHostLinkPart ..> WorkEntriesToldToCell : CellLinked が、知らせの渡し先にかぶせる
    WorkHostLinkPart ..> DispatchingOperationSwitch : セルとしての窓口が使う
    ScreenSources ..> HostLinkSnapshot
    FlowHubSystem --> ConsumableHostLinkPart
    FlowHubSystem --> HostReporting
    WorkHostLinkPart ..> HostReporting : 帳面を分け合う
    ConsumableHostLinkPart ..> HostReporting : 帳面を分け合う
    ScreenSources ..> ContainersSnapshot
```

## オブジェクト

開発用の設定（SQLite、初期データ）で起動して、画面が1つつながっている瞬間です（値は例）。

```mermaid
classDiagram
    direction LR

    class system["システム : FlowHubSystem"]
    class settings["設定 : FlowHubSettings"] {
        DB = SQLite（data/）
        初期データ = InitialData/initial-data.json
        起動したらスタート = true
        外部の通信 = 10秒
        出す ID を待つ = 30秒
        受け渡しの遅れ = 5分
        上位との連携 = ワークも消耗品もインテグレーテッド（消耗品のスタンダードなら、入れ物の記録と窓口が足される）
        残すメッセージ = 200件
    }
    class feed["画面へ : ScreenFeed"] {
        AGV の様子 = 版 57
        搬送の一覧 = 版 23
        ワークの一覧 = 版 4
    }
    class conn["つながっている画面 : ScreenConnections"] {
        operator01（運用）
    }
    class purger["記録を消す : HistoryPurger"] {
        残す期間 = 365日
        次に消す = 1日後
    }
    class partners["外の相手の組 : SimulatedPartners"]
    class router["受け渡しの振り分け : TransferGatewayRouter"]
    class workSim["ワークの仮の相手 : WorkEquipmentSimulator"] {
        入庫の間隔 = 2分
        次の入庫の ID = SIM-000003
        待っている知らせ = W-0002 の加工が終わった（1分後）
    }
    class sim["消耗品の仮の相手 : ConsumablePartnersSimulator"]

    system --> settings
    system --> feed
    feed --> conn
    system --> purger
    system --> partners
    partners --> router
    router --> workSim : ワークの受け渡し
    router --> sim : ほかの受け渡し
```

## 主な型と入り口

| 置き場 | 型 | 受け持ち |
|---|---|---|
| `Program.cs` | （トップレベル） | 設定を読み（現場ごとの設定のフォルダーも）、`AddScreenServices` → `StartAsync` → 画面のファイル → `MapEndpoints` の順に呼んで起動する。`--migrate` なら、DB の作り替えだけをして終える |
| `Composition/FlowHubSystem.cs` | `FlowHubSystem` | DB を開く、前の起動とワークの搬送のモードを比べて、変えていたら前のモードの知らせの覚えを捨てて画面で1回知らせる（`HostLinkDatabase.SettleWorkModeAsync`。2026-12-19）、コンテキストを作る、購読をつなぐ、外の相手の組をつなぐ、後始末（`AfterWorkAsync`）、画面へ送る様子を読む（`ReadAgvs` など）、HTTP の窓口を開く |
| `Composition/SettingsRevisions.cs` | `SettingsRevisions`・`TabRevisions`・`SettingsRevisionEndpoints` | 画面で直す設定の、タブごとの版（docs/domain/system.md「設定を2人が同時に保存したとき」。2026-12-19）。設定の保存の口のグループに `RequireRevision` で付け、ヘッダー `X-FlowHub-Revision` の版が今の版と違えば、何も変えずに `stale` で断る（版を添えなければ 400）。断ったことは、タブと添えた版・今の版をログに残す（2026-12-20）。保存して変えたとき（`saved`・`deleted`）だけ版を進める。版は、構成・AGV の登録・装置の様子のスナップショットに `revisions` として載せる。DB には残さず、起動ごとに違う印から数え直す。画面へ送る様子は `ReadConsistent` で、保存の途中には読まず、データと版をそろえて読む（2026-12-20） |
| `Composition/OperationRecorder.cs`・`RecordedOperations.cs`・`OperationLogEndpoints.cs` | `OperationRecorder`・`RecordedOperations`・`OperationLogEndpoints` | 画面の操作を、HTTP の要求が通る所で1か所でまとめて記録する（秘密は除く）、操作の名前の表（窓口を足したら足す。足し忘れはテストが見つける）、管理者が読む窓口（docs/domain/system.md「操作の記録」） |
| `Composition/LateTransportPartnerUsage.cs` | `LateTransportPartnerUsage` | 受け渡しの相手の登録（Equipment）に渡す、配車にある搬送の受け渡しの相手（`ITransportPartnerUsage`）。登録は配車より先に開くので、配車を作ったあとでつなぐ（つなぐ前は、搬送はない）。搬送がまだ終わっていない相手の受け渡しパネルを変えさせないため（2026-12-17） |
| `Composition/FlowHubSettings.cs`・`TimeoutSetting.cs` | `FlowHubSettings`・`TimeoutSetting` | appsettings を読んだ設定。待つ時間の設定は、誤っていたら既定で動かし、書いた値を覚える |
| `Database/` | `Databases`・`DatabaseOptions`・`DatabaseMigrations`・`SchemaState` | コンテキストごとの DB の設定（PostgreSQL のスキーマか、SQLite のファイル）。PostgreSQL の作り替えを `--migrate` でまとめて当て、起動のときは、当ててあるか・DB のほうが新しくないかを確かめて、合わなければ断る（docs/domain/system.md「版の更新と、DB の作り替え」） |
| `Redundancy/` | `PrimaryHosting`・`PrimaryServer`・`IPrimaryServerStore`・`DbPrimaryServerStore`・`PrimaryServerDbContext`・`PrimaryFence`・`ServingGate`・`StandbyServer` | 同じ DB を使うサーバーのうち、1台だけを主にする（PostgreSQL のときだけ）。主になるまで待って印を進める判断（`PrimaryServer`）、主だけが DB につなげる囲い（`PrimaryFence`）、確かめられないあいだと控えのあいだの断り（`ServingGate`）、控えの口（`StandbyServer`）、起動の組み立て（`PrimaryHosting`）（docs/domain/system.md「2台が同時に主にならない守り」） |
| `Diagnostics/` | `DiagnosticsBundle`・`PublicSettings`・`DatabaseDescription` | `--diagnostics フォルダー` で、版と機械の様子、設定（秘密は隠す）、DB の様子、7日ぶんのログを1つの ZIP にまとめて終わる（docs/domain/system.md「診断の材料の持ち出し」）。設定の節を足したら、`PublicSettings` の一覧にも足す |
| `Hosting/` | `SiteSettings`・`SiteSettingsPlace`・`WindowsServiceHosting`・`StartOnceLifetime`・`ScreenFiles`・`ServerCertificates`・`StartupLog` | 現場ごとの設定と秘密を別のフォルダーから読む（場所は `--settings`、環境変数、既定の順）。Windows サービスとして動かし、時間のかかる起動の前に「始めた」と伝える。ビルドした画面（`wwwroot`）を配る。画面の HTTPS の証明書を1時間ごとに読み直し、期限を知らせる（docs/domain/system.md「Windows サービスと、設定の置き場所」） |
| `InitialData/` | `InitialDataSeeder`・`InitialDataFile` | 開発用の初期データ（`initial-data.json`）を確かめて、DB が空のときだけ入れる |
| `Subscriptions.cs` | `ApiSubscriptions` | 購読の登録（1行ずつ明示的に書く。下の「購読者」） |
| `Composition/HostLinkModeSetting.cs` | `HostLinkModeSetting`・`HostLinkModeCheck` | 上位システムとの連携のモードの設定（ワークと消耗品で別々）。読めない値と、まだ作っていないモードは、既定で動かさず、起動のときにログに残して止める（待つ時間の設定とは扱いが違う） |
| `Composition/WorkHostSetting.cs` | `WorkHostSetting`・`WorkHostCheck`・`WorkHostChoice` | ワークのインテグレーテッドで、上位とつなぐかの設定（`HostLink:WorkHost`。`None` か `Linked`。書いていなければ `None`）。ワークのモードがインテグレーテッドで読めない値なら、起動のときにログに残して止める（モードの設定と同じ流儀）。スタンダード・コネクテッドでは、書いてあっても読まない（`WorkHostCheck.Require` が `None` を返す） |
| `Composition/PlanningParts.cs` | `ToolPlanningPart`・`WorkPlanningPart` | 搬送計画（消耗品、ワーク）を組み込むかどうか。その種類のモードが「インテグレーテッド」なら組み込み（`BuiltIn`）、上位と連携するなら組み込まない（`LeftToHost`：画面に出す中身は空、購読しない）。ワークの搬送が上位と連携しているとき（スタンダード・コネクテッド）は、ワークの搬送計画を組み込まない |
| `Composition/HostConnectionSetting.cs` | `HostConnectionSetting`・`HostConnectionCheck`・`HostReportRoute`・`HostConnection` | 上位システムとの通信の設定（報告を送る先の上位の URL、上位からの窓口を守るキー）。上位と連携するモードか、インテグレーテッドで上位とつなぐ設定（`HostConnectionCheck.Require` に、上位とつなぐか `WorkHostChoice` を渡す）なのに、URL がないか読めない、キーがない、のどれかなら、起動のときにログに残して止める（仮の上位を使うときは、どちらもなくてよい）。キーは `HostAccessKey` で持ち、文字に直しても中身が出ない |
| `Composition/WorkHostLinkPart.cs` | `WorkHostLinkPart`・`WorkSignalsLeftToHost`・`WorkEntriesToldToCell` | 上位との連携（ワーク）を組み込むかどうか。形は3つ（`OpenAsync` が、ワークのモードと、上位とつなぐかから決める。下の「上位との連携の3つの形」）。ワークの搬送のモードがスタンダードかコネクテッドなら、搬送の頼みの窓口を組み込み（`Linked`：上位との連携の DB を開く、上位の頼みの搬送の受け渡しも扱う受け渡しの窓口を作る、装置とローダーの知らせを、ワークの記録へ渡さずに上位との連携へ渡す（`WorkSignalsLeftToHost`。スタンダードでは上位との連携が受けずに捨て、コネクテッドでは受けるだけ受けて覚える）、コネクテッドの見える化の読み元（`Watch`）を出す、上位の役割の画面の操作を断る、画面の運転の停止を上位との連携へ伝える。画面の搬送の取りやめは、配車のイベントで届くので、伝えない）、インテグレーテッドで上位とつなぐなら、セルとしての窓口を組み込み（`CellLinked`）、インテグレーテッドで上位とつながないなら組み込まない（`NotLinked`。上位との連携の DB は、モードの印のためだけに開く）。上位へ報告を送るポートは、設定した上位の URL へ送る本物（Gateway の `HttpHostReportSink`）か、仮の上位（Simulator の `HostSimulator`。設定の `Simulator:UseHost`）を作って渡す（`HostReporting.CreateSink`。報告の帳面と一緒に `HostReporting` が持ち、消耗品の窓口と分け合う）。上位からの HTTP の窓口へ渡す形（`Window`・`CellWindow`）と、画面の頭に出す上位との通信の様子（`Connection`）、上位とつないでいるか（`WorkHostLinked`）、だれが止めたか（`OperationHold`）、画面からの入庫の指定の扱い（`ScreenDesignation`・`DesignateOnScreenAsync`）も、ここから読む |
| `Composition/HostConnectionState.cs` | `HostConnectionState` | 上位との通信の様子（画面の頭に出す）と、上位との連携の窓口が持つ様子からの読み替え |
| `Composition/ConsumableHostLinkPart.cs`・`HostReporting.cs` | `ConsumableHostLinkPart`・`HostReporting` | 上位との連携（消耗品）を組み込むかどうか（2026-12-16。M2c）。消耗品のモードがスタンダードなら（`Linked`）、入れ物の記録（`ConsumablesDatabase.OpenContainerLedgerAsync`）と、消耗品の窓口（`HostLinkDatabase.OpenConsumablesAsync`。`Window`）を開き、消耗品の搬送計画は組み込まない（`ToolPlanningPart.LeftToHost`）。インテグレーテッドなら `NotLinked`（何も開かない）。報告の帳面は、`HostReporting` が、上位と連携する種類か、セルとしての窓口があるときに1つだけ開き（`HostReportChannel`）、ワークと消耗品の窓口に渡す（連番が1つにつながる）。AGV の警報と全体の状態は、ワークの窓口が報告するときは、消耗品の窓口は報告しない（`HostSystemReporting`）。起動のときに AGV の中にあって所在不明にした入れ物は、ログと画面で知らせる |
| `Composition/ContainerEndpoints.cs` | （窓口） | 消耗品のスタンダードの入れ物の手直し：`POST /consumables/containers/{id}/location`（`{ "kind": "station" | "device", "serialNumber" }`。所在不明か AGV の中だけ。結果 `corrected`・`notFound`・`notCorrectable`・`placeNotRegistered`）、`POST /consumables/containers/{id}/remove`（`saved`・`notFound`）。パーミッションは見るのが `viewConsumables`、操作が `consumableCorrect`。消耗品がインテグレーテッドなら、この窓口は開かない（`ConsumableHostLinkPart.Linked` だけが開く） |
| `Composition/DispatchingOperationSwitch.cs` | `DispatchingOperationSwitch` | 上位との連携のポート（`IHostOperationSwitch`：上位からの運転のスタートと停止）を、配車の運転状態の窓口につなぐ。上位からのスタートも、画面のスタートと同じ確かめを通る。配車は、上位を知らない |
| `Subscribers/` | `…Notifier`・`…Logger` | イベントを文にして、ログと画面のメッセージに残す。イベントを公開するコンテキストごとのファイル（`DispatchingSubscribers.cs`・`TrafficSubscribers.cs`・`ConsumablesSubscribers.cs`・`ToolPlanningSubscribers.cs`・`WorkPlanningSubscribers.cs`・`WorksSubscribers.cs`・`HostLinkSubscribers.cs`） |
| `GatewayAlerts.cs` | `GatewayAlerts` | Gateway が受け付けなかった通信（`IGatewayAlerts`：AGV の読めない通知、上位の読めない頼み、上位の窓口のキーが合わない頼み）を、ログと画面で知らせる。キーが合わない頼みは、ログには毎回残し、画面のメッセージは 1分に1回（知らせなかった件数を添える） |
| `Composition/FleetCatalog*.cs` | `FleetCatalog` | AGV と AGV の種類を、交通整理と配車の両方の DB に書く。片方に書けなければ、先に書いた方を元に戻す |
| `Composition/MapPublisher.cs` | `MapPublisher` | マップの下書きを検証して公開する（停止中で、走っている AGV も途中で止まって指示が残っている AGV もなく、装置・ステーション・ローダーの受け渡しパネルと、AGV のいるパネル・これから使うパネルがあるときだけ。受け渡しパネルの確かめは、副作用のない `MapPublishRules`） |
| `Composition/ScreenOperation.cs` | `ScreenOperation` | 画面からの操作の、実行のしかたと答え方（ログに残し、結果を `{ "result": "…" }` で答える。頼みの形の誤りは 400、上位の役割の操作は `hostRole` で断る）。結果を文字にすることは、窓口ごとに行う |
| `Composition/ScreenAuthorization.cs` | `ScreenAuthorization` | 画面の窓口の守り方：ログインとパーミッション（`RequirePage`・`RequireScreenCommand`）、CSRF トークン（`RequireCsrfToken`）、ログインしている人の読み方（`SignedInUserId`） |
| `Composition/StartupWarnings.cs` | `StartupWarnings` | 起動は止めないが人に知らせること（設定の誤り、再起動で所在がわからなくなったもの、ワークの搬送のモードが変わったこと、AGV の登録の食い違い）を、ログと画面で知らせる |
| `Composition/OutdatedMapWarning.cs` | `OutdatedMapWarning` | 起動のときに読み直した版のマップが、今の検証の決まりに合わないことを、ログと画面で知らせる |
| `Composition/HistoryPurger.cs` | `HistoryPurger` | 消耗品のこれまでの動きの古い記録を、起動したときと、1日に1回消す |
| `Composition/AfterWorkFailures.cs` | `AfterWorkFailures` | 後始末の失敗と、交通整理・配車のタイマーの処理の失敗を、ログと画面で知らせる |
| `Composition/BackgroundWork.cs` | `BackgroundWork` | 頼まれずに裏で動く処理（タイマー、上位への報告、仮の上位の頼み、受け付けたあとの割り当て）に、後始末と失敗の知らせをまとめてつなぐ。裏で動く部品が増えたら、ここに足す |
| `Composition/IExternalPartners.cs` | `IExternalPartners`・`ExternalPartnerTargets` | 外の相手の組（ポートの実装、知らせる先のつなぎ、起動の知らせ、知らせ終えるまで待つ。下の「仮の相手」） |
| `Composition/SimulatedPartners.cs` | `SimulatedPartners` | 仮の相手の組（`ConsumablePartnersSimulator`・`WorkEquipmentSimulator`・`TransferGatewayRouter`・`ConsumablesSimulationTarget` をまとめる）。画面で知らせた空のプレートの不足（`PlateShortageNoticed`）は、購読者 `EmptyPlatesShortToPartners` が `IExternalPartners.NoticeEmptyPlatesShortAsync` で伝え、仮のステーションが人の代わりに空のプレートを足す（上位へは送らない。2026-12-17） |
| `Composition/TransferGatewayRouter.cs` | `TransferGatewayRouter` | 受け渡しの許可を、中身で消耗品とワークの仮の相手へ振り分ける |
| `Composition/WorkEquipmentSimulator.cs` | `WorkEquipmentSimulator` | ワークを扱う装置とローダーの仮の相手（下の「仮の相手」） |
| `Composition/ConsumablesSimulationTarget.cs` | `ConsumablesSimulationTarget` | FlowHub.Simulator の通知（`ISimulationTarget`）を、消耗品の管理と受け渡しの窓口へ渡す |
| `Composition/Screens/` | `ScreenFeed`・`ScreenTopics`・`ScreenTopic`・`ScreenHub`・`ScreenAccess`・`…Snapshot`・`…View` | 画面へ送る様子（下の「画面へ送る様子」） |

構成を比べるシミュレーション（`tools/FlowHub.LayoutSimulator`）のための入り口も、`FlowHubSystem` にあります。

- `StartAsync` の `subscribe`：数字を集める購読などを、起動の口で足します。購読の登録は起動のときだけで、組み立てを終えたら固めます（`InProcessEvents.Freeze`。あとから足すと例外。R13。2026-12-21）。起動のあとに作るもの（数え上げの入れ物）を使う購読は、起動の口で登録しておき、処理をあとでつなぎます（LayoutSimulator の `EventTap`）。
- `Delivery`：イベントを届ける側の口（`IEventDelivery`）。後始末（`AfterWorkAsync`）は、ここから届けます。テストは、手が空いたか（`IsIdle`）もここで読みます。アウトボックスに替えるときは、ここを差し替えます。
- `WhenSimulatorIdleAsync`：時刻を手で進めたあと、外の相手の組が通知し終えるまで待ちます。
- `UseWorkEquipmentTimings`：ワークの加工の時間と取り出すまでの時間を、頼まれるたびに決める関数にします（仮の相手の組のときだけ）。

### 上位との連携の3つの形（`WorkHostLinkPart`）

`WorkHostLinkPart.OpenAsync` が、ワークのモード（`HostLink:WorkMode`）と、上位とつなぐか（`HostLink:WorkHost`）から、次のどれかを作ります（仕様は docs/domain/host-link.md「インテグレーテッドで上位と通信する（1台の装置として）」）。

| 形 | いつ | 組み込むもの |
|---|---|---|
| `NotLinked`（組み込まない） | インテグレーテッドで、上位とつながない（既定。スタンドアロン） | 上位との連携を組み込まない（DB は、モードの印のためだけに開く。2026-12-19）。ワークの搬送計画を組み込む。上位からの窓口は、どちらも「連携していない」。入庫の指定をするもとが「上位」でも、画面で指定できる（`HostScreenDesignation.StandingIn`。起動のときに知らせる） |
| `Linked`（搬送の頼みの窓口） | スタンダード・コネクテッド（`HostLink:WorkHost` は読まない） | 搬送の頼みの窓口（`HostWorkLinkService`。`Window`）。ワークの搬送計画は組み込まない。装置とローダーの知らせは、上位との連携へ渡す（`WorkSignalsLeftToHost`）。セルとしての窓口は「連携していない」 |
| `CellLinked`（セルとしての窓口） | インテグレーテッドで、上位とつなぐ（`HostLink:WorkHost=Linked`） | セルとしての窓口（`HostCellLinkService`。`CellWindow`）。ワークの搬送計画を組み込んだまま（何をどこへ運ぶかは、このシステムが決める）。搬送の頼みの窓口は「連携していない」 |

`CellLinked` のときの、組み立てのつなぎです。

- 窓口は、`HostLinkDatabase.OpenCellAsync` で開きます。運転状態を切り替えるポートには `DispatchingOperationSwitch` を、AGV の一覧には交通整理を渡します。購読は `HostCellSubscriptions.Register`（`Linked` の `HostWorkLinkSubscriptions` とは、どちらか片方）。
- 装置とローダーの知らせは、今までどおりワークの記録へ渡します。ローダーの「入庫した」だけ、渡したあとで、セルとしての窓口に伝えます（`EquipmentSignalsTo` が返す包み `WorkEntriesToldToCell`。窓口が、覚えた指定を当て、上位へ報告する）。
- 画面の操作は、インテグレーテッドの今までどおり受けます（`HostRoleOnScreen` が真。ワークの中身も画面へ送る：`WorkContents` は `System`）。入庫の指定だけ、セルとしての窓口を通します（`DesignateOnScreenAsync` → `HostCellLinkService.DesignateOnScreenAsync`。入庫の指定をするもとと、上位との通信の様子で、受けるか断るかが決まる）。
- 画面の運転の停止は、もう停止だったときも、セルとしての窓口に伝えます（`NoticeOperationStoppedAsync(wasRunning)` → `NoticeStoppedOnScreenAsync`。人が止めたものとして覚える）。
- 仮の上位（`Simulator:UseHost`）を使うときは、`WorkHostLinkPart.Attach` が、仮の上位にセルとしての窓口と後始末をつなぎます（`HostSimulator.AttachCell`）。

## HTTP の窓口

窓口は、`Composition/` の `…Endpoints.cs` にあります。URL と返す言葉（`{ "result": "…" }`）は、それぞれのファイルの先頭のコメントに書いてあります。

**断りの形**（上位の窓口と同じ。docs/host-protocol.md「共通」。2026-12-16 に決定（D7）、2026-12-21 に直した）：業務の断り（相手の様子で断った）は **200 と `result`**、知らない相手（搬送、AGV、装置）も **200 と `notFound`**、形の誤りは 400、権限は 403 です。2026-12-21 に、運転のスタート（`started`・`mapPublishing` など）、AGV の操作（`notAllowed`・`notFound`）、搬送の操作（`notFound`）、消耗品の装置の操作（`notFound`）、画面のメッセージの既読（`notYetPosted`）を、409・404 から直しました。同じ日に、ログインとロール・利用者の窓口（`UserLoginEndpoints`。成功も `created`・`issued`・`saved`・`deleted`・`changed`・`unlocked` を返し、断りは `duplicate`・`notFound`・`protected`・`lastAdministrator`・`lockChanged`）と、初期設定（`SetupEndpoints`。`allowed`・`ready`・`created`、もう済んでいれば `completed`）も直しました。成功が中身なしで断りが 200 だと見分けにくいので、これらの窓口は成功も result で返します。パスワードが合わない 401 と、ロック中の 429 は、状態コードのままです（認証の決まり）。画面の仕様は [docs/screens.md](../../docs/screens.md) です。

| ファイル | URL の始まり | 受け持ち | 見るためのパーミッション |
|---|---|---|---|
| `SystemEndpoints.cs` | `/system` | 運転状態（停止とスタート）を読む、切り替える。上位システムとの連携の様子（`GET /system/host-link`：今のモード、上位との通信が切れているか、上位とつないでいるか、だれが止めたか）を読む。画面から停止にしたら、停止にする前にスタートしていたかを添えて、上位との連携へ伝える（下の箇条書き） | 切り替えは `viewMap`。読むのは、ログインだけ |
| `TransportEndpoints.cs` | `/transports` | 搬送の取りやめ、中断した搬送のやり直しと取りやめ、許可の出し直し | `viewTransports` |
| `AgvOperationEndpoints.cs` | `/agvs/{id}` | 緊急停止、アラームクリア、位置リセット、コントロールステータス、マニュアルの動作 | `viewMap` |
| `AgvRegistrationEndpoints.cs` | `/agv-registrations` | AGV の登録を加える・変える・そろえる・消す | `viewAgvs` |
| `FleetEndpoints.cs` | `/agv-types` | AGV の種類を加える・変える・消す | `viewAgvs` |
| `ConsumableEndpoints.cs` | `/devices/{id}`・`/consumables` | ストッカーの設定、出庫、手直し、これまでの動き、在庫の手入力、指名 | `viewDevices`・`viewStation`・`viewConsumables` |
| `ConfigurationEndpoints.cs` | `/configuration` | 消耗品の構成（加工の種類、消耗品の種類、プレートの種類、品種、装置、ステーション、入庫の予定） | `viewConsumableConfig` |
| `WorkSettingsEndpoints.cs` | `/configuration` | ワークの設定（サイズ、フレームの種類、装置のワークの設定、ローダー、レシピ、形ごとのキャリアの種類、入庫の指定をするもと） | `viewConsumableConfig` |
| `WorkEndpoints.cs` | `/works/{id}` | 入庫の指定、優先度の変更、仮の ID を直す、取り除いた、所在の手直し、加工のリクエストの出し直し | `viewWorks` |
| `MapDraftEndpoints.cs` | `/map` | マップの下書きを読む・保存する・検証する・公開する、受け渡しパネルのキャリアの高さを入れる | `viewMapEdit` |
| `MessageEndpoints.cs` | `/messages` | 画面のメッセージを、どこまで見たか（ログインした人ごと）を読む・進める | ログインだけ |
| `UserLoginEndpoints.cs` | `/identity/user` | ログイン、パスワード、利用者、ロールとパーミッション、ログアウト | 利用者とロールは `viewUsers` |
| `SetupEndpoints.cs` | `/identity/setup` | 初期設定（最初の管理者を作る） | 初期設定のパスワード |
| `HealthEndpoints.cs` | `/health` | 死活監視の口。`GET /health/live`（生きているか。何も確かめない）、`GET /health/ready`（受け付けられるか：起動の読み込みが済み、開いたコンテキストの DB にすべてつながる。`SystemReadiness`）。答えは 200（`Healthy`）か 503（`Unhealthy`）の1語だけ（2026-12-17。docs/domain/system.md「死活監視の口」） | **ログインなし**（監視の道具が読めるように。中身は最小限） |

- 死活監視の口は、ASP.NET の標準の HealthChecks（`AddHealthChecks`・`MapHealthChecks`。共有フレームワークに入っていて、パッケージは足していない）で作っています。運転状態と上位との通信は問いません。リクエストのあとの後始末（`AfterWorkAsync`）は通しません（何も変えないので。後始末が詰まっていても、生きているかに答えられるように）。画面からは呼ばないので、Vite の設定に道は足していません。

- AGV との通信の窓口（`/agv/{id}/…`）は、[FlowHub.Gateway](../FlowHub.Gateway/README.md) にあります。`MapEndpoints` が、交通整理の入り口（`AgvLink`）と `GatewayAlerts` を渡して開きます。
- 上位システムからの窓口（`/host/…`。[docs/host-protocol.md](../../docs/host-protocol.md)）も、Gateway にあります。窓口は、役割ごとに2つです：搬送の頼みの窓口（`/host/works/…`・`/host/agvs`・`/host/status`。搬送の頼み、取りやめ、外へ出た知らせ、問い合わせ）と、セルとしての窓口（`/host/cell/…`。入庫の指定、指定の取り消し、優先度の変更、運転のスタートと停止、問い合わせ）。`MapEndpoints` が、2つの窓口を渡す形（`WorkHostLinkPart.Window` と `CellWindow`。選んでいないほうは「連携していない」）と、窓口を守るキー（`HostAccessKey`）と `GatewayAlerts` を渡して開きます。画面のログインは使わず、キーで守ります（画面からは呼びません。Vite の設定に、この道はありません）。
- 上位システムとの連携の様子は、`GET /system/host-link` で読めます（`{ "workMode": "standard" | "connected" | "integrated", "consumableMode": 同じ, "hostConnection": "notLinked" | "connected" | "disconnected", "workHost": "none" | "linked", "stoppedBy": "none" | "screen" | "host", "workLinked": 真偽, "consumableLinked": 真偽, "workCellLinked": 真偽, "sendsReports": 真偽 }`。判定の4つは、下の「画面へ送る様子」の `hostLink`）。運転状態（`GET /system/status`）と同じく、ログインしていれば読めます。変わったときは、SignalR の `hostLink` で届きます（下の「画面へ送る様子」）。
- **画面の運転の停止**（`POST /system/stop`）は、停止にしたあと、停止にする前にスタートしていたか（`wasRunning`）を添えて、上位との連携へ伝えます（`WorkHostLinkPart.NoticeOperationStoppedAsync`。配車が、停止をイベントで出さないため）。もう停止だったときも伝えます（2026-12-15）：搬送の頼みの窓口（`Linked`。消耗品の窓口も）は、`wasRunning` をそのまま窓口（`NoticeStoppedOnScreenAsync`）へ渡し、窓口が、スタートから停止に変わったときだけ上位へ報告します（スタートの知らせがまだ届いていなければ、スタート → 停止の順に。2026-12-18）。セルとしての窓口（`CellLinked`）は、スタートから停止に変わったときに報告し、もう停止だったときも、人が止めたものとして覚えます（上位が止めたあとに人が停止を押したら、上位からはスタートできなくなる）。
- **起動のときの停止**（起動したら、いつも配車を停止にしてから始める）も、上位との連携へ伝えます（`WorkHostLinkPart.NoticeStoppedOnLaunchAsync`・`ConsumableHostLinkPart.NoticeStoppedOnLaunchAsync`。2026-12-17）。画面の操作を通らない停止も、全体の状態として報告するためです。報告するのは、AGV の警報と同じく1つの窓口だけで、起動したら最初の報告（連番 1）が「停止」になります。セルとしての窓口は、人が止めたものとして覚えます。
- **ワークの入庫の指定**（`POST /works/{id}/designate`）は、ワークの記録を直に呼ばず、組み立てが渡す口（`WorkHostLinkPart.DesignateOnScreenAsync`）を通します（2026-12-15）。画面からの指定の扱い（`HostScreenDesignation`）が、画面で指定する（`OnScreen`）なら `IWorkDesignationDesk.DesignateAsync`、上位の代わりに指定する（`StandingIn`：上位とつながない設定で、もとが「上位」。上位とつないでいて、通信が切れているあいだ）なら `IWorkDesignationDesk.DesignateAsUpstreamAsync`、上位が指定する（`ByHost`）なら、何も変えずに断ります（結果は、今までの「上位システムが指定する」と同じ `DesignatedByUpstream`。画面へは、上位の役割の操作の断りと同じ `hostRole` で返します）。セルとしての窓口があれば、指定したことを上位へ報告します。
- パーミッションの確かめは、`ScreenAuthorization`（`ScreenAuthorization.cs`）の2つの拡張メソッドで付けます。`RequirePage("view…")` は、画面を見るパーミッションを確かめます。`RequireScreenCommand("…")` は、操作ごとのパーミッションと CSRF トークンを確かめます。パーミッションの要らない頼み（ログイン、パスワード、ログアウトなど）は、`RequireCsrfToken()` で CSRF トークンだけを確かめます。
- 断ったときは、何も変えずに、結果の言葉を返します。頼みの形が正しくないとき（名前が空、個数が1未満など）は 400 です。
- 窓口の道を足したら、Vite の設定（`frontend/vite.config.ts`）と [docs/development.md](../../docs/development.md) の図も直します。

### 操作ごとの確かめ（画面からの操作）

画面からの操作の共通の流れ（CSRF トークンを読み、送るたびに今の権限を確かめる）は、[docs/development.md「画面からの操作の共通の流れ」](../../docs/development.md#画面からの操作の共通の流れ) の図にあります。操作ごとの、確かめる権限と渡す先です（2026-12-16 に docs/development.md から移しました）。

| 操作 | 窓口 | 確かめる権限 | 渡す先 | 補足 |
|---|---|---|---|---|
| 運転のスタート・停止 | `POST /system/start`、`/system/stop` | operation | 配車 | 成功は 204。未認証は 401、仮パスワードの変更待ちと権限不足は 403、トークン不正は 400。運転状態の取得（`GET /system/status`）は通常ログインだけを確かめる |
| 搬送の取りやめ | `POST /transports/{id}/cancel` | transportCancel | 配車 | 搬送の段階に応じた結果を返す：`canceled`・`stoppingAfterTransfer`（受け渡しを終えてから止める）・`completingTransport`（最後まで終えて完了にする）・`notCancelable`。上位の窓口の取りやめ（docs/host-protocol.md）と同じ言葉（2026-12-16 にそろえた）。未知の搬送番号は 200 と `notFound`（2026-12-21） |
| 待たせている上位の頼みの取りやめ（ワークのコネクテッド） | `POST /transports/held/cancel`（中身は `{ "commandId" }`） | transportCancel | 上位との連携 | `canceled`・`notHeld`（もう配車へ頼んだか、終わった）・`unknownCommand` を返す。コマンド ID がないか読めなければ 400（`invalid`）。取りやめたことは、上位へ報告する。`/transports` は Vite の設定ですでに渡している（2026-12-15） |
| ストッカー設定の保存 | `POST /devices/{deviceId}/stocker-setting`（品種別個数） | stockerSetting | 消耗品の管理 | 権限不足のときは、設定を変えない |
| 置き場所の「確かめてください」を解く | `POST /devices/{deviceId}/plate-places/{place}/resolve-check` | stockUpdate | 消耗品の管理 | `resolved` か `notNeedingCheck` を返す。知らない装置は 200 と `notFound`（2026-12-21）、装置にない置き場所は 400。`/devices` は Vite の設定ですでに渡している |
| 消耗品の出庫・要確認の修正・指名・指名取消 | － | 消耗品操作権限 | 消耗品の管理・搬送計画 | － |
| 在庫の手入力（登録・修正・削除） | － | 在庫手入力権限 | 消耗品の管理・搬送計画 | － |
| キャリアの高さの設定・解除 | 対象パネルと高さ（解除時は null）を送る | 操作別の権限 | マップ | 公開中の版の受け渡しパネルに設定する。保存した高さ、解除結果、または変更できない理由を返す |
| AGV 本体と種類の登録・変更・削除、登録をそろえる | － | 要求された登録操作の権限 | AGV と種類の登録管理 | 交通整理と配車で AGV の登録が食い違い、「登録をそろえる」を選んだ場合も同じ流れ |
| 消耗品の構成の変更（加工の種類・品種・入庫の予定・装置・ステーション） | － | 構成画面の閲覧権限と、要求された作業の権限 | 消耗品の管理 | － |
| 緊急停止 | AGV のカード | emergencyStop | 交通整理 | 確認ダイアログを挟まずに送信を始める。受付結果は、状態による拒否とパネル予約による拒否を区別する。権限不足はカードに理由を出す |
| アラームクリア・位置リセット | AGV のカード | recovery | 交通整理 | 確認ダイアログで確定してから送信する。ほかは緊急停止と同じ |
| コントロールステータスの切り替え | AGV のカード | 現在と切り替え先がともにオート・割り当て停止なら controlBasic、それ以外は controlAdvanced | 配車・交通整理 | 画面を開いてから AGV の状態が変わる場合があるので、サーバーは交通整理が持つ現在の状態と、指定された切り替え先を組にして判定する。権限不足はカードに理由を出す |
| マニュアル操作（移動・単発動作・キャリア昇降） | マニュアル操作欄 | manual | 交通整理 | 操作結果、または状態による拒否を返す。権限不足はマニュアル操作欄に理由を出す |

マップ編集画面で下書きを開くとき（`GET /map/draft`）は、閲覧のみのロールでも通常ログインが済んでいれば取得できます。未ログインは 401、仮パスワードの変更待ちは 403 で、通常ログイン済みなら下書きの状態・公開版番号・キャリアの高さを返します。

マップの下書きは、保存・検証・公開のたびに現在の編集権限を確認します。検証後に権限が外れた場合も、公開時に拒否します。

```mermaid
sequenceDiagram
    participant Map as マップ公開処理
    participant Dispatch as 配車
    participant UI as 運転操作画面
    Map->>Dispatch: 停止を確認して公開を開始
    UI->>Dispatch: スタート要求
    Dispatch-->>UI: 200 mapPublishing（公開後の再操作を案内）
    Map->>Dispatch: 公開処理が終了
    Note over Dispatch: 停止を維持
    UI->>Dispatch: 利用者が再度スタート
    Dispatch-->>UI: 204
```

```mermaid
sequenceDiagram
    participant UI as マップ編集画面
    participant API as 画面用 API
    participant Store as 下書きの保存先
    UI->>API: セッション情報を取得
    API-->>UI: CSRF トークン
    UI->>API: トークンと操作内容を送信（保存・公開には版番号、公開担当者は下書き本体を省略）
    API->>API: ログイン状態・操作別の権限・トークンを確認（下書き本体の公開には編集権限も必要）
    alt 権限不足
        API-->>UI: 403（要求した操作の権限がないことを表示）
    else 認証・権限・トークンが有効
        alt 検証
            API-->>UI: 検証で見つかった問題の一覧
        else 保存
            API->>Store: 版番号が一致すれば保存
            Store-->>API: 保存結果と現在の版番号
            API-->>UI: 保存済み、または競合
        else 公開
            API->>Store: 現在の版番号と保存済みの共有下書きを取得
            API->>API: 版番号を照合し、本体省略時は共有下書きの存在を確認
            API->>API: 運転状態と AGV の停止を確認し、対象のマップを再検証
            API-->>UI: 公開した版番号、または公開できない理由
        end
    end
```

## 画面へ送る様子

画面へは、SignalR のハブ（`/hubs/screen`。`ScreenHub`）で、様子を丸ごと送ります。画面からの操作は、HTTP の窓口を通します。

- `ScreenFeed` は、様子を13種類に分けて持ちます。種類の一覧（送る名前、読み元、送る形、比べ方）は `ScreenTopics` の1か所にあり、つなぐとき、読み直すとき、今の様子を返すときは、一覧の順に回します。種類を足すときは、`ScreenTopics` の1行と、`ScreenSources` の読み元を足します。受け取る名前は `systemStatus`・`agvs`・`messages`・`map`・`equipment`・`transports`・`consumables`・`fleet`・`configuration`・`works`・`hostLink`・`workWatch`・`containers` です。
  - `containers`（`ContainersSnapshot`。2026-12-16 に追加。`Composition/Screens/ContainersView.cs`）は、消耗品のスタンダードの入れ物の一覧です：`{ "version", "containers": [{ "id", "kind", "place": { "kind", "serialNumber", "transportId", "lostReason" } }] }`。`place.kind` は `station`・`device`（`serialNumber`）、`agv`（`transportId`：積んだ搬送）、`lost`（`lostReason`：`idMismatch`・`transferInterrupted`・`restarted`）で、ほかの項目は null です。消耗品の閲覧（`viewConsumables`）があれば送ります。消耗品がインテグレーテッドなら空です。
  - `transports` の入れ物の搬送は、`purpose` が `container` で、`container`（`{ "id", "kind" }`。記録から外した入れ物なら `kind` は null）が付きます。上位の頼みの搬送なので、`hostRequested` は true です。
  - `hostLink`（`HostLinkSnapshot`。2026-12-14 に追加）は、画面の頭に出す、上位システムとの連携の様子です：`{ "version", "workMode", "consumableMode", "hostConnection", "workHost", "stoppedBy" }`。`workMode` と `consumableMode` は `standard`（スタンダード）・`connected`（コネクテッド）・`integrated`（インテグレーテッド）、`hostConnection` は `notLinked`（上位と連携していない）・`connected`（届いている）・`disconnected`（切れている）。上位とつないでいるとき、サーバーは起動したらすぐ報告か確かめを1回送り、その結果が出るまでの「まだわからない」あいだは `connected` と同じに送ります（`HostConnectionState.From`。様子の番号も進めない。2026-12-16）。モードは起動のときに決まり、動いているあいだは変わりません。運転状態と同じく、ログインしていれば、だれにでも送ります。
    - `workHost`（2026-12-15 に追加）は、ワークのインテグレーテッドで上位とつないでいるか（セルとしての窓口があるか）です：`none`（つないでいない。ほかのモードのときも）か `linked`。`linked` のとき、`hostConnection` は `connected` か `disconnected` です。
    - `stoppedBy`（2026-12-15 に追加）は、運転を止めたのはだれかです：`none`（スタートしている。または、上位とつなぐインテグレーテッドでないので、送らない）、`screen`（人が画面で止めた。起動のときの停止も。上位からは、スタートできない）、`host`（上位が止めた）。読み元は `WorkHostLinkPart.OperationHold`（`HostOperationHold`）で、送るのは `workHost` が `linked` のときだけです。
    - 連携の判定（2026-12-16 に追加。B7）：`workLinked`（ワークの搬送が上位と連携している：スタンダードかコネクテッド。画面は、ワークの上位の役割の画面と操作を出さない）、`consumableLinked`（消耗品の搬送が上位と連携している）、`workCellLinked`（ワークのインテグレーテッドで上位とつないでいる。`workHost` の `linked` と同じ）、`sendsReports`（上位へ報告を送る：どれかが連携しているか、つないでいる。画面は、頭に今のモードを出す）。決めるのは HostLink の Contracts の `HostLinkProfile`（`HostLinkScreenState` が、モードと `workHost` から作る）で、画面はモードを自分で比べず、この判定を使います。組み立ての判定（搬送計画を組み込むか、報告を送るか、コネクテッドの設定を確かめるか、スタンドアロンの設定の誤りを知らせるか、消耗品の上位の役割の操作を断るか、仮のワークの装置の動き）も、`HostLinkProfile` に聞きます。
  - `workWatch`（`WorkWatchSnapshot`。2026-12-14 に追加。`Composition/Screens/WorkWatchView.cs`）は、ワークのコネクテッドの見える化です（画面は、2026-12-15 から使っています。M2d-3。出し方は docs/screens.md）：`{ "version", "devices": [{ "serialNumber", "acceptSignals", "finishSignals", "accepting", "processing": [ワークの ID], "finished": [ワークの ID] }], "loaders": [{ "serialNumber", "signals", "accepting", "entered": [ワークの ID] }], "waiting": [{ "commandId", "workId", "source": { "kind", "serialNumber" }, "destination": { "kind", "serialNumber" }, "reason" }] }`。
    - 装置の `acceptSignals`（「受け入れできる」の知らせ）と `finishSignals`（「加工が終わった」の知らせ）は、それぞれ `neverHeard`（その種類の知らせを、まだ一度も受けていない。その種類の知らせは待たない）か `heard`（2026-12-15 に、知らせの種類ごとに分けました。前は `signals` の1つ）。どちらも `neverHeard` なら、知らせをまだ一度も受けていない装置で、ほかの項目は空です。ローダーの `signals` は、`neverHeard` か `heard` の1つのままです（ローダーは搬送を待たせないため）。`accepting` は、まだ使っていない「受け入れできる」の知らせがあるか（運ぶ途中の搬送が押さえているものも含む）。`processing` は加工中、`finished` は加工が終わって取りに来るのを待っているワークです。持てる数が 2 以上の装置では、同時に成り立ちます。`acceptSignals` が `heard` で、どれもなければ、空で、まだ「受け入れできる」と知らせていません。
    - `waiting` は、上位の頼みのうち、配車へ頼まずに待たせているものです（配車の搬送がないので、`transports` にはありません）。`reason` は `destinationNotAccepting`（搬送先の装置が受け入れできない）か `sourceNotFinished`（搬送元の装置の加工が終わっていない）、`kind` は `loader` か `device` です。配車へ頼んだあとの待ち（運転が停止、運べる AGV がいない）は、今までどおり `transports` に出ます。
    - `devices` と `loaders` は、ワークか地図の閲覧（`viewWorks`・`viewMap`）、`waiting` は搬送の閲覧（`viewTransports`）があれば送ります（なければ、その並びを空にします。どれもなければ送りません）。コネクテッドでなければ、どれも空です。
    - 先回りと時間の実績（M2d-2 で追加）：`devices` の1件ごとに、`expectedFinishAt`（加工が終わる見込みの時刻。見込みがなければ null）と、`pickupWaits`（装置の待ち時間の実績：`{ "todayCount", "todayAverageSeconds", "latestSeconds", "latestAt" }`。今日の実績がなければ `todayAverageSeconds` は null、まだ実績がなければ `latestSeconds` と `latestAt` は null）が付きます。`prepositions`（`[{ "deviceSerialNumber", "agv", "workId", "expectedFinishAt", "finishedAt" }]`）は、先回りで寄せている AGV です（1つの装置に1台。見積もりで寄せたものは `expectedFinishAt`、「加工が終わった」の知らせで寄せたものは `finishedAt` に時刻が入り、もう片方は null。2026-12-15）。`prepositions` も、ワークか地図の閲覧があれば送ります。
  - `works`（`WorksSnapshot`）には、画面からの入庫の指定を、どう扱うか（`screenDesignation`。2026-12-15 に追加）が付きます：`onScreen`（画面で指定する）、`byHost`（上位システムが指定するので、画面からは指定しない。ワークの中身を上位が持つときも）、`standingIn`（上位システムが指定する現場だが、上位とつながない設定か、通信が切れているので、上位の代わりに画面で指定できる）。読み元は `WorkHostLinkPart.ScreenDesignation`（`HostScreenDesignation`）で、画面は、これで「指定する」を出すかを決めます。入庫の指定をするもと（`designationSource`）は、今までどおり送ります。
- 後始末のたびに、読み元（`ScreenSources`。`FlowHubSystem` の `ReadAgvs` など）を読み直し、変わった種類だけ番号を進めて送ります。画面は、古い番号の様子を捨てます。
- 送る前に、`ScreenAccess.Project` が、つないでいる利用者のパーミッションで中身を絞ります（例：`viewMap` だけの利用者には、AGV の様子から搬送を外す）。画面がつないだときの最初の様子も、同じ絞り方です。画面に出す項目を隠したときは、「ない」と区別できる隠した印を付けます（AGV の `transportHidden`、品種の `stockedHidden`）。
- **ワークの搬送が上位と連携しているとき（スタンダード・コネクテッド）は、ワークの中身を画面へ送りません**（中身は上位が持つ。扱うのは ID と場所だけ。2026-12-15 に決定。docs/domain/host-link.md「モードごとの原則に合わせて決めたこと」の 2）。だれが持つかは `WorkContentsHolder`（`WorkHostLinkPart.WorkContents`。組み込まなければ `System`、組み込めば `Host`）で、組み立てが、画面へ送るもと（`FlowHubSystem.ReadWorks`・`ReadScreenConfiguration`・`ReadTransports`）に添えます。ワークの記録の持ち方は変えず、画面へ送る形にするときに落とします。
  - `works`：ワークの `stage` を `heldByHost`（中身を上位が持つので送らない）にし、レシピ・サイズ・優先度・工程の数を送らず、装置の上の `phase` を `notTracked` にします（要確認 `needsCheck` は、そのまま送る）。レシピとサイズの一覧（`recipes`・`sizes`）は空、入庫の指定をするもと（`designationSource`）は `heldByHost`、画面からの入庫の指定の扱い（`screenDesignation`）は `byHost`、印 `contentsHeldByHost` を `true` にします（`WorksSnapshot.From`、`WorkWire.WithoutContents`）。ID、仮の ID か、所在、形、入庫のもと、時刻、所在を直すときに選べるローダーと装置は、送ります。
  - `transports`：運んでいるワーク（`work`）は ID だけにし、印 `contentsHeldByHost` を `true` にします（`TransportWorkView.WithoutContents`。レシピを指定していないワークとは、印で見分ける）。
  - `configuration`：レシピの一覧（`recipes`）は空、入庫の指定をするもと（`workDesignationSource`）は `heldByHost` にします（装置のワークの設定、ローダー、ワークのサイズ、キャリアの種類は送る）。
  - コネクテッドの見える化（`workWatch`：装置の知らせで知った、加工中・加工が終わったワークの ID、待ち時間、先回り）は、「見せる」に当たるので、今までどおり送ります。
- ロールやパーミッションを保存したら（ロールのパーミッション、ロールの名前と時間、利用者のロール）、`UserLoginEndpoints` が、そのロールを持つ利用者（利用者のロールを変えたときは、その人）の画面とのつながりを `ScreenConnections.Disconnect` で切ります。画面はつなぎ直し、パーミッションを読み直します（docs/screens.md「共通の認可規則」）。ロールを消すのは、だれも持っていないときだけなので、切るものはありません。デフォルトのロールを変えても、今いる利用者のパーミッションは変わらないので、切りません。
- 利用者の情報（パーミッション）は、`ScreenHub` が画面がつないだときに1回だけ読んで `ScreenConnection.Account` に覚え、`HubScreenBroadcast` は送るたびに読み直しません（R17。2026-12-21 にユーザーが決定）。そのかわり、仮パスワードを出し直したとき（その人）と、自分のパスワードを変えたとき（その人）も、`UserLoginEndpoints` が画面とのつながりを切ります。読み終えるまでの画面には送りません。読む前に一覧に入れるので、読んでいるあいだに切られても取りこぼしません。
  - ロールの保存のあと、だれがそのロールを持つかを読む（利用者の一覧を読む）のに失敗したら、保存は済んでいるので「保存した」を返し、`RoleScreenDisconnection` が、つながりを切れなかったことをログと画面（利用者の管理者。`NoticeAudience.Administrators`）で知らせます（2026-12-12 に決定。文は、古い記録を消せなかったときの `HistoryPurger` の知らせに合わせています）。
- 送る形は `Composition/Screens/` の `…Snapshot`（番号つきの丸ごと）と `…View`・`…Wire`（中の1件）です。コンテキストの公開の形を、画面の言葉（`"idle"`、`"auto"` など）に写します。
- 送るのは、画面ごとの送り口です（2026-12-22）。`HubScreenBroadcast` は、画面ごとの送り口（`ScreenConnection.Outbox`）に様子を足すだけで待たず、`ScreenSender` が画面ごとに順に送ります。受け取りに来ない画面（電波の切れたスマートフォンなど）が1つあっても、ほかの画面への配信と、操作の後始末を待たせません（前は、全部の画面が受け取るまで待っていたので、ほかの画面への配信が10秒近く止まることがありました）。
- 5秒待っても送れない画面は、警告をログに残して切ります。画面は、つなぎ直して最新の様子を受け取ります。

## 購読者（イベントを文にするもの）

`Subscriptions.cs` の `ApiSubscriptions.Register` に、組み立てが購読するイベントを、1行ずつ明示的に書いてあります（今は 45 個）。登録はここだけです。購読者のクラスは、`Subscribers/` の、イベントを公開するコンテキストごとのファイルにあります（名前空間は `FlowHub.Api` のまま。ログの分類の名前を変えないため）。

- 1つのイベントに、1つの購読者のクラス（`…Notifier`。`IEventSubscriber<TEvent>`）があります。ログに残し（`EventId`・`CorrelationId`・`CausationId` つき）、画面のメッセージ（`INoticeBoard.PostAsync`）に、題、文、見せる相手（`NoticeAudience.WithPermission("view…")`）を付けて残します。
- ログだけに残すものは `…Logger` です（`AgvDetouredLogger`、`PlanningDecidedLogger`、`WorkTransportRequestedLogger`。選んだ理由を残す）。
- `AgvAutoRegisteredNotifier` だけは、知らせたあとに AGV の登録の様子を読み直します（`FleetCatalog.ReloadAsync`）。
- 購読者は、状態を変えず、別のイベントも出しません。画面へ送るのは、イベントを届け終えたあとの後始末です。
- 上位との連携のイベント（報告を捨てた `HostReportsDropped`、上位へ送れなくなった・送れるようになった `HostConnectionChanged`）の購読は、同じファイルの `ApiSubscriptions.RegisterHostLink` に書いてあります（上位と連携するときだけ、イベントが出ます）。コネクテッドの、頼みを待たせた `HostTransportHeldBack` と、待たせていた頼みを配車へ頼んだ `HostTransportReleased` は、判断のわけをログに残します（`HostTransportHeldBackLogger`・`HostTransportReleasedNotifier`。待っているわけは、上位への報告と、画面の `workWatch` に出ます）。待たせる期限（`HostLink:HoldLimit`）を過ぎて、知らせを待たずに配車へ頼んだとき（`HostReleaseBasis.HoldLimitPassed`）だけは、ふつうでない動きなので、`HostTransportReleasedNotifier` が、画面のメッセージ「待たせる期限を過ぎたので、装置の知らせを待たずに運びます」も出します（搬送の閲覧の人へ。2026-12-15）。コネクテッドの、先回りの判断をした `HostPrepositionChanged`（見積もった、寄せ始めた、寄せられずに待っている、やめた）も、判断のわけをログにだけ残します（`HostPrepositionChangedLogger`。寄せている AGV と、加工が終わる見込みは、画面の `workWatch` に出ます）。先回りを見直すタイマーの処理が失敗したら、交通整理や配車のタイマーと同じく、ログと画面で知らせます（`WorkHostLinkPart.AttachTimerFailures`）。セルとしての窓口（上位とつなぐインテグレーテッド）の判断をした `HostCellDecided`（上位の入庫の指定を受けるか断るか、入庫の前に覚えた指定を当てるか、画面からの指定、指定の取り消し、上位からのスタートを受けるか断るか、停止）も、判断のわけをログにだけ残します（`HostCellDecidedLogger`。上位へは、答えと報告で伝えています）。報告を捨てた・上位へ送れなくなったの知らせは、セルとしての窓口でも同じに出ます。
- イベントを足したら、公開する側のコンテキストの Contracts にイベントを足し、`Subscribers/` のそのコンテキストのファイルに購読者のクラスを、`Register` に1行を足し、`tests/FlowHub.Api.Tests/WarningSubscriptionsTests.cs` にテストを足します。

## 仮の相手（本物の通信ができるまで）

装置・ステーション・上位システムとの通信の形は、まだ決まっていません（[docs/open-issues.md](../../docs/open-issues.md)）。それまでは、仮の相手の組（`SimulatedPartners`）で代わりをします。組の中は、次の3つです。

- 消耗品の装置・ステーション・上位システム（補充など）：[FlowHub.Simulator](../FlowHub.Simulator/README.md) の `ConsumablePartnersSimulator`。通知は `ConsumablesSimulationTarget` が消耗品の管理へ渡します。
- ワークを扱う装置とローダー：`WorkEquipmentSimulator`。
  - 受け渡しの許可を受けたら、装置の受け渡しの待ち時間のあとに、完了を知らせます。
  - 装置からワークを積み終えたら、その装置の「受け入れできる」を知らせます。
  - 加工のリクエストを受け、加工の待ち時間のあとに「加工が終わった」を知らせます。
  - ワークのコネクテッドでは（`HostDirectsProcessing`。組み立てが、設定のモードから決めて渡す）、このシステムは加工のリクエストを出さないので、装置に降ろし終えたら、上位が加工を頼んだものとして、加工の待ち時間のあとに「加工が終わった」を知らせます（仮の上位は、装置に加工を頼まないため）。知らせは、ワークの記録ではなく、上位との連携へ渡ります。
  - ローダーに出庫したワークは、取り出す待ち時間のあとに「取り出された」と「出庫を受け入れできる」を知らせます。
  - 起動したときは、装置の「受け入れできる」とローダーの「出庫を受け入れできる」を知らせます。
  - 設定の間隔（`Simulator:WorkEntryInterval`）ごとに、設定のあるローダーへ、置ける数に空きがあれば「入庫した」を知らせます（ID は `SIM-000001` からの通し番号）。ワークの搬送が上位と連携しているとき（`WorkMode` がスタンダードかコネクテッド）は、出しません（入庫は上位が受ける。2026-12-15 に決定）。
- 振り分け：`TransferGatewayRouter`。

組み立ては、外の相手を「組」（`IExternalPartners`）としてだけ扱います。組が持つのは、ポートの実装（`Transfers`：`ITransferGateway`、`Stations`：`IStationGateway`、`Upstream`：`IUpstreamGateway`、`WorkProcessing`：`IWorkProcessingGateway`）、知らせる先をつなぐこと（`Attach`）、起動したときの知らせ（`StartAsync`）、知らせ終えるまで待つこと（`WhenIdleAsync`）です。

- 本物の通信ができたら、Gateway の実装で組を作り、`FlowHubSystem.StartAsync(settings, createPartners, …)` に、その組を作る関数を渡します。今の `StartAsync(settings, …)` は、仮の相手の組を作る関数を渡します。
- 組を選ぶ設定は、まだありません（選べる組が1つしかなく、設定の名前や既定値は振る舞いの仕様なので、本物ができたときに決めます）。
- **搬送の頼みと報告の相手の上位システム** は、この組の外です（通信の形が決まって、本物があるため）。上位と連携するモードと、インテグレーテッドで上位とつなぐ設定では、上位へ報告を送るポートを、設定した上位の URL へ送る本物（Gateway の `HttpHostReportSink`）にします。設定の `Simulator:UseHost` が `true` のときだけ、仮の上位（Simulator の `HostSimulator`）にします（`HostReporting.CreateSink`）。仮の上位は、上位の代わりに頼みを出す入り口も持ち、組み立てが、上位との連携の窓口（搬送の頼みの窓口か、セルとしての窓口の、どちらか片方）と後始末につなぎます。

## メトリクス

- `Observability/FlowHubMetrics.cs` が、メーター `FlowHub` で数を出します（製品化の P2。一覧は [docs/domain/system.md「メトリクス」](../../docs/domain/system.md#メトリクス2026-12-21-に決定)）。
- 様子の数（割り当て待ち、AGV の状態と予約待ち、上位へためた報告）は、読まれたときに、配車・交通整理の読み口と、上位への報告の帳面から数えます。起きたことの数（割り当てまでの時間、外との通信の失敗）は、`Subscribers/MetricsSubscribers.cs` がイベントを受けて記録します（購読は `Subscriptions.cs` の `RegisterMetrics`）。
- 割り当てまでの時間は、配車の割り当ての知らせ（`TransportAssigned`）の、頼まれた時刻（`RequestedAt`）から測ります。
- 応答時間は、ASP.NET Core が標準で出す `http.server.request.duration` を使います。
- 読み方の例：`dotnet-counters monitor -n FlowHub.Api --counters FlowHub,Microsoft.AspNetCore.Hosting`

## ログの保存

製品化の P3（仕様は [docs/domain/system.md「ログの保存」](../../docs/domain/system.md#ログの保存2026-12-21-に決定)）。`Program.cs` が `FlowHubLogging.Configure` で組み立てます。

| ファイル | 中身 |
|---|---|
| `Observability/FlowHubLogging.cs` | 組み立て。ファイルの口を足し、ログにトレースの情報（トレース ID、タグの相関 ID）を添えさせ、Windows ではイベントログの口をエラー以上に絞る。`ListenToTraces` で、イベントを届ける流れと HTTP の要求のトレースを作らせる |
| `Observability/JsonFileLoggerProvider.cs` | ファイルの口（設定の名前は `File`）。ログを出した側は待たせず、ためた行を1つの係が書く。あふれた数と、書けないことを知らせる |
| `Observability/JsonLogLine.cs` | 1件を JSON の1行にする（副作用のない計算） |
| `Observability/RollingLogFile.cs` | 日ごとのファイル、大きさで次のファイルへ、古いファイルを消す |
| `Observability/FileLogSettings.cs` | 設定（`Logging:File`）を読む |

- 起動に失敗しても、`await using` でアプリを片付けるので、そこまでのログはファイルに書き終えます。

## 設定（appsettings の項目）

`FlowHubSettings.Read` が読みます。書いていないものは既定値です。**設定のキーと既定値の表は、ここが1つだけのもとです**（ほかの文書は、ここを指し、キーと既定値の表を写しません）。仮の相手の待ち時間（`Simulator:…`）の既定値は、仮の値です。

| 項目 | 中身 | 既定 |
|---|---|---|
| `Kestrel:Endpoints:Http:Url`・`Kestrel:Endpoints:Https:Url`・`…:Https:Certificate:…` | 待ち受ける場所と証明書（ASP.NET Core の決まり）。**本番の画面のログインには HTTPS が要る**（docs/service.md） | `http://localhost:5000` |
| `Logging:File:Directory`・`RetentionDays`・`MaxFileSizeMegabytes` | ログのファイルを置くフォルダー（相対ならアプリのフォルダーから）、残す日数、1つのファイルの大きさの上限（MB） | `logs`、90、100 |
| `Database:Provider`・`ConnectionString`・`SqliteDirectory` | DB の種類（`PostgreSql` か `Sqlite`）、PostgreSQL の接続文字列、SQLite のフォルダー | `PostgreSql`、なし、`data` |
| `Traffic:Planning:Horizon` | 全台の経路を計画する時間の長さの上限（計算の上限） | 10分 |
| `Traffic:Planning:ImprovementBudget` | 止まらない計画ができたあと、改善にかけてよい時間の上限（計算の上限） | 0.2秒 |
| `Traffic:Planning:EmergencyStopReplanDelay` | 緊急停止中の AGV を、障害物にして計画を立て直すまでの時間（止まった時刻から） | 1分 |
| `Traffic:Planning:WaitCycleDelay` | 待ちの輪が続いたら、知らせて計画を立て直すまでの時間 | 10秒 |
| `Traffic:Planning:ChargeStartGrace` | 充電ピンのあるパネルに止まってから、充電していなければ「充電できていない」にするまでの時間 | 30秒 |
| `Traffic:AgvEndpoints:CommandWait` | AGV がコマンドを取りに来たときに待つ時間 | 25秒 |
| `Traffic:ContactLossAfter` | AGV から GET も通知も来なくなってから、通信が切れているおそれにするまでの時間。**このキーの1つだけを読む**（2026-12-16。`Traffic:Planning:ContactLossAfter` は使わないキーで、書いてあれば、起動のときにログと画面（管理者）で知らせる） | 60秒 |
| `Consumables:PlateAnswerTimeout` | プレートを作れるかのステーションの応答を待つ時間（頼んだ時刻から。DB に残すので、再起動のあとも続きから数える）。過ぎたら、ステーションの閲覧の人へ1回知らせる（2026-12-16 に足した） | 5分 |
| `Simulator:DeviceTransferDelay` | 仮の相手：装置に受け渡しの許可を出してから、完了を通知するまで | 10秒 |
| `Simulator:StationTransferDelay` | 仮の相手：ステーションに受け渡しの許可を出してから、完了を通知するまで | 10秒 |
| `Simulator:ShipmentDelay` | 仮の相手：出庫を頼んでから、「出た」を通知するまで | 10秒 |
| `Simulator:DiscardDelay` | 仮の相手：使い終えた消耗品がステーションに戻ってから、廃棄品として排出したと知らせるまで | 10分 |
| `Simulator:ReplenishmentDelay` | 仮の相手：補充を頼んでから、入庫するまで | 60秒 |
| `Simulator:ReplenishmentStation` | 仮の相手：補充を入庫するステーション | なし（ID の順で一番目） |
| `Simulator:SpreadReplenishment` | 仮の相手：補充を入れるステーションを、頼みごとに順に替えるか（`Simulator:ReplenishmentStation` を書けば、そちらを使う） | `false` |
| `Simulator:PlateAnswerDelay` | 仮の相手：プレートを頼んでから、作れるかを応えるまで | 5秒 |
| `Simulator:PlateMakeDelay` | 仮の相手：作れると応えてから、できたと知らせるまで | 30秒 |
| `Simulator:PlateUseDuration` | 仮の相手：装置にプレートを降ろしてから、回収を指示するまで | 5分 |
| `Simulator:WorkProcessingDelay` | 仮の相手：ワークの加工をリクエストしてから、「加工が終わった」まで（`WorkEquipmentSimulator` が使う） | 60秒 |
| `Simulator:WorkTakeOutDelay` | 仮の相手：ローダーに出庫してから、「取り出した」まで（`WorkEquipmentSimulator` が使う） | 30秒 |
| `Simulator:WorkEntryInterval` | 仮の相手：ローダーにワークを入庫する間隔（`WorkEquipmentSimulator` が使う）。0 以下なら入庫しない。ワークの搬送が上位と連携しているとき（`HostLink:WorkMode` が `Standard` か `Connected`）は、この間隔を書いてあっても入庫しない | 0（入庫しない） |
| `Simulator:UseHost` | 上位と連携するモードと、インテグレーテッドで上位とつなぐ設定で、上位の代わりに仮の上位（Simulator の `HostSimulator`）を使うか。使うと、報告を上位の URL へ送らずに、プロセスの中で受ける（上位の URL とキーは、なくてよい） | `false`（使わない） |
| `InitialData:Path` | 開発用の初期データのファイル（アプリのフォルダーからの場所） | なし（入れない） |
| `System:StartOnLaunch` | 起動したらすぐスタートにするか（開発用）。マップが公開されていなくて断られたら、停止のまま、ログと画面（地図の閲覧。2026-12-16 に宛先をそろえた）で「マップを公開してください」と知らせる（`LaunchStart`） | `false`（停止から始める） |
| `Notifications:Capacity` | 画面のメッセージを、新しいほうから何件残すか（起きたことの知らせと、待ちの知らせの、それぞれ）。1 より小さければ、起動を止める（数の設定。docs/domain/system.md「設定の誤りの基準」） | 200 |
| `Map:MinimumCrossDistanceMm` | マップの検証で、十字の交点の間に求める最小の距離 | Map の既定 |
| `Consumables:HistoryRetentionDays` | 消耗品のこれまでの動きを残す日数（1以上） | 365 |
| `Identity:OperationRetentionDays` | 画面の操作の記録を残す日数（1以上） | 365 |
| `External:CallTimeout` | 外部との通信を待つ時間 | 10秒 |
| `Station:PickTimeout` | ステーションが出す消耗品の ID を返すのを待つ時間 | 30秒 |
| `Station:PickRetryAfter` | ステーションが出す消耗品の ID を返さなかったときに、1回だけ判断し直すまでの時間 | 1分 |
| `Dispatching:TransferOverdueAfter` | 受け渡しが終わらないと知らせるまでの時間 | 5分 |
| `Consumables:ReplenishmentOverdueAfter` | 補充を頼んでから、入庫されないと知らせるまでの時間（待ちはじめから数える） | 60分 |
| `Consumables:ShipmentOverdueAfter` | 出庫を頼んでから、出ないと知らせるまでの時間（頼んだ時刻から数える） | 60分 |
| `HostLink:WorkMode`・`HostLink:ConsumableMode` | 上位システムとの連携のモード（ワークの搬送、消耗品の搬送）。`Standard`（スタンダード）、`Connected`（コネクテッド）、`Integrated`（インテグレーテッド）。大文字と小文字は区別しない。古い値（`NotLinked` など）は読み替えず、読めない値として扱う。読めない値と、まだ作っていないモード（消耗品の `Connected`）は、起動を止める。消耗品の `Standard` は、消耗品の搬送計画の代わりに、入れ物の記録と上位との連携（消耗品）を組み込む（2026-12-16）。ワークの `Connected` は、スタンダードに、装置とローダーの知らせを受けて頼みを待たせることを足す | `Integrated` |
| `HostLink:WorkHost` | ワークのインテグレーテッドで、上位とつなぐか。`None`（つながない。スタンドアロン）か `Linked`（つなぐ。セルとしての窓口を組み込む）。大文字と小文字は区別しない。読めない値（空の文字も）は、起動を止める。`Linked` なのに、上位の URL（`HostLink:HostUrl`）かキー（`HostLink:ApiKey`）がなければ、起動を止める（仮の上位を使うときを除く）。ワークのモードがスタンダード・コネクテッドのときは、書いてあっても読まない | `None` |
| `HostLink:ReportCapacity` | 上位へ届く前の報告を、ためておく上限（件数）。超えたら古いものから捨てて、画面で知らせる。1 より小さければ、ワークのスタンダード・コネクテッドと、インテグレーテッドで上位とつなぐときの起動を止める | 10,000 |
| `HostLink:ReportRetryAfter` | 上位へ届かなかった報告を、送り直すまでの間隔（上位の返事を待つ時間は `External:CallTimeout`） | 10秒 |
| `HostLink:CheckInterval` | 送る報告がないあいだ、中身のない確かめを上位へ送る間隔（届いたかで、上位との通信が切れているかを決める） | 30秒 |
| `HostLink:PrepositionGiveUpAfter` | ワークのコネクテッドの先回りで、加工が終わる見込みの時刻（「加工が終わった」が来たあとは、加工が終わった時刻）を過ぎてから、その装置から積む頼みが来ないまま、先回りをやめるまでの時間。0 以下か読めない値なら、既定で動き、起動のときにログと画面で知らせる（コネクテッドのときだけ） | 5分 |
| `HostLink:HoldLimit` | ワークのコネクテッドで、装置の知らせを待たせている頼みの期限（頼みを受けた時刻から数える）。過ぎたら、知らせを待たずに、スタンダードと同じに運び、画面のメッセージ（`HostTransportReleasedNotifier`）と上位への警報で知らせる。0 以下か読めない値なら、既定で動き、起動のときにログと画面で知らせる（コネクテッドのときだけ） | 30分 |
| `HostLink:PickupWaitRetentionDays` | ワークのコネクテッドで、装置から取りに来るまで待った時間の記録を残す日数。1 より小さければ、ワークが上位と連携するモードのときに、起動を止める | 365日 |
| `HostLink:HostUrl` | 報告と確かめを送る先の、上位の URL（http か https の、絶対の URL）。上位と連携するモードか、インテグレーテッドで上位とつなぐ設定（`HostLink:WorkHost=Linked`）で、ないか読めなければ、起動を止める（仮の上位を使うときを除く） | なし |
| `HostLink:ApiKey` | 上位からの窓口（`/host/…`）を守るキー。上位は、ヘッダー `X-FlowHub-Key` に付ける。上位と連携するモードか、インテグレーテッドで上位とつなぐ設定で、なければ、起動を止める（仮の上位を使うときを除く）。なければ、窓口はすべて 401。ログには出さない | なし |
| `HostLink:PreviousApiKey` | キーを入れ替えるあいだだけ、一緒に受け付ける、前のキー（docs/service.md）。`HostLink:ApiKey` がなければ効かない | なし |
| `Identity:SetupPassword` | 初期設定のパスワード。初期設定が済んでいないのに書いていなければ、起動を止める | なし |
| `Identity:Administrator:IdleTimeout`・`Identity:Setup:IdleTimeout` | 操作がないままログインしておける時間 | 8時間 |
| `Identity:LoginFailureLimit`・`LockDuration`・`MinimumPasswordLength` | ログインの失敗でロックする回数、ロックする時間、パスワードの最小の長さ | 5回、15分、8文字 |

- 上位システムとの通信の設定（`HostLink:HostUrl`、`HostLink:ApiKey`）も、モードの設定と同じく、誤っていても既定では動かしません。モードを確かめたすぐあと（DB を開く前）に確かめ、どの設定が悪いかをログ（Error）と例外のわけに残して、起動を止めます（`HostConnectionCheck`）。上位と連携する種類がなく、インテグレーテッドで上位とつなぐのでもなければ、確かめません。`Simulator:UseHost` が `true` なら、URL は使わず、キーもなくてよいです（docs/domain/host-link.md「上位との通信の方式」）。
- 待つ時間（`External:CallTimeout` など。`HostLink:ReportRetryAfter` と `HostLink:CheckInterval`、`Traffic:Planning:*`、`Traffic:AgvEndpoints:CommandWait`、`Consumables:PlateAnswerTimeout` も）は `"00:00:10"` の形で書きます。0 以下か読めない値なら、既定の時間で動き、起動したときにログと画面（管理者）で知らせます（`TimeoutSetting`。`FlowHubSettings.TimeoutSettings` がすべての時間の設定。2026-12-16 に、`Traffic:Planning:*` と `CommandWait` も同じ扱いにした。前は、そのまま読み、0 ならそのまま、読めなければ起動の途中で例外になっていた）。期限の数え始めと、過ぎたときの扱いの決まりは docs/domain/system.md「期限の共通の決まり」、どの設定の誤りで起動を止めるかは「設定の誤りの基準」です。
- 書いてあっても読まないキー（今は `Traffic:Planning:ContactLossAfter`）は、起動のときにログ（Warning）と画面（題「設定の誤り」。管理者へ）で知らせます（`FlowHubSettings.UnusedKeys`、`StartupWarnings.SettingsAsync`）。
- 上位システムとの連携のモード（`HostLink:WorkMode`、`HostLink:ConsumableMode`）は、待つ時間と違って、誤っていても既定では動かしません。起動のはじめ（DB を開く前）に確かめ、どの設定のどの値が悪いかをログ（Error）と例外のわけに残して、起動を止めます（`HostLinkModeCheck`。docs/domain/host-link.md「上位システムとの連携のモード（スタンダード、コネクテッド、インテグレーテッド）」）。空の文字も、読めない値です。搬送計画（ToolPlanning、WorkPlanning）は、その種類のモードが「インテグレーテッド」のときだけ組み込みます（`ToolPlanningPart`、`WorkPlanningPart`）。上位との連携（HostLink）は、ワークの搬送のモードがスタンダードかコネクテッドのとき（搬送の頼みの窓口）と、インテグレーテッドで上位とつなぐとき（セルとしての窓口）に組み込みます（`WorkHostLinkPart`。上の「上位との連携の3つの形」）。
- インテグレーテッドで上位とつなぐかの設定（`HostLink:WorkHost`）も、モードの設定と同じ流儀です。モードを確かめたすぐあとに確かめ（`WorkHostCheck`）、ワークのモードがインテグレーテッドで読めない値なら、ログ（Error）と例外のわけに残して、起動を止めます。続けて、上位との通信の設定を確かめます（`HostConnectionCheck.Require` に、上位とつなぐかを渡す）。
- **上位とつながないインテグレーテッドなのに、入庫の指定をするもとが「上位」** になっているときは、起動を止めずに、ログ（Warning）と画面のメッセージ（題「設定の誤り」。利用者の管理者へ）で知らせ、画面で指定できるようにして動かします（`StartupWarnings.DesignationSourceWithoutHostAsync`。文は `DesignationSourceWithoutHost`。2026-12-15）。入庫の指定をするもとが「画面」なら、何も知らせません。
- ワークのスタンダード・コネクテッドでは、画面の、上位の役割の操作（`POST /works/{id}/designate`・`priority`・`retry-processing`、`POST /configuration/recipes`・`recipes/{id}/edit`・`recipes/{id}/delete`・`work-designation-source`）を断り、結果 `hostRole`（上位の役割だから断る）を返します（何も変えません）。現場の操作（仮の ID を直す、取り除いた、所在の手直し、搬送の取りやめ、運転のスタートと停止）は受けます。運転を停止にしたときは、上位との連携へ伝えます（配車が、停止をイベントで出さないため）。インテグレーテッドで上位とつないでいるとき（セルとしての窓口）は、これらの操作を、インテグレーテッドの今までどおり画面から受けます（入庫の指定だけ、入庫の指定をするもとと、上位との通信の様子で決まります。上の「HTTP の窓口」）。上位とつながないインテグレーテッド（スタンドアロン）では、入庫の指定をするもとを「上位」にする頼み（`work-designation-source` の `upstream`）を断り、結果 `noHostLink` を返します（何も変えません。「画面」にはできます。`WorkHostLinkPart.UpstreamDesignation`。構成の様子 `configuration` には `upstreamDesignation`：`selectable`｜`noHostLink` を添えます。2026-12-16）。所在の手直し（`POST /works/{id}/location`）は、スタンダードでは、所在だけを直します（`{ "kind": "loader" | "device", "serialNumber" }`。レシピを持たないので、加工の段階と終わった工程の数は受け付けません。`IWorkRecordDesk.CorrectPlaceAsync`）。所在の変化は、上位へ報告します。画面（frontend）の出し分けは、まだありません（docs/plan.md の M2b の残り）。画面のためのサーバー側の口（今のモードと、上位との通信の様子）は、`GET /system/host-link` と SignalR の `hostLink` です。
- **中断した上位の頼みの搬送**（要求元が上位との連携。`HostRequestedTransports`）は、やり直し（`POST /transports/{id}/retry`）を断り、結果 `hostRequested`（上位の頼みの搬送だから断る）を返します（配車へは頼みません。取りやめ `cancel-interrupted` は受けます。2026-12-15 に決定。docs/domain/dispatching.md「中断した搬送のやり直しと取りやめ」）。画面へ送る搬送の一覧（`transports`）の1件ごとに、上位の頼みの搬送か（`hostRequested`）を入れるので、画面は「やり直す」を出しません。
- **待たせている上位の頼みの取りやめ**（コネクテッド）：`POST /transports/held/cancel`（中身は `{ "commandId": "C-1" }`。パーミッションは、搬送の取りやめと同じ `transportCancel`）。上位との連携（`WorkHostLinkPart.CancelHeldAsync` → `HostWorkLinkService.CancelHeldAsync`）が、取りやめて、上位へ「取りやめた」と報告します。結果は `canceled`・`notHeld`（もう配車へ頼んだ、または終わった）・`unknownCommand`（上位と連携していないときも）。コマンド ID がないか読めなければ、400（`invalid`）です（2026-12-15）。
- `Identity:` のログインと初期設定の項目は、`IdentitySettings` がまとめて読み（回数・時間・文字数が 0 以下なら、窓口を開くときに例外）、`UserLoginEndpoints` と `SetupEndpoints` に渡します。初期設定のパスワードは値を外に出さず、合っているかだけを答えます。
- 開発用の設定（`appsettings.Development.json`）は、SQLite、初期データ、起動したらスタート、ワークの入庫が2分ごと、です。

## 初期データ

`InitialData/initial-data.json` は、開発用の見本です。中身は、マップ、AGV の種類と AGV、消耗品の構成（`consumables`）、ワークの設定（`works`：サイズ、フレームの種類、装置のワークの設定、ローダー、レシピ、形ごとのキャリアの種類）です。

- `InitialDataSeeder.SeedIfEmptyAsync` が、DB が空のときだけ入れます。
- 中身が正しくなければ、問題をログに残して、起動を止めます。
- 見本の中身の説明は、[docs/development.md](../../docs/development.md) にあります。

## テスト

テストは `tests/FlowHub.Api.Tests` にあります。

```
dotnet test --project tests/FlowHub.Api.Tests
```

| ファイル | 確かめること |
|---|---|
| `FlowHubSystemTests.cs` | 組み立てて起動し、HTTP の窓口とハブを通して確かめる（SQLite のファイルと、本物の HTTP サーバーを使う） |
| `InitialDataTests.cs` | 初期データの検証と、入れたあとの動き |
| `WarningSubscriptionsTests.cs` | 購読者がイベントをログと画面のメッセージにすること |
| `ScreenFeedTests.cs`・`ScreenTopicTests.cs`・`ScreenAccessTests.cs`・`AgvSnapshotTests.cs`・`WorksViewTests.cs` | 画面へ送る様子の番号の進め方、絞り方、形 |
| `ScreenPermissionChangeTests.cs` | ロールやパーミッションを保存したら、そのロールの人の画面だけを切る |
| `EndpointHost.cs`、`TransportEndpointsTests.cs` | 画面の窓口を1つだけ開く小さなサーバー（システムを起動せず、窓口に渡す相手は偽物。守り方は本物と同じものを通る）と、それで試す搬送の窓口。インターフェースだけを受け取る窓口は、これで試せる |
| `IdentitySettingsTests.cs` | ログインと初期設定の設定の読み方 |
| `MessageSeenEndpointsTests.cs` | どこまで見たかを読み進め、ほかの端末でも同じこと。断る頼み |
| `WorkEquipmentSimulatorTests.cs` | ワークの仮の相手の入庫と加工（コネクテッドでは、降ろし終えたら加工を始める） |
| `WorkHostSettingTests.cs` | インテグレーテッドで上位とつなぐかの設定（書いていなければつながない、大文字と小文字を区別しない、インテグレーテッドで読めない値は起動を止める、スタンダードとコネクテッドでは読まない）と、上位とつなぐときの上位の URL とキーの確かめ（なければ起動を止める、仮の上位ならなくてよい、つながなければ確かめない） |
| `FlowHubSystemConsumableStandardTests.cs` | 消耗品のスタンダードの組み立て（消耗品の搬送計画を組み込まずに入れ物の記録と窓口を組み込む、上位の頼みで入れ物を運び画面の搬送の一覧に出す、画面の取りやめ・取り除いたを上位へ報告する、消耗品の上位の役割の構成の操作を断る、ワークもスタンダードなら報告の帳面を分け合い連番が1つにつながり AGV の警報と運転の状態を1回だけ報告する、画面のメッセージ、ワークと消耗品の窓口が互いの搬送を扱わない） |
| `FlowHubSystemWorkCellTests.cs` | インテグレーテッドで上位とつなぐ組み立て（ワークの搬送計画を組み込んだままセルとしての窓口を組み込む、URL とキーがないときと読めない値のときは起動を止める、入庫したワークを上位へ報告して上位の指定を当てる・入庫の前の指定は入庫したら当てる、セルとしての窓口はキーで守って受け、搬送の頼みの窓口は「連携していない」と断る、上位との通信が切れているあいだだけ画面で指定できて、つながったら上位へ報告する、上位が止めたものは上位からスタートでき、人が画面で止めたものはできない）と、上位とつながない設定で入庫の指定をするもとが「上位」のときの起動の知らせ（「画面」なら知らせない） |
| `HostLinkModeSettingTests.cs`・`HostConnectionSettingTests.cs`・`FlowHubSystemHostLinkTests.cs`・`PlanningPartTests.cs` | 上位との連携のモードと、上位との通信の設定（上位の URL、キー、確かめの間隔）を読むこと、誤っていたら起動を止めること、搬送計画を組み込むかどうか。上位の URL へ報告が届くこと、届かなければ切れていると知らせて戻ること、上位からの窓口のキーの確かめ、インテグレーテッドのときの窓口、画面が今のモードと上位との通信の様子を HTTP と SignalR で読めること |
| `FlowHubSystemWorkStandardTests.cs` | ワークのスタンダードの組み立て（搬送計画を組み込まず上位との連携を組み込む、上位の頼みを配車へ頼む、上位の役割の操作を断る、装置とローダーの知らせを受けない、画面の取りやめと停止を上位へ報告する、AGV の一覧の問い合わせと AGV の警報、報告を捨てたことを画面で知らせる、仮の上位から頼んで運び終えるまでの報告が順に届く、HTTP の窓口からキーを付けて頼む・問い合わせる・取りやめる、所在だけの手直しと上位への報告）と、インテグレーテッドのときに、割り当て前のワークの搬送を画面で取りやめたら、ワークの搬送計画が記録を消して予約を解くこと |
| `FlowHubSystemWorkConnectedTests.cs` | ワークのコネクテッドの組み立て（装置とローダーの知らせを上位との連携が受けて覚える、搬送先の装置が受け入れできない頼みと加工が終わっていない頼みを待たせて、仮の装置の知らせが来たら運ぶ、報告が順に仮の上位へ届く、画面へ送る `workWatch` の中身、消耗品のコネクテッドは起動を止める） |
| `FlowHubSystemWorkPrepositionTests.cs` | ワークのコネクテッドの先回りの組み立て（配車と交通整理は本物、上位と装置は仮。実績が 3回たまると、4回めの加工の終わる見込みの前に配車が AGV を寄せ、上位の頼みが来たらその AGV で運ぶ。見込みを決まった時間過ぎたらやめる。実績が足りない装置は寄せない。寄せた AGV に、ほかの搬送を割り当てる） |
| `DiagnosticsBundleTests.cs` | 診断の材料：秘密を出さない、7日ぶんのログ、集められないものがあっても残りを集める |
| `PrimaryServerTests.cs`・`ServingGateTests.cs` | 主になるまでの待ち方、確かめられないとき、替わられたとき、断り方（DB での守りは `tests/FlowHub.IntegrationTests` の `PrimaryServerDatabaseTests`） |
| `SimulatedPartnersTests.cs`・`TransferGatewayRouterTests.cs` | 仮の相手の組の中身と、受け渡しの許可の振り分け |
| `AfterWorkFailuresTests.cs`・`BackgroundWorkTests.cs`・`StartupWarningsTests.cs`・`HistoryPurgerTests.cs`・`GatewayAlertsTests.cs`・`DatabasesTests.cs`・`ScreenOperationTests.cs` | 後始末の失敗、裏で動く処理へのつなぎ、起動のときの知らせ、古い記録を消す、Gateway の知らせ、DB の設定、画面の操作の見分け |

- 時刻を進めるテストは、公式の `FakeTimeProvider`を使います。
- 操作のあとにイベントが届いたことを確かめるときは、`FlowHubSystemTestBase.SettleAsync(system)` を使います（後始末をして、イベントのバスが `IsIdle` になるまで待つ）。`AfterWorkAsync` だけでは、裏の処理が届けている途中なら、届け終える前に戻ります（2026-12-20）。
- ワークのスタンダード・コネクテッドの組み立てのテストは、AGV を走らせずに、配車の知らせ（積む許可、降ろす許可、完了）を直に流します。**AGV を実際に走らせて通す確かめ**（走行・パネルの予約・受け渡しを通して、運び終える・取りやめる・待たせる・先回りで寄せて着く。インテグレーテッドで上位とつなぐ流れは、上位の指定から、加工して取り出されるまで）は、AGV を走らせる仕組みのある `tests/FlowHub.LayoutSimulator.Tests` の `WorkHostLinkRunTests` と `WorkCellRunTests` にあります（[tools/FlowHub.LayoutSimulator/README.md](../../tools/FlowHub.LayoutSimulator/README.md) の「上位と連携するモードの通しのテスト」）。
- PostgreSQL を使う統合テスト（`tests/FlowHub.IntegrationTests`）と、応答時間を測るテスト（`tests/FlowHub.PerformanceTests`）は、別のプロジェクトです（[AGENTS.md](../../AGENTS.md)）。
