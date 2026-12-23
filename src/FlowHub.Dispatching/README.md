# 配車（FlowHub.Dispatching）

搬送の要求の受け付け、要求の間の調停（優先度の順、同じなら必要時刻の順）、AGV の割り当て、搬送の実行（状態遷移）、急ぎの搬送への付け替え、空の AGV を寄せておく頼み（ワークのコネクテッドの先回り）、充電の判断、システムの運転状態（停止とスタート）を受け持ちます。**運ぶもの（消耗品やワーク）は知りません。** 2026-12-10 時点のコード（RV-16 で窓口を分けたあと）から描いています。

- プロジェクト：本体 `FlowHub.Dispatching`、公開の型 `FlowHub.Dispatching.Contracts`
- DB：スキーマ `dispatching`（`agv_types`、`agvs`、`charging_defaults`）。AGV の種類の充電の値、AGV のキャリアの種類、充電の既定値を残します。搬送と待ち行列はメモリーにだけ持ちます（再起動したら、頼んだ側が判断し直して頼み直す）。
- 全体の話は、ここには書き写しません。コンテキストの間の依存は [AGENTS.md](../../AGENTS.md) の「プロジェクトの構成」、仕様は [docs/domain/dispatching.md](../../docs/domain/dispatching.md) の「配車」「搬送の流れ」「急ぎの搬送への付け替え」「充電」、全体の図は [docs/diagrams/](../../docs/diagrams/README.md) にあります。

## システム構成

```mermaid
flowchart LR
    Planning["FlowHub.ToolPlanning、FlowHub.WorkPlanning<br/>（搬送を頼む・取りやめる、距離の見積もり）"]
    Holders["FlowHub.Consumables、FlowHub.Works<br/>（受け渡しの完了を伝える、<br/>許可を出してよいかを読む）"]
    Equipment["FlowHub.Equipment<br/>（取りやめを聞いて、出した許可を忘れる）"]
    HostLinkA["FlowHub.HostLink<br/>（上位の頼みの搬送。コネクテッドの先回り：<br/>空の AGV を寄せておく頼み）"]
    Api["FlowHub.Api<br/>（運転状態、搬送の一覧の操作、<br/>AGV の登録、マップの公開、画面への様子）"]

    subgraph dispatching["FlowHub.Dispatching"]
        Contracts["FlowHub.Dispatching.Contracts<br/>IDispatchingService、IDispatchingRegistry、<br/>IDispatchingStore、ITransportNumberStore、<br/>IAgvApproaches（寄せておく頼み）、<br/>ITransportPartnerUsage、TransportOrder、AgvTransportOrder、TransportId、<br/>ApproachOrder、ApproachId、<br/>TransportPriority、TransferReadiness、イベント"]
        Service["Application<br/>DispatchingService（窓口とロック）、<br/>ChargingCoordinator、ApproachCoordinator、<br/>TransferOverdueTimers、<br/>DispatchingNotices、DispatchingRegistry、<br/>DispatchingSubscriptions"]
        Domain["Domain<br/>Transport、TransportQueue、AgvLedger、AgvDispatch、<br/>AgvCharging、AgvAssigner、UrgentReassignment、<br/>Unassignable、UnassignableNotices、ParkingPlanner、LowestBatteryFirst、<br/>ChargingPortSelector、DispatchingListings、PathDistance、<br/>AgvApproachRules、AgvApproachBook"]
        Repo["Infrastructure<br/>DispatchingDatabase、DbDispatchingRegistryRepository、<br/>DbTransportNumberStore"]
    end

    Traffic["FlowHub.Traffic.Contracts<br/>（ITrafficService：AGV を動かす、AGV の様子）"]
    Map["FlowHub.Map.Contracts<br/>（IMapReader：公開中のマップ）"]
    BB["FlowHub.BuildingBlocks<br/>（IEventPublisher、IEventSubscriber）"]
    DB[("スキーマ dispatching<br/>agv_types、agvs、charging_defaults")]

    Planning -->|"IDispatchingService"| Contracts
    Holders -->|"IDispatchingService"| Contracts
    HostLinkA -->|"IDispatchingService、IAgvApproaches"| Contracts
    Contracts -.イベント（ApproachEnded など）.-> HostLinkA
    Equipment --> Contracts
    Api -->|"DispatchingService、IDispatchingRegistry"| Service
    Service -.実装.-> Contracts
    Service --> Domain
    Service --> Traffic
    Service --> Map
    Service --> BB
    Service --> Repo --> DB
    Traffic -.イベント（着いた、キャリア、止まった、異常、充電残量など）.-> Service
    Contracts -.イベント（受け渡しの許可、完了、中断、取りやめなど）.-> Planning
    Contracts -.イベント.-> Holders
    Contracts -.イベント（TransportCanceled）.-> Equipment
    Contracts -.イベント.-> Api
```

- 要求には、要求元、運ぶものの参照（中身のわからない ID）、搬送元と搬送先、キャリアの種類、優先度、必要時刻を持たせます。公開するイベントには要求元を入れ、各コンテキストは自分の頼んだ搬送のイベントだけを扱います。
- ほかのコンテキストは `IDispatchingService` だけを使います。搬送の一覧と中断した搬送の操作は `IInterruptedTransports`、運転状態と AGV の登録は `DispatchingService` の公開メソッドで、どちらも組み立て（`FlowHub.Api`）だけが呼びます。
- 交通整理への頼みは `ITrafficService`、マップは `IMapReader`、時刻とタイマーは `TimeProvider` を、コンストラクターで受け取ります。
- `DispatchingService` は、入り口とロック、搬送の状態遷移が返したことの実行（`ExecuteAsync`）、後始末を受け持ちます。そのほかは、Application の協力者に分けています（ロックは持たず、窓口のロックの中から呼びます）。

