# AGV のシミュレーター（FlowHub.AgvSimulator）

本物の AGV の代わりに、別のプロセスで、本物と同じく HTTP でシステムにつなぐ開発の道具です（コンテキストではありません）。コマンドを取りに行き、動作ごとに、かかる時間のあとで完了を知らせます。走った距離で充電残量を減らし、充電ピンのあるパネルに停車している間は増やします。2026-12-09 時点のコードから描いています。

- プロジェクト：`FlowHub.AgvSimulator`（`tools/`。実行できる形）
- DB：持ちません。
- `src/` のプロジェクトは参照しません。知っているのは通信の仕様（[agv-protocol.md](../../docs/agv-protocol.md)）だけです（アーキテクチャテストで守らせます）。
- AGV の動き（`SimulatedAgv`）は、構成を比べるシミュレーション（[FlowHub.LayoutSimulator](../FlowHub.LayoutSimulator/README.md)）も、HTTP を通さずに使います。
- 使い方（引数、設定の項目と既定値、動きの決まり）は、下の「使い方」にあります。

## システム構成

```mermaid
flowchart LR
    Dev["開発者<br/>（引数、設定ファイル、Ctrl+C）"]
    Console["コンソール<br/>（受け取ったコマンドと、送った通知のログ）"]

    subgraph tool["FlowHub.AgvSimulator（AGV 1台につき AgvRunner 1つ）"]
        Program["Program<br/>（入り口。台数ぶんの AgvRunner を並べて動かす）"]
        CommandLine["CommandLine<br/>（引数と設定ファイルを読む）"]
        Options["AgvSimulatorOptions<br/>（つなぐ先、AGV、速さ、充電）"]
        Runner["AgvRunner<br/>（取りに行く、時刻を進める、送る、の3つを並べる）"]
        Agv["SimulatedAgv<br/>（1台の動き。通信も待ちもしない）"]
        Server["IAgvServer ／ HttpAgvServer<br/>（HTTP のやり取りと、時間切れ）"]
        Wire["AgvWire<br/>（JSON の読み書き）"]
    end

    System["システム<br/>（FlowHub.Api の /agv/…）"]
    Clock["TimeProvider"]
    Layout["FlowHub.LayoutSimulator<br/>（SimulatedAgv を、HTTP を通さずに使う）"]

    Program --> Clock
    Dev --> Program
    Program --> CommandLine
    CommandLine --> Options
    Program --> Runner
    Runner --> Agv
    Runner --> Server
    Runner --> Clock
    Runner -->|"ログ"| Console
    Server --> Wire
    Server -->|"GET commands、GET position、<br/>POST notifications"| System
    Layout -.使う.-> Agv
```

- `SimulatedAgv` は、時刻を引数で受け取り、出す通知を返すだけです。通信と待ちは `AgvRunner` が受け持ちます。
- `AgvRunner` は、通信を `IAgvServer`、時刻を `TimeProvider` で受け取るので、テストでは、仮のサーバーと手で進める時刻に差し替えます。
- JSON の形を知っているのは `AgvWire` だけです。サーバー側の JSON の読み書き（`src/FlowHub.Gateway` の `AgvMessages`）とは、別に持っています（`src/` を参照しないため）。通信の仕様を変えたら、両方を直します。

## ユースケース

```mermaid
flowchart LR
    Dev["開発者"]
    System["システム"]
    Layout["構成を比べる<br/>シミュレーション"]

    subgraph tool["FlowHub.AgvSimulator"]
        U1(["つなぐ先と、動かす AGV を決めて起動する<br/>（引数か設定ファイル）"])
        U2(["起動したら、システムが把握していた位置を聞き、<br/>今の充電残量を知らせる"])
        U3(["コマンドを取りに行く<br/>（lastReceived は -1 から）"])
        U4(["動作コマンドを受けたらすぐ受信を知らせ、<br/>動作ごとに、かかる時間のあとで完了を知らせる"])
        U5(["緊急停止でその場に止まり、アラームにしてエラーを知らせる<br/>（アラームクリアで続きを再開する）"])
        U6(["位置リセット、アラームクリア、<br/>キャリアの上げ下げを終えて知らせる"])
        U7(["充電残量を、走った距離で減らし、充電ピンの<br/>パネルで増やす。なくなったら充電切れで止まる"])
        U8(["つながらない・時間切れなら、1秒待ってやり直す<br/>（通知は同じものを、順番のまま送り直す）"])
        U9(["受け取ったコマンドと、送った通知を<br/>ログに出す"])
        U10(["1台の動きだけを、時刻を渡して動かす<br/>（HTTP を通さない）"])
    end

    Dev --> U1
    Dev --> U9
    U1 -.include.-> U2
    System --> U3
    U3 -.include.-> U4
    U3 -.include.-> U5
    U3 -.include.-> U6
    U4 -.extend.-> U7
    U3 -.extend.-> U8
    Layout --> U10
```

