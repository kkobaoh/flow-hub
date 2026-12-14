# 上位との連携（FlowHub.HostLink）

上位システム（MES など）からの搬送の頼みを受け付け、上位システムへ報告するコンテキストです。**ワークの段階1の、受け付けと報告の核** があります（docs/plan.md「MES との連携とスタンドアロンの切り替え」の M2a と M2a-2）。**ワークの段階2の「知らせを受けて待たせる」** もあります（M2d-1：装置とローダーの知らせを受けるだけ受けて覚え、搬送先の装置が受け入れできない頼みと、搬送元の装置の加工が終わっていない頼みを、配車へ頼まずに待たせる。先回りは M2d-2）。上位との通信の形（JSON、HTTP）は、外部との窓口（[FlowHub.Gateway](../FlowHub.Gateway/README.md)）にあります（M2b。形式は [docs/host-protocol.md](../../docs/host-protocol.md)）。このコンテキストは、通信の形を知らず、窓口（`IHostWorkLink`）とポート（`IHostReportSink`）だけを見せます。消耗品の頼みは、まだありません（M2c）。2026-12-14 時点のコードから描いています。

- プロジェクト：本体 `FlowHub.HostLink`、公開の型 `FlowHub.HostLink.Contracts`
- DB：スキーマ `hostlink`（テーブルは、下の「DB のテーブル」）
- 参照してよい相手：ワークの管理、消耗品の管理、受け渡す相手、配車、交通整理、マップの Contracts と、BuildingBlocks（搬送計画と同じ「頼み手」の層。決まりのもとは `tests/FlowHub.ArchitectureTests/ContextRules.cs`）。今使っているのは、ワークの管理、受け渡す相手、配車、交通整理、マップ、BuildingBlocks です。**交通整理は、AGV の警報（異常、緊急停止、通信が切れているおそれ）のイベントと、AGV の一覧を読む口（`IAgvDirectory`）のために参照します**（2026-12-14 に決定。AGV を動かす窓口 `ITrafficService` は使いません）。
- 仕様は [docs/domain.md](../../docs/domain.md) の「上位システムとの連携のモード（MCS とスタンドアロン）」（作ったものと、仮に決めたものは「ワークの段階1で作ったもの」）、作る順番は [docs/plan.md](../../docs/plan.md)、全体の構成は [AGENTS.md](../../AGENTS.md) の「プロジェクトの構成」にあります。ここには書き写しません。

## システム構成