| 協力者 | 受け持つこと |
|---|---|
| `ChargingCoordinator` | 充電ポートを探して向かわせる、なければ待たせて知らせる、空いた充電ポートを待っている AGV に回す |
| `ApproachCoordinator` | 寄せておく頼み（空の AGV を1台、受け渡しパネルの手前のパネルへ寄せる）。寄せた AGV を使えなくなったら（搬送を割り当てた、充電、異常、オートでなくなった、運転の停止、寄せた先にいなくなった）、頼んだ側へ知らせる |
| `TransferOverdueTimers` | 受け渡しが終わらないと知らせるタイマー（搬送ごとに作り直し、番号で古いものを見分ける） |
| `DispatchingNotices` | イベントにメタデータ（相関 ID、時刻）を付けて公開する |
| `DispatchingQueries` | 公開中のマップと、移動コストの読み方（協力者で共通） |

### 公開しているもの（Contracts）

| 種類 | 型 | 中身 |
|---|---|---|
| 窓口 | `IDispatchingService` | 搬送を頼む（`RequestTransportAsync`、`RequestTransportFromAgvAsync`。後者は結果の型 `AgvTransportRequestResult` で返し、AGV がどこで止まるかわからなければ `Refused(StopPositionUnknown)` で断る。2026-12-17）、取りやめる（`CancelAsync`。範囲 `TransportCancelScope` で、割り当て前だけか、どの段階でもかを選ぶ。2026-12-21 に1つにした）、受け渡しの完了を伝える（`ReportTransferCompletedAsync`）、許可を出してよいか（`TransferReadinessOf`）、運転状態（`IsRunning`）、距離の見積もり（`EstimateDistanceAsync`。まとめて頼むなら `EstimateDistancesAsync`：1回のロックで、始まりごとに1回だけ経路を調べる。`PathDistance.ShortestTo`。2026-12-21。R17） |
| 窓口 | `IInterruptedTransports` | 搬送の一覧（`ListTransports`）と、中断した搬送のやり直し・取りやめ（`RetryInterruptedAsync`・`CancelInterruptedAsync`）。いま選んでよいか（`InterruptedReadiness`）の決まりは `InterruptedReadinessRule` の1か所で、配車と画面が同じものを使う |
| 窓口 | `IDispatchingRegistry` | AGV の種類の充電の値、充電の既定値、AGV の種類とキャリアの種類の登録（DB に残す） |
| 窓口 | `ITransportPartnerUsage` | まだ終わっていない搬送（割り当て待ちも、割り当てたあとも、中断したものも）が、その受け渡しの相手を搬送元か搬送先にしているか（`HasTransportWith`。受け渡しの相手の登録が、受け渡しパネルを変えてよいかを確かめる。2026-12-17） |
| 窓口 | `IAgvApproaches` | 寄せておく頼み（docs/domain/host-link.md「コネクテッドの中身」の「先回り」。上位との連携が使う）：いま頼めば寄せる AGV が動く時間の見積もり（`EstimateApproachAsync`）、空の AGV を1台寄せる（`RequestApproachAsync`）、取りやめる（`CancelApproachAsync`）。頼みは `ApproachOrder`（要求元、近くへ寄せる受け渡しパネル、キャリアの種類）、答えは `ApproachStarted`（番号 `ApproachId`、寄せる AGV、寄せる先、選んだわけ）か `ApproachNotStarted`（わけ `ApproachRefusal`）。配車は、何のために寄せるかを知りません |
| 頼みの形 | `TransportOrder`、`AgvTransportOrder` | 受け渡しパネルからの搬送と、ものを積んだまま止まった AGV からの搬送 |
| 値の型 | `TransportId`、`CarrierTypeId`、`TransportPriority`（`First`、`Rank(n)`、`Unranked`）、`TransportPriorityOrder`、`TravelDistance`、`DistanceStart`、`ChargePercent` | 作るときに検証します |
| 結果 | `TransportCancelResult`、`TransferCompletionResult`、`InterruptedTransportResult`、`AgvRemovalResult`、`AgvTypeChangeResult`、`TransferReadiness`（決まりは `TransferReadinessRule`）、`InterruptedReadiness`（決まりは `InterruptedReadinessRule`） | 業務上の断りは、結果の型で返します |
| 画面への形 | `TransportListing`、`AgvAssignment`、`TransportProgress`（`WaitingForAgv`、`AssignedTo`）、`AssignmentSource`（`SourceTransferPoint`、`SourceAgv`）、`AssignedTransportStage` | 搬送の一覧と、AGV ごとの割り当て |

公開するイベントは、次の17個です（`DispatchingEvents.cs` の16個と、`AgvApproaches.cs` の `ApproachEnded`）。