- 位置がわからなければ、本物と同じく、画面で位置リセットするのを待ちます。
- アラームの間に受けた動作とキャリアのコマンドは、ログに残し、アラームクリアのあとに動かします。
- 時間のばらつきや、緊急停止・充電切れ以外のエラーは、まだ起こしません。

## ドメインモデル

```mermaid
classDiagram
    class AgvRunner {
        <<1台を動かす>>
        RunAsync
        取りに行く PollAsync
        時刻を進める TickAsync
        送る SendAsync
        送る順の入れ物（outbox）
    }
    class SimulatedAgv {
        <<1台の動き。通信も待ちもしない>>
        string? Panel
        int? Heading
        int Battery
        bool Alarm
        DateTimeOffset? NextDue
        Receive（コマンド、今の時刻）
        Advance（今の時刻）
        RestorePosition
        BatteryNotification
        TakeWarnings
    }
    class AgvSimulatorOptions {
        Uri Server
        string の並び Agvs
        string の並び ChargePanels
        double SpeedMmPerSecond
        double RotateSecondsPer90Degrees
        double CarrierSeconds
        int MeasuredHeightMm
        int InitialBatteryPercent
        int DrainMmPerPercent
        double ChargeSecondsPerPercent
        Validate
    }
    class IAgvServer {
        <<interface>>
        GetCommandsAsync
        GetPositionAsync
        NotifyAsync
    }
    class HttpAgvServer {
        Timeouts（取りに行く 40秒、ほか 10秒）
    }
    class AgvWire {
        <<JSON の読み書き>>
        ReadCommands
        ReadPosition
        Write
    }
    class CommandBatch {
        読めたコマンド
        long? LastNumber
        読めなかったわけ
    }
    class AgvCommand {
        <<コマンド。6種類>>
        long Number
    }
    class MotionCommand {
        動作の並び Steps
    }
    class MotionStep {
        <<MoveStep か RotateStep>>
    }
    class AgvNotification {
        <<通知。JSON にそのまま書く形>>
        string Type
        long? Number
        string? Direction
        string? Panel
        int? Heading
        int? HeightMm
        string? Kind
        int? Percent
        bool? Charging
    }
    class AgvPosition {
        string Panel
        int Heading
    }
    class NotifyResult {
        <<enum>>
        Accepted
        Rejected
    }

    AgvRunner --> SimulatedAgv
    AgvRunner --> IAgvServer
    AgvRunner --> AgvSimulatorOptions
    SimulatedAgv --> AgvSimulatorOptions
    HttpAgvServer ..|> IAgvServer
    HttpAgvServer ..> AgvWire
    IAgvServer ..> CommandBatch
    IAgvServer ..> AgvPosition
    IAgvServer ..> NotifyResult
    CommandBatch "1" *-- "*" AgvCommand
    AgvCommand <|-- MotionCommand
    MotionCommand "1" *-- "*" MotionStep
    SimulatedAgv ..> AgvCommand : 受け取る
    SimulatedAgv ..> AgvNotification : 返す
```

- コマンドは、`MotionCommand`、`EmergencyStopCommand`、`AlarmClearCommand`、`PositionResetCommand`、`LowerCarrierCommand`、`RaiseCarrierCommand` の6種類です。
- 動作は、前進・後退（`MoveStep`。特殊な前進・後退も同じ）と、回転（`RotateStep`。角度を指定した回転、特殊な回転も同じ）です。
- 通知は、種類ごとの作る関数（`AgvNotification.Moved` など）で作ります。使わない項目は null で、JSON には出しません。

## オブジェクト

AG0001 が A にいて、コマンド 12（B へ前進、90度へ回転）を受け取り、前進を終えて `moved` を送るところです（値は例。800mm を 500mm/秒で走るので 1.6秒）。

```mermaid
classDiagram
    direction LR

    class runner["AG0001 : AgvRunner"] {
        lastReceived = 12
    }
    class agv["動き : SimulatedAgv"] {
        Panel = B
        Heading = 0
        Battery = 87
        Alarm = false
        NextDue = 10:00:03.6
    }
    class opt["設定 : AgvSimulatorOptions"] {
        Server = localhost の 5020 番
        SpeedMmPerSecond = 500
        RotateSecondsPer90Degrees = 2
        ChargePanels = SB2
    }
    class cmd["12 : MotionCommand"]
    class s1["1 : MoveStep"] {
        前進 800mm → B（終えた）
    }
    class s2["2 : RotateStep"] {
        90度へ（2秒。今ここ）
    }
    class n1["送った : AgvNotification"] {
        Type = motionReceived
        Number = 12
    }
    class n2["送るところ : AgvNotification"] {
        Type = moved
        Number = 12
        Direction = forward
        Panel = B
    }

    runner --> agv
    runner --> opt
    cmd *-- s1
    cmd *-- s2
    agv ..> cmd : 受け取った
    runner ..> n1 : POST notifications
    runner ..> n2 : POST notifications
```

