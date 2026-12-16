# 外部との窓口（FlowHub.Gateway）

外部の相手（AGV、上位システム。将来は装置とステーション）との通信の窓口です（コンテキストではありません）。通信の形（JSON）を、コンテキストの公開の形（交通整理の `AgvReport`、`AgvOutgoingCommand`、上位との連携の `HostWorkTransportRequest`、`HostDesignationRequest`、`HostReport` など）に写して渡します。2026-12-15 時点のコードから描いています。

- プロジェクト：`FlowHub.Gateway`
- DB：持ちません。
- 今の窓口は、**AGV**（[agv-protocol.md](../../docs/agv-protocol.md)）と、**上位システム（搬送の頼みと報告。ワークの搬送が上位と連携しているとき＝スタンダードかコネクテッド）**（[host-protocol.md](../../docs/host-protocol.md)。2026-12-14 に追加）です。上位システムの窓口は、**役割ごとに2つ** あります（2026-12-15）：搬送の頼みの窓口（`/host/works/…`・`/host/agvs`・`/host/status`。スタンダード・コネクテッド）と、**セルとしての窓口**（`/host/cell/…`。ワークのインテグレーテッドで上位とつなぐとき。入庫の指定、指定の取り消し、優先度の変更、運転のスタートと停止、問い合わせ）です。選んでいないほうの窓口は、409 と `notLinked` で断ります。装置・ステーションと、補充などの上位システムとの通信は、仕様が決まるまでシミュレーターが代わりをしています（[open-issues.md](../../docs/open-issues.md) の「外部機器とのやり取りの方式」）。
- 参照してよい相手は、交通整理・マップ・消耗品の管理・配車・上位との連携・ワークの管理・受け渡す相手の Contracts と、`clients/FlowHub.Client` です（決まりのもとは `tests/FlowHub.ArchitectureTests/ContextRules.cs`。上位との連携・ワークの管理・受け渡す相手は、上位との通信の形のために、2026-12-14 に足しました）。
- 配る DLL（`clients/FlowHub.Client`。DTO を持つ）は、置き場（`clients/`）だけを用意していて、まだ取り込んでいません。今は、AGV の JSON を `AgvMessages` で読み書きしています。
- 全体の中での位置づけ（だれが Gateway を参照するか）は、[AGENTS.md](../../AGENTS.md) の「プロジェクトの構成」にあります。

## システム構成

```mermaid
flowchart LR
    AGV["AGV（現場）"]
    Host["上位システム（MES など）"]

    subgraph gateway["FlowHub.Gateway"]
        Endpoints["Agv/AgvEndpoints<br/>GET /agv/{id}/commands（ロングポーリング）<br/>GET /agv/{id}/position<br/>POST /agv/{id}/notifications"]
        Messages["Agv/AgvMessages<br/>（JSON ⇔ AgvReport・AgvOutgoingCommand）"]
        Options["Agv/AgvEndpointOptions<br/>（コマンドを待つ時間。既定 25秒）"]
        HostEndpoints["HostSystem/HostEndpoints（搬送の頼みの窓口）<br/>POST /host/works/transports・cancellations・removals<br/>GET /host/works/transports・locations、/host/agvs、/host/status"]
        CellEndpoints["HostSystem/HostCellEndpoints（セルとしての窓口）<br/>POST /host/cell/designations・designations/cancellations・<br/>works/priority・operation/start・operation/stop<br/>GET /host/cell/works・devices・agvs・status"]
        CellMessages["HostSystem/HostCellMessages<br/>（JSON ⇔ 指定・答え・問い合わせの答え）"]
        ConsumableEndpoints["HostSystem/HostConsumableEndpoints（消耗品のスタンダード）<br/>POST /host/consumables/transports・cancellations・removals<br/>GET /host/consumables/transports・locations"]
        ConsumableMessages["HostSystem/HostConsumableMessages<br/>（JSON ⇔ 入れ物の頼み・答え・報告）"]
        HostKey["HostSystem/HostAccessKey<br/>（窓口を守るキー。ヘッダー X-FlowHub-Key）"]
        HostMessages["HostSystem/HostMessages<br/>（JSON ⇔ 頼み・答え・報告）"]
        HostSink["HostSystem/HttpHostReportSink<br/>（IHostReportSink の本物。<br/>報告と確かめを、上位の URL へ POST）"]
        Alerts["IGatewayAlerts<br/>（受け付けなかった通信を知らせる口）"]
    end

    Traffic["FlowHub.Traffic.Contracts<br/>IAgvLink"]
    HostLink["FlowHub.HostLink.Contracts<br/>IHostWorkLink（搬送の頼みの窓口）、<br/>IHostCellLink（セルとしての窓口）、<br/>IHostConsumableLink（消耗品のスタンダード）、IHostReportSink（ポート）"]
    Api["FlowHub.Api<br/>（窓口を開く、キーと上位の URL の設定を確かめる、<br/>GatewayAlerts でログと画面に知らせる）"]
    Clock["TimeProvider"]
    Others["FlowHub.Map.Contracts（PanelId・Heading）<br/>FlowHub.Works / Equipment の Contracts（頼みの中の値の型）<br/>FlowHub.Consumables / Dispatching の Contracts<br/>（装置・ステーションの窓口のため。今は使っていない）"]

    AGV <-->|"HTTP"| Endpoints
    Endpoints --> Messages
    Endpoints --> Options
    Endpoints --> Clock
    Endpoints -->|"取り出す、知らせる、位置を聞く"| Traffic
    Endpoints --> Alerts
    Host -->|"HTTP（キーつき）"| HostEndpoints
    HostEndpoints --> HostKey
    HostEndpoints --> HostMessages
    HostEndpoints -->|"頼み、取りやめ、外へ出た知らせ、問い合わせ"| HostLink
    HostEndpoints --> Alerts
    Host -->|"HTTP（キーつき）"| CellEndpoints
    HostEndpoints -->|"/host/cell の下に登録する<br/>（キーの確かめは、共通）"| CellEndpoints
    CellEndpoints --> CellMessages
    CellMessages -->|"AGV の一覧、所在、読み方の部品を借りる"| HostMessages
    CellEndpoints -->|"入庫の指定、指定の取り消し、優先度の変更、<br/>運転のスタートと停止、問い合わせ"| HostLink
    CellEndpoints --> Alerts
    Host -->|"HTTP（キーつき）"| ConsumableEndpoints
    HostEndpoints -->|"/host/consumables の下に登録する"| ConsumableEndpoints
    ConsumableEndpoints --> ConsumableMessages
    ConsumableMessages -->|"読み方の部品、置き場所、進み具合を借りる"| HostMessages
    ConsumableEndpoints -->|"入れ物の頼み、取りやめ、外へ出た知らせ、問い合わせ"| HostLink
    ConsumableEndpoints --> Alerts
    HostLink -->|"報告、確かめ（報告の帳面が呼ぶ）"| HostSink
    HostSink --> HostMessages
    HostSink -->|"入れ物の報告"| ConsumableMessages
    HostSink --> Clock
    HostSink -->|"HTTP（POST）"| Host
    Api --> Endpoints
    Api --> HostEndpoints
    Api --> HostSink
    Api -.実装.-> Alerts
    gateway --> Others
```

