# 上位との連携（FlowHub.HostLink）

上位システム（MES など）からの搬送の頼みを受け付け、上位システムへ報告するコンテキストです。**ワークのスタンダードの、受け付けと報告の核** があります（docs/plan.md「MES との連携とスタンドアロンの切り替え」の M2a と M2a-2）。**ワークのコネクテッドの「知らせを受けて待たせる」** もあります（M2d-1：装置とローダーの知らせを受けるだけ受けて覚え、搬送先の装置が受け入れできない頼みと、搬送元の装置の加工が終わっていない頼みを、配車へ頼まずに待たせる）。**ワークのコネクテッドの「先回り」と、時間の実績** もあります（M2d-2：装置ごとの加工の時間の実績から、加工が終わる時刻を見積もり、配車へ「空の AGV を寄せておいて」と頼む。装置の待ち時間の実績）。上位との通信の形（JSON、HTTP）は、外部との窓口（[FlowHub.Gateway](../FlowHub.Gateway/README.md)）にあります（M2b。形式は [docs/host-protocol.md](../../docs/host-protocol.md)）。このコンテキストは、通信の形を知らず、窓口（`IHostWorkLink`）とポート（`IHostReportSink`）だけを見せます。**消耗品のスタンダード**（M2c。2026-12-16）もあります：上位から入れ物（プレート）の搬送の頼みを受け（`IHostConsumableLink`）、入れ物の記録（消耗品の管理の `IContainerLedger`）を使って運び、報告します。図と説明は、下の「消耗品のスタンダードの窓口」にまとめています。ワークと消耗品の窓口は、ロックの包み（`HostLinkLock`）、頼みの共通の決まり（`HostRequestRules`）、進み具合の決まり（`HostProgressRules`）、報告の帳面（`HostReportChannel`。連番を1つにつなげる）を分け合います。モードの呼び方は、スタンダード・コネクテッド・インテグレーテッドです（2026-12-15 に決定）。**ワークのインテグレーテッドで上位と通信する口（セルとしての窓口）** もあります（docs/plan.md の M7。2026-12-15）：上位とつなぐ設定（`HostLink:WorkHost=Linked`）のときは、搬送の頼みの窓口の代わりに、セルとしての窓口（`IHostCellLink`。上位から入庫の指定を受け、1台の装置として報告する）を組み込みます。上位とつながないインテグレーテッド（既定）のときは、このコンテキストを組み込みません。セルとしての窓口の図と説明は、下の「セルとしての窓口（インテグレーテッドで上位とつなぐ）」にまとめています。2026-12-15 時点のコードから描いています。

- プロジェクト：本体 `FlowHub.HostLink`、公開の型 `FlowHub.HostLink.Contracts`
- DB：スキーマ `hostlink`（テーブルは、下の「DB のテーブル」）
- 参照してよい相手：ワークの管理、消耗品の管理、受け渡す相手、配車、交通整理、マップの Contracts と、BuildingBlocks（搬送計画と同じ「頼み手」の層。決まりのもとは `tests/FlowHub.ArchitectureTests/ContextRules.cs`）。今使っているのは、ワークの管理、消耗品の管理（消耗品のスタンダードの入れ物の記録 `IContainerLedger` とイベント）、受け渡す相手、配車、交通整理、マップ、BuildingBlocks です。**交通整理は、AGV の警報（異常、緊急停止、通信が切れているおそれ）のイベントと、AGV の一覧を読む口（`IAgvDirectory`）のために参照します**（2026-12-14 に決定。AGV を動かす窓口 `ITrafficService` は使いません）。セルとしての窓口が使うのは、ワークの管理（`IWorkLedger`・`IWorkSettings` とイベント）、受け渡す相手（シリアルナンバーの型、受け渡しの相手の名前）、配車（イベントだけ）、交通整理（イベントと `IAgvDirectory`）、BuildingBlocks です（配車の窓口とマップは使いません）。
- 仕様は [docs/domain/host-link.md](../../docs/domain/host-link.md) の「上位システムとの連携のモード（スタンダード、コネクテッド、インテグレーテッド）」と「インテグレーテッドで上位と通信する（1台の装置として）」（確認の前に仮に決めて、まだ確認していないものは docs/open-issues.md の確認待ち C12・C13）、作る順番は [docs/plan.md](../../docs/plan.md)、全体の構成は [AGENTS.md](../../AGENTS.md) の「プロジェクトの構成」にあります。ここには書き写しません。

## システム構成

搬送の頼みの窓口（スタンダード・コネクテッド）の図です。セルとしての窓口（インテグレーテッドで上位とつなぐ）の図は、下の「セルとしての窓口（インテグレーテッドで上位とつなぐ）」にあります。

```mermaid
flowchart LR
    Host["上位システム<br/>（MES など。役割ごとの口）"]
    Gateway["FlowHub.Gateway<br/>（通信の形：HostEndpoints が頼みを写して渡し、<br/>HttpHostReportSink が報告を上位の URL へ POST する）"]
    SimHost["FlowHub.Simulator<br/>（仮の上位 HostSimulator。開発用）"]

    subgraph api["FlowHub.Api（組み立て）"]
        Setting["HostLinkModeSetting・HostConnectionSetting<br/>（HostLink:WorkMode、HostLink:ConsumableMode、<br/>HostLink:HostUrl、HostLink:ApiKey）"]
        Part["WorkHostLinkPart<br/>（スタンダード・コネクテッドのときに、この窓口を組み込む。<br/>報告を送る先を、上位の URL か仮の上位に決める。<br/>画面の運転の停止を伝える。<br/>装置とローダーの知らせを、ここへ渡す）"]
        Notifiers["購読者<br/>（報告を捨てた、上位へ送れなくなった、を画面で知らせる。<br/>頼みを待たせたわけを、ログに残す）"]
    end

    Partners["装置とローダー<br/>（今は、仮の相手 WorkEquipmentSimulator）"]

    subgraph hostlink["FlowHub.HostLink"]
        Contracts["FlowHub.HostLink.Contracts<br/>HostLinkMode・HostLinkModes、<br/>IHostWorkLink（窓口）、IHostReportSink（ポート）、<br/>IHostEquipmentSignals（装置とローダーの知らせを受ける口。コネクテッド）、<br/>頼み・答え・報告の型、装置とローダーの様子、イベント"]
        Service["Application<br/>HostWorkLinkService（頼みの受け付け、取りやめ、<br/>物が外へ出た知らせ、問い合わせ、イベントを報告にする。<br/>コネクテッド：知らせを覚える、頼みを待たせる・見直す）、<br/>HostReportBook（報告の帳面。順に、届くまで送る）、<br/>HostLinkSubscriptions"]
        Domain["Domain<br/>HostTransportRules（受けるか断るか）、<br/>HostCommand（受けた頼みと進み具合）、<br/>HostReportQueue（連番と上限）、<br/>HostEventReports（出来事を報告にする）、<br/>HostEquipmentBook（知らせの覚え。コネクテッド）、<br/>HostHoldRules（待たせるか、配車へ頼むか。コネクテッド）、<br/>HostProcessBook（時間の実績。コネクテッド）、<br/>HostPrepositionRules（先回りの判断。コネクテッド）"]
        Prepositioning["Application<br/>HostPrepositioning（先回りと時間の実績。<br/>窓口のロックの中から呼ぶ。コネクテッド）"]
        Repo["Infrastructure<br/>DbHostCommandRepository、DbHostReportRepository、<br/>DbHostEquipmentRepository、DbHostProcessRepository、<br/>HostLinkDatabase（入り口）"]
        Entry["直下<br/>InMemoryHostLink（DB を使わない窓口を作る）"]
    end

    Works["FlowHub.Works.Contracts<br/>（IWorkLedger：所在を読む、記録を作る・外す。<br/>IWorkSettings：ワークの形とキャリアの種類）"]
    Equipment["FlowHub.Equipment.Contracts<br/>（IEquipmentDirectory：受け渡しパネル）"]
    Dispatching["FlowHub.Dispatching.Contracts<br/>（IDispatchingService：搬送を頼む、取りやめる。<br/>IAgvApproaches：空の AGV を寄せておく頼み）"]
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
    Service --> Prepositioning
    Prepositioning --> Domain
    Prepositioning -->|"寄せておく頼み（見積もり、頼み、取りやめ）"| Dispatching
    Prepositioning --> Repo
    Service --> Works
    Service --> Equipment
    Service --> Dispatching
    Service --> Traffic
    Service --> Repo --> DB
    Repo --> Domain
    Dispatching -.イベント（AGV を割り当てた、終わった、取りやめた、<br/>割り当て前に取りやめた、中断した、<br/>運べる AGV がいない、受け渡しが終わらない、スタート、<br/>寄せておく頼みが終わった）.-> Service
    Traffic -.イベント（AGV が異常になった、緊急停止中になった、<br/>通信が切れているおそれ）.-> Service
    Works -.イベント（所在が変わった、記録から外した、<br/>約束と違う ID、許可を出さなかった・送れなかった）.-> Service
    Service -->|"IHostReportSink（報告と確かめ。裏で、順に）"| Contracts
    Contracts -.イベント（報告を捨てた、上位へ送れなくなった、<br/>頼みを待たせた、待たせていた頼みを配車へ頼んだ、<br/>先回りの判断をした）.-> Notifiers
    Partners -->|"受け入れできる、加工が終わった、<br/>入庫した、取り出された"| Part
    Part -->|"IHostEquipmentSignals（コネクテッド。受けるだけ受ける）"| Contracts
```

