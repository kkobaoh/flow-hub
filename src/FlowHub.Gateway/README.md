# 外部との窓口（FlowHub.Gateway）

外部の機械（AGV、将来は装置とステーション）との通信の窓口です（コンテキストではありません）。通信の形（JSON）を、コンテキストの公開の形（交通整理の `AgvReport`、`AgvOutgoingCommand` など）に写して渡します。2026-12-09 時点のコードから描いています。

- プロジェクト：`FlowHub.Gateway`
- DB：持ちません。
- 今の窓口は、AGV だけです（[agv-protocol.md](../../docs/agv-protocol.md)）。装置・ステーション・上位システムとの通信は、仕様が決まるまでシミュレーターが代わりをしています（[open-issues.md](../../docs/open-issues.md) の「外部機器とのやり取りの方式」）。
- 配る DLL（`clients/FlowHub.Client`。DTO を持つ）は、置き場（`clients/`）だけを用意していて、まだ取り込んでいません。今は、AGV の JSON を `AgvMessages` で読み書きしています。
- 全体の中での位置づけ（だれが Gateway を参照するか）は、[AGENTS.md](../../AGENTS.md) の「プロジェクトの構成」にあります。

## システム構成

```mermaid
flowchart LR
    AGV["AGV（現場）"]

    subgraph gateway["FlowHub.Gateway"]
        Endpoints["AgvEndpoints<br/>GET /agv/{id}/commands（ロングポーリング）<br/>GET /agv/{id}/position<br/>POST /agv/{id}/notifications"]
        Messages["AgvMessages<br/>（JSON ⇔ AgvReport・AgvOutgoingCommand）"]
        Options["AgvEndpointOptions<br/>（コマンドを待つ時間。既定 25秒）"]
        Alerts["IGatewayAlerts<br/>（受け付けなかった通信を知らせる口）"]
    end

    Traffic["FlowHub.Traffic.Contracts<br/>IAgvLink"]
    Api["FlowHub.Api<br/>（窓口を開く、GatewayAlerts でログと画面に知らせる）"]
    Clock["TimeProvider"]
    Others["FlowHub.Map.Contracts（PanelId・Heading）<br/>FlowHub.Consumables / Dispatching の Contracts<br/>（装置・ステーションの窓口のため。今は使っていない）"]

    AGV <-->|"HTTP"| Endpoints
    Endpoints --> Messages
    Endpoints --> Options
    Endpoints --> Clock
    Endpoints -->|"取り出す、知らせる、位置を聞く"| Traffic
    Endpoints --> Alerts
    Api --> Endpoints
    Api -.実装.-> Alerts
    gateway --> Others
```

- 参照するのは組み立て（FlowHub.Api）だけです。Gateway は画面のメッセージ（Notifications）を参照せず、受け付けなかった通信は `IGatewayAlerts` で組み立てに知らせます。
- Gateway は、相手の Contracts だけを参照します。交通整理の本物（`AgvLink`）は、組み立てが作って渡します。
- 待つ時間は `TimeProvider` で測ります。

## ユースケース

```mermaid
flowchart LR
    AGVA["AGV"]

    subgraph gateway["FlowHub.Gateway"]
        U1(["コマンドを取りに来る<br/>（前回受け取った番号つき。<br/>渡すものができるまで待つ）"])
        U2(["位置を問い合わせる"])
        U3(["通知を送る（受信、動作の完了、<br/>キャリア、アラームクリア、位置リセット、<br/>エラー、充電残量と充電しているか）"])
        U4(["初めて通信してきた AGV を、<br/>種類の決まっていない AGV として登録する"])
        U5(["読めない通知を受け付けず、知らせる"])
        U6(["種類の決まっていない AGV には、<br/>コマンドを渡さず、通知は受けて無視する"])
        U7(["知らない AGV の通知を断る"])
    end

    AGVA --> U1
    AGVA --> U2
    AGVA --> U3
    U1 -.extend.-> U4
    U2 -.extend.-> U4
    U1 -.extend.-> U6
    U3 -.extend.-> U5
    U3 -.extend.-> U6
    U3 -.extend.-> U7
```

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

## 主な型と入り口

| ファイル | 型 | 受け持ち |
|---|---|---|
| `Agv/AgvEndpoints.cs` | `AgvEndpoints`（`public`） | AGV との通信の HTTP の窓口。入り口は `MapAgvEndpoints`（組み立てが呼ぶ） |
| `Agv/AgvMessages.cs` | `AgvMessages`（`internal`） | JSON と、交通整理の公開の形との読み書き。副作用のない関数だけ |
| `Agv/AgvEndpointOptions.cs` | `AgvEndpointOptions`（`public`） | 窓口の設定 |
| `IGatewayAlerts.cs` | `IGatewayAlerts`（`public`） | 受け付けなかった通信を知らせる口。実装は FlowHub.Api の `GatewayAlerts` |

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

## 設定（appsettings の項目）

設定は、組み立て（FlowHub.Api の `FlowHubSettings`）が読んで渡します。

| 項目 | 中身 | 既定 |
|---|---|---|
| `Traffic:AgvEndpoints:CommandWait` | コマンドを取りに来た GET に、渡すコマンドがないときに待つ時間 | 25秒 |

## テスト

テストは `tests/FlowHub.Gateway.Tests` にあります（`AgvEndpointsTests.cs`）。

```
dotnet test --project tests/FlowHub.Gateway.Tests
```

- 本物の HTTP サーバーを立て、本物の交通整理（`TrafficService`）につないで、AGV の代わりに HTTP で呼びます。コマンドの JSON の形、通知で交通整理の状態が変わること、読めない通知が 400 になって知らせることを確かめます。
- 待つ時間は、テストのために短くしています（300ミリ秒）。
- 読めない通知を画面のメッセージにするところ（`GatewayAlerts`）のテストは、`tests/FlowHub.Api.Tests/GatewayAlertsTests.cs` にあります。