```mermaid
flowchart LR
    Host["上位システム<br/>（MES など。役割ごとの口）"]
    Gateway["FlowHub.Gateway<br/>（通信の形：HostEndpoints が頼みを写して渡し、<br/>HttpHostReportSink が報告を上位の URL へ POST する）"]
    SimHost["FlowHub.Simulator<br/>（仮の上位 HostSimulator。開発用）"]

    subgraph api["FlowHub.Api（組み立て）"]
        Setting["HostLinkModeSetting・HostConnectionSetting<br/>（HostLink:WorkMode、HostLink:ConsumableMode、<br/>HostLink:HostUrl、HostLink:ApiKey）"]
        Part["WorkHostLinkPart<br/>（段階1・段階2のときだけ組み込む。<br/>報告を送る先を、上位の URL か仮の上位に決める。<br/>画面の運転の停止を伝える。<br/>装置とローダーの知らせを、ここへ渡す）"]
        Notifiers["購読者<br/>（報告を捨てた、上位へ送れなくなった、を画面で知らせる。<br/>頼みを待たせたわけを、ログに残す）"]
    end

    Partners["装置とローダー<br/>（今は、仮の相手 WorkEquipmentSimulator）"]

    subgraph hostlink["FlowHub.HostLink"]
        Contracts["FlowHub.HostLink.Contracts<br/>HostLinkMode・HostLinkModes、<br/>IHostWorkLink（窓口）、IHostReportSink（ポート）、<br/>IHostEquipmentSignals（装置とローダーの知らせを受ける口。段階2）、<br/>頼み・答え・報告の型、装置とローダーの様子、イベント"]
        Service["Application<br/>HostWorkLinkService（頼みの受け付け、取りやめ、<br/>物が外へ出た知らせ、問い合わせ、イベントを報告にする。<br/>段階2：知らせを覚える、頼みを待たせる・見直す）、<br/>HostReportBook（報告の帳面。順に、届くまで送る）、<br/>HostLinkSubscriptions"]
        Domain["Domain<br/>HostTransportRules（受けるか断るか）、<br/>HostCommand（受けた頼みと進み具合）、<br/>HostReportQueue（連番と上限）、<br/>HostEventReports（出来事を報告にする）、<br/>HostEquipmentBook（知らせの覚え。段階2）、<br/>HostHoldRules（待たせるか、配車へ頼むか。段階2）"]
        Repo["Infrastructure<br/>DbHostCommandRepository、DbHostReportRepository、<br/>DbHostEquipmentRepository、<br/>HostLinkDatabase（入り口）"]
        Entry["直下<br/>InMemoryHostLink（DB を使わない窓口を作る）"]
    end

    Works["FlowHub.Works.Contracts<br/>（IWorkLedger：所在を読む、記録を作る・外す。<br/>IWorkSettings：ワークの形とキャリアの種類）"]
    Equipment["FlowHub.Equipment.Contracts<br/>（IEquipmentDirectory：受け渡しパネル）"]
    Dispatching["FlowHub.Dispatching.Contracts<br/>（IDispatchingService：搬送を頼む、取りやめる）"]
    Traffic["FlowHub.Traffic.Contracts<br/>（IAgvDirectory：AGV の一覧を読む）"]
    DB[("スキーマ hostlink")]

    Host -->|"搬送の頼み、取りやめ、外へ出た知らせ、問い合わせ<br/>（HTTP。キーつき）"| Gateway
    Gateway -->|"IHostWorkLink"| Contracts
    Gateway -.実装（IHostReportSink）.-> Contracts
    Gateway -->|"報告と確かめ（HTTP）"| Host
    SimHost -.実装（IHostReportSink。仮の上位）.-> Contracts
    SimHost -->|"上位の代わりに頼む（IHostWorkLink）"| Contracts
    Setting --> Contracts
    Part -->|"HostLinkDatabase.OpenAsync"| Repo
    Part --> Gateway
    Part --> SimHost
    Service -.実装.-> Contracts
    Entry --> Service
    Repo --> Entry
    Service --> Domain
    Service --> Works
    Service --> Equipment
    Service --> Dispatching
    Service --> Traffic
    Service --> Repo --> DB
    Repo --> Domain
    Dispatching -.イベント（AGV を割り当てた、終わった、取りやめた、<br/>割り当て前に取りやめた、中断した、<br/>運べる AGV がいない、受け渡しが終わらない、スタート）.-> Service
    Traffic -.イベント（AGV が異常になった、緊急停止中になった、<br/>通信が切れているおそれ）.-> Service
    Works -.イベント（所在が変わった、記録から外した、<br/>約束と違う ID、許可を出さなかった・送れなかった）.-> Service
    Service -->|"IHostReportSink（報告と確かめ。裏で、順に）"| Contracts
    Contracts -.イベント（報告を捨てた、上位へ送れなくなった、<br/>頼みを待たせた、待たせていた頼みを配車へ頼んだ）.-> Notifiers
    Partners -->|"受け入れできる、加工が終わった、<br/>入庫した、取り出された"| Part
    Part -->|"IHostEquipmentSignals（段階2。受けるだけ受ける）"| Contracts
```