| イベント | いつ |
|---|---|
| `TransferPermissionRequested` | 受け渡しの段階に入った（要求元に、相手へ許可を出してほしい） |
| `TransferOverdue` | 受け渡しを始めてから決めた時間を過ぎても、完了が届かない（受け渡しごとに1回） |
| `TransportAssigned` | 搬送に AGV を割り当てた（割り当てるたびに1回。要求元と AGV を添える。付け替えで外した搬送には出さず、あとで割り当て直したら、また出す。上位との連携が「AGV を割り当てた」と報告する。2026-12-14） |
| `TransportCompleted` | 搬送が完了した |
| `TransportCanceled` | 割り当てたあとの搬送を取りやめた（積んだままか、所在がわからなくなったかを持つ） |
| `TransportCanceledBeforeAssignment` | 割り当て前の搬送を取りやめた（待ち行列から外した。画面からの取りやめでも、頼んだ側が覚えと予約を片づけられるように、要求元を添えて知らせる。2026-12-14） |
| `TransportInterrupted` | AGV の異常か、経路がなくて中断した |
| `TransportReassigned` | 急ぎの搬送のために、まだ積んでいない AGV を付け替えた |
| `TransportUnassignable` | 割り当て待ちの搬送に、運べる AGV がいない（わけが変わるたびに1回） |
| `TransportReportMismatched` | 搬送の段階と合わない知らせが届いた（状態は変えない） |
| `UnknownTransportReported` | 知らない搬送（忘れた搬送など）に、遅れた取りやめか受け渡しの完了が届いたので捨てた（組み立てがログに残すだけ。画面には出さない） |
| `MoveBlocked` | 予約が取れずに止まっている |
| `AgvMoveRefused` | 動かそうとしたが、全台の計画に入らない AGV（マニュアル、ロック、切り離し）なので、交通整理が断った（切り替えと入れ違い。ログだけ。2026-12-21） |
| `NoChargingPortAvailable` | 行ける充電ポートがない |
| `LoadedAgvWaitingForCharge` | ものを積んだまま止まった AGV が、充電を先にして、積んだまま充電を待つ（待ちはじめに1回） |
| `NoParkingSpace` | 停止にしたとき、止める先が空いていなかった |
| `OperationStarted` | 運転状態がスタートになった |
| `ApproachEnded` | 寄せておく頼みが、配車の側のわけで終わった（要求元、寄せていた AGV、わけ `ApproachEndReason`：搬送に譲った、充電、AGV を使えない、運転の停止、寄せた先にいなくなった。頼んだ側の取りやめでは出さない。上位との連携が、寄せ直すかを決める。2026-12-14） |

購読するイベントは、交通整理の9個です（`Application/Subscriptions.cs` に明示）：`AgvArrived`、`CarrierLowered`、`CarrierRaised`、`AgvStopped`、`AgvResumed`、`AgvFaulted`、`AgvPositionResetCompleted`、`AgvBatteryChanged`、`ChargingPortReleased`。

## ユースケース

```mermaid
flowchart LR
    PlanningA["搬送計画<br/>（消耗品、ワーク）"]
    HoldersA["消耗品の管理、ワークの管理"]
    Operator["運用（画面）"]
    TrafficA["交通整理（イベント）"]
    Timer["タイマー"]

    subgraph dispatching["FlowHub.Dispatching"]
        U1(["搬送を頼む（受け渡しパネルから、<br/>積んだまま止まった AGV から）"])
        U2(["割り当て前の搬送を取りやめる"])
        U3(["搬送を取りやめる（割り当てたあとも）"])
        U4(["待ち行列から AGV を割り当てる<br/>（優先度 → 必要時刻、近い AGV）"])
        U5(["運べる AGV がいなければ知らせる"])
        U6(["搬送を進める（移動、キャリア、<br/>受け渡しの許可を頼む）"])
        U7(["受け渡しの完了を受ける"])
        U8(["受け渡しが終わらなければ知らせる"])
        U9(["中断した搬送をやり直す・取りやめる"])
        U10(["充電に向かわせる・空いたポートへ回す"])
        U11(["運転状態をスタート・停止にする<br/>（停止で待機パネルへ止める）"])
        U12(["受け渡しの許可をいま出してよいかを答える"])
        U13(["経路の距離を見積もる"])
        U14(["急ぎの搬送へ、まだ積んでいない<br/>AGV を付け替える"])
        U15(["AGV を登録する・外す、<br/>キャリアと充電の値を変える"])
        U16(["コントロールステータスを切り替える"])
        U17(["停止中だけマップを公開させる"])
        U18(["空の AGV を1台、受け渡しパネルの<br/>手前のパネルへ寄せておく（見積もり、頼み、取りやめ）"])
        U19(["寄せた AGV を使えなくなったら知らせる<br/>（搬送に譲った、充電、運転の停止など）"])
    end

    HostLinkU["上位との連携<br/>（コネクテッドの先回り）"]
    HostLinkU --> U1
    HostLinkU --> U3
    HostLinkU --> U18
    U4 -.extend.-> U19
    U10 -.extend.-> U19
    U11 -.extend.-> U19

    PlanningA --> U1
    PlanningA --> U2
    PlanningA --> U3
    PlanningA --> U13
    HoldersA --> U7
    HoldersA --> U12
    Operator --> U3
    Operator --> U9
    Operator --> U11
    Operator --> U15
    Operator --> U16
    Operator --> U17
    TrafficA --> U6
    TrafficA --> U10
    U1 -.include.-> U4
    U4 -.extend.-> U5
    U4 -.extend.-> U14
    Timer --> U8
```

