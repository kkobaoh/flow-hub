# シミュレーター（FlowHub.Simulator）

本物の通信ができるまで、消耗品の装置・ステーション・上位システムのポートを仮に実装します（コンテキストではありません）。頼まれたら、設定の待ち時間のあとに、いつも頼んだとおりに完了を通知します。AGV のシミュレーターではありません（AGV は本物か、別の道具 `tools/FlowHub.AgvSimulator` で動かします）。搬送の頼みと報告の相手の **仮の上位**（`HostSimulator`。2026-12-14 に追加）も、ここにあります。2026-12-14 時点のコードから描いています。

- プロジェクト：`FlowHub.Simulator`
- DB：持ちません（シミュレーターのデータが本番と混ざらないよう、DB の接続先は環境ごとに分けます）。
- 参照してよい相手は、[docs/architecture.md](../../docs/architecture.md) の依存の図にあります（決まりのもとは `tests/FlowHub.ArchitectureTests/ContextRules.cs`）。上位との連携とワークの管理は、仮の上位のために参照します（ワークの管理は、頼みの中の値の型だけを使います）。ワークを扱う装置とローダーの仮の相手（`WorkEquipmentSimulator`）は、組み立て（[FlowHub.Api](../FlowHub.Api/README.md)）の中にあります。
- 頼みごとの表（何を頼まれたら、何をするか）は、下の「主な型と入り口」にあります（2026-12-16 に docs/development.md の表をここへまとめました）。

## システム構成

```mermaid
flowchart LR
    Desk["FlowHub.Equipment<br/>受け渡しの窓口（TransferDesk）"]
    Consumables["FlowHub.Consumables<br/>（ポートを呼ぶ）"]

    subgraph simulator["FlowHub.Simulator"]
        Sim["ConsumablePartnersSimulator<br/>ITransferGateway（Equipment）・<br/>IStationGateway・IUpstreamGateway（Consumables）を実装"]
        Target["ISimulationTarget<br/>（通知を返す先）"]
        Options["SimulatorOptions<br/>（待ち時間、補充を入れるステーション、仮の上位を使うか）"]
        Host["HostSimulator（仮の上位）<br/>IHostReportSink（HostLink）を実装。<br/>届いた報告を覚える。上位の代わりに頼みを出す<br/>（搬送の頼みの窓口か、セルとしての窓口の、どちらか片方へ）"]
    end

    Api["FlowHub.Api<br/>（TransferGatewayRouter で消耗品の受け渡しを振り分け、<br/>ConsumablesSimulationTarget で消耗品の管理につなぎ、<br/>通知のあとに後始末を呼ぶ。<br/>Simulator:UseHost なら、仮の上位を組み込む）"]
    Clock["TimeProvider"]
    HostLink["FlowHub.HostLink<br/>（報告の帳面、搬送の頼みの窓口 IHostWorkLink、<br/>セルとしての窓口 IHostCellLink）"]

    HostLink -->|"報告と確かめ（IHostReportSink）"| Host
    Host -->|"搬送の頼み、取りやめ、外へ出た知らせ<br/>（IHostWorkLink。スタンダード・コネクテッド）"| HostLink
    Host -->|"入庫の指定、指定の取り消し、優先度の変更、<br/>運転のスタートと停止<br/>（IHostCellLink。インテグレーテッドで上位とつなぐ）"| HostLink
    Host -->|"入れ物の搬送の頼み、取りやめ、外へ出た知らせ<br/>（IHostConsumableLink。消耗品のスタンダード）"| HostLink
    Api --> Host

    Desk -->|"受け渡しの許可<br/>（Api の振り分けを通って届く）"| Sim
    Consumables -->|"出庫、補充、プレート、<br/>出す ID を頼む"| Sim
    Sim -->|"待ち時間のあと、完了を通知"| Target
    Api -.実装.-> Target
    Target -->|"受け渡しの完了"| Desk
    Target -->|"ほかの通知"| Consumables
    Sim --> Options
    Sim --> Clock
```