- 上位からの頼みは、Gateway の HTTP の窓口（`/host/…`）が JSON を読んで、窓口（`IHostWorkLink`）へ渡します。読めない頼みと、ワークの搬送が上位と連携していないときの頼みは、Gateway が断ります（`HostRequestRefusal.Unreadable`・`NotLinked`）。
- 上位へ報告を送るポート（`IHostReportSink`）の実装は、設定した上位の URL へ POST する本物（Gateway の `HttpHostReportSink`）か、プロセスの中で受ける仮の上位（Simulator の `HostSimulator`。設定の `Simulator:UseHost`）です。組み立てが、どちらかを渡します。
- ワークの受け渡し（許可、完了、ID の照合、所在の更新）は、ワークの管理の `WorkTransferService` が行います。上位の頼みの搬送の要求元（`hostlink-works`）を、組み立てが `HostDirectedTransports` で渡します（その搬送では、加工のリクエストを出さず、加工中の装置からも積みます）。
- 上位へ送るのは、報告の帳面が、裏で1本だけ動かします（窓口のロックを持ったまま、上位との通信を待ちません）。
- **段階2** では、組み立てが、装置とローダーの知らせ（受け入れできる、加工が終わった、入庫した、取り出された）を、ワークの記録へ渡さずに、この窓口（`IHostEquipmentSignals`）へ渡します。窓口は、受けるだけ受けて覚えます（ワークの記録と所在は変えず、装置には指示を出しません）。段階1では、同じ口が、受けずに捨てます（`HostSignalResult.NotWatching`）。

## ユースケース

```mermaid
flowchart LR
    Host["上位システム（Gateway の窓口か、仮の上位を通る）"]
    Composer["組み立て（画面の操作を受けたとき）"]
    Events["配車・ワークの管理・交通整理（イベント）"]
    Timer["送り直す間隔のタイマー"]
    CheckTimer["確かめの間隔のタイマー"]

    subgraph hostlink["FlowHub.HostLink"]
        U1(["搬送の頼みを受けるか断る<br/>（断るわけを返す）"])
        U2(["同じコマンド ID の頼みに、前の答えを返す"])
        U3(["知らない ID のワークを、<br/>添えたローダーか装置にあるものとして記録する"])
        U4(["配車へ搬送を頼む<br/>（停止中も受けて、待っていると答える）"])
        U5(["取りやめの頼みを受ける"])
        U6(["外へ出たワークを、記録から外す"])
        U7(["今ある搬送・ワークの所在・<br/>AGV の一覧・運転状態を答える"])
        U8(["進み具合と所在の変化、照合の結果、<br/>警報、運転状態を、報告の帳面に書く"])
        U9(["報告を、順番どおりに、届くまで送る"])
        U10(["上限を超えた報告を捨てて知らせる"])
        U11(["再起動で、終わっていなかった頼みを<br/>中断したと報告して終わりにする"])
        U12(["送る報告がないあいだ、中身のない確かめを送り、<br/>届いたかで、上位との通信が切れているかを決める"])
        U13(["切れたとき・戻ったときに知らせる"])
        U14(["装置とローダーの知らせを、<br/>受けるだけ受けて覚える（段階2）"])
        U15(["搬送先の装置が受け入れできない頼みと、<br/>搬送元の装置の加工が終わっていない頼みを、<br/>受けて、配車へ頼まずに待たせる（段階2）"])
        U16(["待っていた知らせが来た頼みを、<br/>先に運ぶ順に、配車へ頼む（段階2）"])
        U17(["装置とローダーの様子と、<br/>待たせている頼みを答える（画面の見える化）"])
    end

    Equipment2["装置とローダー（組み立てを通る）"]
    Equipment2 --> U14
    U14 -.include.-> U16
    U1 -.extend.-> U15
    U15 -.include.-> U8
    U16 -.include.-> U8
    Composer -->|"画面へ送る様子を読む"| U17

    Host --> U1
    U1 -.include.-> U2
    U1 -.extend.-> U3
    U1 -.extend.-> U4
    Host --> U5
    Host --> U6
    Host --> U7
    Events --> U8
    Composer -->|"運転の停止"| U8
    U4 -.include.-> U8
    U8 -.include.-> U9
    U8 -.extend.-> U10
    Timer --> U9
    CheckTimer --> U12
    U9 -.extend.-> U13
    U12 -.extend.-> U13
    Composer -->|"起動のとき"| U11
```