- 参照するのは組み立て（FlowHub.Api）だけです。Gateway は画面のメッセージ（Notifications）を参照せず、受け付けなかった通信は `IGatewayAlerts` で組み立てに知らせます。
- Gateway は、相手の Contracts だけを参照します。交通整理の本物（`AgvLink`）と、上位との連携の窓口の本物（搬送の頼みの窓口 `HostWorkLinkService` か、セルとしての窓口 `HostCellLinkService`）は、組み立てが作って、渡す形（`HostWorkWindow`・`HostCellWindow`）に入れて渡します。
- 上位との連携は、通信の形（JSON、HTTP）を知りません。上位へ報告を送るポート（`IHostReportSink`）は上位との連携が持ち、本物（`HttpHostReportSink`）を Gateway が実装します。
- 待つ時間は `TimeProvider` で測ります。上位への通信には、待つ時間（`External:CallTimeout`）と `CancellationToken` を付けます。

## ユースケース

```mermaid
flowchart LR
    AGVA["AGV"]
    HostA["上位システム"]
    BookA["上位との連携（報告の帳面）"]

    subgraph gateway["FlowHub.Gateway"]
        U1(["コマンドを取りに来る<br/>（前回受け取った番号つき。<br/>渡すものができるまで待つ）"])
        U2(["位置を問い合わせる"])
        U3(["通知を送る（受信、動作の完了、<br/>キャリア、アラームクリア、位置リセット、<br/>エラー、充電残量と充電しているか）"])
        U4(["初めて通信してきた AGV を、<br/>種類の決まっていない AGV として登録する"])
        U5(["読めない通知を受け付けず、知らせる"])
        U6(["種類の決まっていない AGV には、<br/>コマンドを渡さず、通知は受けて無視する"])
        U7(["知らない AGV の通知を断る"])
        H1(["搬送を頼む（受けたか、断ったわけを答える）"])
        H2(["搬送の取りやめを頼む（5つの結果を答える）"])
        H3(["物が外へ出たと知らせる"])
        H4(["今ある搬送・物の所在・AGV の一覧・<br/>全体の状態を問い合わせる"])
        H5(["キーが合わない頼みを 401 で断り、知らせる"])
        H6(["読めない頼みを「読めない頼み」で断り、知らせる"])
        H7(["ワークの搬送が上位と連携していなければ、<br/>「連携していない」と断る"])
        H8(["報告を、連番と時刻つきの JSON にして、<br/>上位の URL へ POST する"])
        H9(["中身のない確かめを、上位の URL へ POST する"])
        C1(["入庫の指定を送る<br/>（受けたか、断ったわけを答える）"])
        C2(["指定の取り消し・優先度の変更を頼む"])
        C3(["運転のスタートと停止を頼む"])
        C4(["ワークの一覧・装置の様子・AGV の一覧・<br/>全体の状態を問い合わせる"])
        C5(["上位とつなぐインテグレーテッドでなければ、<br/>セルとしての窓口は「連携していない」と断る"])
        K1(["入れ物の搬送を頼む・取りやめる・<br/>外へ出たと知らせる・問い合わせる<br/>（消耗品のスタンダード）"])
        K2(["消耗品の搬送が上位と連携していなければ、<br/>「連携していない」と断る"])
    end

    HostA --> K1
    K1 -.include.-> H5
    K1 -.extend.-> H6
    K1 -.extend.-> K2

    AGVA --> U1
    AGVA --> U2
    AGVA --> U3
    U1 -.extend.-> U4
    U2 -.extend.-> U4
    U1 -.extend.-> U6
    U3 -.extend.-> U5
    U3 -.extend.-> U6
    U3 -.extend.-> U7
    HostA --> H1
    HostA --> H2
    HostA --> H3
    HostA --> H4
    H1 -.include.-> H5
    H2 -.include.-> H5
    H3 -.include.-> H5
    H4 -.include.-> H5
    H1 -.extend.-> H6
    H2 -.extend.-> H6
    H3 -.extend.-> H6
    H1 -.extend.-> H7
    H4 -.extend.-> H7
    BookA --> H8
    BookA --> H9
    HostA --> C1
    HostA --> C2
    HostA --> C3
    HostA --> C4
    C1 -.include.-> H5
    C2 -.include.-> H5
    C3 -.include.-> H5
    C4 -.include.-> H5
    C1 -.extend.-> H6
    C2 -.extend.-> H6
    C1 -.extend.-> C5
    C2 -.extend.-> C5
    C3 -.extend.-> C5
    C4 -.extend.-> C5
```