- 割り当てた AGV の最初の動作が「その AGV を動かす」なら、`ITrafficService.MoveAgvForTransportAsync` で、搬送があることを知らせるのと動かすのを1回で頼みます（全台の計画を2回立てないため。2026-12-19）。それ以外は、`SetHasTransportAsync` で知らせてから、その動作を出します。
- AGV の位置は、交通整理の公開の型 `KnownAgvPosition`（パネルと向き）で受け取ります。配車はルーティングを参照しません（2026-12-19）。
- 割り当てをやり直すきっかけは、搬送を頼まれた、搬送が終わった・取りやめた、AGV が空いた（アラームクリア、位置リセットの完了、コントロールステータスの切り替え、通信が戻った `AgvContactRestored`）、充電残量がわかった・回復した、スタートにした、です。どれも `AssignWaitingAsync` を通ります。
- 通信が切れているおそれのある AGV（`AgvView.ContactMaybeLost`）は、待機中の候補にも付け替えの候補にもしません（`AgvDispatch.CandidateFrom`。今の搬送はそのまま。docs/domain/traffic.md「AGV との通信」）。
- 急ぎの搬送への付け替えは、待機中の AGV で割り当てられなかったときだけ試します。外せるのは、搬送元へ移動の段階で、一時停止中でなく、取りやめを頼まれておらず、まだ一度も外されていない搬送です（`Transport.CanBeReleased`）。外す搬送は、優先度が一番低いもの、同じなら急ぎの搬送元に近い AGV の順に選びます（`UrgentReassignment.Choose`）。
- 充電しているまま充電ピンを離れた AGV（位置リセット、マニュアル操作、マップの公開）は、位置リセットの完了、オートか割り当て停止への切り替え、スタートのときに確かめ、「充電ポートを探す」に戻します（`AgvCharging.OnRelocated`）。
- 停止中は、割り当て、充電に向かわせること、次のコマンドを出すことをしません。取りやめに要るコマンドだけは出します。
  - 停止で止める先（待機パネルなど）へ動かした搬送の AGV が、そこに着いた知らせは、段階と合わないとしません（`Transport.ParkAt`。スタートしたら忘れます）。
  - 止める先へ動かそうとして経路がない（`MoveResult.NoRoute`）ときは、止める先が空いていないときと同じく、止まれる最初の位置で止めて `NoParkingSpace` で知らせます（2026-12-12 に決定）。ほかの止める先は試しません。向かわなかった止める先は、あとの AGV が使えます。
- 位置リセットの完了では、搬送の一時停止（緊急停止のわけ）も外します（交通整理は、位置リセットで緊急停止も解いているため）。中断した搬送はコマンドを出さず、やり直したあとなら、出さずにおいた続きを出します。
  - 位置リセットの完了が届いたとき、キャリアの上げ下げのコマンドを出していたら（上げ下げの5つの段階で、出さずにおいたのでなければ）、交通整理は位置リセットで上げ下げを捨てているので、その搬送を「受け渡しの途中で中断した」にして `TransportInterrupted` で知らせます（`Transport.OnCarrierCommandDiscarded`。積んだか降ろしたかわからないので、やり直せず、取りやめると所在不明 `CargoLost`。2026-12-12 に決定）。緊急停止したかどうかによりません（交通整理の `AgvTravel.ResetPosition` は、緊急停止せずに位置リセットしたときも、まだ AGV に渡していない上げ下げを捨てるため）。交通整理には手を入れず、位置リセットの完了（`AgvPositionResetCompleted`）で見分けます。この中断には相手の完了を待っていないので、あとから届いた受け渡しの完了は段階と合わない知らせです。
  - 上げ下げのコマンドを出したあとに「異常」（`AgvFaulted`）になったときも、同じく「受け渡しの途中で中断した」にします（`Transport.Interrupt`。2026-12-12 に決定）。そのあとの位置リセットの完了では、もう中断しているので、2回は知らせません。
- 中断した搬送に、もう一度「異常」が届いても、何もしません（中断した段階と、受け渡しの途中で中断した覚えを残します）。
- 受け渡しの途中で中断した搬送に、あとから相手の完了が届いたら、完了を正として受け渡しは済んだと記録し（積んだ、または降ろした）、受け渡しの途中で中断した覚えを解きます（`Transport.OnTransferCompleted`。中断したまま、何も頼みません。段階と合わないとはしません）。やり直せるようになり、取りやめても所在不明（`CargoLost`）にしません（積み込みのあとなら積んだまま止まった、降ろしのあとなら完了）。受け渡しの途中でないところで中断した搬送への完了は、段階と合わない知らせです。
- AGV 自身が搬送元の搬送は、中断しているものも重なりに数えます（同じ AGV に2つめを受け付けません）。割り当ての前に、その AGV がまだそのものを積んでいるかを確かめ（`AgvLedger.StillHolds`）、積んでいなければ割り当てずに取りやめて、`TransportCanceled`（積んでいない）で知らせます（`TransportQueue.CancelUnheld`）。
- ものを積んだまま止まった AGV（取りやめで積んだまま、一部だけ降ろして完了）の充電残量が下がったら、届ける・返すより充電を先にします（割り当ての候補は、充電が済むまで空いていないものとするので、AGV 自身が搬送元の搬送も、充電のあとに割り当てます）。充電を始めたとき（`AgvDispatch.StartsChargingWhileLoaded`）に1回、`LoadedAgvWaitingForCharge` で知らせます。
- 移動の結果（`MoveResult`）は、搬送と充電のそれぞれで1つの `switch` で扱い、知らない値は例外にします。充電ポートへの移動で経路が見つからないときは、行ける充電ポートがないときと同じく、その場で待たせて `NoChargingPortAvailable` で知らせます。

## ドメインモデル