- 上位との通信が切れているかは、報告か確かめが届いたかで決めます（届かなかったら切れている、届いたら戻す。`HostConnectionChanged` を、変わったときに1回ずつ出す）。確かめ（`IHostReportSink.CheckAsync`）は、送る報告がなく、送り直しも待っていないあいだだけ、決めた間隔（`HostReportSettings.CheckInterval`。既定 30秒）で送ります。連番は使わず、帳面にも残しません。届かなくても、同じ間隔で確かめ続けます。間隔は、最後に送り終えたところから数え直します。
- 断るわけ（`HostRequestRefusal`）は、仕様の一覧のものと、仮に足した2つ（搬送元が登録にない、キャリアの種類を決めていない）です。
- 知らない ID のワークは、添えた搬送元がローダーなら、ワークの管理の「入庫した」と同じ記録を、装置なら、上位が知らせた装置の上のワークの記録（`IWorkLedger.ReportFoundOnDeviceAsync`。形は装置の出す形、入庫のもとはその装置）を作ってから運びます（2026-12-14）。
- 取りやめは、配車の取りやめ（画面と同じ決まり）を呼びます。取りやめたら、答えを返す前に、その場で「取りやめた」と報告します。配車も取りやめをイベントで知らせてきますが（割り当て前は `TransportCanceledBeforeAssignment`、あとは `TransportCanceled`）、もう終わりにしてあるので、報告は重なりません。画面からの取りやめは、このイベントで報告します。
- 「AGV を割り当てた」は、配車の `TransportAssigned` で報告します。まだ積んでいない頼み（受けた、待っている）だけを進めます（`HostCommand.AssignAgv`）。急ぎの搬送への付け替えで AGV を外された搬送は、何も報告しません（進み具合は「AGV を割り当てた」のまま。割り当て直されても、報告を重ねません）。
- AGV の警報（異常になった `AgvFaulted`、緊急停止中になった `AgvStopped`、通信が切れているおそれ `AgvContactLost`）は、起きたときに1回、警報として報告します（上位の頼みの搬送に関わっていない AGV も）。消えたこと（位置リセットが済んだ、アラームクリアが済んだ、また通信が来た）は報告せず、購読もしません。今の様子は、AGV の一覧の問い合わせ（`IHostWorkLink.Agvs`）で答えます。
- 外へ出たワークを外すのは、ワークの管理の「取り除いた」と同じ入り口です。外したことのイベントを受けて、所在の変化を報告し、積む前の搬送を取りやめます（積んだあとは取りやめません）。
- **段階2の待たせ方**（判断は `HostHoldRules`。仕様と、仮に決めたものは docs/domain.md「ワークの段階2で作ったもの」）
  - 搬送元が、知らせを受けたことのある装置で、そのワークの「加工が終わった」を覚えていなければ、待たせます（`SourceNotFinished`）。搬送先が、知らせを受けたことのある装置で、まだ使っていない「受け入れできる」の知らせがなければ、待たせます（`DestinationNotAccepting`）。両方なら、搬送元のわけを先にします。
  - 知らせを一度も受けていない装置と、ローダーについては、待たせません（段階1と同じに運びます）。
  - 「受け入れできる」の知らせは、1回でワーク1個です。頼みを配車へ頼むときに押さえ、降ろし終えたら使い切ります。運ばずに終わったら（取りやめた、中断した）、手放して、次に待っている頼みが使います。
  - 知らせを受けたあと（重なった知らせでも）と、押さえていた知らせが空いたあとに、待たせている頼みを見直します。先に運ぶ順は、優先度、必要時刻、受けた順、コマンド ID です。
  - 待たせたとき・待つわけが変わったときは「待っている」（わけを添える）を、待ちが解けて配車へ頼んだときは「受けた」（運転が停止なら「待っている（運転が停止）」）を報告します。判断のわけは、イベント（`HostTransportHeldBack`・`HostTransportReleased`）に添え、組み立てがログに残します。
  - 待たせている頼みの取りやめは、配車へ頼んでいないので、窓口が、その場で取りやめたと報告します。

## ドメインモデル