- 上位からの窓口は、キーを確かめてから、その役割の窓口があるか（連携しているか）を確かめ、そのあとで中身を読みます（キーが合わなければ、中身を読まずに 401）。キーの確かめは、2つの窓口で共通です（`/host` の下のすべて）。
- 窓口は、役割ごとに分けています（2026-12-15）。搬送の頼みの窓口（H1〜H4）は、ワークの搬送が上位と連携しているとき（スタンダード・コネクテッド）だけ、セルとしての窓口（C1〜C4）は、インテグレーテッドで上位とつなぐときだけ受けます。選んでいないほうは、409 と `notLinked` です（上位とつながないインテグレーテッドのときは、両方）。消耗品のスタンダードの窓口（K1。`/host/consumables/…`。2026-12-16）は、消耗品のモードがスタンダードのときだけ受けます。`/host/agvs` と `/host/status` は、ワークか消耗品のどちらかの搬送の頼みの窓口があれば答えます。
- 上位へ送る報告と確かめは、成功の状態コード（2xx）が返れば届いた、ほかは届かなかったとして例外にします（報告の帳面が、決めた間隔で、同じ連番で送り直します）。
- 充電残量の通知には、充電しているか（`charging`。真偽）を添えられます（2026-12-09 に追加）。省略したら「知らせていない」として渡します。真偽でない値なら、読めない通知です。

## ドメインモデル