- 上位からの頼みは、Gateway の HTTP の窓口（`/host/works/…`・`/host/agvs`・`/host/status`）が JSON を読んで、窓口（`IHostWorkLink`）へ渡します。読めない頼みと、ワークの搬送が上位と連携していないとき（インテグレーテッド。上位とつなぐ設定でも、搬送の頼みの窓口はありません）の頼みは、Gateway が断ります（`HostRequestRefusal.Unreadable`・`NotLinked`）。
- 上位へ報告を送るポート（`IHostReportSink`）の実装は、設定した上位の URL へ POST する本物（Gateway の `HttpHostReportSink`）か、プロセスの中で受ける仮の上位（Simulator の `HostSimulator`。設定の `Simulator:UseHost`）です。組み立てが、どちらかを渡します。
- ワークの受け渡し（許可、完了、ID の照合、所在の更新）は、ワークの管理の `WorkTransferService` が行います。上位の頼みの搬送の要求元（`hostlink-works`）を、組み立てが `HostDirectedTransports` で渡します（その搬送では、加工のリクエストを出さず、加工中の装置からも積みます）。
- 上位へ送るのは、報告の帳面が、裏で1本だけ動かします（窓口のロックを持ったまま、上位との通信を待ちません）。
- **コネクテッド** では、組み立てが、装置とローダーの知らせ（受け入れできる、加工が終わった、入庫した、取り出された）を、ワークの記録へ渡さずに、この窓口（`IHostEquipmentSignals`）へ渡します。窓口は、受けるだけ受けて覚えます（ワークの記録と所在は変えず、装置には指示を出しません）。スタンダードでは、同じ口が、受けずに捨てます（`HostSignalResult.NotWatching`）。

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
        U14(["装置とローダーの知らせを、<br/>受けるだけ受けて覚える（コネクテッド）"])
        U15(["搬送先の装置が受け入れできない頼みと、<br/>搬送元の装置の加工が終わっていない頼みを、<br/>受けて、配車へ頼まずに待たせる（コネクテッド）"])
        U16(["待っていた知らせが来た頼みを、<br/>先に運ぶ順に、配車へ頼む（コネクテッド）"])
        U17(["装置とローダーの様子と、<br/>待たせている頼みを答える（画面の見える化）"])
        U18(["加工の時間と、取りに来るまで<br/>待った時間を、実績に数えて残す（コネクテッド）"])
        U19(["加工が終わる時刻を見積もり、その前に、<br/>配車へ空の AGV を寄せておくよう頼む（コネクテッド）"])
        U20(["積む頼みが来たら先回りを終え、<br/>見込み（か、加工が終わった時刻）を<br/>決まった時間過ぎたら、やめる（コネクテッド）"])
        U22(["「加工が終わった」が来たとき、積む頼みも<br/>先回りの AGV もなければ、その場で<br/>配車へ寄せておくよう頼む（コネクテッド）"])
        U21(["加工が終わる見込み、待ち時間の実績、<br/>先回りで寄せている AGV を答える（画面の見える化）"])
    end

    PrepositionTimer["先回りを見直すタイマー"]
    U14 -.include.-> U18
    U8 -.include.-> U18
    U18 -.extend.-> U19
    U14 -.extend.-> U22
    PrepositionTimer --> U22
    PrepositionTimer --> U19
    PrepositionTimer --> U20
    U1 -.include.-> U20
    Events -->|"寄せておく頼みが終わった"| U19
    Composer -->|"画面へ送る様子を読む"| U21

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
  - **起動したら（`LoadAsync`）、間隔を待たずに、すぐ1回送ります**（2026-12-16）。残っている報告があればそれを送り（届けば、確かめは送らない）、なければ確かめを1回送ります。届かなければ、すぐ「切れている」にします。
  - 届いているかは `HostReach`（Contracts。まだわからない `Unconfirmed`、届いている `Reachable`、切れている `Unreachable`）で持ちます。起動してから最初の結果が出るまでは `Unconfirmed` です。次の様子と知らせること（`HostReachNotice`：`None`・`Lost`・`Restored`）は、Domain の `HostReachRules.After` が決めます（起動してから初めて届いたときは知らせない、初めて届かなかったときは「切れた」と知らせる）。窓口（`HostWorkLinkService.Reach`、`HostCellLinkService.Reach`）は、帳面の様子をそのまま見せます。
- 断るわけ（`HostRequestRefusal`）は、仕様の一覧のものと、仮に足した2つ（搬送元が登録にない、キャリアの種類を決めていない）です。
- 知らない ID のワークは、添えた搬送元がローダーなら、ワークの管理の「入庫した」と同じ記録を、**置ける数を見ない入り口**（`IWorkLedger.ReportFoundOnLoaderAsync`。置ける数を超えても知らせない。運ぶものと置く場所は上位が決めるため。2026-12-15 に決定）で、装置なら、上位が知らせた装置の上のワークの記録（`IWorkLedger.ReportFoundOnDeviceAsync`。形は装置の出す形、入庫のもとはその装置）を作ってから運びます（2026-12-14）。
- 取りやめは、配車の取りやめ（画面と同じ決まり）を呼びます。取りやめたら、答えを返す前に、その場で「取りやめた」と報告します。配車も取りやめをイベントで知らせてきますが（割り当て前は `TransportCanceledBeforeAssignment`、あとは `TransportCanceled`）、もう終わりにしてあるので、報告は重なりません。画面からの取りやめは、このイベントで報告します。
- 「AGV を割り当てた」は、配車の `TransportAssigned` で報告します。まだ積んでいない頼み（受けた、待っている）だけを進めます（`HostCommand.AssignAgv`）。急ぎの搬送への付け替えで AGV を外された搬送は、何も報告しません（進み具合は「AGV を割り当てた」のまま。割り当て直されても、報告を重ねません）。
- AGV の警報（異常になった `AgvFaulted`、緊急停止中になった `AgvStopped`、通信が切れているおそれ `AgvContactLost`）は、起きたときに1回、警報として報告します（上位の頼みの搬送に関わっていない AGV も）。消えたこと（位置リセットが済んだ、アラームクリアが済んだ、また通信が来た）は報告せず、購読もしません。今の様子は、AGV の一覧の問い合わせ（`IHostWorkLink.Agvs`）で答えます。
- 外へ出たワークを外すのは、ワークの管理の「取り除いた」と同じ入り口です。外したことのイベントを受けて、所在の変化を報告し、積む前の搬送を取りやめます（積んだあとは取りやめません）。
- **コネクテッドの待たせ方**（判断は `HostHoldRules`。仕様は docs/domain/host-link.md「コネクテッドの中身」）
  - 搬送元が、「加工が終わった」を受けたことのある装置で、そのワークの「加工が終わった」を覚えていなければ、待たせます（`SourceNotFinished`）。搬送先が、「受け入れできる」を受けたことのある装置で、まだ使っていない「受け入れできる」の知らせがなければ、待たせます（`DestinationNotAccepting`）。両方なら、搬送元のわけを先にします。
  - **待たせるかは、知らせの種類ごとに見ます**（2026-12-15）：「加工が終わった」を一度も受けていない装置から積む頼みと、「受け入れできる」を一度も受けていない装置へ運ぶ頼みは、待たせません（スタンダードと同じに運びます）。ローダーについても、待たせません。
    - 「受けたことがある」は、相手ごと・知らせの種類ごとに覚えます（`HostHeardEquipment.Signals`。型は `HostHeardSignals`：`AcceptanceOnly`・`WorkOnly`・`Both`。「どちらも受けていない」は作れず、そのときは覚えに行がありません）。受けたことのない種類の知らせを覚えている組み合わせ（「受け入れできる」を受けていないのに知らせがある、など）は、作るときに断ります。「受けたことがある」を戻す操作はありません。
    - 中身を覚えないワークの知らせ（記録ではほかのところにあるワークの「加工が終わった」、読めなかった ID の「入庫した」、「取り出された」）も、その種類の知らせを送る相手だということは覚えます（`HearWork`）。
  - 「受け入れできる」の知らせは、1回でワーク1個です。頼みを配車へ頼むときに押さえ、降ろし終えたら使い切ります。運ばずに終わったら（取りやめた、中断した）、手放して、次に待っている頼みが使います。
  - 知らせを受けたあと（重なった知らせでも）と、押さえていた知らせが空いたあとに、待たせている頼みを見直します。先に運ぶ順は、優先度、必要時刻、受けた順、コマンド ID です。
  - 待たせたとき・待つわけが変わったときは「待っている」（わけを添える）を、待ちが解けて配車へ頼んだときは「受けた」（運転が停止なら「待っている（運転が停止）」）を報告します。判断のわけは、イベント（`HostTransportHeldBack`・`HostTransportReleased`）に添え、組み立てがログに残します。
  - 待たせている頼みの取りやめは、配車へ頼んでいないので、窓口が、その場で取りやめたと報告します。画面からも、待たせている頼みを取りやめられます（`HostWorkLinkService.CancelHeldAsync`。結果は `HostHeldCancelResult`：取りやめた、待たせている頼みではない、知らない頼み。もう配車へ頼んだ頼みは、この口では取りやめません。2026-12-15）。
  - **待たせる期限**（2026-12-15 に決定。`HostHoldSettings.HoldLimit`。設定は `HostLink:HoldLimit`、既定 30分）：頼みを受けた時刻 ＋ 期限になった頼みは、知らせを待たずに配車へ頼みます（`HostHoldDecision.Release` の `Basis` が `HostReleaseBasis.HoldLimitPassed`。知らせが空いていれば押さえ、なければ押さえない）。上位へは、警報 `HostAlarm.HoldLimitPassed` を先に、続けて、待ちが解けたときと同じ進み具合を報告します。イベント `HostTransportReleased` に `Basis` を添えるので、組み立てが、ログと画面のメッセージで知らせます。期限の時刻には、先回りと同じ1本のタイマーが鳴って、待たせている頼みを見直します（次に期限が来る時刻は `HostHoldRules.NextDeadline`。掛け直すたびに番号を進めるので、古いタイマーが遅れて鳴っても、何もしません。見直しは、今の時刻と今の様子から判断し直すので、2度鳴っても崩れません）。配車へ頼めなかったら、待たせたままにして、次の見直しでやり直します。