- 参照するのは組み立て（FlowHub.Api）だけです。本物の通信ができたら、Gateway の実装に差し替えます（組み立てで設定して差し替える）。
- 受け渡しの許可は、Equipment の受け渡しの窓口が出します。組み立ての `TransferGatewayRouter` が、ワークの受け渡しでないものを、このシミュレーターへ渡します。
- 受け渡しの完了は、`ISimulationTarget` を通って、受け渡しの窓口へ返します（窓口が、許可を出した要求元へイベントで届けます）。
- 時刻は `TimeProvider` から取るので、テストでは時間を進めて動かせます。
- 仮の上位（`HostSimulator`）は、上位と連携するモード（ワークのスタンダードかコネクテッド）か、ワークのインテグレーテッドで上位とつなぐ設定（`HostLink:WorkHost=Linked`）で、設定の `Simulator:UseHost` が `true` のときだけ、組み立てが、上位の URL へ送る本物（Gateway の `HttpHostReportSink`）の代わりに組み込みます。このときは、上位の URL とキーがなくても起動できます（URL が書いてあっても使いません。キーがなければ、上位からの窓口はすべて 401 で断ります。docs/domain/host-link.md「上位との通信の方式」）。
- 仮の上位が頼みを渡す先は、役割ごとの窓口の **どちらか片方だけ** です（2026-12-15）：搬送の頼みの窓口（`Attach`。スタンダード・コネクテッド）か、セルとしての窓口（`AttachCell`。インテグレーテッドで上位とつなぐ）。組み立てが、組み込んだほうをつなぎます。つないでいないほうの頼みを出したら、契約違反（`InvalidOperationException`）です。
- 消耗品のスタンダードの窓口（`AttachConsumables`。2026-12-16）は、ワークの窓口とは別に、もう1つつなげます（`RequestContainerTransportAsync`、`CancelContainerTransportAsync`、`ReportContainerTakenOutAsync`）。
- 仮の装置・仮のステーションは、入れ物の ID を添えた許可（消耗品のスタンダード）を受けると、待ち時間のあとに、添えられた ID で受け渡しの完了を知らせます（`ISimulationTarget.ReportContainerTransferredAsync`）。照合の食い違いを試すために、`ReportContainerAs(約束した ID, 知らせる ID)` で、知らせる ID を取り違えさせられます。

## ユースケース

```mermaid
flowchart LR
    DeskA["受け渡しの窓口（Equipment）"]
    ConsumablesA["消耗品の管理"]
    Fast["早送りのシミュレーション・テスト"]
    BookA["上位との連携（報告の帳面）"]
    Dev["開発する人・組み立てのテスト"]

    subgraph simulator["FlowHub.Simulator"]
        H1(["上位への報告を、プロセスの中で受けて覚える<br/>（新しいほうから 1,000 件）"])
        H2(["中身のない確かめを受ける（回数を数える）"])
        H3(["届かない上位の代わりをする（Fail）"])
        H4(["上位の代わりに、搬送の頼み・取りやめ・<br/>外へ出た知らせを出す（そのあと、後始末を呼ぶ）"])
        H5(["上位の代わりに、セルとしての頼み<br/>（入庫の指定、指定の取り消し、優先度の変更、<br/>運転のスタートと停止）を出す<br/>（そのあと、後始末を呼ぶ）"])
        U1(["装置への受け渡しの許可を受け、<br/>待ち時間のあとに受け渡しの完了を知らせる<br/>（降ろしたら、ストッカーに入れたと知らせる）"])
        U2(["ステーションへの受け渡しの許可を受け、<br/>完了を知らせる"])
        U3(["出庫を受け、ステーションから出したと知らせる"])
        U4(["補充を受け、入庫の予定を登録して、<br/>ステーションで読んだと知らせる"])
        U5(["プレートを頼まれ、応答し、作って知らせる。<br/>空のプレートの枚数を知らせる"])
        U6(["装置の置き場所のプレートを使い終えたら、<br/>回収を頼む"])
        U7(["出す消耗品の ID を返す（入庫した順）"])
        U8(["プレートの受け渡しの許可を受け、<br/>完了を知らせる（装置とステーション）"])
        U9(["画面の空のプレートの不足の知らせを見た人として、<br/>空のプレートを1枚足す（組み立てが伝える）"])
        U10(["時刻が来た通知を、通知し終えるまで待つ"])
        U11(["入れ物の ID を添えた許可を受け、<br/>その ID で完了を知らせる（取り違えさせられる）"])
        H6(["上位の代わりに、入れ物の搬送の頼み・取りやめ・<br/>外へ出た知らせを出す（消耗品のスタンダード）"])
    end

    DeskA --> U11
    Dev --> H6

    DeskA --> U1
    DeskA --> U2
    DeskA --> U8
    ConsumablesA --> U3
    ConsumablesA --> U4
    ConsumablesA --> U5
    ConsumablesA --> U7
    ConsumablesA --> U9
    U8 -.extend.-> U6
    Fast --> U10
    BookA --> H1
    BookA --> H2
    Dev --> H3
    Dev --> H4
    Dev --> H5
```