```mermaid
classDiagram
    class AgvEndpoints {
        <<HTTP の窓口>>
        MapAgvEndpoints(endpoints, traffic, options, timeProvider, alerts)$
    }
    class AgvMessages {
        <<JSON の読み書き>>
        Commands(commands)$
        Position(position)$
        ParseNotification(body)$
    }
    class AgvEndpointOptions {
        TimeSpan CommandWait
    }
    class IGatewayAlerts {
        <<interface>>
        UnreadableAgvNotificationAsync(AgvSerialNumber, 本文)
        UnreadableHostRequestAsync(どの頼みか, 本文)
        HostKeyRejectedAsync(どの頼みか)
    }
    class HostEndpoints {
        <<HTTP の窓口>>
        KeyHeader キーのヘッダーの名前（X-FlowHub-Key）
        MapHostEndpoints(endpoints, works, cell, consumables, key, alerts)$
    }
    class HostConsumableWindow {
        <<消耗品のスタンダードの窓口を渡す形>>
        NotLinked 連携していない$
        LinkedTo(IHostConsumableLink)$
    }
    class HostConsumableEndpoints {
        <<HTTP の窓口。/host/consumables の下>>
        MapConsumableEndpoints(group, consumables, alerts)$
    }
    class HostConsumableMessages {
        <<JSON の読み書き>>
        ParseTransportRequest(body)$
        ParseRemoval(body)$
        Answer(answer)$
        RefusalText(reason)$
        RemovalResult(result)$
        Transports(transports)$
        Locations(containers)$
        TryWriteReport(json, content)$
    }
    class IHostConsumableLink {
        <<上位との連携の公開の窓口>>
        RequestTransportAsync
        CancelAsync
        ReportTakenOutAsync
        Transports・ContainerLocations
    }
    class HostWorkWindow {
        <<搬送の頼みの窓口を渡す形>>
        NotLinked 連携していない$
        LinkedTo(IHostWorkLink)$
    }
    class HostCellWindow {
        <<セルとしての窓口を渡す形>>
        NotLinked セルとしての窓口は、ない$
        LinkedTo(IHostCellLink)$
    }
    class HostCellEndpoints {
        <<HTTP の窓口。/host/cell の下>>
        MapCellEndpoints(group, cell, alerts)$
    }
    class HostCellMessages {
        <<JSON の読み書き>>
        ParseDesignation(body)$
        ParseCancellation(body)$
        ParsePriorityChange(body)$
        Answer(answer)$
        CancelResult(result)$
        PriorityResult(result)$
        StartResult(result)$
        Stopped()$
        Works(works, pending)$
        Devices(devices)$
        Status(status)$
        RefusalText(reason)$
    }
    class IHostCellLink {
        <<上位との連携の公開の窓口>>
        DesignateAsync
        CancelDesignationAsync
        ChangePriorityAsync
        StartOperationAsync・StopOperationAsync
        Works・PendingDesignations・Devices・Agvs・Status
    }
    class HostAccessKey {
        <<窓口を守るキー>>
        NotConfigured 設定していない（どのキーも合わない）$
        Of(key)$
        bool IsConfigured
        Matches(presented) 時間が一定の比較
        ToString() 中身を出さない
    }
    class HostMessages {
        <<JSON の読み書き>>
        ParseTransportRequest(body)$
        ParseCancellation(body)$
        ParseRemoval(body)$
        Answer(answer)$
        Refused(reason)$
        CancelResult(result)$
        RemovalResult(result)$
        Transports(transports)$
        WorkLocations(works)$
        Agvs(agvs)$
        SystemStatus(status)$
        Report(report)$
        Check(now)$
    }
    class HttpHostReportSink {
        <<IHostReportSink の本物>>
        SendAsync(HostReport)
        CheckAsync()
        IsUsable(url)$
    }
    class IHostWorkLink {
        <<上位との連携の公開の窓口>>
        RequestTransportAsync
        CancelAsync
        ReportTakenOutAsync
        Transports・WorkLocations・Agvs・SystemStatus
    }
    class IAgvLink {
        <<交通整理の公開の入り口>>
        ContactAsync
        Sender
        NextChangeAsync
        TakeCommandsAsync
        PositionAsync
        ReportAsync
    }
    class AgvOutgoingCommand {
        <<AgvMotionCommand・AgvEmergencyStopCommand・<br/>AgvAlarmClearCommand・AgvPositionResetCommand・<br/>AgvLowerCarrierCommand・AgvRaiseCarrierCommand>>
        long Number
    }
    class AgvReport {
        <<AgvMotionReceivedReport・AgvMovedReport・AgvRotatedReport・<br/>AgvCarrierLoweredReport・AgvCarrierRaisedReport・<br/>AgvCarrierHeightMeasuredReport・AgvAlarmClearedReport・<br/>AgvPositionResetCompletedReport・AgvErrorReport・AgvBatteryReport>>
    }
    class AgvBatteryReport {
        int Percent
        AgvChargingReport Charging
    }
    class AgvChargingReport {
        <<enum>>
        Charging
        NotCharging
        NotReported
    }

    AgvEndpoints --> AgvMessages
    AgvEndpoints --> AgvEndpointOptions
    AgvEndpoints --> IGatewayAlerts
    AgvEndpoints --> IAgvLink
    AgvMessages ..> AgvOutgoingCommand : JSON にする
    AgvMessages ..> AgvReport : JSON から読む
    AgvReport <|-- AgvBatteryReport
    AgvBatteryReport --> AgvChargingReport
    HostEndpoints --> HostAccessKey
    HostEndpoints --> HostWorkWindow
    HostEndpoints --> HostMessages
    HostEndpoints --> IGatewayAlerts
    HostWorkWindow --> IHostWorkLink
    HttpHostReportSink --> HostMessages
    HostEndpoints --> HostCellWindow
    HostEndpoints --> HostCellEndpoints : /host/cell の下に登録する
    HostCellEndpoints --> HostCellWindow
    HostCellEndpoints --> HostCellMessages
    HostCellEndpoints --> IGatewayAlerts
    HostCellWindow --> IHostCellLink
    HostCellMessages ..> HostMessages : 読み方の部品、AGV の一覧、所在
    HostMessages ..> HostCellMessages : 報告の中の、断るわけの名前
    HostEndpoints --> HostConsumableWindow
    HostEndpoints --> HostConsumableEndpoints : /host/consumables の下に登録する
    HostConsumableEndpoints --> HostConsumableWindow
    HostConsumableEndpoints --> HostConsumableMessages
    HostConsumableWindow --> IHostConsumableLink
    HostConsumableMessages ..> HostMessages : 読み方の部品、置き場所、進み具合
    HttpHostReportSink --> HostConsumableMessages : 入れ物の報告
```