```mermaid
classDiagram
    class Transport {
        <<搬送：状態遷移>>
        TransportId Id
        TransportStage 段階
        AgvSerialNumber? 割り当てた AGV
        TransportStage? 中断した段階
        bool 一時停止中
        bool 外してよい
        Assign(AGV)
        Release()
        ParkAt(止める先)
        RequestCancel()
        Interrupt()
        OnCarrierCommandDiscarded() 位置リセットで上げ下げが捨てられた
        Retry(キャリアが上がっているか)
        CancelInterrupted()
    }
    class TransportRequest {
        string 要求元
        string[] 運ぶものの参照
        TransferPoint 搬送元
        TransferPoint 搬送先
        CarrierTypeId キャリアの種類
        TransportPriority 優先度
        DateTimeOffset 必要時刻
        AgvSerialNumber? 搬送元の AGV
        bool 降ろしたあとも積んだまま
        TransportId? 積んだ搬送（AGV から）
    }
    class TransferPoint {
        PanelId 受け渡しパネル
        string 受け渡しの相手
    }
    class TransportQueue {
        <<待ち行列：優先度 → 必要時刻 → 頼まれた順>>
        Add(頼み)
        Cancel(番号)
        CancelUnheld(まだ積んでいるか) もう積んでいない AGV からの搬送を取りやめる
        AssignWaiting(候補) 割り当てと付け替え
        IsCrowded(搬送) 搬送元か搬送先へ上限まで向かっているか
    }
    class Assignment {
        Transport 割り当てた搬送
        TransportAction[] 頼むこと
        Transport? 外した搬送
    }
    class TransportStage {
        <<enumeration>>
        Waiting
        MovingToSource
        LoweringAtSource
        TransferringAtSource
        RaisingAtSource
        MovingToDestination
        LoweringAtDestination
        TransferringAtDestination
        RaisingAtDestination
        Completed
        Interrupted
        RaisingForRetry
        Canceled
    }
    class PauseReason {
        <<enumeration>>
        AgvStopped
        OperationStopped
    }
    class TransportAction {
        <<Transport が返すやること>>
        MoveAgv・LowerCarrier・RaiseCarrier・
        RequestTransferPermission・StopAgv・
        NotifyCompleted・NotifyInterrupted・NotifyCanceled
    }
    class AgvLedger {
        <<AGV の台帳>>
        Register(AGV)
        Unregister(ID) AgvRemovalResult
        HolderOf(搬送) 割り当てている AGV
        FinishTransport(AGV, 積んだ搬送, 積んだままか)
        RememberCargo(積んだ搬送, AGV)
        TryGetCargoHolder(積んだ搬送)
        StillHolds(AGV からの頼み) まだ積んでいるか
    }
    class AgvDispatch {
        <<AGV 1台の配車での様子>>
        AgvSerialNumber Id
        CarrierTypeId キャリアの種類
        ChargingPolicy 充電の値（AgvCharging が持つ）
        bool 積んでいる
        ChangeCarrier()・ChangePolicy()
        Assign(搬送, 外した搬送)
        FinishTransport(積んだままか)
        CandidateFrom(交通整理の様子)
    }
    class AgvCandidate {
        <<割り当ての候補>>
        bool 待機中
        bool 付け替えてよい
        int 充電残量
        long 累計の走行距離
    }
    class AgvCharging {
        ChargingState 状態
        int? 充電残量
        PanelId? 充電ポート
    }
    class ChargingState {
        <<enumeration>>
        Normal
        PendingAfterTransport
        SeekingPort
        WaitingForPort
        GoingToPort
        Charging
    }
    class TransportPriority {
        <<First・Ranked(n)・Unranked>>
    }
    class AgvAssigner {
        <<純粋な関数>>
        Choose(候補) 近い AGV を選ぶ
    }
    class UrgentReassignment {
        <<純粋な関数>>
        Choose(搬送中の AGV) 付け替える AGV と外す搬送
    }
    class Unassignable {
        <<純粋な関数>>
        Of(AGV の様子) 運べる AGV がいるか
        ReachOf() 搬送元へ行けるか
    }
    class UnassignableNotices {
        <<知らせたわけ>>
        ShouldNotify(搬送, 待っているもの)
    }
    class DispatchingListings {
        <<純粋な関数>>
        Assignments(台帳)
        Transports(台帳, 割り当て待ち)
        ReadinessOf(台帳, 搬送, 運転状態)
    }
    class TransferReadiness {
        <<enumeration>>
        Ready
        SystemStopped
        Paused
        Interrupted
        NotTransferring
    }

    TransportQueue "1" o-- "*" Transport : 頼まれた搬送（割り当て待ちは段階で決まる）
    TransportQueue ..> Assignment : 返す
    TransportQueue ..> AgvAssigner : 待機中の AGV から選ぶ
    TransportQueue ..> UrgentReassignment : 選べなければ付け替える
    Transport "1" *-- "1" TransportRequest
    TransportRequest --> TransferPoint
    TransportRequest --> TransportPriority
    Transport --> TransportStage
    Transport --> PauseReason : 一時停止の理由
    Transport ..> TransportAction : 状態を進めて返す
    AgvLedger "1" o-- "*" AgvDispatch : 登録した AGV
    AgvDispatch "1" o-- "0..1" Transport : 割り当てている
    DispatchingListings ..> AgvLedger : 一覧を作る
    Unassignable ..> UnassignableNotices : 知らせるか
    AgvDispatch "1" *-- "1" AgvCharging
    AgvDispatch ..> AgvCandidate : 作る
    AgvAssigner ..> AgvCandidate
    UrgentReassignment ..> AgvCandidate
    AgvCharging --> ChargingState
    Transport ..> TransferReadiness : 許可を出してよいか
```

- 判断は Domain の純粋な関数で行い、交通整理への頼みとイベントは `DispatchingService` が行います。