```mermaid
classDiagram
    class HostWorkTransportRequest {
        HostCommandId Command コマンド ID
        WorkId Work ワークの ID
        WorkAcceptor Destination 搬送先（装置かローダー）
        HostRequestedSource Source 添えた搬送元（なくてもよい）
        WorkPriority Priority 優先度（なくてもよい）
        HostNeededBy NeededBy 必要時刻（なくてもよい）
    }
    class HostRequestAnswer {
        <<abstract>>
    }
    class HostRequestAccepted {
        HostWaitingReason Waiting 待っているわけ
    }
    class HostRequestRefused {
        HostRequestRefusal Reason 断るわけ
    }
    class HostCommand {
        <<受けた頼みの覚え>>
        HostWorkTransportRequest Request
        WorkNumber Work 変わらない内部の番号
        WorkAcceptor Source 搬送元
        HostDispatch Dispatch 配車への頼み方
        HostRequestAccepted Answer 返した答え
        HostTransportProgress Progress 進み具合
        HostWaitingReason Waiting
        bool Ended 終わったか
        Advance(progress, waiting) 進める
        AssignAgv() まだ積んでいなければ「AGV を割り当てた」に進める
        Requested(transport, holdsAcceptance) 待たせていた頼みを、配車へ頼んだ
        WithoutAcceptance() 押さえていた知らせを手放す
    }
    class HostDispatch {
        <<abstract>>
        Held 待たせている（運び方 HostTransportPlan を持つ）
        Requested 配車へ頼んだ（搬送と、知らせを押さえているか）
        NeverRequested 頼まないまま終わった
    }
    class HostEquipmentBook {
        <<知らせの覚え。段階2>>
        Heard 知らせを受けたことのある相手
        TryFind(place) その相手の覚え
        RecordAccepting(place, now) 受け入れできる
        UseAcceptance(place) 知らせを使い切る
        RecordWork(place, work) 加工が終わった・入庫した
        ForgetWork(place, work) 運び出した・取り出された
        Hear(place) 知らせを送る相手だと覚える
    }
    class HostHeardEquipment {
        WorkAcceptor Place 装置かローダー
        HostAcceptance Acceptance まだ使っていない「受け入れできる」
        Works 装置は加工が終わったワーク、ローダーは入庫したワーク
    }
    class HostHoldRules {
        <<判断。段階2>>
        Decide(held, book, promised) 頼みごとに、配車へ頼むか待たせるか
    }
    class HostHoldDecision {
        <<abstract>>
        Release 配車へ頼む（知らせを押さえるか）
        Wait 待たせる（わけ）
        string Why 判断のわけ
    }
    class HostAgvStatus {
        <<AGV の一覧の1台ぶん>>
        AgvSerialNumber Agv
        AgvPosition Position 位置（わからないこともある）
        AgvState State
        ControlStatus Control
        BatteryLevel Battery
        AgvChargingStatus Charging
        bool ContactMaybeLost
    }
    class HostTransportRules {
        <<判断>>
        Decide(request, facts) 前の答え・断る・運ぶ
    }
    class HostTransportPlan {
        bool RegisterAtSource 記録を作るか
        WorkAcceptor Source
        WorkForm Form 搬送元の設定から決めた形
        CarrierTypeId Carrier
        TransportPriority Priority
        DateTimeOffset NeededBy
        HostWaitingReason Waiting
    }
    class HostReportQueue {
        <<報告の帳面の中身>>
        long LastSequence 最後に付けた連番
        Pending まだ届いていない報告
        Append(contents, now, capacity) 足す。超えたら古いものから捨てる
        Without(sequence) 届いたものを消す
    }
    class HostReport {
        long Sequence 連番
        DateTimeOffset At 時刻
        HostReportContent Content 中身
    }
    class HostReportContent {
        <<abstract>>
        HostTransportProgressReport 搬送の進み具合
        HostWorkLocationReport 所在の変化
        HostIdMismatchReport ID の照合の結果
        HostAlarmReport 警報（受け渡しの3つと、AGV の3つ）
        HostOperationReport 全体の状態
    }
    class HostWorkPlace {
        HostWorkPlaceKind Kind ローダー・装置・AGV の中・所在不明・外
        string SerialNumber
    }

    HostRequestAnswer <|-- HostRequestAccepted
    HostRequestAnswer <|-- HostRequestRefused
    HostTransportRules ..> HostWorkTransportRequest : 判断する
    HostTransportRules ..> HostTransportPlan : 運ぶなら
    HostTransportRules ..> HostCommand : 同じコマンド ID の覚えと比べる
    HostCommand --> HostWorkTransportRequest
    HostCommand --> HostRequestAccepted
    HostCommand --> HostDispatch
    HostDispatch ..> HostTransportPlan : 待たせているあいだ持つ
    HostEquipmentBook --> HostHeardEquipment : 相手ごと
    HostHoldRules ..> HostCommand : 待たせている頼みを判断する
    HostHoldRules ..> HostEquipmentBook : 知らせを読む
    HostHoldRules ..> HostHoldDecision : 判断
    HostReportQueue --> HostReport : 連番の順
    HostReport --> HostReportContent
    HostReportContent ..> HostWorkPlace : 所在の変化で使う
```