## ドメインモデル

```mermaid
classDiagram
    class ConsumablePartnersSimulator {
        <<装置・ステーション・上位システムの代わり>>
        予定した通知（時刻つき）
        品種ごとの通し番号
        ステーションごとの空のプレートの知らせの番号
        回収したプレートを運んでいる搬送
        取り違える入れ物の ID
        Attach(target, afterNotified)
        ReportContainerAs(granted, reported)
        WhenIdleAsync()
    }
    class SimulatorOptions {
        TimeSpan 装置の受け渡し（既定 10秒）
        TimeSpan ステーションの受け渡し（既定 10秒）
        TimeSpan 出庫（既定 10秒）
        TimeSpan 廃棄品の排出（既定 10分）
        TimeSpan 補充（既定 60秒）
        string? 補充を入れるステーション
        TimeSpan プレートの応答（既定 5秒）
        TimeSpan プレートを作る（既定 30秒）
        TimeSpan プレートを使う時間（既定 5分）
        TimeSpan ワークの加工（既定 60秒）
        TimeSpan ワークを取り出す（既定 30秒）
        TimeSpan ワークの入庫の間隔（既定 入庫しない）
        bool 仮の上位を使うか（既定 使わない）
    }
    class HostSimulator {
        <<仮の上位>>
        Kept 覚えておく報告の件数（1,000）
        bool Fail 届かないことにするか
        Received 届いた報告（届いた順）
        int Attempts 報告を送ろうとした回数
        int Checks 確かめを送ろうとした回数
        Attach(link, afterWork) 搬送の頼みの窓口をつなぐ
        AttachCell(link, afterWork) セルとしての窓口をつなぐ
        SendAsync(report)
        CheckAsync()
        RequestTransportAsync(request)
        CancelAsync(command)
        ReportTakenOutAsync(work)
        DesignateAsync(request)
        CancelDesignationAsync(work)
        ChangePriorityAsync(work, priority)
        StartOperationAsync()
        StopOperationAsync()
        AttachConsumables(link, afterWork) 消耗品の窓口をつなぐ
        RequestContainerTransportAsync(request)
        CancelContainerTransportAsync(command)
        ReportContainerTakenOutAsync(container)
    }
    class IHostConsumableLink {
        <<interface：HostLink。入れ物の頼みを渡す先>>
    }
    class IHostReportSink {
        <<interface：HostLink>>
        SendAsync
        CheckAsync
    }
    class IHostWorkLink {
        <<interface：HostLink。頼みを渡す先>>
    }
    class IHostCellLink {
        <<interface：HostLink。セルとしての頼みを渡す先>>
    }
    class ISimulationTarget {
        <<interface：通知を返す先。下の3つを合わせたもの>>
    }
    class ITransferTarget {
        <<interface：受け渡しと装置>>
        ReportTransferCompletedAsync
        ReportContainerTransferredAsync
        ReportStoredInStockerAsync
        ReportPlateRecoveryRequestedAsync
        置き場所のプレートを読む
    }
    class IStationStockTarget {
        <<interface：ステーションの在庫>>
        RegisterExpectedArrival
        ReportReadAtStationAsync
        ReportShippedFromStationAsync
        ReportDiscardedFromStationAsync
        ステーション・在庫・品種を読む
    }
    class IPlateTarget {
        <<interface：プレート>>
        ReportPlateAnswerAsync
        ReportPlateMadeAsync
        ReportEmptyPlatesAsync
        頼まれたプレート・空のプレートを読む
    }
    class ITransferGateway {
        <<interface：Equipment>>
        GrantTransferAsync
    }
    class IStationGateway {
        <<interface：Consumables>>
        RequestShipmentAsync
        RequestPlatesAsync
        PickAsync
    }
    class IUpstreamGateway {
        <<interface：Consumables>>
        RequestReplenishmentAsync
        NotifySetupErrorAsync
    }

    ConsumablePartnersSimulator ..|> ITransferGateway
    ConsumablePartnersSimulator ..|> IStationGateway
    ConsumablePartnersSimulator ..|> IUpstreamGateway
    ConsumablePartnersSimulator --> SimulatorOptions
    ConsumablePartnersSimulator --> ISimulationTarget
    ISimulationTarget --|> ITransferTarget
    ISimulationTarget --|> IStationStockTarget
    ISimulationTarget --|> IPlateTarget
    HostSimulator ..|> IHostReportSink
    HostSimulator --> IHostWorkLink : どちらか片方だけ
    HostSimulator --> IHostCellLink : どちらか片方だけ
    HostSimulator --> IHostConsumableLink : 消耗品のスタンダードのとき
```