## 使い方

本物の AGV のかわりに、**別のプロセス** で、本物と同じく HTTP でシステムにつなぎます（[agv-protocol.md](../../docs/agv-protocol.md)）。`src/` のプロジェクトは参照しません（通信の仕様だけを知る。アーキテクチャテストで守らせる）。

```powershell
dotnet run --project tools/FlowHub.AgvSimulator -- --server http://localhost:5020 --agvs AG0001,AG0002 --charge-panels SB2
dotnet run --project tools/FlowHub.AgvSimulator -- --config agv-sim.json   # 細かい設定はファイルで（項目は下の表の名前）
```

- 起動したら、システムが把握していた位置を聞き（わかれば、そこから始める）、今の充電残量を知らせ、コマンドを `lastReceived=-1` から取りに行きます（再起動と同じ）。位置がわからなければ、本物と同じく、**画面で位置リセットするのを待ちます**。
- 受け取ったコマンドと、送った通知を、ログ（コンソール）に出します。止めるときは Ctrl+C です。

| 設定（JSON の名前） | 中身 | 既定値 |
|---|---|---|
| `server`（`--server`） | つなぐシステムの URL | `http://localhost:5020` |
| `agvs`（`--agvs`） | 動かす AGV のシリアルナンバー | `AG0001` |
| `chargePanels`（`--charge-panels`） | 充電ピンのあるパネルの ID（シミュレーターはマップを知らないので渡す） | なし |
| `speedMmPerSecond` | 走る速さ。前進・後退にかかる時間は、距離をこれで割る | 500 |
| `rotateSecondsPer90Degrees` | 90度の回転にかかる秒数（近いほうに回った角度に比例） | 2 |
| `carrierSeconds` | キャリアを上げる、下げるのにかかる秒数 | 3 |
| `measuredHeightMm` | 高さのないキャリアを下げるコマンドで、測ったことにする高さ | 100 |
| `initialBatteryPercent` | 起動したときの充電残量 | 100 |
| `drainMmPerPercent` | 充電残量が 1% 減るまでに走る距離（mm） | 10000（10m） |
| `chargeSecondsPerPercent` | 充電ピンのあるパネルに停車している間、1% 増えるまでの秒数 | 10 |

- 動作コマンドは、受け取ったらすぐ受信を知らせ、動作ごとに、かかる時間のあとで完了を知らせます。次の動作は、前の動作を終えた時刻から始めます。
- 緊急停止は、その場で止まり、アラームにしてエラー（`serverRequestedStop`）を知らせます。残りの動作は持ったままで、アラームクリアを受けたら、止まった地点から続きを再開します（docs/domain/traffic.md「緊急停止」）。アラームの間に受けた動作とキャリアのコマンドも、ログに残して持っておき、アラームクリアのあとに動かします。位置リセットを受けたら、残りの動作を捨て、アラームも解きます。
- 充電残量が 0% になったら、充電切れのエラー（`batteryDepleted`）を知らせて止まります（アラームになる。アラームクリアで、続きを再開する）。
- 位置リセットを終えたら、今の充電残量も知らせます（登録されたばかりの AGV の残量を、システムが知るため）。
- どの通知にも、通知の連番（`sequence`）を添えます（2026-12-16）。1 から、出した順に1つずつ増やし、送り直すときは同じ連番で送ります（`AgvRunner.SendAsync` が付け、`IAgvServer.NotifyAsync` に渡す）。起動するたびに 1 から数えます（コマンドも `lastReceived=-1` から取りに行くので、システムは再起動したとわかる）。
- 充電残量の通知には、充電しているか（`charging`）を添えます。充電ピンのあるパネルに停車していて満充電でなければ、充電しています。残量が変わったときのほか、充電しているかが変わったとき（停車した、動き始めた、満充電になった）にも知らせます。
- つながらない・時間切れなら、1秒待ってやり直します。通知は出した順に送り、送れなかった通知は同じものを送り直します（順番を崩さない）。読めない・登録されていないと断られた通知は、ログに残して送り直しません。
- 応答の JSON が壊れていたとき（と、思わぬ失敗をしたとき）は、わけをログに出して、**その AGV だけ** 止めます。ほかの AGV は動き続けます。どの AGV も止まったら、終わりの値 1 で終わります（2026-12-23）。
- 時間のばらつきや、緊急停止・充電切れ以外のエラー（バンパー、十字の検出漏れなど）は、まだ起こしません。