| 判断 | どこ |
|---|---|
| 搬送の状態遷移と、次に頼むこと | `Transport`（`TransportAction` の一覧を返す） |
| 待ち行列の順と、割り当て | `TransportQueue.AssignWaiting`、`AgvAssigner.Choose` |
| 同じ受け渡しパネルへ同時に向かわせる台数の上限 | `TransportQueue.IsCrowded`（`MaxAgvsPerSource`、`MaxAgvsPerDestination`。2026-12-22） |
| 段階ごとの性質（画面に出す段階、移動・キャリアの上げ下げ・受け渡しの段階か） | `TransportStages`（段階を足すときに直す表。2026-12-21） |
| 積み荷の位置と中断の種類 | `Transport` の `CargoPosition`（搬送元・AGV の上・搬送先）と `Interruption`（中断した段階と、やり直せるか・受け渡しの途中か）。bool の組み合わせから直した（2026-12-21） |
| 急ぎの搬送への付け替え | `UrgentReassignment.Choose`、`Transport.CanBeReleased`、`AgvCandidate.CanBeReassignedTo` |
| 運べる AGV がいるか | `Unassignable.Of`（`WaitingFor` を返す）、`Unassignable.ReachOf`（搬送元へ行けるか） |
| 運べないことを知らせるか（わけが変わるまで1回） | `UnassignableNotices.ShouldNotify` |
| 充電に向かう・戻す | `AgvCharging`（`ChargingDecision` を返す）、`ChargingPolicy` |
| 向かう充電ポート | `ChargingPortSelector.Choose` |
| 空いた充電ポートを待っている AGV に探させる順 | `ChargingPortSelector.OrderWaiting` |
| 画面への一覧（割り当て、搬送）と、許可を出してよいか | `DispatchingListings` |
| AGV の割り当て・搬送の終わり・キャリアと充電の値の置き換え | `AgvDispatch` のメソッド（外から状態を書き換えない） |
| 停止にしたときに止める先 | `ParkingPlanner` |
| 一時停止の外し方 | `TransportResumption.Resume`（理由を外す `Transport.RemovePause` のあと、要れば、もう一度行き先へ向かわせる） |
| 近い順、充電残量が少ない順（取り合うとき） | `AgvAssigner.NearestFirst`、`LowestBatteryFirst.Order` |
| 経路の距離（目安） | `PathDistance`（マップの版ごとに、つながりを1回だけ組み立てる） |

### ロックと後始末

- `DispatchingService` は、1つの `SemaphoreSlim`（`_gate`）で、処理を1つずつ順に行います。非同期の入り口は `RunAsync` を、同期の入り口（`RegisterAgv`、`ListTransports`、`TransferReadinessOf` など）は `Run` を通り、同じロックを取ります（例外は、ロックの外で公開の処理を行う `PublishMapWhileStoppedAsync` だけです）。
- 協力者（`ChargingCoordinator`、`TransferOverdueTimers` など）と台帳（`AgvLedger`）はロックを持たず、窓口のロックの中からだけ呼びます。タイマーの時間が過ぎたときも、`RunAsync` でロックを取ってから確かめます。
- ロックの中から、交通整理（下のコンテキスト）を呼びます。順番は「配車 → 交通整理」です。交通整理は配車を呼びません（イベントで知らせます）。
- イベントは、ロックの中で `IEventPublisher` に渡します。本番の `InProcessEvents`（BuildingBlocks の入り口）は、渡されたイベントをためておき、あとで届けるので、購読者が配車を呼び返してもロックは重なりません。
- 搬送が終わった・取りやめたときの後始末は `OnTransportFinishedAsync` にまとめています（割り当てを外して積んだままかを覚える `AgvLedger.FinishTransport`。積んだままなら、積んだまま止まった AGV として、そのものを積んだ搬送で覚え、積んでいなければ、その AGV を指す覚えをすべて消す。交通整理に搬送がなくなったと知らせる、待っていた充電に向かわせる、割り当てをやり直す）。
- 割り当てのあとは、いつも `NoticeUnassignableAsync` で、運べる AGV がいない搬送を確かめます。
- マップの公開は `PublishMapWhileStoppedAsync` を通します。停止中だけ受け付け、公開しているあいだのスタートは `OperationStartResult.MapPublishing` で断ります。今の版のマップが今の検証の決まりに合わない（`IMapReader.CurrentProblems` が空でない）あいだのスタートは、`MapNeedsRepublish` で断ります。マップをまだ公開していないときのスタートは、`MapNotPublished` で断ります（どれも状態を変えません）。公開の処理そのものは、ロックの外で行います。

### メモリーに持つ状態

| 状態 | 中身 |
|---|---|
| `_queue`（`TransportQueue`） | 頼まれた搬送の置き場（1か所。2026-12-21）と、割り当て待ちの並び（段階が割り当て待ちの搬送を並べる）。搬送の番号もここで振ります |
| （`_queue` の中） | 頼まれた搬送は、番号から引けます（`TryGet`）。終わった（完了した、取りやめた）搬送は、`FinishedTransportsKept`（既定 1000 件）まで覚え、古いものから忘れる。忘れた搬送は、知らない搬送として扱う（遅れた取りやめ `CancelAsync` と受け渡しの完了 `ReportTransferCompletedAsync` は、結果の型の `UnknownTransport` で返し、`UnknownTransportReported` を出して捨てる。2026-12-11 に決定。割り当て前だけの取りやめも同じ。2026-12-21。中断した搬送のやり直し・取りやめは、今までどおり例外） |
| `_agvs`（`AgvLedger`） | AGV ごとの `AgvDispatch`（キャリアの種類、充電、割り当てている搬送、積んだままか）と、そのものを積んだ搬送と、積んだまま止まっている AGV（取りやめで積んだまま止まった、一部だけ降ろして完了した）。積んでいない AGV と、外した AGV を指す覚えは残さない |
| `_unassignableNoticed`（`UnassignableNotices`） | 運べる AGV がいないと知らせた搬送と、そのわけ |
| `_transferTimers`（`TransferOverdueTimers`） | 受け渡しが終わらないと知らせるタイマー |
| `_approaches`（`ApproachCoordinator` の中の `AgvApproachBook`） | 続いている寄せておく頼み（番号、頼み、寄せる AGV、寄せる先、着いたか）。1台の AGV は、同時に1つの頼みでだけ寄せる |
| `_running`、`_mapPublications` | 運転状態と、公開中のマップの数 |

再起動すると、これらはなくなります。AGV の登録（DB）は組み立てが読み直して `RegisterAgv` で渡し、搬送は頼んだ側が頼み直します。寄せておく頼みは、頼み直しません（先回りは、やり直さない）。

### 寄せておく頼み（先回り）

