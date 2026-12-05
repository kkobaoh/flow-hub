# 組み立て（FlowHub.Api）

各コンテキストを組み立てて起動し、画面の HTTP の窓口と、画面とつなぐハブ（SignalR）を開くエントリーポイントです。イベントを文にしてログと画面で知らせる購読者、初期データ、設定、画面へ送る様子の形も受け持ちます。業務の判断はしません。2026-12-06 時点のコードから描いています。

- プロジェクト：`FlowHub.Api`（すべてのプロジェクトを参照する）
- DB：持ちません。各コンテキストの DB を、設定（`Database`）で PostgreSQL（スキーマを分ける）か SQLite（コンテキストごとのファイル）にして開きます。

## システム構成

```mermaid
flowchart TB
    Browser["画面（ブラウザー）"]
    AGV["AGV"]

    subgraph api["FlowHub.Api"]
        Program["Program.cs"]
        System["FlowHubSystem<br/>（組み立て、後始末、画面へ送る様子を読む）"]
        Endpoints["HTTP の窓口<br/>System・Transport・AgvOperation・AgvRegistration・<br/>Fleet・Consumable・MapDraft・Configuration・<br/>UserLogin・Setup"]
        Hub["ScreenHub・ScreenFeed<br/>（様子を SignalR で送る）"]
        Subs["ApiSubscriptions<br/>（イベントを文にして、ログと画面で知らせる）"]
        Settings["FlowHubSettings・TimeoutSetting・<br/>Databases・InitialDataSeeder"]
        Helpers["FleetCatalog・MapPublisher・HistoryPurger・<br/>GatewayAlerts・AfterWorkFailures"]
    end

    Contexts["Map・Routing・PathPlanning・Traffic・Dispatching・<br/>Consumables・ToolPlanning・Identity・Notifications・BuildingBlocks"]
    Gateway["FlowHub.Gateway"]
    Simulator["FlowHub.Simulator"]
    DB[("PostgreSQL（スキーマごと）<br/>または SQLite（ファイルごと）")]
    Config["appsettings・環境変数・<br/>initial-data.json"]

    Browser -->|"HTTP"| Endpoints
    Browser <-->|"SignalR"| Hub
    AGV <-->|"HTTP"| Gateway
    Program --> System
    System --> Contexts
    System --> Gateway
    System --> Simulator
    System --> Endpoints
    System --> Hub
    System --> Subs
    System --> Settings
    System --> Helpers
    Settings --> Config
    Contexts --> DB
```

- リクエストを処理したら、後始末（ためたイベントを届けて、画面へ変わった様子を送る）を、すべて `AfterWorkAsync` で行います。画面からの操作（状態を変える頼み）は、結果を先に返してから後始末をします（docs/domain.md「応答時間」）。後始末が失敗したら、ログと画面で知らせます。
- シミュレーターの通知と、交通整理のタイマーのあとも、同じ後始末を通します。

## ユースケース

```mermaid
flowchart LR
    Ops["運用者（サーバーを起こす人）"]
    Browser["画面"]
    EventsA["各コンテキストのイベント"]
    Timer["タイマー"]

    subgraph api["FlowHub.Api"]
        U1(["起動する（設定を読む、DB を開く、<br/>初期データを入れる、コンテキストを組み立てる）"])
        U2(["設定の誤りを、既定で動かしてログと画面で知らせる"])
        U3(["再起動で戻した結果を知らせる<br/>（AGV の中にあった消耗品を所在不明に）"])
        U4(["画面の窓口で操作を受ける<br/>（ログイン、CSRF、パーミッションを確かめる）"])
        U5(["画面へ様子を送る<br/>（運転状態、AGV、メッセージ、マップ、装置、<br/>搬送、消耗品、AGV の登録、構成）"])
        U6(["イベントを文にして、ログと画面で知らせる"])
        U7(["マップを公開してよいか確かめる<br/>（停止中、AGV がいるパネルを消さない）"])
        U8(["AGV と種類を、交通整理と配車にそろえて登録する"])
        U9(["古いこれまでの動きを1日に1回消す"])
    end

    Ops --> U1
    U1 -.include.-> U2
    U1 -.include.-> U3
    Browser --> U4
    U4 -.include.-> U5
    Browser --> U7
    Browser --> U8
    EventsA --> U6
    Timer --> U9
```

## ドメインモデル

組み立ての部品と、画面へ送る様子の形です。

```mermaid
classDiagram
    class FlowHubSystem {
        <<組み立て>>
        Traffic・Dispatching・Consumables・ToolPlanning
        Notices・Events・Fleet・MapPublisher
        StartAsync(settings)$
        MapEndpoints(app)
        AfterWorkAsync()
    }
    class FlowHubSettings {
        DatabaseOptions DB
        TrafficPlanningOptions 全台の計画
        AgvEndpointOptions AGV の窓口
        SimulatorOptions シミュレーター
        string? 初期データ
        TimeoutSetting 外部の通信・出す ID・受け渡しの遅れ
        int 残すメッセージの件数
        int これまでの動きを残す日数
    }
    class ScreenFeed {
        <<様子の種類ごとに番号を進めて送る>>
    }
    class ScreenSources {
        運転状態・AGV・メッセージ・マップ・装置・
        搬送・消耗品・AGV の登録・構成
    }
    class ApiSubscriptions {
        <<イベント → ログと画面のメッセージ>>
    }
    class FleetCatalog {
        <<AGV と種類を、交通整理と配車にそろえる>>
    }
    class MapPublisher {
        <<マップを公開してよいかを確かめて公開する>>
    }
    class AgvSnapshot {
        位置・状態・コントロールステータス・
        充電残量・予約・経路・搬送・待っているわけ
    }
    class TransportSnapshot {
        番号・搬送元と搬送先・必要時刻・種類と方式・
        段階・AGV・許可を断ったわけ
    }

    FlowHubSystem --> FlowHubSettings
    FlowHubSystem --> ScreenFeed
    ScreenFeed --> ScreenSources
    FlowHubSystem --> ApiSubscriptions
    FlowHubSystem --> FleetCatalog
    FlowHubSystem --> MapPublisher
    ScreenSources ..> AgvSnapshot
    ScreenSources ..> TransportSnapshot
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
        外部の通信 = 10秒
        出す ID を待つ = 30秒
        受け渡しの遅れ = 5分
        残すメッセージ = 200件
    }
    class feed["画面へ : ScreenFeed"] {
        AGV の様子 = 版 57
        搬送の一覧 = 版 23
    }
    class conn["つながっている画面 : ScreenConnections"] {
        operator01（運用）
    }
    class purger["記録を消す : HistoryPurger"] {
        残す期間 = 365日
        次に消す = 1日後
    }

    system --> settings
    system --> feed
    feed --> conn
    system --> purger
```