- `SimulatorOptions` のワークの3つ（加工、取り出す、入庫の間隔）は、このプロジェクトでは使いません。組み立ての `WorkEquipmentSimulator` が、同じ設定から読みます。

## オブジェクト

搬送 #12 で AA0001 に許可が出て、10秒後に受け渡しの完了を知らせる予定を持っている瞬間です（値は例）。

```mermaid
classDiagram
    direction LR

    class desk["受け渡しの窓口 : TransferDesk"]
    class router["振り分け : TransferGatewayRouter"]
    class sim["シミュレーター : ConsumablePartnersSimulator"]
    class opt["設定 : SimulatorOptions"] {
        装置の受け渡し = 10秒
        補充 = 60秒
        補充を入れるステーション = ST0001
    }
    class plan["予定 : 受け渡しの完了"] {
        搬送 = 12
        相手 = 装置 AA0001（降ろす）
        中身 = ストッカーの T-0101 → スロット 3
        知らせる時刻 = 10:12:13
    }
    class target["返す先 : ConsumablesSimulationTarget"]

    desk --> router : 許可を出す
    router --> sim : ワークでない受け渡し
    sim --> opt
    sim *-- plan
    plan ..> target : 時刻が来たら知らせる
    target ..> desk : 受け渡しの完了
```

仮の上位が、頼み C-1 を出して、報告を2件受けたところです（値は例）。

```mermaid
classDiagram
    direction LR

    class host["仮の上位 : HostSimulator"] {
        Fail = false
        Attempts = 2
        Checks = 0
    }
    class r1["1 : HostReport"] {
        Content = 所在の変化（W-1：外 → LD0001）
    }
    class r2["2 : HostReport"] {
        Content = C-1 受けた
    }
    class desk["窓口 : IHostWorkLink"]

    host --> desk : 頼みを渡す（C-1：W-1 を FR0001 へ）
    host *-- r1 : 届いた報告
    host *-- r2
```