## オブジェクト

AG0001 がコマンド 11 まで受け取っていて、取りに来た GET に、コマンド 12（動作）を返した瞬間です（値は例）。充電残量の通知も届いています。

```mermaid
classDiagram
    direction LR

    class get["GET /agv/AG0001/commands?lastReceived=11"]
    class cmd["12 : AgvMotionCommand"] {
        前進 800mm → P3
        前進 800mm → P4
        回転 → 180
    }
    class json["応答の JSON"] {
        commands = [ number 12, motion … ]
    }
    class post["POST /agv/AG0001/notifications"]
    class rep["届いた知らせ : AgvMovedReport"] {
        Number = 12
        Direction = Forward
        Panel = P3
    }
    class battery["届いた知らせ : AgvBatteryReport"] {
        Percent = 57
        Charging = Charging
    }

    get ..> cmd : 交通整理から取り出す
    cmd ..> json : AgvMessages
    post ..> rep : AgvMessages
    post ..> battery : AgvMessages
```

上位が、W-1 を LD0001 から FR0001 へ運ぶ頼み C-1 を送り、受けたと答えた瞬間と、そのあとの報告です（値は例）。

```mermaid
classDiagram
    direction LR

    class hostPost["POST /host/works/transports（X-FlowHub-Key つき）"]
    class request["C-1 : HostWorkTransportRequest"] {
        Work = W-1
        Destination = 装置 FR0001
        Source = ローダー LD0001（添えた）
        Priority = 順位なし
        NeededBy = 添えていない
    }
    class answer["答えの JSON"] {
        result = accepted
    }
    class report["2 : HostReport"] {
        At = 2026-12-14T09:00:05Z
        Content = C-1 受けた
    }
    class reportJson["POST（上位の URL）"] {
        sequence = 2
        type = transportProgress
        commandId = C-1
        progress = accepted
    }

    hostPost ..> request : HostMessages
    request ..> answer : 上位との連携が答える
    report ..> reportJson : HostMessages
```

インテグレーテッドで上位とつないでいて、上位が、まだ入庫していない W-2 の指定 D-2 を送り、入庫を待って覚えたと答えた瞬間と、W-1 の工程の報告です（値は例）。

```mermaid
classDiagram
    direction LR

    class cellPost["POST /host/cell/designations（X-FlowHub-Key つき）"]
    class designation["D-2 : HostDesignationRequest"] {
        Work = W-2
        Recipe = R1
        Size = 12インチ
        Priority = 順位なし（省いた）
    }
    class cellAnswer["答えの JSON"] {
        result = accepted
        state = awaitingEntry
    }
    class cellReport["8 : HostReport"] {
        At = 2026-12-15T09:03:10Z
        Content = 工程の進み具合（W-1：1番めの工程が AA0001 で始まった）
    }
    class cellReportJson["POST（上位の URL）"] {
        sequence = 8
        type = processStep
        workId = W-1
        step = 1
        device = AA0001
        state = started
    }

    cellPost ..> designation : HostCellMessages
    designation ..> cellAnswer : 上位との連携が答える
    cellReport ..> cellReportJson : HostMessages
```

消耗品のスタンダードで、上位が入れ物 P-1 の搬送を頼み、システムが積んだことを報告した瞬間です（値は例）。

```mermaid
classDiagram
    direction LR
    class conPost["POST /host/consumables/transports（X-FlowHub-Key つき）"]
    class conRequest["C-1 : HostContainerTransportRequest"] {
        入れ物 = P-1
        種類 = BLADE-PLATE
        搬送先 = 装置 AA0001
        搬送元 = ステーション ST0001
    }
    class conReport["5 : HostReport"] {
        HostContainerLocationReport（P-1、ST0001 → agv）
    }
    class conReportJson["POST（上位の URL）"] {
        type = containerLocation
        containerId = P-1
    }
    conPost ..> conRequest : HostConsumableMessages
    conReport ..> conReportJson : HostConsumableMessages
```

## 主な型と入り口