仕様は、docs/domain/dispatching.md「寄せておく頼み」と、docs/domain/host-link.md「コネクテッドの中身」の「先回り」。

- **寄せる先** は、受け渡しパネルに隣り合う通常パネルです（`AgvApproachRules.SpotOf`。受け渡しパネルは、ふさぎません）。選べなければ、寄せません。
- **寄せる AGV** は、搬送の割り当ての候補（`AgvDispatch.CandidateFrom`）のうち、搬送を割り当ててよく、ものを積んでおらず、キャリアの種類が合い、ほかへ寄せていないもので、寄せる先に一番近い1台です（`AgvApproachRules.Choose`。近さが同じなら、搬送の割り当てと同じ順）。いなければ、待たずに断ります（頼んだ側が、頼み直します）。
  - **その条件の AGV が、頼まれた受け渡しパネルにもういれば**（降ろしたまま、空で止まっている）、ほかの AGV より先に選び、**動かさずに、寄せ終えたものとして覚えます**（2026-12-15。`AgvApproachChoice.Chosen.Spot` が、手前のパネルではなく、その受け渡しパネルになる。`MoveAgvAsync` を呼ばない。見積もりの動く時間は 0）。どかされたら、ほかの寄せ終えた AGV と同じく、寄せた先にいないことで気づいて終えます。
- 走らせるのは、交通整理のふつうの移動（`ITrafficService.MoveAgvAsync`。搬送のない移動）です。**走行の安全は、今までどおりパネルの予約で守ります。** 交通整理には「搬送がある」と知らせないので、寄せた AGV が通り道を塞いだら、交通整理が待機パネルへどかします。
- **寄せた AGV は、割り当ての候補のまま** です。寄せる先へ走っている途中でも、空いているものとして候補にします（`CandidateFrom` の `approaching`）。搬送を割り当てたら、寄せは終わりで、行き先は、交通整理が、渡した区間を走り終えたところから搬送元へ変えます（急ぎの搬送への付け替えと同じ）。
- 寄せは、搬送を割り当てた、充電が要るようになった、異常になった、オートでなくなった、運転を停止にした、で終わり、`ApproachEnded` で知らせます。登録から外した AGV と、寄せ終えたのに寄せた先にいない AGV（どかされた）は、知らせが来ないので、次に寄せておく頼みを見直すとき（割り当てのやり直し、見積もり、頼み、取りやめ）に気づいて終えます（`ApproachCoordinator.EndLostAsync`）。緊急停止では、終えません。
- 頼んだ側の取りやめでは、寄せている途中の AGV を止めます（`StopAgvAsync`。渡した区間を走り終えたところで止まる）。寄せ終えた AGV は、動かしません。

### タイマー

- 受け渡しが終わらないと知らせるタイマーだけです（`TransferOverdueTimers`）。受け渡しの許可を頼むたびに、`TimeProvider.CreateTimer` で搬送ごとに作り直します（`Start`）。
- 時間は `TransferOverdueAfter`（既定5分。組み立てが設定から渡す）です。
- 古いタイマーは番号（`TransferOverdueTicket`）で見分けます。時間が過ぎたとき、窓口がロックを取り、`TryEnd` で今のタイマーかを確かめ、同じ受け渡しの段階のままなら、`TransferOverdue` を1回だけ公開します。公開したら、ロックを外してから、組み立てがつないだ後始末（`AttachAfterBackgroundWork`。イベントを届ける。交通整理と同じつなぎ方）を呼びます。次のリクエストや知らせを待たずに、画面に届けるためです（公開しなかったときは呼びません。FX-10）。
- 時間が過ぎたときの処理は、だれも待たずに走ります（投げっぱなし）。処理で起きた例外は、組み立てがつないだ口（`AttachTimerFailures`）へ、どの処理か（`受け渡しが終わらないかの確かめ（transport:番号）`）を添えて渡します。組み立ては、ログと画面で知らせます（イベントを受けた処理の失敗と同じ扱い。自動ではやり直しません）。口をつないでいなければ、例外はタイマーの処理のタスクに残ります。
- `RequestTransportsAsync` は、まとめて頼まれた搬送を、番号を1回で残してから全部待ち行列に入れ、割り当て（`AssignWaitingAsync`）を1回だけ行います。`RequestTransportAsync` は、1件だけの束として同じ道を通ります（2026-12-21。R17）。
- `RequestTransportAsync` で、待ち行列に入れたあとの割り当て（`AssignWaitingAsync`）が例外になったときは、受け付けた搬送の番号を返し、例外は組み立てがつないだ口（`AttachAssignmentFailures`）へ、どの処理か（`搬送 transport:番号 を受け付けたあとの AGV の割り当て`）を添えて、ロックを外してから渡します（2026-12-17。H13。頼んだ側が予約を戻して2回頼まないように）。組み立ては、ログと画面（管理者）で知らせます。口をつないでいなければ、今までどおり例外を返します。
- 走っている処理は `TransferOverdueTimers` が覚えていて（タイマーのスレッドからも触るので、ここだけ自前のロックで守ります）、`WhenTimersIdleAsync` で、すべて終わるまで待てます（テストや、時刻を手で進めるシミュレーションのため）。

### DB

| テーブル | 中身 |
|---|---|
| `agv_types` | AGV の種類と、充電に向かう値・割り当てに戻す値 |
| `agvs` | AGV と、使う AGV の種類・キャリアの種類 |
| `charging_defaults` | システム全体の充電の既定値（設定していなければ 20% と 80%） |
| `transport_numbers` | 次に付ける搬送の番号（1行。再起動のあとも続きから数える。2026-12-16） |

