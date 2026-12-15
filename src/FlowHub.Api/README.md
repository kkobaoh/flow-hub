# 組み立て（FlowHub.Api）

各コンテキストを組み立てて起動し、画面の HTTP の窓口と、画面とつなぐハブ（SignalR）を開くエントリーポイントです。イベントを文にしてログと画面で知らせる購読者、初期データ、設定、画面へ送る様子の形も受け持ちます。業務の判断はしません。2026-12-10 時点のコードから描いています。

- プロジェクト：`FlowHub.Api`（すべてのプロジェクトを参照する。ほかのプロジェクトからは参照されない）
- DB：持ちません。各コンテキストの DB を、設定（`Database`）で PostgreSQL（スキーマを分ける）か SQLite（コンテキストごとのファイル）にして開きます。
- コンテキストの間の依存の向きと、全体の構成は、[AGENTS.md](../../AGENTS.md) の「プロジェクトの構成」と [docs/diagrams/](../../docs/diagrams/README.md) にあります。ここには、このプロジェクトの中身だけを書きます。

## システム構成

```mermaid
flowchart TB
    Browser["画面（ブラウザー）"]
    AGV["AGV"]
    Host["上位システム<br/>（上位と連携するモードのとき）"]

    subgraph api["FlowHub.Api"]
        Program["Program.cs"]
        System["FlowHubSystem<br/>（組み立て、後始末、画面へ送る様子を読む）"]
        Endpoints["HTTP の窓口<br/>System・Transport・AgvOperation・AgvRegistration・<br/>Fleet・Consumable・MapDraft・Configuration・<br/>Work・WorkSettings・UserLogin・Setup"]
        Hub["ScreenHub・ScreenFeed・ScreenTopics・ScreenAccess<br/>（様子の種類の一覧を回し、パーミッションで絞って SignalR で送る）"]
        Subs["ApiSubscriptions（登録）・Subscribers/（購読者）<br/>（イベントを文にして、ログと画面で知らせる）"]
        Settings["FlowHubSettings・TimeoutSetting・HostLinkModeSetting・HostConnectionSetting・<br/>PlanningParts・WorkHostLinkPart・Databases・InitialDataSeeder"]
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
    Host <-->|"HTTP（頼みと問い合わせはキーつき。<br/>報告と確かめは、上位の URL へ）"| Gateway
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
    Stand -->|"EquipmentSimulator を持つ。受け渡しの許可を振り分ける、通知を渡す"| Simulator
    Stand -->|"完了と知らせを渡す"| Contexts
    Settings --> Config
    Contexts --> DB
```