インテグレーテッドで上位とつないでいて、仮の上位が、入庫した W-1 に指定 D-1 を出して、報告を2件受けたところです（値は例）。

```mermaid
classDiagram
    direction LR

    class cellHost["仮の上位 : HostSimulator"] {
        Fail = false
        Attempts = 2
        Checks = 0
    }
    class c1["1 : HostReport"] {
        Content = 入庫した（W-1：LD0001、指定を待っている）
    }
    class c2["2 : HostReport"] {
        Content = 指定を受けた（W-1：R1、上位）
    }
    class cellDesk["窓口 : IHostCellLink"]

    cellHost --> cellDesk : 指定を渡す（D-1：W-1 にレシピ R1）
    cellHost *-- c1 : 届いた報告
    cellHost *-- c2
    class conPlan["予定 : 入れ物の受け渡しの完了（消耗品のスタンダード）"] {
        搬送 = 31
        相手 = ステーション ST0001（積む）
        約束した入れ物 = P-1
        知らせる入れ物 = P-9（ReportContainerAs で取り違え）
    }
    cellHost ..> conPlan : 別の見本（仮の装置・ステーションの予定）
```

## 主な型と入り口

| ファイル | 型 | 受け持ち |
|---|---|---|
| `ConsumablePartnersSimulator.cs` | `ConsumablePartnersSimulator`（`public`） | 3つのポートの仮の実装。頼みを受けて、待ち時間のあとに通知する |
| `DelayedNotifications.cs` | `DelayedNotifications`（`public`） | 待ち時間のあとに知らせ、時刻が来た知らせを終えるまで待つ仕組み。閉じたら、待っている知らせは出さない。ワークの仮の相手（FlowHub.Api の `WorkEquipmentSimulator`）も使う |
| `ISimulationTarget.cs` | `ISimulationTarget`（`public`） | 通知を返す先と、在庫などを読む口。3つの役割（`ITransferTarget`：受け渡しと装置、`IStationStockTarget`：ステーションの在庫、`IPlateTarget`：プレート）を合わせたもの。実装は FlowHub.Api の `ConsumablesSimulationTarget`。テストでは記録する偽物に差し替える |
| `StationPicking.cs` | `StationPicking`（`internal`） | 出す・プレートに載せる消耗品を選ぶ決まり（指名したものが先、残りは入庫した順） |
| `SimulatorOptions.cs` | `SimulatorOptions`（`public`） | 待ち時間の設定と、仮の上位を使うか |
| `HostSimulator.cs` | `HostSimulator`（`public`） | 仮の上位。上位へ報告を送るポート（`IHostReportSink`）の仮の実装と、上位の代わりに頼みを出す入り口（搬送の頼みと、セルとしての頼みと、入れ物の頼み） |

仮の上位（`HostSimulator`）の入り口です。