## くわしい説明

### 主なクラスの責務

| クラス | 責務 |
|---|---|
| `Program` | 入り口。引数を読み、AGV ごとに `AgvRunner` を作って並べて動かします。Ctrl+C を、止める合図にします。ログの時刻も、AGV の動きと同じ `TimeProvider` から読みます。 |
| `CommandLine` | 引数を読みます。`--config` の設定ファイルを読んでから、ほかの引数で上書きし、値を確かめます。ファイルを読む関数は外から渡します（テストでファイルを使わないため）。 |
| `AgvSimulatorOptions` | 設定と既定値。`Validate` で範囲を確かめます。 |
| `AgvRunner` | 1台を動かします。コマンドを取りに行く、時刻を進めて動作を終える、通知を送る、の3つを並べて行います。 |
| `SimulatedAgv` | 1台の動き。受け取ったコマンドを順に、時間をかけて行い、出す通知を返します。通信も待ちもせず、時刻は呼ぶ側が渡します。 |
| `IAgvServer`、`HttpAgvServer` | システムとのやり取り。やり取りごとに時間切れを決めます（コマンドを取りに行くときは、システムが待つ 25秒より長い 40秒）。 |
| `AgvWire` | JSON の読み書き。読めないコマンドと動作は、警告を残して飛ばします（番号は進めます）。 |
| `AgvMessages.cs` | コマンド（`AgvCommand`）、動作（`MotionStep`）、通知（`AgvNotification`）の型。 |

### 流れ

```mermaid
sequenceDiagram
    participant Poll as AgvRunner（取りに行く）
    participant Tick as AgvRunner（時刻を進める）
    participant Agv as SimulatedAgv
    participant Send as AgvRunner（送る）
    participant System as システム

    Poll->>System: GET position（起動のとき）
    Poll->>Agv: RestorePosition（位置がわかれば）
    Poll->>Send: 今の充電残量の通知
    loop くり返す
        Poll->>System: GET commands?lastReceived=…
        System-->>Poll: コマンド
        Poll->>Agv: Receive（コマンド、今の時刻）
        Agv-->>Poll: すぐ出す通知（受信の完了など）
        Poll->>Send: 通知を、送る順の入れ物へ
        Poll->>Tick: 起こす（次に終える時刻が変わった）
    end
    loop 次に知らせる時刻（NextDue）まで待つ
        Tick->>Agv: Advance（今の時刻）
        Agv-->>Tick: 終えた動作の完了、充電残量
        Tick->>Send: 通知を、送る順の入れ物へ
    end
    loop 出した順に1つずつ
        Send->>System: POST notifications
    end
```

- `SimulatedAgv` に触るのは、ロックの中だけです。ロックの中では通信しません。
- 通知は、出した順に1つずつ送ります。つながらない・時間切れなら、1秒待って同じ通知を送り直します。読めない・登録されていないと断られた通知（400、404）は、ログに残して送り直しません。
- `SimulatedAgv` の中では、コマンドを「かかる時間と、終えたときにすること」の列にして持ちます。次の動作は、前の動作を終えた時刻から始めます。時刻をまとめて進めても、完了は起きた順に返します。
- 充電しているか（充電ピンのあるパネルに停車していて、満充電でない）が、最後に知らせたものから変わったら、充電残量の通知を出し直します。

### テスト

テストは `tests/FlowHub.AgvSimulator.Tests` にあります。

```powershell
dotnet test --project tests/FlowHub.AgvSimulator.Tests
```

| テスト | 確かめること |
|---|---|
| `SimulatedAgvTests` | 1台の動き（動作の時間、緊急停止、アラーム、位置リセット、キャリア、充電残量）。時刻を渡すだけで、通信も待ちもなしに試します。 |
| `AgvWireTests` | JSON の読み書き（コマンドの応答、位置の応答、通知）。 |
| `HttpAgvServerTests` | URL と状態コードの扱い、時間切れ。HTTP は、仮のハンドラーに差し替えます。 |
| `AgvRunnerTests` | 起動からの流れ、ログ、送り直しと順番、壊れた応答でその AGV だけ止まること。仮のサーバーと、`FakeTimeProvider` を継いだ、タイマーができたら進める時計（`SignalingClock`）を使います。 |
| `CommandLineTests` | 引数と設定ファイルの読み方、断る引数。 |