| ファイル | 型 | 受け持ち |
|---|---|---|
| `Agv/AgvEndpoints.cs` | `AgvEndpoints`（`public`） | AGV との通信の HTTP の窓口。入り口は `MapAgvEndpoints`（組み立てが呼ぶ） |
| `Agv/AgvMessages.cs` | `AgvMessages`（`internal`） | JSON と、交通整理の公開の形との読み書き。副作用のない関数だけ |
| `Agv/AgvEndpointOptions.cs` | `AgvEndpointOptions`（`public`） | 窓口の設定 |
| `IGatewayAlerts.cs` | `IGatewayAlerts`（`public`） | 受け付けなかった通信を知らせる口。実装は FlowHub.Api の `GatewayAlerts` |
| `HostSystem/HostEndpoints.cs` | `HostEndpoints`・`HostWorkWindow`（`public`） | 上位からの HTTP の窓口。入り口は `MapHostEndpoints`（組み立てが呼ぶ。搬送の頼みの窓口とセルとしての窓口を、渡す形で受け取る）。キーの確かめ（`/host` の下のすべて）、搬送の頼みの窓口の口、セルとしての窓口の口の登録（`/host/cell`）。`HostWorkWindow` は、搬送の頼みの窓口を渡す形（連携していなければ `NotLinked`） |
| `HostSystem/HostCellEndpoints.cs` | `HostCellWindow`（`public`）・`HostCellEndpoints`（`internal`） | セルとしての窓口の HTTP の口（`MapCellEndpoints`。`MapHostEndpoints` が `/host/cell` の下に登録する）。`HostCellWindow` は、セルとしての窓口を渡す形（上位とつなぐインテグレーテッドでなければ `NotLinked`） |
| `HostSystem/HostCellMessages.cs` | `HostCellMessages`・`HostPriorityChange`（`internal`） | セルとしての窓口の JSON と、上位との連携の公開の形との読み書き（指定、取り消し、優先度の変更、答え、結果、問い合わせの答え、断るわけの名前）。名前（ワークの ID、レシピ、サイズ）が 100 文字を超えたら、読めない頼み。副作用のない関数だけ |
| `HostSystem/HostConsumableEndpoints.cs` | `HostConsumableWindow`（`public`）・`HostConsumableEndpoints`（`internal`） | 消耗品のスタンダードの HTTP の口（`MapConsumableEndpoints`。`MapHostEndpoints` が `/host/consumables` の下に登録する）。`HostConsumableWindow` は、消耗品の窓口を渡す形（消耗品がインテグレーテッドなら `NotLinked`） |
| `HostSystem/HostConsumableMessages.cs` | `HostConsumableMessages`（`internal`） | 入れ物の頼み（`containerId`、`kind`、ステーションか装置の置き場所）、答え（断るわけの2つを入れ物の言葉に読み替える）、外へ出た知らせ、問い合わせの答え、入れ物の報告（`transportProgress`・`containerLocation`・`idMismatch` に入れ物の ID を添える）の読み書き。副作用のない関数だけ |
| `HostSystem/HostAccessKey.cs` | `HostAccessKey`（`public`） | 窓口を守るキー。時間が一定の比較（`CryptographicOperations.FixedTimeEquals`。長さをそろえるため、ハッシュ同士を比べる）。文字に直しても中身を出さない |
| `HostSystem/HostMessages.cs` | `HostMessages`（`internal`） | JSON と、上位との連携の公開の形との読み書き。外から来た値を、値の型に変換して確かめる。副作用のない関数だけ。報告の JSON（`Report`）は、セルとしての報告の種類も書く |
| `HostSystem/HttpHostReportSink.cs` | `HttpHostReportSink`（`public`） | 上位へ報告を送るポート（`IHostReportSink`）の本物。報告と確かめを、上位の URL へ POST する |

窓口ごとの動きです（URL と JSON の形は [agv-protocol.md](../../docs/agv-protocol.md)）。

- **コマンドを取りに来る**（`GET /agv/{id}/commands?lastReceived=…`）
  - `lastReceived` がないか、読めないか、-1 より小さければ 400 です。
  - 交通整理に、通信があったと知らせます（`ContactAsync`。知らない AGV は、種類の決まっていない AGV として登録されます）。
  - 種類の決まっていない AGV には、待つ時間のあとに、空の並びを返します。
  - 渡すコマンドがあれば、すぐに返します。なければ、次の変化（`NextChangeAsync`）か、待つ時間が過ぎるまで待ちます。取り逃しのないよう、取り出す前に、次の変化を待つ準備をします。
- **位置を問い合わせる**（`GET /agv/{id}/position`）：最後に把握していた位置を返します。わからないとき、種類の決まっていない AGV のときは 204 です。
- **通知を送る**（`POST /agv/{id}/notifications`）
  - 送り主を確かめます（`Sender`）。知らない AGV は 404（登録しません）、種類の決まっていない AGV は 204（受けて無視）です。
  - 読めない通知（JSON でない、知らない種類、項目が足りない、範囲の外。`moved` のパネルが空白だけ、`carrierHeightMeasured` の高さが 0 以下も）は、`IGatewayAlerts` で知らせて 400 です。
  - 読めた通知は、交通整理に渡して 204 です（交通整理が無視しても 204）。

JSON の言葉と、交通整理の形の対応は、`AgvMessages` の中にだけあります。

- コマンドの `type`：`motion`・`emergencyStop`・`alarmClear`・`positionReset`・`lowerCarrier`・`raiseCarrier`
- 動作の `action`：`forward`・`backward`・`rotate`・`rotate_free`・`forward_special`・`backward_special`・`rotate_special`
- 通知の `type`：`motionReceived`・`moved`・`rotated`・`carrierLowered`・`carrierRaised`・`carrierHeightMeasured`・`alarmCleared`・`positionResetCompleted`・`error`・`battery`
- エラーの `kind`：`crossMissed`・`crossFalselyDetected`・`bumperPressed`・`communicationLost`・`batteryDepleted`・`motorDriverError`・`hardwareError`・`serverRequestedStop`