- `new HostSimulator()`：組み立てが作り、上位へ報告を送るポートとして、上位との連携に渡します。
- `Attach(link, afterWork)`：頼みを渡す先（上位との連携の、搬送の頼みの窓口 `IHostWorkLink`）と、頼みのあとの後始末（ためたイベントを届ける）をつなぎます。窓口は、このポートを受け取って作るので、あとからつなぎます（1回だけ）。
- `AttachCell(link, afterWork)`：指定を渡す先（セルとしての窓口 `IHostCellLink`。インテグレーテッドで上位とつなぐ）と、後始末をつなぎます（2026-12-15）。`Attach` とは、どちらか片方だけを、1回だけつなげます（もうつないであれば、契約違反）。
- `RequestTransportAsync`・`CancelAsync`・`ReportTakenOutAsync`：上位の代わりに頼みを出します（窓口へそのまま渡し、答えを返します）。頼みのあとは、本物の HTTP の窓口と同じく、後始末を呼びます。搬送の頼みの窓口につないでいなければ、契約違反です。
- `DesignateAsync`・`CancelDesignationAsync`・`ChangePriorityAsync`・`StartOperationAsync`・`StopOperationAsync`：上位の代わりに、セルとしての頼み（入庫の指定、指定の取り消し、優先度の変更、運転のスタートと停止）を出します（セルとしての窓口へそのまま渡し、答えを返して、後始末を呼びます）。セルとしての窓口につないでいなければ、契約違反です。
- `AttachConsumables(link, afterWork)`：入れ物の頼みを渡す先（消耗品のスタンダードの窓口 `IHostConsumableLink`）と、後始末をつなぎます（2026-12-16。ワークの窓口とは別に、1回だけ）。`RequestContainerTransportAsync`・`CancelContainerTransportAsync`・`ReportContainerTakenOutAsync` で、上位の代わりに入れ物の頼みを出します。つないでいなければ、契約違反です。
- `Received`・`Attempts`・`Checks`・`Fail`：届いた報告と回数を読み、届かない上位の代わりをさせます（テストと、開発のときの確かめ）。

装置・ステーション・上位システムの代わり（`ConsumablePartnersSimulator`）の入り口は3つです。

- `new ConsumablePartnersSimulator(options, timeProvider, logger)`：組み立てが作り、ポートとして消耗品の管理と受け渡しの窓口に渡します。
- `Attach(target, afterNotified)`：通知を返す先と、通知のあとの後処理（ためたイベントを届ける）をつなぎます。消耗品の管理は、このシミュレーターを受け取って作るので、あとからつなぎます。
- `WhenIdleAsync()`：通知する時刻が来た頼みが、すべて終わるまで待ちます。時刻を手で進めるとき（テスト、早送りのシミュレーション）に、進めたあとで呼びます。

頼まれたときの動きです。

| ポート | 頼み | すること | 待ち時間 |
|---|---|---|---|
| `ITransferGateway` | 装置のストッカーの受け渡しの許可 | 頼んだとおりの完了を知らせる。降ろしたら、続けて、指示されたスロットに入れたと知らせる | 装置の受け渡し |
| `ITransferGateway` | ステーションの受け渡しの許可 | 完了を知らせる。回収したプレートを降ろしたら、空のプレートを1枚増やす | ステーションの受け渡し |
| `ITransferGateway` | 装置でのプレートの受け渡しの許可 | 完了を知らせる。降ろしたら、使う時間のあとに回収を指示する。積んだら（回収）、プレートの種類を覚える | 装置の受け渡し、プレートを使う時間 |
| `ITransferGateway` | ステーションでのプレートの受け渡しの許可 | 作ったプレートの中身で完了を知らせる。降ろしたら（返したプレート）、空のプレートを1枚増やす | ステーションの受け渡し |
| `ITransferGateway` | 入れ物の ID を添えた受け渡しの許可（消耗品のスタンダード） | 添えられた ID（`ReportContainerAs` で取り違えさせていれば、その ID）で完了を知らせる | 装置かステーションの受け渡し |
| `IStationGateway` | 出庫 | ステーションから出たと知らせる | 出庫 |
| （頼みなし） | 使い終えた消耗品が、ステーションに戻った | 廃棄品として排出したと知らせる（人の確認を待つものと、待つあいだに出たものは除く） | 排出（`DiscardDelay`。既定 10分） |
| `IStationGateway` | プレート | 作れるか（在庫と空のプレートがあるか）を応え、作れるなら、指名したものと、そのステーションの在庫の入庫した順に載せて「できた」を知らせ、空のプレートを1枚減らした枚数を知らせる | プレートの応答、プレートを作る |
| `IStationGateway` | 出す消耗品の ID | すぐに、指名したものと、在庫の入庫した順（先入れ先出し）で選んだ ID を返す（除いてほしい ID は選ばない。足りなければ、あるぶんだけ） | なし |
| `IUpstreamGateway` | 補充 | 頼まれた数だけ **新品** の消耗品を、新しい ID（`SIM-品種-連番`）で入庫の予定に登録し、ステーションで読んだと知らせる。ステーションが1つもなければ、補充できないことをわけと一緒に警告のログに残し、何も知らせない（2026-12-10 に決定） | 補充 |
| `NoticeEmptyPlatesShortAsync`（組み立てが、画面の知らせ `PlateShortageNoticed` を受けて呼ぶ。上位へは送らない。2026-12-17） | 空のプレートが足りない | 人が空のプレートを1枚足したことにして知らせる（同じステーションとプレートの種類で足しに行っているあいだは、重ねない） | 補充 |
| `IUpstreamGateway` | 段取り替えのエラー | ログに残すだけ | なし |

