# 外部との窓口（FlowHub.Gateway）

外部の機械（AGV、将来は装置とステーション）との通信の窓口です（コンテキストではありません）。通信の形（JSON）を、コンテキストの公開の形（交通整理の `AgvReport`、`AgvOutgoingCommand` など）に写して渡します。2026-12-06 時点のコードから描いています。

- プロジェクト：`FlowHub.Gateway`
- DB：持ちません。
- 今の窓口は、AGV だけです（[agv-protocol.md](../../docs/agv-protocol.md)）。装置・ステーション・上位システムとの通信は、仕様が決まるまでシミュレーターが代わりをしています（未決事項「外部機器とのやり取りの方式」）。
- 配る DLL（`clients/FlowHub.Client`。DTO を持つ）は、置き場（`clients/`）だけを用意していて、まだ取り込んでいません。今は、AGV の JSON を `AgvMessages` で読み書きしています。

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
    Others["FlowHub.Map / Consumables / Dispatching の Contracts<br/>（装置・ステーションの窓口のため）"]

    AGV <-->|"HTTP"| Endpoints
    Endpoints --> Messages
    Endpoints --> Options
    Endpoints -->|"取り出す、知らせる、位置を聞く"| Traffic
    Endpoints --> Alerts
    Api --> Endpoints
    Api -.実装.-> Alerts
    gateway --> Others
```

- 参照するのは組み立て（FlowHub.Api）だけです。Gateway は画面のメッセージ（Notifications）を参照せず、受け付けなかった通信は `IGatewayAlerts` で組み立てに知らせます。

## ユースケース

```mermaid
flowchart LR
    AGVA["AGV"]

    subgraph gateway["FlowHub.Gateway"]
        U1(["コマンドを取りに来る<br/>（前回受け取った番号つき。<br/>渡すものができるまで待つ）"])
        U2(["位置を問い合わせる"])
        U3(["通知を送る（受信、動作の完了、<br/>キャリア、アラームクリア、位置リセット、<br/>エラー、充電残量）"])
        U4(["初めて通信してきた AGV を、<br/>種類の決まっていない AGV として登録する"])
        U5(["読めない通知を受け付けず、知らせる"])
    end

    AGVA --> U1
    AGVA --> U2
    AGVA --> U3
    U1 -.extend.-> U4
    U3 -.extend.-> U5
```

## ドメインモデル

```mermaid
classDiagram
    class AgvEndpoints {
        <<HTTP の窓口>>
    }
    class AgvMessages {
        <<JSON の読み書き>>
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
        TakeCommandsAsync
        PositionAsync
        ReportAsync
        NextChangeAsync
    }
    class AgvOutgoingCommand {
        <<AgvMotionCommand・AgvEmergencyStopCommand・<br/>AgvAlarmClearCommand・AgvPositionResetCommand・<br/>AgvLowerCarrierCommand・AgvRaiseCarrierCommand>>
        long Number
    }
    class AgvReport {
        <<AgvMovedReport・AgvRotatedReport・AgvErrorReport・<br/>AgvBatteryReport など>>
    }

    AgvEndpoints --> AgvMessages
    AgvEndpoints --> AgvEndpointOptions
    AgvEndpoints --> IGatewayAlerts
    AgvEndpoints --> IAgvLink
    AgvMessages ..> AgvOutgoingCommand : JSON にする
    AgvMessages ..> AgvReport : JSON から読む
```

## オブジェクト

AG0001 がコマンド 11 まで受け取っていて、取りに来た GET に、コマンド 12（動作）を返した瞬間です（値は例）。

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

    get ..> cmd : 交通整理から取り出す
    cmd ..> json : AgvMessages
    post ..> rep : AgvMessages
```