- **コネクテッドの先回りと、時間の実績**（判断は `HostPrepositionRules` と `HostProcessBook`、実行は `HostPrepositioning`。仕様は docs/domain/host-link.md「先回り」）
  - 加工の始まりは、ワークの所在が「AGV の中」から「装置の上」に変わったとき（`WorkLocationChanged`）、終わりは、初めて受けた「加工が終わった」です。始まりを知っている加工だけを、実績に数えます（装置ごとに直近 5回。DB に残す）。
  - 「加工が終わった」から、AGV が積み終える（所在が「AGV の中」になる）までを、待ち時間の実績に数えます（DB に残し、決めた日数より古い記録は、足すときに消す）。
  - 実績が 3回以上ある装置では、降ろし終えたときに、終わる見込みの時刻（始まり ＋ 直近の真ん中の値）を決めて、先回りを予定します（1つの装置に1つ。メモリーにだけ持ち、再起動したら、やり直しません）。
  - 予定は、窓口のロックを取る入り口の後始末（`LockedAsync`）で、毎回見直します。次に見直す時刻には、タイマーを1本だけ掛けます（掛け直すたびに番号を進め、古いタイマーが遅れて鳴っても、番号で見分けて捨てます）。
  - 配車に、いま頼めば寄せる AGV が動く時間を聞き（`IAgvApproaches.EstimateApproachAsync`）、見込みの時刻からその時間ぶん前になったら、寄せておく頼みを出します（`RequestApproachAsync`）。寄せられる AGV がいなければ、見込みの時刻までは 10秒ごとに見直します。
    - **動く時間が 0 の AGV**（もう寄せる先にいる。降ろしたまま装置の受け渡しパネルに止まっている AGV など）は、動く時間ぶん前を待たずに、その場で寄せておく頼みを出します（`HostPrepositionRules.Decide` が `Approach` を返す。2026-12-15）。配車は、その AGV を動かさず（`AgvApproachRules.Choose`）、寄せ終えた先回りとして覚えるので、ほかの AGV を寄せません。
  - **「加工が終わった」の知らせでも寄せます**（2026-12-15）。初めて受けたとき、その装置から積む上位の頼みがまだなく、先回りの AGV もいなければ、動く時間を待たずに、その場で寄せることにします（判断は `HostPrepositionRules.DecideOnFinished`）。見込みより早く終わって、まだ寄せていなかったときと、実績が 3回に足りなくて見積もれない装置です。先回りの予定のもと（`HostPrepositionBasis`）が、見込み（`HostPrepositionForecast`）ではなく、加工が終わった知らせ（`HostPrepositionFinished`）になり、やめる時刻は、加工が終わった時刻から決まった時間です（寄せられる AGV がいなければ、その時刻まで 10秒ごとに見直します）。運転の停止・どかされた・寄せる先を選べない・寄せておく頼みに失敗した、でやめた加工には、知らせが来ても寄せません。
    - **そのワークのために、もう寄せていたとき**（見積もりで寄せたあとに、「加工が終わった」が来た）は、寄せた AGV はそのままにして、先回りのもとを、見込みから「加工が終わった」の知らせに替えます（判断は `HostFinishedDecision.Recount`。2026-12-15）。やめる時刻は、どちらの寄せ方でも、加工が終わった時刻から決まった時間になります（見込みより早く終わったら早くやめ、遅く終わったら延びます）。もとを替えたあとは、「加工が終わった」の知らせで寄せた先回りと同じに扱います（寄せた AGV を使えなくなったら、やめる時刻まで寄せ直す。画面の `prepositions` は `finishedAt` を出す）。ほかのワークのための先回りの AGV がいるときは、そのままです。
  - その装置から積む上位の頼み（まだ積み終えていないもの。待たせているものも）があれば、先回りは役目を終えます。見込みの時刻（「加工が終わった」が来たあとは、加工が終わった時刻）を決まった時間（`HostPrepositionSettings.GiveUpAfter`）過ぎても来なければ、やめます。運転が停止になったとき、ワークが手直しや取り除きで装置を離れたときも、やめます。終えるときに、配車の寄せておく頼みを取りやめます（`CancelApproachAsync`）。
  - 配車が、寄せた AGV を搬送に譲った・充電に向かわせた・使えなくなったとき（`ApproachEnded`）は、見込みの時刻までは、寄せ直します。どかされたとき・運転の停止のときは、やめます。
  - 判断のわけは、イベント（`HostPrepositionChanged`）に添え、組み立てがログに残します。
  - **先回りで動かすのは、配車の寄せておく頼み（空の AGV）だけ** です。搬送は頼まず、装置には指示を出しません。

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
        <<知らせの覚え。コネクテッド>>
        Heard 知らせを受けたことのある相手
        TryFind(place) その相手の覚え
        RecordAccepting(place, now) 受け入れできる
        UseAcceptance(place) 知らせを使い切る
        RecordWork(place, work) 加工が終わった・入庫した
        ForgetWork(place, work) 運び出した・取り出された
        HearWork(place) ワークの知らせを送る相手だと覚える
    }
    class HostHeardEquipment {
        WorkAcceptor Place 装置かローダー
        HostHeardSignals Signals 受けたことのある知らせの種類
        HostAcceptance Acceptance まだ使っていない「受け入れできる」
        Works 装置は加工が終わったワーク、ローダーは入庫したワーク
    }
    class HostHoldRules {
        <<判断。コネクテッド>>
        Decide(held, book, promised, now, holdLimit) 頼みごとに、配車へ頼むか待たせるか
        NextDeadline(held, holdLimit, now) 次に期限が来る時刻
    }
    class HostHoldDecision {
        <<abstract>>
        Release 配車へ頼む（知らせを押さえるか。もとは、知らせが来たか、期限を過ぎたか）
        Wait 待たせる（わけ）
        string Why 判断のわけ
    }
    class HostProcessBook {
        <<時間の実績の覚え。コネクテッド>>
        Begin(device, work, at) 降ろし終えた（加工の始まり）
        Finish(device, work, at) 加工が終わった（実績に数える）
        PickUp(device, work, at) AGV が積み終えた（待ち時間に数える）
        Forget(device, work) ほかの手段で装置を離れた
        EstimateOf(device) 加工の時間の見積もり
        Forecasts() 加工中のワークの終わる見込み
        WaitsOf(device, dayStart) 待ち時間のまとめ
    }
    class HostProcessRun {
        DeviceSerialNumber Device
        DateTimeOffset StartedAt 降ろし終えた時刻
        DateTimeOffset FinishedAt 加工が終わったを受けた時刻
    }
    class HostPickupWait {
        DeviceSerialNumber Device
        DateTimeOffset FinishedAt
        DateTimeOffset LoadedAt AGV が積み終えた時刻
    }
    class HostProcessEstimate {
        <<abstract>>
        Typical 直近の実績の真ん中の値
        NotEnough 実績が 3回に足りない
    }
    class HostPrepositionPlan {
        <<先回りの予定。1つの装置に1つ>>
        DeviceSerialNumber Device
        WorkId Work
        HostPrepositionBasis Basis もと（見込みの時刻か、加工が終わった知らせ）
        HostPrepositionStage Stage まだ寄せていない・寄せている（AGV）
    }
    class HostPrepositionBasis {
        <<abstract。先回りのもと>>
        HostPrepositionForecast 加工が終わる見込みの時刻
        HostPrepositionFinished 加工が終わった知らせを受けた時刻
    }
    class HostPrepositionRules {
        <<判断。コネクテッド>>
        Decide(facts) 寄せる・待つ・やめる
        DecideOnFinished(facts) 加工が終わった知らせで、寄せる・寄せない・やめる時刻を数え直す
        GiveUpAt(basis) やめる時刻
    }
    class HostPrepositionDecision {
        <<abstract>>
        Approach 配車へ寄せておく頼みを出す
        AskTravel 配車に動く時間を聞く
        Hold その時刻まで待つ
        End 先回りを終える（わけ）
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
    HostProcessBook --> HostProcessRun : 装置ごとに直近 5回
    HostProcessBook --> HostPickupWait : 装置ごと
    HostProcessBook ..> HostProcessEstimate : 見積もる
    HostPrepositionRules ..> HostPrepositionPlan : 予定を判断する
    HostPrepositionPlan --> HostPrepositionBasis
    HostPrepositionRules ..> HostPrepositionDecision : 判断
    HostPrepositionPlan ..> HostProcessBook : 見込みは、始まり ＋ 見積もり
    HostReportQueue --> HostReport : 連番の順
    HostReport --> HostReportContent
    HostReportContent ..> HostWorkPlace : 所在の変化で使う
```

- 集約は3つです。受けた頼み（`HostCommand`）と、装置とローダーの知らせの覚え（`HostEquipmentBook`。コネクテッド）は、窓口 `HostWorkLinkService` が、同じロックを取って進めます。報告の帳面（`HostReportQueue`）は、`HostReportBook` がロックを取って足す・消します。
- 待たせている頼みの運び方（`HostTransportPlan`）と、「受け入れできる」の知らせを押さえていること（`HoldsAcceptance`）は、メモリーにだけ持ちます（再起動したら、終わっていなかった頼みは中断にし、知らせは「まだ使っていない」に戻ります）。
- 見える化に出す形（`HostEquipmentWatch`：装置ごとの `HostDeviceWatch`、ローダーごとの `HostLoaderWatch`）は、知らせの覚えとワークの記録から作ります（`HostEquipmentWatches`）。装置の様子は、知らせをまだ一度も受けていない（`HostDeviceNeverHeard`）か、受けたことがある（`HostDeviceHeard`：受けたことのある知らせの種類 `Signals`、受け入れできるか、加工中のワーク、加工が終わったワーク）です。ローダーの様子（`HostLoaderHeard`）は、知らせの種類ごとには分けません（搬送を待たせないため）。加工中のワークは、ワークの記録で装置の上にあって、「加工が終わった」がまだ来ていないものです。
- 時間の実績の覚え（`HostProcessBook`）と、先回りの予定（`HostPrepositionPlan`）は、`HostPrepositioning` が持ち、窓口と同じロックの中で進めます。実績（加工の時間の直近 5回、待ち時間）は DB に残し、加工の様子（始まりと終わりの時刻）と先回りの予定は、メモリーにだけ持ちます（再起動をまたいだ加工は実績に数えず、先回りはやり直しません）。
- 見える化に出す、時間の実績と先回りの形（`HostTimingWatch`：装置ごとの `HostDeviceTiming`（加工が終わる見込み `HostFinishForecast`、待ち時間のまとめ `HostPickupWaitSummary`）、先回りで寄せている AGV `HostPrepositionedAgv`）は、`HostPrepositioning` の写しから作ります（ロックを取らずに読めます）。待ち時間の「今日」は、読むときの時計（サーバーの現地時刻の 0時から）で数えます。
- 終わった頼み（`Ended`）は、今ある搬送に数えませんが、覚えは残します（同じコマンド ID の頼みに、前の答えを返すため）。
- 報告の連番は、届いても、捨てても、戻しません。
- 名前の補い（2026-12-15 に、ドメイン仕様から移しました）
  - 上位との連携は `HostLink`、モードは `HostLinkMode`（スタンダード `Standard`、コネクテッド `Connected`、インテグレーテッド `Integrated`）、種類ごとのモードの組は `HostLinkModes`（ワーク `Work`、消耗品 `Consumable`）。「上位の搬送の頼みを受ける口が、今ない」ことを表す名前（断るわけ `HostRequestRefusal.NotLinked`、上位との通信の様子 `HostConnectionState.NotLinked` など。通信と画面の値は `notLinked`）は、モードの名前とは別で、「連携していない」のままです。
    - **窓口は、役割ごとに分けています**（2026-12-15）：搬送の頼みの窓口（`IHostWorkLink`。スタンダード・コネクテッド）と、セルとしての窓口（`IHostCellLink`。上位とつなぐインテグレーテッド）です。`NotLinked` は「その役割の窓口が、今ない」ことで、選んでいないほうの窓口への頼みを、Gateway が断るときに使います（スタンダード・コネクテッドのときのセルとしての窓口、インテグレーテッドのときの搬送の頼みの窓口。上位とつながないインテグレーテッドのときは、両方）。読めない指定と、セルとしての窓口がないことも、Gateway が、どちらの窓口でも同じ `HostRequestRefusal.Unreadable`・`NotLinked` で断ります（通信の値は `unreadable`・`notLinked`。入庫の指定を断るわけ `HostDesignationRefusal` には、この2つを持たせていません）。上位とつなぐインテグレーテッドでは、搬送の頼みの窓口はなくても、上位との通信の様子は `Connected` か `Disconnected` です（`NotLinked` にはなりません）。
  - 取りやめの結果は `HostCancelResult`（取りやめた、受け渡しを終えてから止める `StoppingAfterTransfer`、最後まで終えて完了にする `CompletingTransport`、取りやめられない、知らない頼み）、物が外へ出た知らせの結果は `HostTakenOutResult`。
  - 上位の頼みの搬送の要求元は `hostlink-works`（`HostLinkTransports.WorkRequester`）。画面の頭に出す様子は `HostLinkScreenState`（今のモードと、上位との通信の様子 `HostConnectionState`）。
  - あとから足した断るわけ（docs/domain/host-link.md「上位からの搬送の頼み」）は、`SourceNotRegistered`（搬送元が登録にないかワークの設定がない）と `CarrierNotDecided`（その形を運ぶキャリアの種類を決めていない）。
  - 装置の様子は `HostDeviceCondition`（`HostDeviceNeverHeard` か `HostDeviceHeard`）。待たせるか運ぶかの判断は `HostHoldRules.Decide`（期限の時刻には、タイマーが見直します）。配車へ頼むことにしたもと `HostReleaseBasis` は、待っていた知らせが来た `SignalsReady` か、待たせる期限を過ぎた `HoldLimitPassed`（警報は `HostAlarm.HoldLimitPassed`。上位への報告では `holdLimitPassed`）。
  - 時間の実績の決まりは `HostProcessRules`。「加工が終わった」の知らせで寄せる判断は `HostPrepositionRules.DecideOnFinished`（判断は `HostFinishedDecision`）。実績のテーブルは、スキーマ `hostlink` の `process_runs`・`pickup_waits`（`hostlink.process_runs`、`hostlink.pickup_waits`）。
  - 設定の値の書き方の例：ワークをコネクテッドにするには `HostLink:WorkMode=Connected`（古い値 `NotLinked`・`Stage1`・`Stage2` は読み替えず、起動を止めます）。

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

## セルとしての窓口（インテグレーテッドで上位とつなぐ）

ワークのモードがインテグレーテッドで、上位とつなぐ設定（`HostLink:WorkHost=Linked`）のときに、組み立てが、搬送の頼みの窓口（`HostWorkLinkService`）の代わりに組み込む窓口（`HostCellLinkService`。`IHostCellLink`）です（2026-12-15。M7）。このシステムを製造セル（1台の大きな装置）に見立てます。仕様は docs/domain/host-link.md「インテグレーテッドで上位と通信する（1台の装置として）」、通信の形は [docs/host-protocol.md](../../docs/host-protocol.md) の「セルとしての窓口」です。

- セルの中（何をどこへ運ぶか、加工のリクエスト）は、ワークの管理とワークの搬送計画が、今までどおり回します。**この窓口は、搬送を頼まず、装置に指示を出しません。** 指定・優先度の変更・取り消しは、ワークの記録の窓口（`IWorkLedger`）を呼びます。ワークの管理と配車は、モードも上位も知りません。
- 報告の仕組み（報告の帳面 `HostReportBook`、ポート `IHostReportSink`、連番、送り直し、確かめ、切れたかの判断）は、搬送の頼みの窓口と同じものを使います。
- 搬送の頼みの窓口とは、どちらか片方だけを組み込みます（購読の登録も、`HostLinkSubscriptions` か `HostCellSubscriptions` のどちらか）。コネクテッドの部品（知らせの覚え、待たせる、先回り、時間の実績）は、使いません。

### システム構成（セルとしての窓口）

```mermaid
flowchart LR
    Host["上位システム<br/>（MES など）"]
    Gateway["FlowHub.Gateway<br/>（通信の形：HostCellEndpoints が /host/cell/… の頼みを写して渡し、<br/>HttpHostReportSink が報告を上位の URL へ POST する）"]
    SimHost["FlowHub.Simulator<br/>（仮の上位 HostSimulator。開発用）"]

    subgraph api["FlowHub.Api（組み立て）"]
        Setting["WorkHostSetting・HostConnectionSetting<br/>（HostLink:WorkHost、<br/>HostLink:HostUrl、HostLink:ApiKey）"]
        Part["WorkHostLinkPart.CellLinked<br/>（インテグレーテッドで上位とつなぐときに組み込む。<br/>画面からの入庫の指定と、画面の運転の停止を伝える）"]
        Entries["WorkEntriesToldToCell<br/>（ローダーの「入庫した」を、ワークの記録へ<br/>渡したあとで、この窓口に伝える）"]
        Switch["DispatchingOperationSwitch<br/>（IHostOperationSwitch の実装。<br/>配車の運転状態の窓口につなぐ）"]
        Logger["購読者<br/>（判断のわけを、ログに残す HostCellDecidedLogger。<br/>報告を捨てた、上位へ送れなくなった、を画面で知らせる）"]
    end

    Partners["装置とローダー<br/>（今は、仮の相手 WorkEquipmentSimulator）"]

    subgraph hostlink["FlowHub.HostLink"]
        Contracts["FlowHub.HostLink.Contracts<br/>IHostCellLink（窓口）、IHostOperationSwitch（ポート）、<br/>IHostReportSink（ポート）、<br/>指定・答え・断るわけ、HostOperationHold、<br/>HostScreenDesignationRules、<br/>セルとしての報告と問い合わせの型、<br/>イベント HostCellDecided"]
        Service["Application<br/>HostCellLinkService（入庫の指定、指定の取り消し、<br/>優先度の変更、運転のスタートと停止、問い合わせ、<br/>画面からの指定、入庫の知らせ、<br/>イベントを報告にする）、<br/>HostReportBook（報告の帳面。順に、届くまで送る）、<br/>HostCellSubscriptions"]
        Domain["Domain<br/>HostDesignation（受けた指定の覚え）、<br/>HostDesignationRules（指定と取り消しの判断）、<br/>HostOperationRules（だれが止めたか）、<br/>HostCellReports（出来事をセルとしての報告にする）、<br/>HostReportQueue・HostEventReports（搬送の頼みの窓口と同じ）"]
        Repo["Infrastructure<br/>DbHostDesignationRepository、DbHostReportRepository、<br/>HostLinkDatabase.OpenCellAsync（入り口）"]
        Entry["直下<br/>InMemoryHostLink.CreateCellAsync<br/>（DB を使わない窓口を作る）"]
    end

    Works["FlowHub.Works.Contracts<br/>（IWorkLedger：記録を読む、指定する、<br/>指定を取り消す、優先度を変える。<br/>IWorkSettings：入庫の指定をするもと、<br/>レシピ、サイズ、装置のワークの設定）"]
    Dispatching["FlowHub.Dispatching<br/>（運転状態の窓口。本物は、組み立てが渡す）"]
    Traffic["FlowHub.Traffic.Contracts<br/>（IAgvDirectory：AGV の一覧を読む）"]
    DB[("スキーマ hostlink<br/>（designations、reports、report_counters）")]

    Host -->|"入庫の指定、指定の取り消し、優先度の変更、<br/>運転のスタートと停止、問い合わせ<br/>（HTTP。キーつき）"| Gateway
    Gateway -->|"IHostCellLink"| Contracts
    Gateway -.実装（IHostReportSink）.-> Contracts
    Gateway -->|"報告と確かめ（HTTP）"| Host
    SimHost -.実装（IHostReportSink。仮の上位）.-> Contracts
    SimHost -->|"上位の代わりに頼む（IHostCellLink）"| Contracts
    Setting --> Part
    Part -->|"HostLinkDatabase.OpenCellAsync"| Repo
    Part -->|"画面からの指定、画面の停止"| Service
    Partners -->|"入庫した"| Entries
    Entries -->|"ワークの記録へ渡す"| Works
    Entries -->|"OnWorkEnteredAsync"| Service
    Switch -.実装（IHostOperationSwitch）.-> Contracts
    Switch --> Dispatching
    Service -.実装.-> Contracts
    Entry --> Service
    Repo --> Entry
    Service --> Domain
    Service --> Works
    Service -->|"IHostOperationSwitch（スタートと停止）"| Contracts
    Service --> Traffic
    Service --> Repo --> DB
    Repo --> Domain
    Dispatching -.イベント（搬送が終わった、取りやめた、中断した、<br/>受け渡しが終わらない、スタート）.-> Service
    Traffic -.イベント（AGV が異常になった、緊急停止中になった、<br/>通信が切れているおそれ）.-> Service
    Works -.イベント（所在が変わった、記録から外した、<br/>許可を出さなかった・送れなかった）.-> Service
    Service -->|"IHostReportSink（報告と確かめ。裏で、順に）"| Contracts
    Contracts -.イベント（判断をした HostCellDecided、<br/>報告を捨てた、上位へ送れなくなった）.-> Logger
```

- 上位からの頼みは、Gateway の HTTP の窓口（`/host/cell/…`）が JSON を読んで、窓口（`IHostCellLink`）へ渡します。読めない頼みと、上位とつないでいないときの頼みは、Gateway が、搬送の頼みの窓口と同じ言葉で断ります（`HostRequestRefusal.Unreadable`・`NotLinked`。通信の値は `unreadable`・`notLinked`）。
- ワークの入庫は、イベントではなく、組み立ての包み（`WorkEntriesToldToCell`）が、ローダーの「入庫した」をワークの記録に渡したあとで伝えます（`HostCellLinkService.OnWorkEnteredAsync`）。ほかの知らせ（受け入れできる、加工が終わった、取り出された）は、今までどおり、ワークの記録だけが受けます。
- 上位からのスタートと停止は、ポート（`IHostOperationSwitch`）を通します。実装は、組み立てが、配車の運転状態の窓口につなぎます（`DispatchingOperationSwitch`。上位からのスタートも、画面のスタートと同じ確かめを通ります）。配車は、停止をイベントで出さないので、画面の停止は、組み立てが伝えます（`NoticeStoppedOnScreenAsync`）。スタートは、配車の `OperationStarted` で報告します。
- 配車のイベントは、ワークの搬送計画が頼んだ搬送（要求元 `WorkTransportRequests.Requester`）のものだけを扱います。
- ロックの順は、この窓口 → ワークの管理 → 配車です。上位へ送るのは、報告の帳面が、裏で行います（窓口のロックを持ったまま、上位との通信を待ちません）。ロックの中で決めた報告は、ロックを持ったまま帳面に足します（起きた順のまま残すため）。

### ユースケース（セルとしての窓口）

```mermaid
flowchart LR
    Host["上位システム（Gateway の窓口か、仮の上位を通る）"]
    Composer["組み立て（画面の操作を受けたとき）"]
    Loader["ローダー（組み立てを通る）"]
    Events["配車・ワークの管理・交通整理（イベント）"]

    subgraph hostlink["FlowHub.HostLink（セルとしての窓口）"]
        C1(["入庫の指定を受けるか断る<br/>（断るわけを返す）"])
        C2(["同じコマンド ID の指定に、前の答えを返す"])
        C3(["入庫しているワークに、その場で当てる"])
        C4(["まだ入庫していない ID の指定を、<br/>覚えておく（DB に残す）"])
        C5(["入庫したワークに、覚えた指定を当てる。<br/>当てられなければ、断ったと報告する"])
        C6(["指定を取り消す（覚えた指定を捨てる、<br/>まだ運び始めていないワークを<br/>「指定を待っている」に戻す）"])
        C7(["指定の済んだワークの優先度を変える"])
        C8(["運転をスタートにする<br/>（人が止めたものは断る）"])
        C9(["運転を停止にして、<br/>だれが止めたかを覚える"])
        C10(["ワークの一覧・入庫の前に覚えた指定・<br/>装置の様子・AGV の一覧・全体の状態を答える"])
        C11(["画面からの入庫の指定を、受けるか断る<br/>（入庫の指定をするもとと、<br/>上位との通信の様子で決める）"])
        C12(["ワークの入りと出、工程の進み具合、<br/>セルの中の搬送の様子、所在の変化、<br/>警報、全体の状態を、報告の帳面に書く"])
        C13(["報告を、順番どおりに、届くまで送る<br/>（搬送の頼みの窓口と同じ仕組み）"])
        C14(["判断のわけを、イベントで知らせる"])
    end

    Host --> C1
    C1 -.include.-> C2
    C1 -.extend.-> C3
    C1 -.extend.-> C4
    Loader -->|"入庫した"| C5
    Host --> C6
    Host --> C7
    Host --> C8
    Host --> C9
    Host --> C10
    Composer -->|"画面の「指定する」"| C11
    Composer -->|"画面の運転の停止"| C9
    Composer -->|"画面へ送る様子を読む<br/>（だれが止めたか、画面から指定できるか）"| C10
    Events --> C12
    C3 -.include.-> C12
    C5 -.include.-> C12
    C9 -.include.-> C12
    C11 -.include.-> C12
    C12 -.include.-> C13
    C1 -.include.-> C14
    C5 -.extend.-> C14
    C6 -.include.-> C14
    C8 -.include.-> C14
    C9 -.include.-> C14
    C11 -.include.-> C14
```

- **入庫の指定**（判断は `HostDesignationRules.Decide`）：確かめる順は、同じコマンド ID の覚え（同じ中身なら前の答え、違えば `CommandIdReused`）、入庫の指定をするもと（「画面」なら `DesignatedOnScreen`）、レシピがあるか、サイズがあるか、もう指定してあるか（指定の済んだワーク、入庫を待って覚えた指定のあるワーク）です。入庫しているワークには、ワークの記録の「上位システムの側からの指定」の口（`IWorkLedger.DesignateAsUpstreamAsync`）で当てます（形と入庫のもとの確かめは、ワークの記録がします。断ったわけは `HostDesignationRules.RefusalOf` で通信の言葉にする）。まだ入庫していない ID なら、覚えます（答えは `HostDesignationState.AwaitingEntry`）。断った指定は、覚えません。
- **入庫したとき**（`OnWorkEnteredAsync`）：覚えた指定があれば当て、「入庫した（指定済み）」と「指定を受けた」を報告します。当てられなければ、「入庫した（指定を待っている）」と「指定を断った」（`HostDesignationRefusedReport`）を報告して、覚えた指定を使い終わりにします（`HostDesignationStatus.RefusedAtEntry`）。覚えた指定がなければ、「入庫した（指定を待っている）」だけです。仮の ID を付けたワークは、仮の ID で報告し、覚えた指定は当てません。
- **指定の取り消し**（判断は `HostDesignationRules.DecideCancel`）：入庫の指定をするもとが「画面」の現場では断ります。入庫を待って覚えた指定があれば捨て（`HostDesignationStatus.Canceled`）、なければ、ワークの記録に取り消しを頼みます（`IWorkLedger.WithdrawDesignationAsync`。もう運び始めていたら `AlreadyMoving`）。
- **運転のスタートと停止**（判断は `HostOperationRules`）：だれが止めたか（`HostOperationHold`：`Running`・`StoppedByPerson`・`StoppedByHost`）を、メモリーにだけ持ちます（起動のときは、人が止めたもの）。上位からのスタートは、人が止めたものなら断ります（`HostStartResult.StoppedByPerson`）。上位が止めたあとに人が画面で停止を押したら、人が止めたものにします。スタートから停止に変わったときだけ、全体の状態として報告します。スタートの知らせ（配車のイベント）が届く前に停止になったら、先に「スタート → 停止」と報告し、遅れて届いた知らせでは重ねません。
- **画面からの指定**（判断は Contracts の `HostScreenDesignationRules.Decide`。組み立ても、上位とつながないときの判断に使うので、公開しています）：結果は `HostScreenDesignation`（画面で指定する `OnScreen`、上位が指定する `LeftToHost`、上位の代わりに画面で指定できる `StandingIn`）。上位の代わりに指定するときは、ワークの記録の「上位システムの側からの指定」の口を使います。指定できたら、「指定を受けた（画面で）」と報告します（切れているあいだは、帳面にたまります）。
- **報告にする決まり**（`HostCellReports.OfMove`）：ワークの所在（装置の上の加工の段階も）が変わったら、搬送の様子（積んだ、降ろした）、所在の変化、工程の進み具合（始まった、終わった）か出庫できる、警報（要確認、所在不明）の順に報告にします。搬送の終わり（終わった、中断した、取りやめた）は、積んだと報告した搬送だけを、同じ搬送の番号とワークの ID で報告します（積む前に終わった搬送は、報告しません）。同じイベント（同じ `EventId`）がもう一度届いても、報告を重ねません。
- 判断のわけは、イベント（`HostCellDecided`。種類は `HostCellDecisionKind`）に添え、組み立てがログに残します。

### ドメインモデル（セルとしての窓口）

```mermaid
classDiagram
    class IHostCellLink {
        <<窓口>>
        DesignateAsync(request) 入庫の指定
        CancelDesignationAsync(work) 指定の取り消し
        ChangePriorityAsync(work, priority) 優先度の変更
        StartOperationAsync() 運転のスタート
        StopOperationAsync() 運転の停止
        Works() ワークの一覧
        PendingDesignations() 入庫の前に覚えた指定
        Devices() 装置の様子
        Agvs() AGV の一覧
        Status() 全体の状態
    }
    class HostCellLinkService {
        <<Application。窓口の実装>>
        HostOperationHold Hold 今の運転状態と、だれが止めたか
        HostReach Reach 上位へ報告か確かめが届いているか（起動してすぐは、まだわからない）
        ScreenDesignation() 画面からの指定を、どう扱うか
        DesignateOnScreenAsync(work, recipe, size, priority) 画面からの指定
        NoticeStoppedOnScreenAsync(wasRunning) 画面で停止にした
        OnWorkEnteredAsync(loader, entered) 入庫した
    }
    class HostDesignationRequest {
        HostCommandId Command コマンド ID
        WorkId Work ワークの ID
        RecipeId Recipe レシピの名前
        WorkSizeId Size サイズ
        WorkPriority Priority 優先度（省いたら、順位なし）
    }
    class HostDesignationAnswer {
        <<abstract>>
        HostDesignationAccepted 受けた（その場で当てた Designated・入庫を待って覚えた AwaitingEntry）
        HostDesignationRefused 断った（わけ HostDesignationRefusal）
    }
    class HostDesignation {
        <<受けた指定の覚え。コマンド ID ごと>>
        HostDesignationRequest Request
        HostDesignationState Answered 受けたときに返した答え
        HostDesignationStatus Status 入庫を待っている・当てた・取り消した・入庫のときに当てられなかった
        DateTimeOffset ReceivedAt 受けた時刻
        bool Pending 入庫を待っているか
    }
    class HostDesignationRules {
        <<判断>>
        Decide(request, facts) 前の答え・断る・その場で当てる・覚える
        RefusalOf(result) ワークの記録の断りを、通信の言葉にする
        DecideCancel(source, pendingForWork) 断る・覚えた指定を捨てる・ワークの記録に頼む
        CancelResultOf(result) 取り消しの結果を、通信の言葉にする
    }
    class HostDesignationDecision {
        <<abstract>>
        Replay 前の答えを返す
        Refuse 断る（わけ）
        Apply その場で当てる
        Remember 覚える
        string Why 判断のわけ
    }
    class HostCancelDecision {
        <<abstract>>
        Refuse 断る
        DropRemembered 覚えた指定を捨てる
        Withdraw ワークの記録に、取り消しを頼む
        string Why 判断のわけ
    }
    class HostOperationHold {
        <<enum。運転状態と、止めたのはだれか>>
        Running スタートしている
        StoppedByPerson 人が止めた（起動のときの停止も）
        StoppedByHost 上位が止めた
    }
    class HostOperationRules {
        <<判断>>
        DecideHostStart(hold) 上位からのスタートを、受けるか
        AfterStop(before, by) 停止にしたあとの、だれが止めたか
        HoldOf(running, lastStop) 今の運転状態と、だれが止めたか
    }
    class IHostOperationSwitch {
        <<ポート。運転状態を切り替える>>
        bool IsRunning
        StartAsync() 画面のスタートと同じ確かめを通る
        StopAsync()
    }
    class HostScreenDesignationRules {
        <<判断。Contracts>>
        Decide(source, connection) OnScreen・LeftToHost・StandingIn
    }
    class HostCellReports {
        <<判断。出来事を、セルとしての報告にする>>
        OfMove(work, before, after, stage) 所在が変わったときの報告
        RecipeOf(stage) 指定とレシピの進み具合
        WorkOf(record) 問い合わせの答えの形
    }
    class HostReportContent {
        <<abstract。セルとして足した報告>>
        HostWorkEnteredReport 入庫した（指定を待っているか・指定済みか）
        HostWorkDesignatedReport 指定を受けた（だれが：上位か画面か）
        HostDesignationRefusedReport 指定を断った（入庫のときに当てられなかった）
        HostProcessStepReport 工程が始まった・終わった
        HostWorkReadyToExitReport 出庫できる
        HostWorkTakenOutReport 取り出された
        HostCellTransportReport セルの中の搬送の様子（搬送の番号とワークの ID）
        HostAlarmReport 警報（WorkNeedsCheck・WorkLost を足した）
    }
    class HostCellWork {
        <<ワークの一覧の1個ぶん>>
        WorkId Work
        HostWorkPlace Place 所在
        HostCellWorkState State ワークの様子
        HostCellRecipeProgress Recipe まだ指定していない HostCellNotDesignated・指定済み HostCellDesignated
    }
    class HostCellDevice {
        <<装置の様子の1台ぶん>>
        DeviceSerialNumber Device
        bool Accepting まだ使っていない「受け入れできる」があるか
        Works 装置の上のワーク
    }
    class HostCellStatus {
        HostOperationHold Hold
    }

    HostCellLinkService ..|> IHostCellLink
    HostCellLinkService --> HostDesignation : コマンド ID ごとに覚える
    HostCellLinkService ..> HostDesignationRules : 判断させる
    HostCellLinkService ..> HostOperationRules : 判断させる
    HostCellLinkService ..> HostCellReports : 報告にする
    HostCellLinkService ..> HostScreenDesignationRules : 画面からの指定
    HostCellLinkService --> IHostOperationSwitch : スタートと停止
    IHostCellLink ..> HostDesignationRequest : 受ける
    IHostCellLink ..> HostDesignationAnswer : 答える
    HostDesignation --> HostDesignationRequest
    HostDesignationRules ..> HostDesignation : 同じコマンド ID・同じワークの覚えと比べる
    HostDesignationRules ..> HostDesignationDecision : 判断
    HostDesignationRules ..> HostCancelDecision : 判断
    HostOperationRules ..> HostOperationHold
    HostCellStatus --> HostOperationHold
    HostCellReports ..> HostReportContent : 作る
    HostCellReports ..> HostCellWork : 作る
    IHostCellLink ..> HostCellWork : 答える
    IHostCellLink ..> HostCellDevice : 答える
    IHostCellLink ..> HostCellStatus : 答える
```

- 集約は、受けた指定の覚え（`HostDesignation`。コマンド ID ごと）と、報告の帳面（`HostReportQueue`。搬送の頼みの窓口と同じ）です。受けた指定は、使い終えたものも残します（同じコマンド ID の指定に、前の答えを返すため）。入庫を待って覚えた指定も、DB に残すので、再起動で失いません。
- メモリーにだけ持つもの：だれが運転を止めたか（起動のときは、人が止めたもの）、積んだと報告した搬送と運んでいるワークの組（搬送の終わりを、同じ搬送の番号とワークの ID で報告するため。再起動をまたいだ搬送の終わりは、報告しません）、扱ったイベントの ID（新しいほうから 1,000 件）。
- ワークの様子（`HostCellWorkState`：`AwaitingDesignation`・`WaitingForTransport`・`InTransport`・`Processing`・`ProcessingFinished`・`NeedsCheck`・`ReadyToExit`・`Lost`）は、ワークの記録の所在と進み具合から、問い合わせのたびに決めます（`HostCellReports.WorkOf`）。問い合わせは、窓口のロックを取らずに読みます（入庫の前に覚えた指定は、写しを読む）。
- 名前の補い
  - 取り消しの結果は `HostDesignationCancelResult`（取り消した `Canceled`、取り消す指定がない `NotDesignated`、もう運び始めた `AlreadyMoving`、画面で指定する現場 `DesignatedOnScreen`）、優先度の変更の結果は `HostPriorityChangeResult`、スタートの結果は `HostStartResult`（`Accepted`、`StoppedByPerson`、マップの3つ）。
  - 上位との通信の様子（画面から指定できるかの判断に使う）は `HostCellConnection`（上位とつながない設定 `NoHost`、`Connected`、`Disconnected`、起動してすぐの、まだわからない `Unconfirmed`）。`Unconfirmed` は、切れているとみなさない（入庫の指定をするもとが「上位」なら、画面からは指定させない。2026-12-16）。停止にしたのはだれかは `HostStopper`（`Host`・`Person`。Domain）。
  - 報告の中の値：入庫したワークの指定の様子 `HostEntryDesignation`、指定したのはだれか `HostDesignator`（`Host`・`Screen`）、工程の様子 `HostStepState`（`Started`・`Finished`）。セルの中の搬送の様子（`HostCellTransportReport`）で報告する進み具合は、積んだ・降ろした・終わった・中断した・取りやめた、だけです（ほかは、作るときに断ります）。

### オブジェクト（セルとしての窓口）

W-2 の指定 D-2 を入庫の前に受けて覚えていて、W-1（指定 D-1 を当てた）が、最初の工程の装置 AA0001 に降ろされたところです（上位へは、連番 5 まで届いている。値は例）。

```mermaid
classDiagram
    direction LR

    class cell["窓口 : HostCellLinkService"] {
        Hold = Running
        Reach = Reachable
    }
    class d1["D-1 : HostDesignation"] {
        Request = W-1 にレシピ R1、サイズ 12インチ、順位なし
        Answered = Designated
        Status = Applied
    }
    class d2["D-2 : HostDesignation"] {
        Request = W-2 にレシピ R1、サイズ 12インチ、優先度 1
        Answered = AwaitingEntry
        Status = AwaitingEntry
    }
    class queue["帳面 : HostReportQueue"] {
        LastSequence = 8
    }
    class r6["6 : HostReport"] {
        Content = セルの中の搬送の様子（搬送 1、W-1：降ろした）
    }
    class r7["7 : HostReport"] {
        Content = 所在の変化（W-1：AGV の中 → AA0001）
    }
    class r8["8 : HostReport"] {
        Content = 工程の進み具合（W-1：1番めの工程が AA0001 で始まった）
    }
    class sent["届いた報告（帳面から消した）"] {
        1 = 全体の状態（スタート）
        2 = 入庫した（W-1：LD0001、指定を待っている）
        3 = 指定を受けた（W-1：R1、上位）
        4 = セルの中の搬送の様子（搬送 1、W-1：積んだ）
        5 = 所在の変化（W-1：LD0001 → AGV の中）
    }

    cell --> d1 : 使い終えた指定も覚える
    cell --> d2 : 入庫を待っている
    cell --> queue
    queue --> r6 : まだ届いていない
    queue --> r7
    queue --> r8
    queue ..> sent : 連番は続きから
```

## 消耗品のスタンダードの窓口

消耗品のモードがスタンダード（`HostLink:ConsumableMode=Standard`）のときに、組み立てが組み込む窓口（`HostConsumableLinkService`。`IHostConsumableLink`）です（2026-12-16。M2c）。上位は、入れ物（プレート）を1つずつの ID で運ぶよう頼みます。仕様は docs/domain/host-link.md「消耗品のスタンダード」、通信の形は [docs/host-protocol.md](../../docs/host-protocol.md) の「消耗品の入れ物の搬送（消耗品のスタンダード）」です。仮に決めたものは、確認待ち C14 です。

- ワークの窓口とは別に組み込み、ワークのモードとは独立です（ワークがスタンダードでも、インテグレーテッドでも）。同じ報告の帳面（`HostReportChannel`）に足すので、連番は1つにつながります。
- AGV の3つの警報と全体の状態の報告は、ワークの窓口が報告するとき（ワークがスタンダードかコネクテッド）は任せ（`HostSystemReporting.LeftToWorkLink`）、そうでなければ、この窓口が報告します（`Reports`）。
- 入れ物の記録と受け渡し（許可に ID を添える、完了で照合する）は、消耗品の管理（`ContainerLedger`）が受け持ちます。この窓口は、頼みの判断（`HostContainerTransportRules`）、配車への搬送の頼み（要求元 `hostlink-consumables`）、取りやめ、外へ出た知らせ、問い合わせ、イベントを報告にすることを受け持ちます。

### システム構成（消耗品のスタンダード）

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

### ユースケース（消耗品のスタンダード）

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

### ドメインモデル（消耗品のスタンダード）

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

### オブジェクト（消耗品のスタンダード）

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

## DB のテーブル

| テーブル | 中身 |
|---|---|
| `commands` | 受けた頼み（コマンド ID ごと）。頼みの中身（ワークの ID、搬送先、添えた搬送元・優先度・必要時刻）、内部の番号、搬送元、配車の搬送（配車へ頼んでいなければ空：待たせている、頼まないまま終わった）、返した答え、進み具合、終わったか、受けた時刻。 |
| `reports` | 上位へ届く前の報告（連番ごと）。時刻、中身の種類と、種類ごとの項目。届いたら消します。セルとしての報告のために、列 `Recipe`（レシピの名前。「指定を受けた」だけ）、`Step`（何番めの工程か。工程の進み具合だけ）、`TransportId`（このシステムの搬送の番号。セルの中の搬送の様子だけ）を足しました（2026-12-15。ほかの報告では空）。 |
| `designations` | 上位から受けた入庫の指定（コマンド ID ごと。セルとしての窓口。2026-12-15 に追加）。ワークの ID、レシピ、サイズ、優先度（順位なしなら空）、受けたときに返した答え（`Answered`）、今の様子（`Status`：入庫を待っている、当てた、取り消した、入庫のときに当てられなかった）、受けた時刻。入庫を待って覚えている指定も、使い終えた指定も残します（同じコマンド ID の指定に、前の答えを返すため）。断った指定は、残しません。 |
| `report_counters` | 最後に付けた報告の連番（1行）。報告がすべて届いて消えても、続きから付けるため。 |
| `container_commands` | 受けた入れ物の頼み（コマンド ID ごと。消耗品のスタンダード。2026-12-16 に追加）。入れ物の ID、種類、搬送先、添えた搬送元・優先度・必要時刻、搬送元、配車の搬送、返した答え、進み具合、待っているわけ、終わったか、受けた時刻。入れ物の報告は `reports` に、ワークの報告と同じ列（ワークの ID の列に入れ物の ID）で残し、種類（`containerProgress`・`containerLocation`・`containerIdMismatch`）で分けます。 |
| `heard_equipment` | 知らせを受けたことのある相手（装置かローダー。種類とシリアルナンバーごと。コネクテッド）。まだ使っていない「受け入れできる」の知らせを受けた時刻（なければ空）と、受けたことのある知らせの種類（`HeardSignals`：`acceptance`・`work`・`both`。2026-12-15 に追加）。行がなければ、知らせをまだ一度も受けていません。 |
| `signaled_works` | 相手が知らせてきたワーク（装置は「加工が終わった」、ローダーは「入庫した」。コネクテッド）。相手、ワークの ID、知らせの順。運び出したら（ローダーは、取り出されても）消します。 |
| `process_runs` | 装置の加工の時間の実績（装置のシリアルナンバーと、古いほうからの順。コネクテッド）。始まり（AGV が降ろし終えた時刻）と終わり（「加工が終わった」を受けた時刻）。装置ごとに、直近 5回だけを残します（足すたびに、その装置のぶんを丸ごと入れ替える）。 |
| `pickup_waits` | 装置から取りに来るまで待った実績（コネクテッド）。装置のシリアルナンバー、「加工が終わった」を受けた時刻、AGV が積み終えた時刻。決めた日数（`HostLink:PickupWaitRetentionDays`）より古い記録は、新しい記録を足すときに消します。 |

- PostgreSQL のマイグレーションは `Infrastructure/Migrations`（`InitialHostLink`、`HostLinkStage2`、`HostLinkPreposition`、`HostLinkHeardSignals`、`HostLinkCell`、`HostLinkContainerCommands`）。SQLite は、今のモデルからテーブルを作ります。
  - `HostLinkContainerCommands`（2026-12-16）は、テーブル `container_commands` を作ります。
- 報告の帳面（`reports`・`report_counters`）は、組み立てが `HostLinkDatabase.OpenReportsAsync`（DB を使わないときは `InMemoryHostLink.CreateReportsAsync`）で1つだけ開き（`HostReportChannel`）、ワークの窓口（`OpenAsync`・`OpenCellAsync`）と消耗品の窓口（`OpenConsumablesAsync`）に渡します。窓口は、帳面を読み込んだり閉じたりしません（`SharesReports`）。
  - `HostLinkCell`（2026-12-15）は、テーブル `designations` を作り、`reports` に `Recipe`・`Step`・`TransportId` の列を足します（今ある行は、どれも空）。
  - `HostLinkHeardSignals`（2026-12-15）は、`heard_equipment` に `HeardSignals` の列を足します。今ある行は、覚えている知らせから決めます：「受け入れできる」だけを覚えていれば `acceptance`、知らせてきたワークだけを覚えていれば `work`、両方を覚えているときと、どちらも覚えていない（決められない）ときは `both`（今までどおり、どちらの知らせも待つ）。
- スタンダードで開いたときは、`heard_equipment`・`signaled_works`・`process_runs`・`pickup_waits` を読みません（コネクテッドで残した覚えがあっても、待たせず、先回りもしません）。
- セルとしての窓口（`HostLinkDatabase.OpenCellAsync`）が読み書きするのは、`designations`・`reports`・`report_counters` だけです（`commands` と、コネクテッドのテーブルは使いません）。搬送の頼みの窓口（`OpenAsync`）は、`designations` を使いません。
- `process_runs` と `pickup_waits` の時刻は、UTC の Ticks（整数）で残します（SQLite でも、時刻で絞れるようにするため）。起動のときに読む待ち時間は、直近 2日ぶんと、装置ごとの直近の1件だけです。

## 設定

| キー | 中身 | 既定 |
|---|---|---|
| `HostLink:WorkMode`・`HostLink:ConsumableMode` | 上位システムとの連携のモード。ワークは `Standard`・`Connected`・`Integrated`、消耗品は `Standard`・`Integrated` を選べます。 | `Integrated` |
| `HostLink:WorkHost` | ワークのインテグレーテッドで、上位とつなぐか（組み立ての設定 `WorkHostSetting`）。`None`（つながない。このコンテキストを組み込まない）か `Linked`（つなぐ。セルとしての窓口を組み込む）。読めない値と、つなぐのに上位の URL かキーがないときは、起動を止めます。スタンダード・コネクテッドでは、読みません。 | `None` |
| `HostLink:ReportCapacity` | 上位へ届く前の報告を、ためておく上限（件数）。超えたら古いものから捨てて、画面で知らせます。 | 10,000 |
| `HostLink:ReportRetryAfter` | 届かなかった報告を、送り直すまでの間隔。 | 10秒 |
| `HostLink:CheckInterval` | 送る報告がないあいだ、中身のない確かめを上位へ送る間隔。 | 30秒 |
| `HostLink:PrepositionGiveUpAfter` | 加工が終わる見込みの時刻（「加工が終わった」が来たあとは、加工が終わった時刻）を過ぎてから、その装置から積む頼みが来ないまま、先回りをやめるまでの時間（コネクテッド）。0 以下か読めない値なら、既定で動きます。 | 5分 |
| `HostLink:HoldLimit` | 装置の知らせを待たせている頼みの期限（コネクテッド。頼みを受けた時刻から数える。`HostHoldSettings`）。過ぎたら、知らせを待たずに配車へ頼みます。0 以下か読めない値なら、既定で動きます。 | 30分 |
| `HostLink:PickupWaitRetentionDays` | 装置から取りに来るまで待った時間の記録を残す日数（コネクテッド）。1 より小さければ、起動を止めます。 | 365日 |

- 上位の返事を待つ時間は、外部との通信を待つ時間（`External:CallTimeout`）と同じです。設定を読むのは、組み立て（[FlowHub.Api](../FlowHub.Api/README.md)）です。
- 報告を送る先の上位の URL（`HostLink:HostUrl`）と、上位からの窓口を守るキー（`HostLink:ApiKey`）は、通信の形の側（Gateway）の設定です。組み立てが確かめます。

## テスト

- 場所：`tests/FlowHub.HostLink.Tests`
  - `HostLinkModesTests.cs`：モードの3つの値、種類ごとに別々に持つこと、決めていない値では作れないこと
  - `HostTransportRulesTests.cs`：受けるか断るかの判断の表（搬送元の決め方、形の確かめ、断るわけ、同じコマンド ID、進み具合）
  - `HostReportRulesTests.cs`：報告の連番と上限、出来事を報告にする決まり、値の型の確かめ
  - `HostReportBookTests.cs`：順番どおりに送る、届かなければ決めた間隔で送り直す、上限を超えたら捨てて知らせる、再起動、ロックの外で送る、送る報告がないあいだの確かめ（間隔、連番を使わない、切れた・戻ったの知らせ）、起動したらすぐ報告か確かめを1回送る（届かなければすぐ切れている、結果が出るまではまだわからない）
  - `HostReachRulesTests.cs`：届いたかで、次の様子と知らせることを決める表
  - `HostWorkLinkServiceTests.cs`：頼みの受け付けから運び終えるまで（知らない ID を、ローダーにも装置にも記録する）、AGV を割り当てた、取りやめ、外へ出た知らせ、警報（受け渡しと AGV）、AGV の一覧、再起動（ワークの管理は本物、配車と交通整理と上位は代わり）
  - `HostHoldRulesTests.cs`：コネクテッドの、知らせの覚え（重なった知らせ、使い切る、忘れる）と、待たせるか配車へ頼むかの判断の表（知らせを受けていない装置、ローダー、搬送元と搬送先、先に運ぶ順、わけ）
  - `HostWorkLinkConnectedTests.cs`：コネクテッドの窓口（待たせる、知らせが来たら配車へ頼む、取りやめ、同じコマンド ID、運転の停止、押さえた知らせを手放す、知らせの重なりと遅れ、ローダーの知らせ、再起動、スタンダードでは受けない）
  - `HostProcessBookTests.cs`：コネクテッドの、時間の実績（加工の時間の数え方と直近 5回、真ん中の値、3回に足りなければ見積もらない、待ち時間の数え方とまとめ、今日の始まり）
  - `HostPrepositionRulesTests.cs`：コネクテッドの、先回りの判断の表（寄せ始める時刻、寄せられる AGV がいない、積む頼みがある、運転の停止、やめる時刻、「加工が終わった」の知らせで寄せるか・寄せたあとのやめる時刻、わけ）
  - `HostWorkLinkPrepositionTests.cs`：コネクテッドの窓口の先回り（実績が 3回たまるまでは「加工が終わった」の知らせで寄せる、見込みより早く終わったらその場で寄せる、積む頼みがもうあれば寄せない、見込みの前に寄せる、頼みが来たら終える、5分過ぎたらやめる、寄せ直し、運転の停止、取り除き、失敗、待ち時間の実績、再起動、スタンダードでは持たない。配車の寄せておく頼みは代わり `FakeApproaches`）
  - `HostLinkDatabaseTests.cs`：受けた頼み（配車へ頼んでいないものも）と報告、装置とローダーの知らせの覚え、時間の実績、上位から受けた指定（入庫を待っているものも、使い終えたものも）、セルとしての報告を DB（SQLite）に残して読み直す
  - `HostCellRulesTests.cs`：セルとしての窓口の判断の表（指定を受けるか断るかと確かめる順、同じコマンド ID、ワークの記録の断りを通信の言葉にする、指定の取り消し、画面から指定できるか、だれが止めたか、所在の変化を報告にする決まり、ワークの様子、作れない報告）
  - `HostCellLinkServiceTests.cs`：セルとしての窓口（入庫のあとの指定と入庫の前の指定、再起動しても残る、入庫のときに当てられなかった指定、同じコマンド ID、画面で指定する現場、切れているあいだだけの画面からの指定、指定の取り消し、優先度の変更、工程を順に加工して取り出されるまでの報告の順、報告しない搬送と重なった知らせ、警報、スタートと停止とだれが止めたか、問い合わせ。ワークの管理は本物、運転状態のポートと交通整理と上位は代わり。現場は `HostCellSite.cs`、ワークの動かし方は `HostCellTestWorks.cs`）
  - `HostContainerTransportRulesTests.cs`：消耗品のスタンダードの、入れ物の頼みを受けるか断るかの判断の表（確かめる順、知らない ID の記録、種類、搬送先が受けられるか、キャリア、同じコマンド ID）
  - `HostConsumableLinkServiceTests.cs`：消耗品のスタンダードの窓口（頼みから運び終えるまでの報告の順、照合の食い違い、取りやめ、外へ出た知らせと画面の取り除いた、問い合わせ、AGV の警報と運転の状態をワークの側に任せる、再起動。入れ物の記録は本物、配車と交通整理と上位は代わり。現場は `HostConsumableSite.cs`）
  - `HostConsumableDatabaseTests.cs`：受けた入れ物の頼みと入れ物の報告を DB（SQLite）に残して読み直す、ワークと報告の帳面を分け合う
- 流し方：`dotnet test --project tests/FlowHub.HostLink.Tests`
- 設定を読むことと、組み立てのテストは、組み立ての側（`tests/FlowHub.Api.Tests` の `HostLinkModeSettingTests.cs`、`HostConnectionSettingTests.cs`、`WorkHostSettingTests.cs`、`FlowHubSystemHostLinkTests.cs`、`FlowHubSystemWorkStandardTests.cs`、`FlowHubSystemWorkConnectedTests.cs`、`FlowHubSystemWorkPrepositionTests.cs`、`FlowHubSystemWorkCellTests.cs`）にあります。通信の形のテストは `tests/FlowHub.Gateway.Tests`（`HostEndpointsTests.cs`、`HostCellEndpointsTests.cs`、`HttpHostReportSinkTests.cs`）、仮の上位のテストは `tests/FlowHub.Simulator.Tests/HostSimulatorTests.cs` です。AGV を実際に走らせて通す確かめは `tests/FlowHub.LayoutSimulator.Tests`（`WorkHostLinkRunTests.cs`、`WorkCellRunTests.cs`）、PostgreSQL での確かめは `tests/FlowHub.IntegrationTests/HostLinkDatabaseTests.cs` です。