- 入り口は `DispatchingDatabase`（`Infrastructure`）です。開くと `IDispatchingStore`（登録の `IDispatchingRegistry` と、搬送の番号の `ITransportNumberStore`）を返します。決まりごと（値の確かめ、既定値で埋める、使っている種類は消さない）は `DispatchingRegistry` が持ち、`DbDispatchingRegistryRepository` と `DbTransportNumberStore` は読み書きだけをします。
- `DispatchingService` は、搬送に番号を付ける前に、次の番号を `ITransportNumberStore` に残します（渡されなければ、メモリーの中にだけ持ち、再起動で 1 に戻る）。
- マイグレーションは `Infrastructure/Migrations` にあります（作り方は [AGENTS.md](../../AGENTS.md)）。

## オブジェクト

ST0001 から AA0001 へ届ける搬送 #12 を AG0001 が運んでいます。優先度の高い搬送 #14 が来たので、搬送元へ向かっていた AG0002 を #13 から付け替え、#13 は割り当て待ちに戻した瞬間です（値は例）。

```mermaid
classDiagram
    direction LR

    class t12["#12 : Transport"] {
        段階 = TransferringAtDestination
        割り当てた AGV = AG0001
    }
    class r12["#12 の頼み : TransportRequest"] {
        要求元 = consumables
        運ぶものの参照 = T-0101
        キャリアの種類 = tool-carrier
        優先度 = Ranked(2)
        必要時刻 = 10:02
    }
    class src12["搬送元 : TransferPoint"] {
        ST / station:ST0001
    }
    class dst12["搬送先 : TransferPoint"] {
        D1 / device:AA0001
    }
    class t13["#13 : Transport"] {
        段階 = Waiting
        優先度 = Unranked
        外されたことがある = true
    }
    class t14["#14 : Transport"] {
        段階 = MovingToSource
        優先度 = Ranked(1)
        割り当てた AGV = AG0002
    }
    class queue["待ち行列 : TransportQueue"]
    class ledger["台帳 : AgvLedger"]
    class a1["AG0001 : AgvDispatch"] {
        キャリアの種類 = tool-carrier
        積んでいる = false
    }
    class c1["AG0001 : AgvCharging"] {
        状態 = PendingAfterTransport
        充電残量 = 18
    }
    class a2["AG0002 : AgvDispatch"] {
        キャリアの種類 = tool-carrier
        積んでいる = false
    }
    class c2["AG0002 : AgvCharging"] {
        状態 = Normal
        充電残量 = 72
    }

    t12 *-- r12
    r12 --> src12
    r12 --> dst12
    ledger o-- a1
    ledger o-- a2
    a1 o-- t12
    a1 *-- c1
    a2 o-- t14
    a2 *-- c2
    queue o-- t13
```

- #13 は一度外されたので、もう外されません。AG0001 は充電に向かう値を下回りましたが、搬送の途中なので、#12 を終えてから充電ポートを探します。
- 「積んでいる」は、搬送を取りやめて、ものを積んだまま止まっているときと、一部だけ降ろして完了したときだけ true です（搬送の途中で積んでいることは、搬送の段階でわかります）。

## テスト

テストは `tests/FlowHub.Dispatching.Tests` にあります。流し方は、次のとおりです。

```powershell
dotnet test --project tests/FlowHub.Dispatching.Tests
```

| ファイル | 確かめること |
|---|---|
| `TransportTests`、`InterruptedTransportTests` | 搬送の状態遷移、取りやめ、一時停止、中断したあとのやり直しと取りやめ |
| `TransportQueueTests`、`AgvAssignerTests`、`UnassignableTests` | 待ち行列の順、割り当て、急ぎの搬送への付け替え、運べる AGV がいるか、運べないことを知らせるか |
| `AgvChargingTests`、`ChargingPolicyTests`、`ChargingPortSelectorTests` | 充電の判断と、充電ポートの選び方、空いた充電ポートを待つ AGV の順 |
| `AgvDispatchTests`、`AgvLedgerTests` | AGV ごとの状態の変え方（割り当て、搬送の終わり、キャリアと充電の値）と、AGV の台帳 |
| `DispatchingListingsTests` | 画面への一覧（割り当て、搬送）と、許可を出してよいか |
| `ParkingPlannerTests`、`TransferReadinessTests` | 止める先の決め方、許可を出してよいかの決まり |
| `DispatchingServiceTests` | 窓口を通した流れ（交通整理の偽物 `FakeTraffic` と、イベントを記録する偽物を使う） |
| `DispatchingParkingTests`、`DispatchingChargingPortTests`、`DispatchingSpecialTransferTests`、`DispatchingDistanceTests` | 複数台での停止、充電ポートの取り合い、特殊消耗品受け渡しパネル、距離の見積もり（`TestDoubles.cs` の `FakeTraffic` を使う） |
| `DispatchingSubscriptionsTests` | 交通整理のイベントの購読 |
| `AgvApproachRulesTests`、`DispatchingApproachTests` | 寄せておく頼み（寄せる先のパネル、寄せる AGV の選び方、見積もり、同じ頼みは2台めを寄せない、寄せている AGV への搬送の割り当て、取りやめ、充電・異常・オートでなくなった・運転の停止・どかされた・登録から外した、で終わること） |
| `DispatchingRegistryTests` | DB に残す登録（メモリ上の SQLite） |
| `DispatchingTransportNumberTests` | 搬送の番号を DB に残し、再起動のあとも続きから数える（メモリ上の SQLite） |

- Domain のテストは、偽物を使わずに型と関数を直接呼びます。
- 時刻は `TimeProvider` の偽物で渡します。タイマーを進めるテストは 公式の `FakeTimeProvider`を使います。実時間は待ちません。
- PostgreSQL での確かめは `tests/FlowHub.IntegrationTests`、応答時間は [tests/FlowHub.PerformanceTests](../../tests/FlowHub.PerformanceTests/README.md) です。