`clients/FlowHub.Client` の DTO を取り込むときは、`AgvMessages` を DTO の読み書きに置き換えます。コンテキストは、通信の形を知りません。

上位システムとの窓口ごとの動きです（URL と JSON の形、断るわけの一覧は [host-protocol.md](../../docs/host-protocol.md)）。

- **どの頼みも**：ヘッダー `X-FlowHub-Key` のキーを確かめます。合わなければ（ヘッダーがない、キーを設定していない、も）、中身を読まずに 401 で断り、`IGatewayAlerts.HostKeyRejectedAsync` で知らせます（送ってきたキーは渡しません）。そのあと、頼まれた役割の窓口があるかを確かめます：搬送の頼みの窓口（`/host/works/…`・`/host/agvs`・`/host/status`）は、ワークの搬送が上位と連携していなければ（インテグレーテッド。上位とつなぐ設定でも）、セルとしての窓口（`/host/cell/…`）は、上位とつなぐインテグレーテッドでなければ（スタンダード・コネクテッド、上位とつながないインテグレーテッド）、409 と `{ "result": "refused", "reason": "notLinked" }` で断ります。
- **搬送を頼む**（`POST /host/works/transports`）：JSON を `HostWorkTransportRequest` に写して、`IHostWorkLink.RequestTransportAsync` へ渡し、答え（受けた・待っているわけ、断ったわけ）を 200 で返します。
- **取りやめを頼む**（`POST /host/works/cancellations`）、**物が外へ出たと知らせる**（`POST /host/works/removals`）：コマンド ID・ワークの ID を読んで渡し、結果を 200 で返します。
- **問い合わせる**（`GET /host/works/transports`・`/host/works/locations`・`/host/agvs`・`/host/status`）：窓口の答えを JSON にして返します。
- **読めない頼み**（JSON でない、項目が足りない、値の型や範囲が違う、時差のない時刻、値の型の確かめを通らない値）は、渡さずに 400 と `{ "result": "refused", "reason": "unreadable" }` で断り、`IGatewayAlerts.UnreadableHostRequestAsync` で知らせます。
- **セルとしての窓口**（`/host/cell/…`。`HostCellEndpoints`。URL と JSON の形は [host-protocol.md](../../docs/host-protocol.md) の「セルとしての窓口」）
  - **入庫の指定**（`POST /host/cell/designations`）：JSON を `HostDesignationRequest` に写して（優先度を省いたら、順位なし）、`IHostCellLink.DesignateAsync` へ渡し、答え（受けた：`designated` か `awaitingEntry`、断ったわけ）を 200 で返します。
  - **指定の取り消し**（`POST /host/cell/designations/cancellations`）、**優先度の変更**（`POST /host/cell/works/priority`）：ワークの ID（と優先度）を読んで渡し、結果を 200 で返します。
  - **運転のスタートと停止**（`POST /host/cell/operation/start`・`operation/stop`）：中身のない頼みです（中身は読みません）。スタートの結果（`accepted`、人が画面で止めた `stoppedOnScreen`、マップの3つ）と、停止の `accepted` を 200 で返します。
  - **問い合わせる**（`GET /host/cell/works`・`devices`・`agvs`・`status`）：ワークの一覧（入庫の前に覚えた指定 `pendingDesignations` も）、装置の様子、AGV の一覧（搬送の頼みの窓口と同じ形）、全体の状態（停止なら、だれが止めたか `stoppedBy`：`screen` か `host`）を返します。
  - 読めない頼み（400、`unreadable`）と、知らせ方は、搬送の頼みの窓口と同じです（`HostEndpoints.ReceiveAsync` を使う）。
- **報告の種類**（`HostMessages.Report` の `type`）：搬送の頼みの窓口の報告（搬送の進み具合、所在の変化、ID の照合の結果、警報、全体の状態）に、セルとしての報告を足しました（2026-12-15）：`workEntered`（入庫した）、`workDesignated`（指定を受けた）、`designationRefused`（指定を断った）、`processStep`（工程の進み具合）、`workReadyToExit`（出庫できる）、`workTakenOut`（取り出された）、`cellTransport`（セルの中の搬送の様子）。警報の種類にも、`workNeedsCheck`（ワークが要確認になった）と `workLost`（ワークが所在不明になった）を足しました。項目の一覧は host-protocol.md です。
- **消耗品のスタンダードの窓口**（`/host/consumables/…`。`HostConsumableEndpoints`。2026-12-16。形は [host-protocol.md](../../docs/host-protocol.md) の「消耗品の入れ物の搬送（消耗品のスタンダード）」）：ワークの搬送の頼みの窓口と同じ並び（`transports`・`cancellations`・`removals`・`locations`）で、JSON を `HostContainerTransportRequest` などに写して `IHostConsumableLink` へ渡します。消耗品の搬送が上位と連携していなければ、409 と `notLinked` です。報告の JSON は、`HostMessages.Report` が入れ物の報告を `HostConsumableMessages.TryWriteReport` に任せます。
- **装置・ステーションとの受け渡しの形**：入れ物の ID を添えた許可と、ID を添えた完了の、本物の通信の形はありません（受け渡しの相手との通信は、今は仮の装置・仮のステーションだけ。Gateway には、まだ装置・ステーションの窓口がない）。
- **報告と確かめ**（`HttpHostReportSink`）：`HostReport` を、連番（`sequence`）と時刻（`at`）つきの JSON にして、上位の URL へ POST します。確かめは `{ "type": "check", "at": … }`（連番なし）です。成功の状態コード（2xx）でなければ `HttpRequestException`、待つ時間のうちに返事がなければ `TimeoutException` にします（どちらも「届かなかった」）。窓口のキーは、上位へ送りません。