- 集約は3つです。受けた頼み（`HostCommand`）と、装置とローダーの知らせの覚え（`HostEquipmentBook`。段階2）は、窓口 `HostWorkLinkService` が、同じロックを取って進めます。報告の帳面（`HostReportQueue`）は、`HostReportBook` がロックを取って足す・消します。
- 待たせている頼みの運び方（`HostTransportPlan`）と、「受け入れできる」の知らせを押さえていること（`HoldsAcceptance`）は、メモリーにだけ持ちます（再起動したら、終わっていなかった頼みは中断にし、知らせは「まだ使っていない」に戻ります）。
- 見える化に出す形（`HostEquipmentWatch`：装置ごとの `HostDeviceWatch`、ローダーごとの `HostLoaderWatch`）は、知らせの覚えとワークの記録から作ります（`HostEquipmentWatches`）。装置の様子は、知らせをまだ一度も受けていない（`HostDeviceNeverHeard`）か、受けたことがある（`HostDeviceHeard`：受け入れできるか、加工中のワーク、加工が終わったワーク）です。加工中のワークは、ワークの記録で装置の上にあって、「加工が終わった」がまだ来ていないものです。
- 終わった頼み（`Ended`）は、今ある搬送に数えませんが、覚えは残します（同じコマンド ID の頼みに、前の答えを返すため）。
- 報告の連番は、届いても、捨てても、戻しません。

## オブジェクト

W-1 をローダー LD0001 から装置 FR0001 へ運ぶ頼み C-1 を受けて、積んだところ（上位へは、連番 3 まで届いている）です。

```mermaid
classDiagram
    direction LR

    class command["C-1 : HostCommand"] {
        Request = W-1 を FR0001 へ（搬送元 LD0001 を添えた）
        Work = 1
        Source = LD0001
        Dispatch = 配車へ頼んだ（搬送 1）
        Answer = 受けた（待っていない）
        Progress = Loaded
        Ended = false
    }
    class queue["帳面 : HostReportQueue"] {
        LastSequence = 4
    }
    class r4["4 : HostReport"] {
        Content = 所在の変化（W-1：LD0001 → AGV の中）
    }
    class sent["届いた報告（帳面から消した）"] {
        1 = 所在の変化（W-1：外 → LD0001）
        2 = C-1 受けた
        3 = C-1 積んだ
    }

    queue --> r4 : まだ届いていない
    queue ..> sent : 連番は続きから
    command ..> r4 : この搬送の報告
```

## DB のテーブル

| テーブル | 中身 |
|---|---|
| `commands` | 受けた頼み（コマンド ID ごと）。頼みの中身（ワークの ID、搬送先、添えた搬送元・優先度・必要時刻）、内部の番号、搬送元、配車の搬送（配車へ頼んでいなければ空：待たせている、頼まないまま終わった）、返した答え、進み具合、終わったか、受けた時刻。 |
| `reports` | 上位へ届く前の報告（連番ごと）。時刻、中身の種類と、種類ごとの項目。届いたら消します。 |
| `report_counters` | 最後に付けた報告の連番（1行）。報告がすべて届いて消えても、続きから付けるため。 |
| `heard_equipment` | 知らせを受けたことのある相手（装置かローダー。種類とシリアルナンバーごと。段階2）。まだ使っていない「受け入れできる」の知らせを受けた時刻（なければ空）。行がなければ、知らせをまだ一度も受けていません。 |
| `signaled_works` | 相手が知らせてきたワーク（装置は「加工が終わった」、ローダーは「入庫した」。段階2）。相手、ワークの ID、知らせの順。運び出したら（ローダーは、取り出されても）消します。 |