- リクエストを処理したら、後始末（ためたイベントを届けて、画面へ変わった様子を送る）を、すべて `AfterWorkAsync` で行います。画面からの操作（状態を変える頼み）は、結果を先に返してから後始末をします（docs/domain/system.md「応答時間」）。後始末が失敗したら、ログと画面で知らせます（`AfterWorkFailures`）。イベントを受けた処理（ハンドラー）の失敗（`EventDeliveryException`）は、どの流れの、どのイベントを、どのハンドラーが処理しそこねたかを、1つずつ知らせます。自動ではやり直しません。交通整理と配車と消耗品の管理のタイマーの処理の失敗も、同じに扱います（組み立てが `AttachTimerFailures` で `AfterWorkFailures.ReportTimerFailureAsync` をつなぎ、どの処理が失敗したかを知らせます）。
- シミュレーターの通知、ワークの仮の相手の知らせ、交通整理のタイマー、配車のタイマー（受け渡しが終わらないかの確かめ）、消耗品の管理のタイマー（プレートの応答待ち、補充の待ち）、古い記録を消すタイマーのあとも、同じ後始末を通します（交通整理と配車と消耗品の管理には `AttachAfterBackgroundWork` でつなぎます。交通整理のタイマーの処理が失敗したときも、失敗を知らせたあとに呼ばれます）。
- 起動のとき、装置の登録（`EquipmentDatabase`）を先に開き、消耗品の管理（`ConsumablesDatabase`）とワークの管理（`WorksDatabase`。設定と、ワークの記録）に渡します。
- 外の相手（装置・ステーション・上位システム・ワークの装置とローダー）のポートの実装は、組み立てが「外の相手の組」（`IExternalPartners`）からだけ受け取ります（下の「仮の相手」）。
- 受け渡しの許可は、Equipment の受け渡しの窓口（`TransferDesk`）が出します。組み立ては、窓口に組の `Transfers` を渡します。今の組（`SimulatedPartners`）では `TransferGatewayRouter` で、中身がワーク（`WorkTransferContents`）ならワークの仮の相手（`WorkEquipmentSimulator`）へ、ほかは消耗品のシミュレーター（`EquipmentSimulator`）へ振り分けます。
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
    end

    Ops --> U1
    U1 -.include.-> U2
    U1 -.include.-> U3
    Ops --> U15
    Browser --> U4
    U4 -.include.-> U5
    Browser --> U7
    Browser --> U8
    Browser --> U10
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
        WorkHostLinkPart 上位との連携（ワークのスタンダード・コネクテッドのときだけ組み込む）
        WorkSettings・WorkLedger・WorkTransfers
        Notices・Events・Fleet・MapPublisher
        StartAsync(settings)$
        StartAsync(settings, createPartners)$
        AddScreenServices(services)$
        MapEndpoints(app)
        AfterWorkAsync()
        Subscribe(createHandler)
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
        搬送・消耗品・AGV の登録・構成・ワーク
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
        段階・AGV・許可を断ったわけ・運んでいるワーク
    }
    class WorksSnapshot {
        <<SignalR の works で送る>>
        ワークの一覧（ID・仮の ID か・所在・形・
        入庫のもと・段階・レシピ・サイズ・優先度）
        指定に使えるレシピとサイズ
    }
    class ConfigurationSnapshot {
        消耗品の構成
        workSizes・frameTypes・deviceWorkSettings・
        loaders・recipes
    }
    class AfterWorkFailures {
        <<後始末とタイマーの処理の失敗を、ログと画面で知らせる>>
        RunAsync(後始末)
        ReportTimerFailureAsync(処理, 例外)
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
        上位との連携 = ワークも消耗品もインテグレーテッド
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
    class sim["消耗品の仮の相手 : EquipmentSimulator"]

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
| `Program.cs` | （トップレベル） | 設定を読み、`AddScreenServices` → `StartAsync` → `MapEndpoints` の順に呼んで起動する |
| `Composition/FlowHubSystem.cs` | `FlowHubSystem` | DB を開く、コンテキストを作る、購読をつなぐ、外の相手の組をつなぐ、後始末（`AfterWorkAsync`）、画面へ送る様子を読む（`ReadAgvs` など）、HTTP の窓口を開く |
| `Composition/FlowHubSettings.cs`・`TimeoutSetting.cs` | `FlowHubSettings`・`TimeoutSetting` | appsettings を読んだ設定。待つ時間の設定は、誤っていたら既定で動かし、書いた値を覚える |
| `Database/` | `Databases`・`DatabaseOptions` | コンテキストごとの DB の設定（PostgreSQL のスキーマか、SQLite のファイル）と、起動するときの準備 |
| `InitialData/` | `InitialDataSeeder`・`InitialDataFile` | 開発用の初期データ（`initial-data.json`）を確かめて、DB が空のときだけ入れる |
| `Subscriptions.cs` | `ApiSubscriptions` | 購読の登録（1行ずつ明示的に書く。下の「購読者」） |
| `Composition/HostLinkModeSetting.cs` | `HostLinkModeSetting`・`HostLinkModeCheck` | 上位システムとの連携のモードの設定（ワークと消耗品で別々）。読めない値と、まだ作っていないモードは、既定で動かさず、起動のときにログに残して止める（待つ時間の設定とは扱いが違う） |
| `Composition/PlanningParts.cs` | `ToolPlanningPart`・`WorkPlanningPart` | 搬送計画（消耗品、ワーク）を組み込むかどうか。その種類のモードが「インテグレーテッド」なら組み込み（`BuiltIn`）、上位と連携するなら組み込まない（`LeftToHost`：画面に出す中身は空、購読しない）。ワークの搬送が上位と連携しているとき（スタンダード・コネクテッド）は、ワークの搬送計画を組み込まない |
| `Composition/HostConnectionSetting.cs` | `HostConnectionSetting`・`HostConnectionCheck`・`HostReportRoute`・`HostConnection` | 上位システムとの通信の設定（報告を送る先の上位の URL、上位からの窓口を守るキー）。上位と連携するモードなのに、URL がないか読めない、キーがない、のどれかなら、起動のときにログに残して止める（仮の上位を使うときは、どちらもなくてよい）。キーは `HostAccessKey` で持ち、文字に直しても中身が出ない |
| `Composition/WorkHostLinkPart.cs` | `WorkHostLinkPart`・`HostConnectionState`・`WorkSignalsLeftToHost` | 上位との連携（ワーク）を組み込むかどうか。ワークの搬送のモードがスタンダードかコネクテッドなら組み込み（`Linked`：上位との連携の DB を開く、上位の頼みの搬送の受け渡しも扱う受け渡しの窓口を作る、装置とローダーの知らせを、ワークの記録へ渡さずに上位との連携へ渡す（`WorkSignalsLeftToHost`。スタンダードでは上位との連携が受けずに捨て、コネクテッドでは受けるだけ受けて覚える）、コネクテッドの見える化の読み元（`Watch`）を出す、上位の役割の画面の操作を断る、画面の運転の停止を上位との連携へ伝える。画面の搬送の取りやめは、配車のイベントで届くので、伝えない）、インテグレーテッドなら組み込まない（`NotLinked`：DB も開かない）。上位へ報告を送るポートは、設定した上位の URL へ送る本物（Gateway の `HttpHostReportSink`）か、仮の上位（Simulator の `HostSimulator`。設定の `Simulator:UseHost`）を作って渡す（`CreateReports`）。上位からの HTTP の窓口へ渡す形（`Window`）と、画面の頭に出す上位との通信の様子（`Connection`）も、ここから読む |
| `Subscribers/` | `…Notifier`・`…Logger` | イベントを文にして、ログと画面のメッセージに残す。イベントを公開するコンテキストごとのファイル（`DispatchingSubscribers.cs`・`TrafficSubscribers.cs`・`ConsumablesSubscribers.cs`・`ToolPlanningSubscribers.cs`・`WorkPlanningSubscribers.cs`・`WorksSubscribers.cs`・`HostLinkSubscribers.cs`） |
| `GatewayAlerts.cs` | `GatewayAlerts` | Gateway が受け付けなかった通信（`IGatewayAlerts`：AGV の読めない通知、上位の読めない頼み、上位の窓口のキーが合わない頼み）を、ログと画面で知らせる。キーが合わない頼みは、ログには毎回残し、画面のメッセージは 1分に1回（知らせなかった件数を添える） |
| `Composition/FleetCatalog*.cs` | `FleetCatalog` | AGV と AGV の種類を、交通整理と配車の両方の DB に書く。片方に書けなければ、先に書いた方を元に戻す |
| `Composition/MapPublisher.cs` | `MapPublisher` | マップの下書きを検証して公開する（停止中で、走っている AGV がなく、装置・ステーション・ローダーの受け渡しパネルと AGV のいるパネルがあるときだけ。受け渡しパネルの確かめは、副作用のない `MapPublishRules`） |
| `Composition/OutdatedMapWarning.cs` | `OutdatedMapWarning` | 起動のときに読み直した版のマップが、今の検証の決まりに合わないことを、ログと画面で知らせる |
| `Composition/HistoryPurger.cs` | `HistoryPurger` | 消耗品のこれまでの動きの古い記録を、起動したときと、1日に1回消す |
| `Composition/AfterWorkFailures.cs` | `AfterWorkFailures` | 後始末の失敗と、交通整理・配車のタイマーの処理の失敗を、ログと画面で知らせる |
| `Composition/IExternalPartners.cs` | `IExternalPartners`・`ExternalPartnerTargets` | 外の相手の組（ポートの実装、知らせる先のつなぎ、起動の知らせ、知らせ終えるまで待つ。下の「仮の相手」） |
| `Composition/SimulatedPartners.cs` | `SimulatedPartners` | 仮の相手の組（`EquipmentSimulator`・`WorkEquipmentSimulator`・`TransferGatewayRouter`・`ConsumablesSimulationTarget` をまとめる） |
| `Composition/TransferGatewayRouter.cs` | `TransferGatewayRouter` | 受け渡しの許可を、中身で消耗品とワークの仮の相手へ振り分ける |
| `Composition/WorkEquipmentSimulator.cs` | `WorkEquipmentSimulator` | ワークを扱う装置とローダーの仮の相手（下の「仮の相手」） |
| `Composition/ConsumablesSimulationTarget.cs` | `ConsumablesSimulationTarget` | FlowHub.Simulator の通知（`ISimulationTarget`）を、消耗品の管理と受け渡しの窓口へ渡す |
| `Composition/Screens/` | `ScreenFeed`・`ScreenTopics`・`ScreenTopic`・`ScreenHub`・`ScreenAccess`・`…Snapshot`・`…View` | 画面へ送る様子（下の「画面へ送る様子」） |

構成を比べるシミュレーション（`tools/FlowHub.LayoutSimulator`）のための入り口も、`FlowHubSystem` にあります。

- `Subscribe`：組み立てたあとに、数字を集める購読を足します。
- `WhenSimulatorIdleAsync`：時刻を手で進めたあと、外の相手の組が通知し終えるまで待ちます。
- `UseWorkEquipmentTimings`：ワークの加工の時間と取り出すまでの時間を、頼まれるたびに決める関数にします（仮の相手の組のときだけ）。

## HTTP の窓口

窓口は、`Composition/` の `…Endpoints.cs` にあります。URL と返す言葉（`{ "result": "…" }`）は、それぞれのファイルの先頭のコメントに書いてあります。画面の仕様は [docs/screens.md](../../docs/screens.md) です。

| ファイル | URL の始まり | 受け持ち | 見るためのパーミッション |
|---|---|---|---|
| `SystemEndpoints.cs` | `/system` | 運転状態（停止とスタート）を読む、切り替える。上位システムとの連携の様子（`GET /system/host-link`：今のモードと、上位との通信が切れているか）を読む | 切り替えは `viewMap`。読むのは、ログインだけ |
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

- AGV との通信の窓口（`/agv/{id}/…`）は、[FlowHub.Gateway](../FlowHub.Gateway/README.md) にあります。`MapEndpoints` が、交通整理の入り口（`AgvLink`）と `GatewayAlerts` を渡して開きます。
- 上位システムからの窓口（`/host/…`。搬送の頼み、取りやめ、外へ出た知らせ、問い合わせ。[docs/host-protocol.md](../../docs/host-protocol.md)）も、Gateway にあります。`MapEndpoints` が、上位との連携の窓口（`WorkHostLinkPart.Window`。連携していなければ「連携していない」）と、窓口を守るキー（`HostAccessKey`）と `GatewayAlerts` を渡して開きます。画面のログインは使わず、キーで守ります（画面からは呼びません。Vite の設定に、この道はありません）。
- 上位システムとの連携の様子は、`GET /system/host-link` で読めます（`{ "workMode": "standard" | "connected" | "integrated", "consumableMode": 同じ, "hostConnection": "notLinked" | "connected" | "disconnected" }`）。運転状態（`GET /system/status`）と同じく、ログインしていれば読めます。変わったときは、SignalR の `hostLink` で届きます（下の「画面へ送る様子」）。
- パーミッションの確かめは、`UserLoginEndpoints` の2つの拡張メソッドで付けます。`RequirePage("view…")` は、画面を見るパーミッションを確かめます。`RequireScreenCommand("…")` は、操作ごとのパーミッションと CSRF トークンを確かめます。
- 断ったときは、何も変えずに、結果の言葉を返します。頼みの形が正しくないとき（名前が空、個数が1未満など）は 400 です。
- 窓口の道を足したら、Vite の設定（`frontend/vite.config.ts`）と [docs/development.md](../../docs/development.md) の図も直します。

## 画面へ送る様子

画面へは、SignalR のハブ（`/hubs/screen`。`ScreenHub`）で、様子を丸ごと送ります。画面からの操作は、HTTP の窓口を通します。

- `ScreenFeed` は、様子を12種類に分けて持ちます。種類の一覧（送る名前、読み元、送る形、比べ方）は `ScreenTopics` の1か所にあり、つなぐとき、読み直すとき、今の様子を返すときは、一覧の順に回します。種類を足すときは、`ScreenTopics` の1行と、`ScreenSources` の読み元を足します。受け取る名前は `systemStatus`・`agvs`・`messages`・`map`・`equipment`・`transports`・`consumables`・`fleet`・`configuration`・`works`・`hostLink`・`workWatch` です。
  - `hostLink`（`HostLinkSnapshot`。2026-12-14 に追加）は、画面の頭に出す、上位システムとの連携の様子です：`{ "version", "workMode", "consumableMode", "hostConnection" }`。`workMode` と `consumableMode` は `standard`（スタンダード）・`connected`（コネクテッド）・`integrated`（インテグレーテッド）、`hostConnection` は `notLinked`（上位と連携していない）・`connected`（届いている）・`disconnected`（切れている）。モードは起動のときに決まり、動いているあいだは変わりません。運転状態と同じく、ログインしていれば、だれにでも送ります。
  - `workWatch`（`WorkWatchSnapshot`。2026-12-14 に追加。`Composition/Screens/WorkWatchView.cs`）は、ワークのコネクテッドの見える化です（画面は、2026-12-15 から使っています。M2d-3。出し方は docs/screens.md）：`{ "version", "devices": [{ "serialNumber", "acceptSignals", "finishSignals", "accepting", "processing": [ワークの ID], "finished": [ワークの ID] }], "loaders": [{ "serialNumber", "signals", "accepting", "entered": [ワークの ID] }], "waiting": [{ "commandId", "workId", "source": { "kind", "serialNumber" }, "destination": { "kind", "serialNumber" }, "reason" }] }`。
    - 装置の `acceptSignals`（「受け入れできる」の知らせ）と `finishSignals`（「加工が終わった」の知らせ）は、それぞれ `neverHeard`（その種類の知らせを、まだ一度も受けていない。その種類の知らせは待たない）か `heard`（2026-12-15 に、知らせの種類ごとに分けました。前は `signals` の1つ）。どちらも `neverHeard` なら、知らせをまだ一度も受けていない装置で、ほかの項目は空です。ローダーの `signals` は、`neverHeard` か `heard` の1つのままです（ローダーは搬送を待たせないため）。`accepting` は、まだ使っていない「受け入れできる」の知らせがあるか（運ぶ途中の搬送が押さえているものも含む）。`processing` は加工中、`finished` は加工が終わって取りに来るのを待っているワークです。持てる数が 2 以上の装置では、同時に成り立ちます。`acceptSignals` が `heard` で、どれもなければ、空で、まだ「受け入れできる」と知らせていません。
    - `waiting` は、上位の頼みのうち、配車へ頼まずに待たせているものです（配車の搬送がないので、`transports` にはありません）。`reason` は `destinationNotAccepting`（搬送先の装置が受け入れできない）か `sourceNotFinished`（搬送元の装置の加工が終わっていない）、`kind` は `loader` か `device` です。配車へ頼んだあとの待ち（運転が停止、運べる AGV がいない）は、今までどおり `transports` に出ます。
    - `devices` と `loaders` は、ワークか地図の閲覧（`viewWorks`・`viewMap`）、`waiting` は搬送の閲覧（`viewTransports`）があれば送ります（なければ、その並びを空にします。どれもなければ送りません）。コネクテッドでなければ、どれも空です。
    - 先回りと時間の実績（M2d-2 で追加）：`devices` の1件ごとに、`expectedFinishAt`（加工が終わる見込みの時刻。見込みがなければ null）と、`pickupWaits`（装置の待ち時間の実績：`{ "todayCount", "todayAverageSeconds", "latestSeconds", "latestAt" }`。今日の実績がなければ `todayAverageSeconds` は null、まだ実績がなければ `latestSeconds` と `latestAt` は null）が付きます。`prepositions`（`[{ "deviceSerialNumber", "agv", "workId", "expectedFinishAt", "finishedAt" }]`）は、先回りで寄せている AGV です（1つの装置に1台。見積もりで寄せたものは `expectedFinishAt`、「加工が終わった」の知らせで寄せたものは `finishedAt` に時刻が入り、もう片方は null。2026-12-15）。`prepositions` も、ワークか地図の閲覧があれば送ります。
- 後始末のたびに、読み元（`ScreenSources`。`FlowHubSystem` の `ReadAgvs` など）を読み直し、変わった種類だけ番号を進めて送ります。画面は、古い番号の様子を捨てます。
- 送る前に、`ScreenAccess.Project` が、つないでいる利用者のパーミッションで中身を絞ります（例：`viewMap` だけの利用者には、AGV の様子から搬送を外す）。画面がつないだときの最初の様子も、同じ絞り方です。画面に出す項目を隠したときは、「ない」と区別できる隠した印を付けます（AGV の `transportHidden`、品種の `stockedHidden`）。
- **ワークの搬送が上位と連携しているとき（スタンダード・コネクテッド）は、ワークの中身を画面へ送りません**（中身は上位が持つ。扱うのは ID と場所だけ。2026-12-15 に決定。docs/domain/host-link.md「モードごとの原則に合わせて決めたこと」の 2）。だれが持つかは `WorkContentsHolder`（`WorkHostLinkPart.WorkContents`。組み込まなければ `System`、組み込めば `Host`）で、組み立てが、画面へ送るもと（`FlowHubSystem.ReadWorks`・`ReadScreenConfiguration`・`ReadTransports`）に添えます。ワークの記録の持ち方は変えず、画面へ送る形にするときに落とします。
  - `works`：ワークの `stage` を `leftToHost` にし、レシピ・サイズ・優先度・工程の数を送らず、装置の上の `phase` を `notTracked` にします（要確認 `needsCheck` は、そのまま送る）。レシピとサイズの一覧（`recipes`・`sizes`）は空、入庫の指定をするもと（`designationSource`）は `leftToHost`、印 `contentsLeftToHost` を `true` にします（`WorksSnapshot.From`、`WorkWire.WithoutContents`）。ID、仮の ID か、所在、形、入庫のもと、時刻、所在を直すときに選べるローダーと装置は、送ります。
  - `transports`：運んでいるワーク（`work`）は ID だけにし、印 `contentsLeftToHost` を `true` にします（`TransportWorkView.WithoutContents`。レシピを指定していないワークとは、印で見分ける）。
  - `configuration`：レシピの一覧（`recipes`）は空、入庫の指定をするもと（`workDesignationSource`）は `leftToHost` にします（装置のワークの設定、ローダー、ワークのサイズ、キャリアの種類は送る）。
  - コネクテッドの見える化（`workWatch`：装置の知らせで知った、加工中・加工が終わったワークの ID、待ち時間、先回り）は、「見せる」に当たるので、今までどおり送ります。
- ロールやパーミッションを保存したら（ロールのパーミッション、ロールの名前と時間、利用者のロール）、`UserLoginEndpoints` が、そのロールを持つ利用者（利用者のロールを変えたときは、その人）の画面とのつながりを `ScreenConnections.Disconnect` で切ります。画面はつなぎ直し、パーミッションを読み直します（docs/screens.md「共通の認可規則」）。ロールを消すのは、だれも持っていないときだけなので、切るものはありません。デフォルトのロールを変えても、今いる利用者のパーミッションは変わらないので、切りません。
  - ロールの保存のあと、だれがそのロールを持つかを読む（利用者の一覧を読む）のに失敗したら、保存は済んでいるので「保存した」を返し、`RoleScreenDisconnection` が、つながりを切れなかったことをログと画面（利用者の管理者。`NoticeAudience.Administrators`）で知らせます（2026-12-12 に決定。文は、古い記録を消せなかったときの `HistoryPurger` の知らせに合わせています）。
- 送る形は `Composition/Screens/` の `…Snapshot`（番号つきの丸ごと）と `…View`・`…Wire`（中の1件）です。コンテキストの公開の形を、画面の言葉（`"idle"`、`"auto"` など）に写します。
- 送れなかったときは、警告をログに残して続けます。画面は、次に変わったときか、つなぎ直したときに最新の様子を受け取ります。

## 購読者（イベントを文にするもの）

`Subscriptions.cs` の `ApiSubscriptions.Register` に、組み立てが購読するイベントを、1行ずつ明示的に書いてあります（今は 45 個）。登録はここだけです。購読者のクラスは、`Subscribers/` の、イベントを公開するコンテキストごとのファイルにあります（名前空間は `FlowHub.Api` のまま。ログの分類の名前を変えないため）。

- 1つのイベントに、1つの購読者のクラス（`…Notifier`。`IEventSubscriber<TEvent>`）があります。ログに残し（`EventId`・`CorrelationId`・`CausationId` つき）、画面のメッセージ（`INoticeBoard.PostAsync`）に、題、文、見せる相手（`NoticeAudience.WithPermission("view…")`）を付けて残します。
- ログだけに残すものは `…Logger` です（`AgvDetouredLogger`、`PlanningDecidedLogger`、`WorkTransportRequestedLogger`。選んだ理由を残す）。
- `AgvAutoRegisteredNotifier` だけは、知らせたあとに AGV の登録の様子を読み直します（`FleetCatalog.ReloadAsync`）。
- 購読者は、状態を変えず、別のイベントも出しません。画面へ送るのは、イベントを届け終えたあとの後始末です。
- 上位との連携のイベント（報告を捨てた `HostReportsDropped`、上位へ送れなくなった・送れるようになった `HostConnectionChanged`）の購読は、同じファイルの `ApiSubscriptions.RegisterHostLink` に書いてあります（上位と連携するときだけ、イベントが出ます）。コネクテッドの、頼みを待たせた `HostTransportHeldBack` と、待たせていた頼みを配車へ頼んだ `HostTransportReleased` は、判断のわけをログに残します（`HostTransportHeldBackLogger`・`HostTransportReleasedNotifier`。待っているわけは、上位への報告と、画面の `workWatch` に出ます）。待たせる期限（`HostLink:HoldLimit`）を過ぎて、知らせを待たずに配車へ頼んだとき（`HostReleaseBasis.HoldLimitPassed`）だけは、ふつうでない動きなので、`HostTransportReleasedNotifier` が、画面のメッセージ「待たせる期限を過ぎたので、装置の知らせを待たずに運びます」も出します（搬送の閲覧の人へ。2026-12-15）。コネクテッドの、先回りの判断をした `HostPrepositionChanged`（見積もった、寄せ始めた、寄せられずに待っている、やめた）も、判断のわけをログにだけ残します（`HostPrepositionChangedLogger`。寄せている AGV と、加工が終わる見込みは、画面の `workWatch` に出ます）。先回りを見直すタイマーの処理が失敗したら、交通整理や配車のタイマーと同じく、ログと画面で知らせます（`WorkHostLinkPart.AttachTimerFailures`）。
- イベントを足したら、公開する側のコンテキストの Contracts にイベントを足し、`Subscribers/` のそのコンテキストのファイルに購読者のクラスを、`Register` に1行を足し、`tests/FlowHub.Api.Tests/WarningSubscriptionsTests.cs` にテストを足します。

## 仮の相手（本物の通信ができるまで）

装置・ステーション・上位システムとの通信の形は、まだ決まっていません（[docs/open-issues.md](../../docs/open-issues.md)）。それまでは、仮の相手の組（`SimulatedPartners`）で代わりをします。組の中は、次の3つです。

- 消耗品の装置・ステーション・上位システム（補充など）：[FlowHub.Simulator](../FlowHub.Simulator/README.md) の `EquipmentSimulator`。通知は `ConsumablesSimulationTarget` が消耗品の管理へ渡します。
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
- **搬送の頼みと報告の相手の上位システム** は、この組の外です（通信の形が決まって、本物があるため）。上位と連携するモードでは、上位へ報告を送るポートを、設定した上位の URL へ送る本物（Gateway の `HttpHostReportSink`）にします。設定の `Simulator:UseHost` が `true` のときだけ、仮の上位（Simulator の `HostSimulator`）にします（`WorkHostLinkPart.CreateReports`）。仮の上位は、上位の代わりに頼みを出す入り口も持ち、組み立てが、上位との連携の窓口と後始末につなぎます。

## 設定（appsettings の項目）

`FlowHubSettings.Read` が読みます。書いていないものは既定値です。

| 項目 | 中身 | 既定 |
|---|---|---|
| `Database:Provider`・`ConnectionString`・`SqliteDirectory` | DB の種類（`PostgreSql` か `Sqlite`）、PostgreSQL の接続文字列、SQLite のフォルダー | `PostgreSql`、なし、`data` |
| `Traffic:Planning` | 全台の計画のオプション（交通整理の `TrafficPlanningOptions`） | 交通整理の既定 |
| `Traffic:AgvEndpoints:CommandWait` | AGV がコマンドを取りに来たときに待つ時間 | 25秒 |
| `Simulator:…` | 仮の相手の待ち時間（[FlowHub.Simulator](../FlowHub.Simulator/README.md) の表） | 表のとおり |
| `InitialData:Path` | 開発用の初期データのファイル（アプリのフォルダーからの場所） | なし（入れない） |
| `System:StartOnLaunch` | 起動したらすぐスタートにするか（開発用）。マップが公開されていなくて断られたら、停止のまま、ログと画面（スタートのパーミッション）で「マップを公開してください」と知らせる（`LaunchStart`） | `false`（停止から始める） |
| `Notifications:Capacity` | 画面のメッセージを、新しいほうから何件残すか | 200 |
| `Map:MinimumCrossDistanceMm` | マップの検証で、十字の交点の間に求める最小の距離 | Map の既定 |
| `Consumables:HistoryRetentionDays` | 消耗品のこれまでの動きを残す日数（1以上） | 365 |
| `External:CallTimeout` | 外部との通信を待つ時間 | 10秒 |
| `Station:PickTimeout` | ステーションが出す消耗品の ID を返すのを待つ時間 | 30秒 |
| `Station:PickRetryAfter` | ステーションが出す消耗品の ID を返さなかったときに、1回だけ判断し直すまでの時間 | 1分 |
| `Dispatching:TransferOverdueAfter` | 受け渡しが終わらないと知らせるまでの時間 | 5分 |
| `Consumables:ReplenishmentOverdueAfter` | 補充を頼んでから、入庫されないと知らせるまでの時間（待ちはじめから数える） | 60分 |
| `HostLink:WorkMode`・`HostLink:ConsumableMode` | 上位システムとの連携のモード（ワークの搬送、消耗品の搬送）。`Standard`（スタンダード）、`Connected`（コネクテッド）、`Integrated`（インテグレーテッド）。大文字と小文字は区別しない。古い値（`NotLinked` など）は読み替えず、読めない値として扱う。読めない値と、まだ作っていないモード（消耗品の `Standard` と `Connected`）は、起動を止める。ワークの `Connected` は、スタンダードに、装置とローダーの知らせを受けて頼みを待たせることを足す | `Integrated` |
| `HostLink:ReportCapacity` | 上位へ届く前の報告を、ためておく上限（件数）。超えたら古いものから捨てて、画面で知らせる。1 より小さければ、ワークのスタンダード・コネクテッドの起動を止める | 10,000 |
| `HostLink:ReportRetryAfter` | 上位へ届かなかった報告を、送り直すまでの間隔（上位の返事を待つ時間は `External:CallTimeout`） | 10秒 |
| `HostLink:CheckInterval` | 送る報告がないあいだ、中身のない確かめを上位へ送る間隔（届いたかで、上位との通信が切れているかを決める） | 30秒 |
| `HostLink:PrepositionGiveUpAfter` | ワークのコネクテッドの先回りで、加工が終わる見込みの時刻（「加工が終わった」が来たあとは、加工が終わった時刻）を過ぎてから、その装置から積む頼みが来ないまま、先回りをやめるまでの時間。0 以下か読めない値なら、既定で動き、起動のときにログと画面で知らせる（コネクテッドのときだけ） | 5分 |
| `HostLink:HoldLimit` | ワークのコネクテッドで、装置の知らせを待たせている頼みの期限（頼みを受けた時刻から数える）。過ぎたら、知らせを待たずに、スタンダードと同じに運び、画面のメッセージ（`HostTransportReleasedNotifier`）と上位への警報で知らせる。0 以下か読めない値なら、既定で動き、起動のときにログと画面で知らせる（コネクテッドのときだけ） | 30分 |
| `HostLink:PickupWaitRetentionDays` | ワークのコネクテッドで、装置から取りに来るまで待った時間の記録を残す日数。1 より小さければ、ワークが上位と連携するモードのときに、起動を止める | 365日 |
| `HostLink:HostUrl` | 報告と確かめを送る先の、上位の URL（http か https の、絶対の URL）。上位と連携するモードで、ないか読めなければ、起動を止める（仮の上位を使うときを除く） | なし |
| `HostLink:ApiKey` | 上位からの窓口（`/host/…`）を守るキー。上位は、ヘッダー `X-FlowHub-Key` に付ける。上位と連携するモードで、なければ、起動を止める（仮の上位を使うときを除く）。なければ、窓口はすべて 401。ログには出さない | なし |
| `Identity:SetupPassword` | 初期設定のパスワード。初期設定が済んでいないのに書いていなければ、起動を止める | なし |
| `Identity:Administrator:IdleTimeout`・`Identity:Setup:IdleTimeout` | 操作がないままログインしておける時間 | 8時間 |
| `Identity:LoginFailureLimit`・`LockDuration`・`MinimumPasswordLength` | ログインの失敗でロックする回数、ロックする時間、パスワードの最小の長さ | 5回、15分、8文字 |

- 上位システムとの通信の設定（`HostLink:HostUrl`、`HostLink:ApiKey`）も、モードの設定と同じく、誤っていても既定では動かしません。モードを確かめたすぐあと（DB を開く前）に確かめ、どの設定が悪いかをログ（Error）と例外のわけに残して、起動を止めます（`HostConnectionCheck`）。上位と連携する種類がなければ、確かめません。`Simulator:UseHost` が `true` なら、URL は使わず、キーもなくてよいです（docs/domain/host-link.md「上位との通信の方式」）。
- 待つ時間（`External:CallTimeout` など。`HostLink:ReportRetryAfter` と `HostLink:CheckInterval` も）は `"00:00:10"` の形で書きます。0 以下か読めない値なら、既定の時間で動き、起動したときにログと画面で知らせます（`TimeoutSetting`）。
- 上位システムとの連携のモード（`HostLink:WorkMode`、`HostLink:ConsumableMode`）は、待つ時間と違って、誤っていても既定では動かしません。起動のはじめ（DB を開く前）に確かめ、どの設定のどの値が悪いかをログ（Error）と例外のわけに残して、起動を止めます（`HostLinkModeCheck`。docs/domain/host-link.md「上位システムとの連携のモード（スタンダード、コネクテッド、インテグレーテッド）」）。空の文字も、読めない値です。搬送計画（ToolPlanning、WorkPlanning）は、その種類のモードが「インテグレーテッド」のときだけ組み込みます（`ToolPlanningPart`、`WorkPlanningPart`）。上位との連携（HostLink）は、ワークの搬送のモードがスタンダードかコネクテッドのときだけ組み込みます（`WorkHostLinkPart`）。
- ワークのスタンダード・コネクテッドでは、画面の、上位の役割の操作（`POST /works/{id}/designate`・`priority`・`retry-processing`、`POST /configuration/recipes`・`recipes/{id}/edit`・`recipes/{id}/delete`・`work-designation-source`）を断り、結果 `leftToHost` を返します（何も変えません）。現場の操作（仮の ID を直す、取り除いた、所在の手直し、搬送の取りやめ、運転のスタートと停止）は受けます。運転を停止にしたときは、上位との連携へ伝えます（配車が、停止をイベントで出さないため）。所在の手直し（`POST /works/{id}/location`）は、スタンダードでは、所在だけを直します（`{ "kind": "loader" | "device", "serialNumber" }`。レシピを持たないので、加工の段階と終わった工程の数は受け付けません。`IWorkLedger.CorrectPlaceAsync`）。所在の変化は、上位へ報告します。画面（frontend）の出し分けは、まだありません（docs/plan.md の M2b の残り）。画面のためのサーバー側の口（今のモードと、上位との通信の様子）は、`GET /system/host-link` と SignalR の `hostLink` です。
- **中断した上位の頼みの搬送**（要求元が上位との連携。`HostRequestedTransports`）は、やり直し（`POST /transports/{id}/retry`）を断り、結果 `leftToHost` を返します（配車へは頼みません。取りやめ `cancel-interrupted` は受けます。2026-12-15 に決定。docs/domain/dispatching.md「中断した搬送のやり直しと取りやめ」）。画面へ送る搬送の一覧（`transports`）の1件ごとに、上位の頼みの搬送か（`hostRequested`）を入れるので、画面は「やり直す」を出しません。
- **待たせている上位の頼みの取りやめ**（コネクテッド）：`POST /transports/held/cancel`（中身は `{ "commandId": "C-1" }`。パーミッションは、搬送の取りやめと同じ `transportCancel`）。上位との連携（`WorkHostLinkPart.CancelHeldAsync` → `HostWorkLinkService.CancelHeldAsync`）が、取りやめて、上位へ「取りやめた」と報告します。結果は `canceled`・`notHeld`（もう配車へ頼んだ、または終わった）・`unknownCommand`（上位と連携していないときも）。コマンド ID がないか読めなければ、400（`invalid`）です（2026-12-15）。
- `Identity:` の項目のうち、ロックとパスワードの長さは、`UserLoginEndpoints` と `SetupEndpoints` が窓口を開くときに読みます。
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
| `MessageSeenEndpointsTests.cs` | どこまで見たかを読み進め、ほかの端末でも同じこと。断る頼み |
| `WorkEquipmentSimulatorTests.cs` | ワークの仮の相手の入庫と加工（コネクテッドでは、降ろし終えたら加工を始める） |
| `HostLinkModeSettingTests.cs`・`HostConnectionSettingTests.cs`・`FlowHubSystemHostLinkTests.cs`・`PlanningPartTests.cs` | 上位との連携のモードと、上位との通信の設定（上位の URL、キー、確かめの間隔）を読むこと、誤っていたら起動を止めること、搬送計画を組み込むかどうか。上位の URL へ報告が届くこと、届かなければ切れていると知らせて戻ること、上位からの窓口のキーの確かめ、インテグレーテッドのときの窓口、画面が今のモードと上位との通信の様子を HTTP と SignalR で読めること |
| `FlowHubSystemWorkStandardTests.cs` | ワークのスタンダードの組み立て（搬送計画を組み込まず上位との連携を組み込む、上位の頼みを配車へ頼む、上位の役割の操作を断る、装置とローダーの知らせを受けない、画面の取りやめと停止を上位へ報告する、AGV の一覧の問い合わせと AGV の警報、報告を捨てたことを画面で知らせる、仮の上位から頼んで運び終えるまでの報告が順に届く、HTTP の窓口からキーを付けて頼む・問い合わせる・取りやめる、所在だけの手直しと上位への報告）と、インテグレーテッドのときに、割り当て前のワークの搬送を画面で取りやめたら、ワークの搬送計画が記録を消して予約を解くこと |
| `FlowHubSystemWorkConnectedTests.cs` | ワークのコネクテッドの組み立て（装置とローダーの知らせを上位との連携が受けて覚える、搬送先の装置が受け入れできない頼みと加工が終わっていない頼みを待たせて、仮の装置の知らせが来たら運ぶ、報告が順に仮の上位へ届く、画面へ送る `workWatch` の中身、消耗品のコネクテッドは起動を止める） |
| `FlowHubSystemWorkPrepositionTests.cs` | ワークのコネクテッドの先回りの組み立て（配車と交通整理は本物、上位と装置は仮。実績が 3回たまると、4回めの加工の終わる見込みの前に配車が AGV を寄せ、上位の頼みが来たらその AGV で運ぶ。見込みを決まった時間過ぎたらやめる。実績が足りない装置は寄せない。寄せた AGV に、ほかの搬送を割り当てる） |
| `SimulatedPartnersTests.cs`・`TransferGatewayRouterTests.cs` | 仮の相手の組の中身と、受け渡しの許可の振り分け |
| `AfterWorkFailuresTests.cs`・`HistoryPurgerTests.cs`・`GatewayAlertsTests.cs`・`DatabasesTests.cs`・`ScreenOperationTests.cs` | 後始末の失敗、古い記録を消す、Gateway の知らせ、DB の設定、画面の操作の見分け |

- 時刻を進めるテストは、公式の `FakeTimeProvider`を使います。
- ワークのスタンダード・コネクテッドの組み立てのテストは、AGV を走らせずに、配車の知らせ（積む許可、降ろす許可、完了）を直に流します。**AGV を実際に走らせて通す確かめ**（走行・パネルの予約・受け渡しを通して、運び終える・取りやめる・待たせる・先回りで寄せて着く）は、AGV を走らせる仕組みのある `tests/FlowHub.LayoutSimulator.Tests` の `WorkHostLinkRunTests` にあります（[tools/FlowHub.LayoutSimulator/README.md](../../tools/FlowHub.LayoutSimulator/README.md) の「上位と連携するモードの通しのテスト」）。
- PostgreSQL を使う統合テスト（`tests/FlowHub.IntegrationTests`）と、応答時間を測るテスト（`tests/FlowHub.PerformanceTests`）は、別のプロジェクトです（[AGENTS.md](../../AGENTS.md)）。