## 設定（appsettings の項目）

設定は、組み立て（FlowHub.Api の `FlowHubSettings`）が読んで渡します。

| 項目 | 中身 | 既定 |
|---|---|---|
| `Traffic:AgvEndpoints:CommandWait` | コマンドを取りに来た GET に、渡すコマンドがないときに待つ時間 | 25秒 |
| `HostLink:ApiKey` | 上位からの窓口を守るキー（上位は、ヘッダー `X-FlowHub-Key` に付ける）。ワークか消耗品の搬送が上位と連携しているとき（スタンダード・コネクテッド）と、インテグレーテッドで上位とつなぐとき（`HostLink:WorkHost=Linked`）に、なければ起動を止める（仮の上位を使うときを除く）。なければ、窓口はすべて 401 | なし |
| `HostLink:HostUrl` | 報告と確かめを送る先の、上位の URL（http か https の、絶対の URL）。ワークか消耗品の搬送が上位と連携しているとき（スタンダード・コネクテッド）と、インテグレーテッドで上位とつなぐときに、ないか読めなければ起動を止める（仮の上位を使うときを除く） | なし |
| `HostLink:WorkHost` | ワークのインテグレーテッドで、上位とつなぐか（`None` か `Linked`）。`Linked` のときだけ、組み立てが、セルとしての窓口を渡す（`HostCellWindow.LinkedTo`）。読むのは組み立て（[FlowHub.Api](../FlowHub.Api/README.md)） | `None` |
| `External:CallTimeout` | 上位の返事を待つ時間（外部との通信の決まりと同じ） | 10秒 |

## テスト

テストは `tests/FlowHub.Gateway.Tests` にあります（`AgvEndpointsTests.cs`、`AgvEndpointsWithTrafficTests.cs`、`HostEndpointsTests.cs`、`HostCellEndpointsTests.cs`、`HostConsumableEndpointsTests.cs`、`HttpHostReportSinkTests.cs`）。

```
dotnet test --project tests/FlowHub.Gateway.Tests
```

- 本物の HTTP サーバーを立て、本物の交通整理（`TrafficService`）につないで、AGV の代わりに HTTP で呼びます。コマンドの JSON の形、通知で交通整理の状態が変わること、読めない通知が 400 になって知らせることを確かめます。
- 待つ時間は、テストのために短くしています（300ミリ秒）。
- 上位からの窓口（`HostEndpointsTests.cs`）は、本物の HTTP サーバーを立て、上位との連携の窓口の代わり（`FakeHostWorkLink`）につないで、上位の代わりに HTTP で呼びます。頼みが公開の形に写ること、答えと断るわけの名前、取りやめの5つの結果、問い合わせの JSON、読めない頼みが 400 になって知らせること、キーが合わなければ 401 になること、連携していなければ 409 になることを確かめます。
- セルとしての窓口（`HostCellEndpointsTests.cs`）は、同じ HTTP サーバー（`HostEndpointHost.cs`）に、セルとしての窓口の代わりをつないで呼びます。指定が公開の形に写ること（優先度を省いたら順位なし）、答えと断るわけの名前、読めない指定・取り消し・優先度の変更が 400 になって知らせること、取り消し・優先度の変更・スタートの結果の名前、停止、問い合わせの JSON（ワークの一覧と入庫の前に覚えた指定、ワークの様子の名前、装置の様子、全体の状態）、窓口を役割ごとに分けたこと（上位とつなぐインテグレーテッドでは搬送の頼みの窓口が、スタンダードとコネクテッドではセルとしての窓口が、409 の `notLinked`）、キーが合わなければ 401 になることを確かめます。
- 報告を送る側（`HttpHostReportSinkTests.cs`）は、上位の代わりのローカルのサーバーへ送って、報告の JSON の形（セルとしての報告の種類も）、確かめ、成功でない状態コード・つながらない・返事がないときに例外になることを確かめます。
- 読めない通知・読めない頼み・キーが合わない頼みを、ログと画面のメッセージにするところ（`GatewayAlerts`）のテストは、`tests/FlowHub.Api.Tests/GatewayAlertsTests.cs` にあります。