- PostgreSQL のマイグレーションは `Infrastructure/Migrations`（`InitialHostLink`、`HostLinkStage2`）。SQLite は、今のモデルからテーブルを作ります。
- 段階1で開いたときは、`heard_equipment` と `signaled_works` を読みません（段階2で残した覚えがあっても、待たせません）。

## 設定

| キー | 中身 | 既定 |
|---|---|---|
| `HostLink:WorkMode`・`HostLink:ConsumableMode` | 上位システムとの連携のモード。ワークは `NotLinked`・`Stage1`・`Stage2`、消耗品は `NotLinked` だけを選べます。 | `NotLinked` |
| `HostLink:ReportCapacity` | 上位へ届く前の報告を、ためておく上限（件数）。超えたら古いものから捨てて、画面で知らせます。 | 10,000 |
| `HostLink:ReportRetryAfter` | 届かなかった報告を、送り直すまでの間隔。 | 10秒 |
| `HostLink:CheckInterval` | 送る報告がないあいだ、中身のない確かめを上位へ送る間隔。 | 30秒 |

- 上位の返事を待つ時間は、外部との通信を待つ時間（`External:CallTimeout`）と同じです。設定を読むのは、組み立て（[FlowHub.Api](../FlowHub.Api/README.md)）です。
- 報告を送る先の上位の URL（`HostLink:HostUrl`）と、上位からの窓口を守るキー（`HostLink:ApiKey`）は、通信の形の側（Gateway）の設定です。組み立てが確かめます。

## テスト

- 場所：`tests/FlowHub.HostLink.Tests`
  - `HostLinkModesTests.cs`：モードの3つの値、種類ごとに別々に持つこと、決めていない値では作れないこと
  - `HostTransportRulesTests.cs`：受けるか断るかの判断の表（搬送元の決め方、形の確かめ、断るわけ、同じコマンド ID、進み具合）
  - `HostReportRulesTests.cs`：報告の連番と上限、出来事を報告にする決まり、値の型の確かめ
  - `HostReportBookTests.cs`：順番どおりに送る、届かなければ決めた間隔で送り直す、上限を超えたら捨てて知らせる、再起動、ロックの外で送る、送る報告がないあいだの確かめ（間隔、連番を使わない、切れた・戻ったの知らせ）
  - `HostWorkLinkServiceTests.cs`：頼みの受け付けから運び終えるまで（知らない ID を、ローダーにも装置にも記録する）、AGV を割り当てた、取りやめ、外へ出た知らせ、警報（受け渡しと AGV）、AGV の一覧、再起動（ワークの管理は本物、配車と交通整理と上位は代わり）
  - `HostHoldRulesTests.cs`：段階2の、知らせの覚え（重なった知らせ、使い切る、忘れる）と、待たせるか配車へ頼むかの判断の表（知らせを受けていない装置、ローダー、搬送元と搬送先、先に運ぶ順、わけ）
  - `HostWorkLinkStage2Tests.cs`：段階2の窓口（待たせる、知らせが来たら配車へ頼む、取りやめ、同じコマンド ID、運転の停止、押さえた知らせを手放す、知らせの重なりと遅れ、ローダーの知らせ、再起動、段階1では受けない）
  - `HostLinkDatabaseTests.cs`：受けた頼み（配車へ頼んでいないものも）と報告、装置とローダーの知らせの覚えを DB（SQLite）に残して読み直す
- 流し方：`dotnet test --project tests/FlowHub.HostLink.Tests`
- 設定を読むことと、組み立てのテストは、組み立ての側（`tests/FlowHub.Api.Tests` の `HostLinkModeSettingTests.cs`、`HostConnectionSettingTests.cs`、`FlowHubSystemHostLinkTests.cs`、`FlowHubSystemWorkStage1Tests.cs`、`FlowHubSystemWorkStage2Tests.cs`）にあります。通信の形のテストは `tests/FlowHub.Gateway.Tests`（`HostEndpointsTests.cs`、`HttpHostReportSinkTests.cs`）、仮の上位のテストは `tests/FlowHub.Simulator.Tests/HostSimulatorTests.cs` です。PostgreSQL での確かめは `tests/FlowHub.IntegrationTests/HostLinkDatabaseTests.cs` です。
