# システム構成図

flow-hub を動かすときの、機械・プロセス・プロジェクト・DB のつながりです。2026-11-30 時点のコードから描いています（Equipment と Works は 2026-12-08 時点）。開発のときのつながり（Vite、E2E、統合テスト）は、docs/development.md の図にあります。

## 全体

```mermaid
flowchart LR
    subgraph users["利用者"]
        Browser["ブラウザー<br/>画面（React の SPA）"]
    end

    subgraph field["現場"]
        AGV["AGV"]
        Device["装置"]
        Station["ステーション"]
        Upstream["上位システム"]
    end

    subgraph server["サーバー（ASP.NET、.NET 10。1つのプロセス）"]
        subgraph api["FlowHub.Api（組み立てとエントリーポイント）"]
            Hub["SignalR のハブ<br/>/hubs/screen<br/>様子を番号つきで丸ごと送る"]
            Http["画面の HTTP の窓口<br/>/system、/transports、/agvs、/agv-types、<br/>/agv-registrations、/devices、/consumables、<br/>/works、/configuration、/map/…、ログイン"]
            Compose["組み立て・後始末（AfterWorkAsync）<br/>イベントを届けてから、画面へ様子を送る"]
        end
        Gateway["FlowHub.Gateway（外部との窓口）<br/>/agv/{agvSerialNumber}/commands、/position、/notifications<br/>/host/works/transports ほか（上位からの頼みと問い合わせ）"]
        Simulator["FlowHub.Simulator<br/>装置・ステーション・上位システムの代わり"]
        Contexts["コンテキスト（下の図）"]
    end

    subgraph db["PostgreSQL（本番）／SQLite（開発・テスト）"]
        Schemas[("コンテキストごとのスキーマ<br/>（SQLite はコンテキストごとのファイル）")]
    end

    Client["clients/FlowHub.Client<br/>（配る DLL。netstandard2.0。DTO を持つ）"]

    Browser -->|"HTTP（操作）"| Http
    Hub -->|"SignalR（様子）"| Browser
    AGV -->|"HTTP：ロングポーリングで取りに来る、<br/>イベントが起きたら POST"| Gateway
    Device -.->|"（予定）FlowHub.Client で<br/>ロングポーリングと POST"| Gateway
    Client -.-|"DTO"| Gateway
    Simulator -.-|"今は代わりをしている"| Device
    Simulator -.- Station
    Simulator -.- Upstream
    Upstream -->|"HTTP：搬送の頼み、取りやめ、問い合わせ<br/>（上位と連携するモード。キーつき）"| Gateway
    Gateway -->|"HTTP：報告と確かめ<br/>（設定した上位の URL へ）"| Upstream
    api --> Gateway
    api --> Simulator
    api --> Contexts
    Gateway --> Contexts
    Simulator --> Contexts
    Contexts --> Schemas
```

- 画面への様子は、運転状態、AGV、メッセージ、マップ、装置とステーション、搬送の一覧、消耗品の記録、AGV と種類の登録、消耗品の構成（ワークの設定を含む）、ワーク、上位システムとの連携（今のモードと、上位との通信が切れているか）ごとに番号を付け、変わったときだけ送ります。
- 上位システムとの通信（搬送の頼みと報告。[host-protocol.md](../host-protocol.md)）は、ワークの搬送のモードがスタンダードのときに使います。開発では、仮の上位（Simulator）が代わりをします。補充などの、消耗品の上位システムの役は、今もシミュレーターが代わりをしています。
- 画面の窓口とハブは、ログインして使います。パーミッションをサーバーでも確かめます。

## サーバーの中（プロジェクトとスキーマ）

```mermaid
flowchart TD
    Api["FlowHub.Api"]
    Gateway["FlowHub.Gateway"]
    Simulator["FlowHub.Simulator"]
    Client["clients/FlowHub.Client"]

    subgraph contexts["コンテキスト"]
        Identity["Identity<br/>利用者とロール"]
        ToolPlanning["ToolPlanning<br/>消耗品の搬送計画"]
        Consumables["Consumables<br/>消耗品の管理"]
        Works["Works<br/>ワークの管理"]
        HostLink["HostLink<br/>上位との連携"]
        Equipment["Equipment<br/>受け渡す相手"]
        Dispatching["Dispatching<br/>配車"]
        Traffic["Traffic<br/>交通整理"]
        Routing["Routing<br/>ルーティング（計算だけ）"]
        PathPlanning["PathPlanning<br/>全台の経路の計画（計算だけ）"]
        Map["Map<br/>マップ"]
        Notifications["Notifications<br/>画面のメッセージ"]
    end

    BuildingBlocks["BuildingBlocks<br/>イベントの仕組み"]

    subgraph schemas["DB のスキーマ"]
        SIdentity[("identity")]
        SConsumables[("consumables")]
        SWorks[("works")]
        SHostLink[("hostlink")]
        SEquipment[("equipment")]
        SDispatching[("dispatching")]
        STraffic[("traffic")]
        SMap[("map")]
        SNotifications[("notifications")]
    end

    Api --> Identity
    Api --> Notifications
    Api --> ToolPlanning
    Api --> Works
    Api --> Gateway
    Api --> Simulator
    Gateway --> Traffic
    Gateway --> Consumables
    Gateway --> Dispatching
    Gateway -.->|"DTO だけ"| Client
    Gateway -->|"上位との通信の形を写す"| HostLink
    Gateway --> Works
    Gateway --> Equipment
    Simulator --> Consumables
    Simulator --> Equipment
    Simulator --> Dispatching
    Simulator -->|"仮の上位"| HostLink
    Simulator --> Works
    ToolPlanning --> Consumables
    ToolPlanning --> Equipment
    ToolPlanning --> Dispatching
    ToolPlanning --> Map
    Consumables --> Equipment
    Consumables --> Dispatching
    Consumables --> Map
    Works --> Equipment
    Works --> Dispatching
    Works --> Map
    Api --> HostLink
    HostLink --> Works
    HostLink --> Consumables
    HostLink --> Equipment
    HostLink --> Dispatching
    HostLink -->|"AGV の警報と AGV の一覧"| Traffic
    HostLink --> Map
    Equipment --> Dispatching
    Equipment --> Map
    Dispatching --> Traffic
    Dispatching --> Routing
    Dispatching --> Map
    Traffic --> Routing
    Traffic --> PathPlanning
    Traffic --> Map

    Identity --- SIdentity
    Consumables --- SConsumables
    Works --- SWorks
    HostLink --- SHostLink
    Equipment --- SEquipment
    Dispatching --- SDispatching
    Traffic --- STraffic
    Map --- SMap
    Notifications --- SNotifications
```

- 矢印は「参照してよい」向きです（AGENTS.md の依存の向き）。イベントは逆の向き（参照される側から、参照する側へ）に、コミットのあとプロセスの中で届きます（BuildingBlocks の `InProcessEventBus`）。BuildingBlocks への線は省いています。
- ルーティングと全台の経路の計画は状態を持たず、DB もありません。消耗品の搬送計画は、状態をメモリにだけ持ち、DB はありません。Equipment の「装置を使っている相手」も DB に残さず、ワークの管理が起動のたびに付け直します。
- `clients/` は `src/` を参照しません。サーバーで `FlowHub.Client` を参照するのは、外部との窓口だけです。
