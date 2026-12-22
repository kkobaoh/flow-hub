# 上位との連携：消耗品のスタンダードの窓口

[FlowHub.HostLink の README](README.md) から分けたファイルです（2026-12-16）。コンテキスト全体の説明、DB のテーブル、設定、テストは README にあります。

消耗品のモードがスタンダード（`HostLink:ConsumableMode=Standard`）のときに、組み立てが組み込む窓口（`HostConsumableLinkService`。`IHostConsumableLink`）です（2026-12-16。M2c）。上位は、入れ物（プレート）を1つずつの ID で運ぶよう頼みます。仕様は docs/domain/host-link.md「消耗品のスタンダード」、通信の形は [docs/host-protocol.md](../../docs/host-protocol.md) の「消耗品の入れ物の搬送（消耗品のスタンダード）」です。仮に決めたもの（もと確認待ち C14）は、2026-12-16 に推奨で決定として、同じ節へ移しました。

- ワークの窓口とは別に組み込み、ワークのモードとは独立です（ワークがスタンダードでも、インテグレーテッドでも）。同じ報告の帳面（`HostReportChannel`）に足すので、連番は1つにつながります。
- AGV の3つの警報と全体の状態の報告は、ワークの窓口が報告するとき（ワークがスタンダードかコネクテッド）は任せ（`HostSystemReporting.LeftToWorkLink`）、そうでなければ、この窓口が報告します（`Reports`）。
- 入れ物の記録と受け渡し（許可に ID を添える、完了で照合する）は、消耗品の管理（`ContainerLedger`）が受け持ちます。この窓口は、頼みの判断（`HostContainerTransportRules`）、配車への搬送の頼み（要求元 `hostlink-consumables`）、取りやめ、外へ出た知らせ、問い合わせ、イベントを報告にすることを受け持ちます。

## システム構成（消耗品のスタンダード）

```mermaid
flowchart LR
    Gateway["FlowHub.Gateway<br/>（/host/consumables/… を写す）"]
    Api["FlowHub.Api<br/>（ConsumableHostLinkPart で組み込む、<br/>報告の帳面を1つ開いて分け合う）"]
    subgraph hostlink["FlowHub.HostLink"]
        Service["Application<br/>HostConsumableLinkService、HostConsumableSubscriptions、<br/>HostLinkLock、HostReportChannel"]
        Rules["Domain<br/>HostContainerTransportRules、HostContainerCommand、<br/>HostRequestRules、HostProgressRules"]
        Repo["Infrastructure<br/>DbHostContainerCommandRepository（container_commands）"]
    end
    Consumables["FlowHub.Consumables.Contracts<br/>（IContainerLedger、入れ物のイベント）"]
    Dispatching["FlowHub.Dispatching.Contracts<br/>（搬送を頼む・取りやめる、搬送のイベント）"]
    Traffic["FlowHub.Traffic.Contracts<br/>（AGV の警報、IAgvDirectory）"]
    Sink["IHostReportSink<br/>（Gateway の HttpHostReportSink か、仮の上位）"]

    Gateway -->|"IHostConsumableLink"| Service
    Api --> Service
    Service --> Rules
    Service --> Repo
    Service -->|"記録を作る・取り除く・読む"| Consumables
    Service -->|"搬送を頼む・取りやめる"| Dispatching
    Service --> Traffic
    Service -->|"報告を送る"| Sink
    Consumables -.イベント（所在が変わった、取り除いた、照合の食い違い、許可の断り）.-> Service
    Dispatching -.イベント（割り当て、積んだ、終わった、取りやめた、中断した）.-> Service
```

## ユースケース（消耗品のスタンダード）

```mermaid
flowchart LR
    Host["上位システム"]
    Screen["画面（組み立て）"]
    DispatchingA["配車（イベント）"]
    ConsumablesA["入れ物の記録（イベント）"]
    subgraph hostlink["FlowHub.HostLink（消耗品のスタンダード）"]
        C1(["入れ物の搬送を頼む<br/>（受けるか断るか。知らない ID は搬送元に記録する）"])
        C2(["頼みを取りやめる"])
        C3(["入れ物が外へ出たと知らせる"])
        C4(["今ある搬送と入れ物の所在を問い合わせる"])
        C5(["進み具合・所在の変化・照合の結果・警報を報告する"])
        C6(["画面の取りやめ・取り除いたを報告にする"])
    end
    Host --> C1
    Host --> C2
    Host --> C3
    Host --> C4
    Screen --> C6
    DispatchingA --> C5
    ConsumablesA --> C5
```

## ドメインモデル（消耗品のスタンダード）

```mermaid
classDiagram
    direction LR
    class HostConsumableLinkService {
        <<Application>>
        RequestTransportAsync()
        CancelAsync()
        ReportTakenOutAsync()
        Transports()
        ContainerLocations()
    }
    class HostContainerTransportRules {
        <<Domain>>
        Decide(頼み, 今の様子) Replay・Refuse・Carry
    }
    class HostContainerCommand {
        <<Domain>>
        Request
        Source
        Transport
        Answer
        Progress
        Advance()
        AssignAgv()
    }
    class HostReportChannel {
        <<Application>>
        報告の帳面を、ワークの窓口と分け合う
    }
    class IContainerLedger {
        <<Consumables.Contracts>>
    }
    HostConsumableLinkService ..> HostContainerTransportRules : 判断させる
    HostConsumableLinkService --> HostContainerCommand : コマンド ID ごとに覚える
    HostConsumableLinkService --> HostReportChannel : 報告を足す
    HostConsumableLinkService --> IContainerLedger
```

## オブジェクト（消耗品のスタンダード）

上位の頼み C-1（入れ物 P-1 を ST0001 から AA0001 へ）を受けて、AGV が ST0001 で積み終えた瞬間です（値は例）。

```mermaid
classDiagram
    direction LR
    class c1["C-1 : HostContainerCommand"] {
        入れ物 = P-1（BLADE-PLATE）
        搬送元 = ステーション ST0001
        搬送先 = 装置 AA0001
        搬送 = #31
        進み具合 = loaded
    }
    class r1["連番 4 : 報告"] {
        transportProgress（C-1、P-1、loaded）
    }
    class r2["連番 5 : 報告"] {
        containerLocation（P-1、ST0001 → agv）
    }
    c1 ..> r1
    c1 ..> r2
```