- 消耗品の受け渡しでない中身（ワークなど）が届いたら、例外にします（振り分けの誤り）。
- 通知が失敗したら、ログに残して、ほかの頼みは続けます。
- 閉じたら（`Dispose`）、待っている通知は出しません（通知を返す先も閉じるため。2026-12-22）。
- ステーションの在庫と空のプレートを読んで変える処理は、頼まれた順に1つずつ行います（同じ消耗品を2枚のプレートに載せないため）。
- 空のプレートの知らせの番号は、最初が振り直しの印で、そのあと 1 から続けます。
- 補充を入れるステーションは、設定がなければ、その品種の種類を扱うステーションのうち ID の順で一番目です。
- 時間のばらつきや、エラー（照合のエラー、空きスロットがないなど）は、まだ起こしません。必要になったら足せる作りにします。待ち時間の既定値は仮の値で、現場の目安がわかったら合わせます。
- 仮の上位を使っているときに、HTTP で頼みを試したいときは、キー（`HostLink:ApiKey`）を設定して、本物と同じ窓口（[docs/host-protocol.md](../../docs/host-protocol.md) の `/host/…`）へ送ります。

## 設定（appsettings の項目）

`Simulator` の節を、組み立て（FlowHub.Api の `FlowHubSettings`）が読んで渡します。時間は `"00:00:10"` の形で書きます。待ち時間の既定値は、仮の値です。項目（`Simulator:DeviceTransferDelay` などの待ち時間、`Simulator:ReplenishmentStation`、`Simulator:WorkEntryInterval`、`Simulator:UseHost`）と既定値の表は、[FlowHub.Api の README「設定」](../FlowHub.Api/README.md#設定appsettings-の項目) にあります。

## テスト

テストは `tests/FlowHub.Simulator.Tests` にあります（`ConsumablePartnersSimulatorTests.cs`、`HostSimulatorTests.cs`）。

```
dotnet test --project tests/FlowHub.Simulator.Tests
```

- 通知を記録する偽物（`RecordingTarget`。`ISimulationTarget`）につなぎ、公式の `FakeTimeProvider` で時刻を進めてから `WhenIdleAsync` を待って、通知の中身と順番を確かめます。実時間は待ちません。
- 仮の上位は、届いた報告を覚えること、届かないことにできること、頼みを窓口へ渡して後始末を呼ぶこと、セルとしての頼み（指定、取り消し、優先度の変更、スタート、停止）をセルとしての窓口へ渡して後始末を呼ぶこと、窓口はどちらか一つだけつなげること（つなぐ前の頼みは契約違反）を確かめます。仮の上位から頼んで、運び終えるまでの報告が順に届くことは、組み立てのテスト（`tests/FlowHub.Api.Tests/FlowHubSystemWorkStandardTests.cs`。セルとしての指定と報告は `FlowHubSystemWorkCellTests.cs`）で確かめます。
- ワークの仮の相手（`WorkEquipmentSimulator`）のテストは、`tests/FlowHub.Api.Tests/WorkEquipmentSimulatorTests.cs` にあります。
