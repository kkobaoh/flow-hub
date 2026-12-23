# 交通整理（FlowHub.Traffic）

パネルの予約、デッドロックの防止、走行の指示の分割と送信、位置の追跡、緊急停止と復旧、コントロールステータス、AGV の状態（位置、充電残量、充電しているか、エラー）を受け持ちます。2026-12-10 時点のコードから描いています（RV-15 で窓口を協力者に分けたあと）。

- プロジェクト：本体 `FlowHub.Traffic`、公開の型 `FlowHub.Traffic.Contracts`
- DB：スキーマ `traffic`（`agv_types`、`agvs`、`command_numbers`、`agv_travels`）。AGV の種類、AGV の登録とコントロールステータス、AGV ごとのコマンドの番号、AGV ごとの走行（位置、パネルの予約、渡した区間、状態の段階、キャリアの状態、待っているコマンド）を残します。まだ渡していない区間と行き先はメモリーにだけ持ちます。
- 参照してよい相手は、[docs/architecture.md](../../docs/architecture.md) の依存の図にあります（決まりのもとは `tests/FlowHub.ArchitectureTests/ContextRules.cs`）。
- 全体の話は、ここには書き写しません。次の文書を読みます。
  - コンテキストの間の依存、設計の観点：[AGENTS.md](../../AGENTS.md)
  - 仕様：[docs/domain/traffic.md](../../docs/domain/traffic.md)（「AGV の走行」「デッドロックの防止」「コントロールステータス」）、[docs/domain/dispatching.md](../../docs/domain/dispatching.md)（「充電しているかの見分け方」）
  - AGV との通信の形：[docs/agv-protocol.md](../../docs/agv-protocol.md)
  - 全体の図：[docs/diagrams/](../../docs/diagrams/README.md)

## システム構成

```mermaid
flowchart LR
    AGV["AGV（現場）"]
    Gateway["FlowHub.Gateway<br/>（AGV との HTTP の窓口）"]
    Dispatching["FlowHub.Dispatching<br/>（搬送で AGV を動かす、<br/>キャリアの上げ下げ、止める）"]
    HostLink["FlowHub.HostLink<br/>（AGV の警報を上位へ報告する、<br/>AGV の一覧を答える）"]
    Api["FlowHub.Api<br/>（画面からの AGV の操作、<br/>AGV の登録、マップの公開、画面への様子）"]

    subgraph traffic["FlowHub.Traffic"]
        Contracts["FlowHub.Traffic.Contracts<br/>ITrafficService、IAgvDirectory、IAgvLink、ITrafficStore、<br/>AgvView、AgvSerialNumber、ControlStatus、<br/>AgvOutgoingCommand、AgvReport、イベント"]
        Service["Application<br/>TrafficService（窓口）と協力者<br/>（FleetPlanning、WaitCycleWatch、ChargingWatch、<br/>TrafficTimers、TrafficMap、AgvEntry）、<br/>AgvLink、TrafficStore"]
        Domain["Domain<br/>AgvOperation、AgvTravel、TravelSection、<br/>PanelReservations、PassingOrderGate、PlanAddition、<br/>FleetPlanOrder、WaitCycles、Escapes、WaitGraphs、ChargingJudge、<br/>ManualSectionBuilder、RouteGraphFactory、PlanningMapFactory"]
        Repo["Infrastructure<br/>TrafficDatabase、DbTrafficRepository、<br/>TrafficDbContext"]
    end

    Map["FlowHub.Map.Contracts<br/>（今の版、キャリアの高さ）"]
    Routing["FlowHub.Routing.Contracts<br/>（1台の経路、移動コスト）"]
    Planning["FlowHub.PathPlanning.Contracts<br/>（全台の計画、通る順番、寄り道）"]
    BB["FlowHub.BuildingBlocks<br/>（イベントの公開）"]
    DB[("スキーマ traffic")]

    AGV <-->|"HTTP（ロングポーリング、通知）"| Gateway
    Gateway -->|"IAgvLink"| Contracts
    Dispatching -->|"ITrafficService"| Contracts
    HostLink -->|"IAgvDirectory"| Contracts
    Api -->|"ITrafficStore、AgvView"| Contracts
    Api -->|"TrafficService を作って呼ぶ"| Service
    Service -.実装.-> Contracts
    Service --> Domain
    Service --> Map
    Service --> Routing
    Service --> Planning
    Service --> BB
    Service --> Repo --> DB
    Contracts -.イベント.-> Dispatching
    Contracts -.イベント（異常、緊急停止、通信が切れているおそれ）.-> HostLink
    Contracts -.イベント.-> Api
```

- 走らせてよいのは、区間のパネルを **すべて予約できたとき** だけです（基本の原則1）。経路の探索と全台の計画は、効率にだけ関わります。
- AGV からの知らせは、Gateway が通信の形（JSON）を `AgvReport` に写して渡します。交通整理は、通信の形を知りません。
- 組み立て（`FlowHub.Api`）は、`TrafficService` を作り、配車には `ITrafficService` として、Gateway には `AgvLink`（`IAgvLink`）として渡します。画面からの操作（緊急停止、マニュアルなど）は、組み立てが `TrafficService` を直接呼びます。

### 主な型

| 層 | 型 | 役割 |
|---|---|---|
| Application | `TrafficService` | 交通整理の窓口です。ロック、後始末（`CompleteChangeAsync`）、イベントの公開、AGV ごとの頼みと通知の受け付け、緊急停止が長引いたかのタイマーを受け持ちます。下の協力者を、ロックの中で呼びます。 |
| Application | `FleetPlanning` | 全台の経路の計画です。全台を計画し直す（`ReplanAll`）、1台だけ足す（`TryAddToPlan`）、区間を渡す（`DispatchAll`）、PathPlanning の入力への写しと結果を区間に戻す変換、パネルごとの通る順番（`PassingOrderGate`）、どかしてよいか（`EvacuationEnabled`）を持ちます。 |
| Application | `WaitCycleWatch` | 待ちの輪の見張りです。見張りの段階とタイマー、知らせて立て直すこと、1台を待機パネルへ逃がすこと、特定の AGV のものではない知らせ（待ちの輪、逃がせない）の覚えを持ちます。タイマーには番号を付け、捨てる前に動き始めていた古いタイマーは何もしません。 |
| Application | `ChargingWatch` | 充電の見張りです。充電ピンのあるパネルに止まっている時間を測り、充電しているかを決め（`ChargingJudge`）、「充電できていない」を知らせます。確かめ直すタイマーをかけます。 |
| Application | `TrafficTimers`、`TimerFollowUp` | タイマーの包みです。どのタイマーの処理も、窓口の `RunTimerWorkAsync` を通して、ロックを取り、後始末をします。 |
| Application | `TrafficMap` | 今公開されているマップと、そこから引くもの（特殊消耗品受け渡しパネル、充電ピンのあるパネル、予約されている充電ポート）です。ルーティングの入力のグラフ（`RouteGraphFor`。特殊な前進・後退を通れるかの2通り）と、動く時間の見積もり（`EstimateMoveCost` の結果。出発の位置と向き、行き先、着いたときの向き、動きの速さごと）を、マップのスナップショットごとに覚えておきます。マップが変わったら捨て、見積もりは 100,000 件を超えたら捨てます（在庫が変わったあとの見積もりを速くするため。2026-12-19）。 |
| Application | `AgvEntry` | `AgvOperation` に、技術的なもの（タイマー、覚えたイベント、待っている GET への知らせ）を足したものです。 |
| Application | `AgvLink` | AGV との窓口（Gateway）の入り口です。内部の型（`AgvCommand`、`TravelCommand`、`Pose`）と公開の形（`AgvOutgoingCommand`、`AgvStep`、`AgvLinkPosition`）の間を写します。 |
| Application | `TrafficStore`、`ITrafficRepository` | 登録の決まりごと（ID や名前の重なりを断る、使っている種類は消さない、新しい AGV は切り離しから始める）を受け持ちます。読み書きは `ITrafficRepository` に頼みます。 |
| Domain | `AgvOperation` | AGV 1台の交通整理での扱いです（コントロールステータス、行き先、計画の結果、障害物にするか、逃がしている先、搬送があるか）。 |
| Domain | `AgvTravel` | 1台の走行です。コマンドの番号付けと受け渡し、位置の追跡、パネルの予約と解放、通知の照合、キャリアの上げ下げ、取り下げを受け持ちます。 |
| Domain | `TravelSection`、`TravelSectionBuilder` | 区間（AGV にまとめて渡す指示の単位）と、経路を区間に分ける計算です。 |
| Domain | `PanelReservations` | 全台で共有する、パネルの予約表です。 |
| Domain | `PassingOrderGate`（`ITurnGate`） | 全台の計画の「パネルごとの通る順番」を守らせます。 |
| Domain | `PlanAddition` | 動かす頼みの AGV を、計画を立て直さずに1台だけ足せるかの判断です。 |
| Domain | `FleetPlanOrder`、`PlanningRole` | 全台の計画での役（動かすか、どんなわけで障害物にするか）と、動かす AGV を計画する順番を決める計算です。 |
| Domain | `WaitGraphs`、`WaitCycles`、`Escapes` | 待ちのグラフを作り、待ちの輪を見つけ、逃がす AGV と待機パネルを選びます（選んだ理由を返します）。 |
| Domain | `ChargingJudge` | 充電しているかを決める計算です。 |
| Domain | `ManualSectionBuilder` | マニュアルの1つずつの動作を、マップの決まりを確かめて区間にします。 |
| Domain | `RouteGraphFactory`、`PlanningMapFactory` | マップのスナップショットを、ルーティングと全台の計画の入力の形に変えます。 |
| Infrastructure | `TrafficDatabase`、`DbTrafficRepository`、`TrafficDbContext` | DB を開く入り口（公開）と、EF Core での読み書き（internal）です。 |
| 直下 | `InMemoryCommandNumberStore`、`InMemoryControlStatusStore`、`NoAgvAutoRegistrationStore` | DB を使わないとき（テストなど）の、残す先の代わりです。 |

### 公開しているもの（Contracts）

- **窓口のインターフェース**
  - `ITrafficService`：配車が使います。`GetAgv`、`EstimateMoveCost`、`IsReservedByOther`、`MoveAgvAsync`、`MoveAgvForTransportAsync`（搬送があることを覚えてから動かす。`SetHasTransportAsync` と `MoveAgvAsync` を続けて呼ぶのと同じで、全台の計画を1回で済ませる。2026-12-19）、`StopAgvAsync`、`LowerCarrierAsync`、`RaiseCarrierAsync`、`SetEvacuationEnabledAsync`、`SetHasTransportAsync`、`ChangeControlStatusAsync`（マニュアルで走っている途中の AGV を、オートか割り当て停止へ切り替えるのは断る。`ManualActivity` が「走らせていない」になってから。2026-12-17）。
  - `IAgvDirectory`：上位との連携が使います。`ListAgvs`（登録している AGV の今の様子を、ID の順に読むだけ。上位の「AGV の一覧」の問い合わせに答えるため。2026-12-14）。
  - `IAgvLink`：Gateway が使います。`ContactAsync`、`Sender`、`NextChangeAsync`、`TakeCommandsAsync`、`PositionAsync`、`ReportAsync`。
  - `ITrafficStore`：組み立てが使います。`ITrafficRegistry`（AGV の種類と AGV の登録）と、下の3つのポートをまとめたものです。
- **ポート（残す先）**：`ICommandNumberStore`（次に付けるコマンドの番号）、`IControlStatusStore`（コントロールステータス）、`IAgvAutoRegistrationStore`（種類を決めないままの登録）、`IAgvTravelStore`（走行。中身の文字列の形は交通整理が決める）。
- **値の型と様子**：`AgvSerialNumber`、`ControlStatus`、`AgvView`（`AgvPosition`（`KnownAgvPosition`：パネルと向きがわかっている位置。配車と組み立ては、位置をこの型で受け取る）、`AgvState`、`BatteryLevel`、`AgvChargingReport`、`AgvChargingStatus`、`AgvWaiting`、`ManualActivity`）、`MoveResult`（全台の計画に入らない AGV への動かす頼みは、例外にせず `NotSystemControlled` で断る。2026-12-21）、`MoveEstimate`、`MoveDeadline`、`PositionReset`、`TrafficPlanningOptions`。
- **AGV とやり取りする形**：渡すコマンド `AgvOutgoingCommand`（`AgvMotionCommand`、`AgvEmergencyStopCommand`、`AgvAlarmClearCommand`、`AgvPositionResetCommand`、`AgvLowerCarrierCommand`、`AgvRaiseCarrierCommand`）、動作 `AgvStep`、通知 `AgvReport`（受信、移動、回転、キャリア、高さの測定、アラームクリア、位置リセット、エラー、充電残量）。
- **マニュアルの形**：`ManualStep`（`ManualForward`、`ManualBackward`、`ManualRotate`、`ManualFreeRotate`）、`ManualMoveResult`、`ManualStepResult`。
- **登録の形**：`AgvMotion`（AGV の動きの速さ。ルーティングの `MotionProfile` を外へ出さないための自前の型で、交通整理の中で写す。2026-12-19）、`AgvTypeSettings`、`AgvConfiguration`、`TrafficAgvRegistration`、`AgvTypeChoice`、`AgvTypeSaveResult`、`AgvTypeDeleteResult`、`AgvUnregisterResult`。

`TrafficService` には、インターフェースにない公開の入り口もあります（組み立てが呼びます）。

- 登録：`RegisterAgv`、`UnregisterAgv`、`MarkUnconfigured`、`UpdateAgvMotion`
- 画面：`ListAgvs`、`EmergencyStopAsync`、`ClearAlarmAsync`、`ResetPositionAsync`、`ManualMoveAsync`、`ManualStepAsync`、`ManualLowerCarrierAsync`、`ManualRaiseCarrierAsync`
- そのほか：`MapPublishedAsync`（マップの新しい版を公開したあと）、`AttachAfterBackgroundWork`（タイマーのあとの後始末をつなぐ）

### DB のテーブル（スキーマ `traffic`）

| テーブル | キー | 中身 |
|---|---|---|
| `agv_types` | `Id` | AGV の種類。名前（重なりなし）、前進・後退・回転の速さ、特殊消耗品受け渡しパネルを走れるか。 |
| `agvs` | `Id` | AGV の登録。使う種類（自動で登録して、まだ決まっていなければ null）、コントロールステータス（文字列で残す。新しい AGV は切り離し）。 |
| `command_numbers` | `AgvSerialNumber` | AGV ごとの、次に付けるコマンドの番号。AGV の登録を消しても消しません（登録し直したら続きから数える。2026-12-10 に決定。D3）。 |
| `agv_travels` | `AgvSerialNumber` | AGV ごとの走行（`AgvTravelState` を `AgvTravelStateJson` で JSON にしたもの）。位置、予約しているパネル、渡した区間（番号、区間、まだ完了していない動作）、直前に受け付けた完了の通知、位置リセットで捨てた番号、状態の段階（緊急停止中・異常と、完了を待っているアラームクリア・位置リセットの番号）、キャリアの状態（完了を待っている・渡し直すキャリアのコマンドも）、待っているコマンド（まだ渡していないもの、渡したが受け取りを確かめていないもの）、切り離しから戻す位置リセットを待っているときの戻す先（`PendingControl`）。待っているコマンドを持たない前の形は、渡した区間を AGV に渡したものとして読みます。AGV の登録を消すと消します。 |

- DB を開く入り口は `TrafficDatabase.OpenAsync` です。`ITrafficStore` を返します。
- マイグレーションは `Infrastructure/Migrations`（PostgreSQL 用だけ）にあります。
- 再起動すると、コマンドの番号とコントロールステータスと走行（位置、予約、渡した区間、状態の段階、キャリア、待っているコマンド）は、DB から戻します（`RegisterAgv` で戻す。docs/domain/system.md「外部とのやり取りと、再起動の決まり」。RX-7、RX-20）。走っている途中だった AGV は、渡した区間を走り切ってよく、その通り道は予約したままです。待っているコマンドは、番号と「渡したか」を変えずに戻し、AGV が受け取っていなければ、次の GET で渡します。異常・緊急停止中・位置リセット待ちは、その段階のまま戻ります（配車へ知らせるイベントは出し直しません）。
- 切り離し中（戻す先が決まっていない）の AGV は、走行を戻したあとに予約を外します（マップの上にいないため。2026-12-11 に決定）。
- 再起動すると消えるもの：まだ渡していない区間、行き先、充電残量、搬送があるか、緊急停止が長引いたかを測るタイマー（緊急停止中のまま戻した AGV は、起動した時刻から数え直す）。
- 走行は、後始末（`CompleteChangeAsync`）で、番号の保存のあとに、処理の中で変わった AGV のぶんをまとめて1回で保存します（`SaveChangedTravels`）。保存に失敗したら、番号の保存と同じく例外をそのまま投げます。

### ロックと後始末

- ロックは `TrafficService` の `SemaphoreSlim`（`_gate`）1本です。全台の状態（`_agvs`、`_reservations`、通る順番）を、これで守ります。処理は1つずつ順に行います。
- ロックの包みは2つの形です（R11。2026-12-21）。待たずに済む処理（読むだけ、登録を変えるだけ）は `Locked`、後始末やイベントの要る処理は `RunAsync`（と、下の「後始末」を通す入り口）。テストのための入り口 `MotionOf`・`DestinationOf` は残します（公開の様子に行き先を足すと、テストのためだけに契約が広がるため。推奨で決定（2026-12-21。覆せます））。
- 協力者（`FleetPlanning`、`WaitCycleWatch`、`ChargingWatch`、`TrafficMap`）は、窓口と同じ `_agvs` と `_reservations` を受け取り、窓口のロックの中でだけ呼ばれます。自分ではロックを取らず、後始末もしません（起きたことは、AGV ごとの `PendingEvents` か、`WaitCycleWatch.PendingEvents` に覚えるだけです）。

```mermaid
flowchart TD
    Entry["入り口<br/>（RunAsync、MapPublishedAsync、<br/>SetHasTransportAsync、SetEvacuationEnabledAsync）"]
    Timers["TrafficTimers<br/>（4つのタイマー）"]
    RunTimer["RunTimerWorkAsync<br/>（ロックを取る）"]
    Complete["CompleteChangeAsync<br/>（後始末）"]
    After["AttachAfterBackgroundWork<br/>でつないだ後始末（ロックの外）"]

    subgraph locked["ロックの中（TrafficService._gate）"]
        Fleet["FleetPlanning<br/>全台の経路の計画"]
        Wait["WaitCycleWatch<br/>待ちの輪の見張り"]
        Charging["ChargingWatch<br/>充電の見張り"]
        Map["TrafficMap<br/>今のマップ"]
        Complete
    end

    Entry --> Fleet
    Entry --> Complete
    Timers -->|"時間がたった"| RunTimer --> Complete
    RunTimer -->|"処理（TimerFollowUp を返す）"| Fleet
    RunTimer --> Wait
    Timers -->|"ロックを外してから（失敗したときは、知らせたあとに）"| After
    RunTimer -->|"失敗したら、見張りが止まっていれば確かめ直しのタイマー"| Wait
    Complete -->|"後始末の初めに Watch"| Charging
    Complete -->|"立て直し・区間を渡す"| Fleet
    Complete -->|"後始末の終わりに Watch"| Wait
    Wait -->|"立て直す"| Fleet
    Wait -.タイマーをかける.-> Timers
    Charging -.タイマーをかける.-> Timers
    Fleet --> Map
    Wait --> Map
    Charging --> Map
```

- AGV 1台への頼みと通知は、`RunAsync` を通します。`RunAsync` は、ロックを取り、処理の前後を比べて、次のことをします。
  - 緊急停止中になったら `AgvStopped` を覚え、緊急停止が長引いたかを測るタイマーをかけます。緊急停止中のまま戻した AGV は、登録したとき（起動したとき）にかけます。
  - 異常になったら `AgvFaulted` を覚え、行き先と残りの経路を捨てて、計画を立て直します。
  - 最後に、後始末（`CompleteChangeAsync`）を呼びます。
- 後始末は `BeginChange`（処理の前の様子を覚える）と `CompleteChangeAsync` の組です。`CompleteChangeAsync` は、次の順に行います。
  1. 充電ピンのあるパネルに止まっている時間を確かめます（`ChargingWatch.Watch`）。
  2. 区間を渡す処理なら、要るときに計画を立て直し（塞がれて待っている AGV がいる、マニュアルの動作で予約が変わった、逃がした AGV が着いた。塞がれた AGV の試し直しを休んでいるあいだは、休み終わりにタイマーで行う）、渡せる AGV に区間を渡します（`FleetPlanning.ReplanAll`、`DispatchAll`）。予約が取れなかったマニュアルの動作は捨てて、`ManualStepsDropped` を覚えます。
  3. 待ちの輪を探します（`WaitCycleWatch.Watch`）。
  4. コマンドの番号を `ICommandNumberStore` に保存します。頼まれた AGV だけでなく、処理の中で番号が進んだ AGV すべてのぶんです（ほかの AGV の処理の後始末で区間を渡したときも、再起動で同じ番号を付けないため）。続けて、走行（位置、予約、渡した区間、状態の段階、キャリア、待っているコマンド）が変わった AGV のぶんを `IAgvTravelStore` にまとめて保存します。
  5. AGV ごとに覚えたイベントと、全体のイベント（`WaitCycleWatch.PendingEvents`。待ちの輪など）を公開します。全体のイベントは、すべて公開してから忘れさせます（`ClearEvents`）。立て直し（2）で出た知らせ（`AgvDetoured` など）も、この回のうちに公開します（2026-12-11。前は公開のあとに立て直していたので、次の処理まで届かなかった）。
  6. コマンドを待っている GET を起こします。頼まれた AGV と、処理の中で新しいコマンドができたほかの AGV です。
  7. 処理の中で予約が外れた充電ポートを、`ChargingPortReleased` で知らせます。
- `CompleteChangeAsync` を通す入り口は、`RunAsync`、`MapPublishedAsync`、`SetHasTransportAsync`、`SetEvacuationEnabledAsync`、4つのタイマーです。`SetHasTransportAsync` と `SetEvacuationEnabledAsync` は、値が変わったときだけ計画を立て直して後始末を通し、待っている GET をすべて起こします（今と同じ値なら何もしません）。
- イベントは、起きたことを `PendingEvents`（AGV ごと）と `WaitCycleWatch.PendingEvents`（全体）に覚えておき、後始末でまとめて公開します。一連の流れの ID は、配車からの頼みに付いてきたものを使います（なければ `agv:<シリアルナンバー>`）。
- コマンドを取りに来た GET は、`NextChangeAsync` のタスクで待ちます。コマンドや位置を取り出すだけの処理では、待っている GET を起こしません（取りに来るたびに起き続けるため）。
- AGV との通信は、ロックの中では行いません。ロックの中では状態を変えて、渡すコマンドを用意するだけです。AGV は、GET で取りに来ます。

### タイマー

どれも `TrafficTimers.Start` でかける、1回きりのタイマーです（4つ）（中は `TimeProvider.CreateTimer`）。時間は `TrafficPlanningOptions` で決めます。タイマーの処理は、窓口の `RunTimerWorkAsync` の1か所を通ります。ロックを取り、処理の前の様子を覚え（`BeginChange`）、処理（ロックの中で状態を変えて、あとにすること `TimerFollowUp` を返すだけ）をして、後始末をします。ロックを外してから、`TrafficTimers` が、組み立てがつないだ後始末（`AttachAfterBackgroundWork`。イベントを届ける）を呼びます。処理が `Nothing`（もうすることがない）を返したら、どちらの後始末もしません。

- タイマーの処理は、だれも待たずに走ります（投げっぱなし）。処理で起きた例外は、組み立てがつないだ口（`AttachTimerFailures`）へ、どの処理か（`Start` に渡した名前）を添えて渡します。組み立ては、ログと画面で知らせます（イベントを受けた処理の失敗と同じ扱い。自動ではやり直しません）。状態は、処理の中で変えたところまでのままです。口をつないでいなければ、例外はタイマーの処理のタスクに残ります。
- 失敗を知らせたあと、`TrafficTimers` は、組み立てがつないだ後始末を呼び、それまでにためたイベントを届けます（ロックの中の後始末 `CompleteChangeAsync` が途中で失敗したときも同じ。docs/domain/system.md「時間で動く処理」。FX-11）。
- `Start` には、失敗したときにロックの中で行う処理（`afterFailure`）を渡せます。`RunTimerWorkAsync` は、処理か後始末が失敗したら、ロックの中でそれを行ってから、例外をそのまま投げます。待ちの輪の見張りは、これで「見張りが止まったら、`WaitCycleDelay` のあとにもう一度確かめる」をします（下の「待ちの輪の見張りの段階」）。
- 走っているタイマーの処理は `TrafficTimers` が覚えていて、`WhenTimersIdleAsync` で、すべて終わるまで待てます（テストや、時刻を手で進めるシミュレーションのため）。

| タイマー | 持ち主 | 時間（既定） | あとにすること | すること |
|---|---|---|---|---|
| 緊急停止が長引いた | AGV ごと（`TrafficService`） | `EmergencyStopReplanDelay`（1分） | 立て直したら `CompleteAndDispatch`、もう再開していたら `Nothing` | その AGV を障害物にして、計画を立て直します。 |
| 充電が始まらない | AGV ごと（`ChargingWatch`） | `ChargeStartGrace`（30秒） | `Complete` | 充電ピンのあるパネルに止まり始めたらかけます。たったら後始末で確かめて、充電していなければ `AgvChargingFailed` で知らせます。 |
| 通信が切れているおそれ | AGV ごと（`TrafficService`） | `ContactLossAfter`（60秒） | たったら `Complete`、まだなら残りの時間でかけ直して `Nothing` | AGV から GET か通知が来たら（`RunAsync` の `fromAgv`）時刻を覚え、タイマーがなければかける。たったときに最後に来た時刻から決めた時間たっていれば、`AgvContactLost` で知らせて `AgvView.ContactMaybeLost` にする（予約と行き先はそのまま）。また来たら解いて `AgvContactRestored` で知らせる。一度も来ていない AGV は見張らない。 |
| 待ちの輪 | 全体で1本（`WaitCycleWatch`） | `WaitCycleDelay`（10秒） | `CompleteAndDispatch` | 輪が続いたら、知らせて立て直し、次に1台を逃がし、逃がせなければ試し直します（下の「待ちの輪の見張りの段階」）。 |

### 全台の計画の使い方（`FleetPlanning`）

- `ReplanAll`：全台の経路を計画し直します。位置のわかる AGV を、動かす AGV（計画に入れる）と障害物に分けます（`FleetPlanOrder.RoleOf`）。障害物は、マニュアル（行き先なし）、ロック、位置リセット待ち、異常、長引いた緊急停止、逃がしている AGV です。計画の順番（`FleetPlanOrder.Order`）は、マニュアルの行き先、行き先のある AGV（必要時刻の早い順、必要時刻のない移動はそのあと、同じなら頼まれた順、それも同じなら ID の順）、行き先のない AGV の順です。計画の結果から、通る順番（`PassingOrderGate`）とまだ渡していない区間を入れ替え、全台を入れ替えてから区間を渡します。
- 続けて立て直しすぎないように、休みます（`FleetPlanning.Rest`。2026-12-23）。改善（`ImprovementBudget`）は、前に改善した計画にかかった時間の4倍、塞がれた AGV の試し直し（`RetryRequested`）は、前の立て直しにかかった時間の4倍がたつまで休みます。休み終わりは `TrafficService.StartRetryTimer` が見張るので、ほかにきっかけがなくても試し直します。異常、行き先の変更、搬送があるかの変化などの立て直しは、休みません。
- `TryAddToPlan`：動かす頼みの AGV を、今の計画を変えずに一番あとに1台だけ足します。足せない（`PlanAddition`）か、足しても行けなければ、`ReplanAll` にします。
- 計画が「待機パネルへの寄り道」を返したら、新しく始まったときだけ `AgvDetoured` で知らせます（理由つき）。
- 行き先へ行けないまま（`Blocked`）ほかの AGV を塞いでいる AGV には、計画が待機パネルまでの動作を返すので、それを渡して退かせます（`MayYield`。オートか割り当て停止の AGV だけ）。退き終えたら計画を立て直し、行けるようになっていれば行き先へ向かわせます（2026-12-22）。
- 行き先がなく、搬送もない AGV は、通り道を塞いでいたら待機パネルへどかせます（`IsMovable`）。配車が `SetEvacuationEnabledAsync` と `SetHasTransportAsync` で止められます。

### 待ちの輪の見張りの段階（`WaitCycleWatch` の `WaitCycleStage`）

1. `None`：輪はありません。後始末のたびに探します。
2. `Watching`：輪を見つけました。決まった時間続いたら、`WaitCycleDetected` で知らせて、計画を立て直します。
3. `Replanned`：立て直しました。まだ残っていたら、輪の中の1台を待機パネルへ逃がします（`AgvEscaped`。逃がす先までのパネルを先にすべて予約します）。
4. `Stuck`：どの AGV も逃がせませんでした（逃がす先までの予約が取れないか、同じ行き先のあいだに 3回逃がしたため）。`EscapeImpossible` で知らせます（最初の1回だけ。上限は `Escapes.MaxEscapes`）。決まった時間ごとに、立て直しと逃がすことを試し直します。

運転状態が停止（どかす動きを止めている）のあいだは、逃がしません。

逃がしている途中の AGV を取りやめ（`StopAgvAsync`）たり、位置リセットしたりしたら、逃がす先と寄り道を忘れます（`AgvOperation.CancelRoute`、`AgvOperation.ResetPosition`）。逃がす経路のぶんの予約も、今いるパネル（と走っている区間）のほかは外します。忘れないと、障害物のまま残り、次に動かす頼みに「始めた」と答えても走りません（2026-12-11。H4）。

見張りのタイマーの処理（後始末を含む）が失敗して、見張りが止まったとき（失敗した処理が次のタイマーをかけていないか、見張りのタイマーがないとき。タイマーの番号で見分けます）は、`WaitCycleDelay` のあとに確かめ直します（`Recheck`）。輪が続いていれば今の段階のまま見張りを続け、輪が解けていれば見張りをやめます（段階が `None` なら、輪を探すところから始めます）。確かめ直しは `Complete` を返し、後始末で、残っていたイベントも公開します。失敗した処理そのもの（立て直し、逃がすこと）は、その場ではやり直しません。

## ユースケース

```mermaid
flowchart LR
    AGVA["AGV"]
    DispatchingA["配車"]
    Maintainer["保守・運用（画面）"]
    Setup["組み立て（起動、登録、マップの公開）"]
    Timer["タイマー"]

    subgraph traffic["FlowHub.Traffic"]
        U1(["コマンドを取りに来る<br/>（渡すコマンドができたら、すぐ返す）"])
        U2(["動作の完了・キャリアの上げ下げ・エラー・<br/>充電残量と充電しているかを知らせる"])
        U3(["位置を問い合わせる（再起動したとき）"])
        U4(["行き先へ動かす<br/>（計画に1台足すか、全台を立て直す。<br/>区間ごとに予約して渡す）"])
        U5(["キャリアを下げる・上げる"])
        U6(["止める（行き先の取り下げ、緊急停止）"])
        U7(["コントロールステータスを切り替える"])
        U8(["アラームクリア・位置リセット"])
        U9(["マニュアルで動かす<br/>（行き先、1つずつの動作、キャリア）"])
        U10(["待ちの輪を見張り、<br/>立て直す・待機パネルへ逃がす"])
        U11(["AGV の様子を読む<br/>（待っているわけ、充電しているかを含む）"])
        U12(["移動コストを見積もる・<br/>パネルの予約を確かめる"])
        U13(["どかしてよいか・搬送があるかを知らせる"])
        U14(["AGV と AGV の種類を登録する・外す<br/>（未登録の AGV は種類を決めないまま登録）"])
        U15(["マップの新しい版で計画し直す"])
        U16(["長引いた緊急停止を障害物にして立て直す"])
        U17(["充電が始まらないことを見つけて知らせる"])
    end

    AGVA --> U1
    AGVA --> U2
    AGVA --> U3
    AGVA --> U14
    DispatchingA --> U4
    DispatchingA --> U5
    DispatchingA --> U6
    DispatchingA --> U7
    DispatchingA --> U11
    DispatchingA --> U12
    DispatchingA --> U13
    Maintainer --> U6
    Maintainer --> U7
    Maintainer --> U8
    Maintainer --> U9
    Maintainer --> U11
    Setup --> U14
    Setup --> U15
    Timer --> U10
    Timer --> U16
    Timer --> U17
```

- 知らせたことは、イベントで、配車と組み立て（画面の知らせ、ログ）に届けます。

| イベント | いつ |
|---|---|
| `AgvArrived` | 頼まれたパネルに着いた（マニュアルの行き先では知らせません）。 |
| `CarrierLowered`、`CarrierRaised` | キャリアが下がった、上がった。 |
| `AgvStopped`、`AgvResumed` | 緊急停止中になった、アラームクリアが済んだ。 |
| `AgvFaulted`、`AgvPositionResetCompleted` | 異常になった（位置リセットが要る）、位置リセットが済んだ。 |
| `AgvBatteryChanged` | 充電残量の知らせが届いた。 |
| `ChargingPortReleased` | 充電ピンのあるパネルの予約が外れた。 |
| `AgvChargingFailed` | 充電ピンのあるパネルに止まって決まった時間たっても、充電していない（なったときに1回）。 |
| `AgvContactLost`、`AgvContactRestored` | 決めた時間 GET も通知も来ない（通信が切れているおそれ。なったときに1回）、また来た。組み立てが画面で知らせ、配車が割り当ての候補から外す・戻す。 |
| `ManualStepsDropped` | マニュアルで並べた動作を、予約が取れないので捨てた。 |
| `AgvAutoRegistered` | 未登録の AGV が初めて GET してきたので、種類を決めないまま登録した。 |
| `AgvReportIgnored` | AGV からの通知を無視した（意味がわからない、予期しない、重複、古い、異常のとき、切り離し中の AGV からのエラー）。 |
| `AgvCommandNumbersRecounted` | GET の「前回受け取った番号」に、まだ渡していない番号（今の番号より大きい）が載ってきたので、その次から数え直した（まだ一度も渡していないコマンドは、数え直した番号で渡す）。画面とログで知らせる。 |
| `WaitCycleDetected`、`AgvEscaped`、`EscapeImpossible` | 待ちの輪が続いた、1台を逃がした、どれも逃がせない。 |
| `AgvDetoured` | 全台の計画が、待機パネルへの寄り道を決めた（画面では知らせず、理由をログに残します）。 |

## ドメインモデル

```mermaid
classDiagram
    class AgvOperation {
        <<集約：AGV 1台の交通整理での扱い>>
        MotionProfile 速さ
        ControlStatus コントロールステータス
        ControlStatus? 切り離しから切り替える先
        bool 特殊消耗品受け渡しパネルを走れる
        int? 充電残量
        AgvChargingReport 充電しているかの知らせ
        PanelId? 行き先
        int? 着いたときの向き
        DateTimeOffset? 必要時刻
        PlanStatus? 計画の結果
        AgvSerialNumber[] 塞いでいる AGV
        PlanDetour 寄り道
        PanelId? 逃がしている先
        bool 搬送がある
        bool 緊急停止が長引いている
    }
    class AgvEntry {
        <<Application：技術的なものを足す>>
        ITimer? 緊急停止のタイマー
        ITimer? 充電のタイマー
        DateTimeOffset? 充電ピンに止まり始めた時刻
        bool 充電できていないを知らせた
        覚えたイベント
        待っている GET への知らせ
    }
    class AgvTravel {
        <<走行：区間と指示と位置>>
        AgvSerialNumber Id
        Pose? 位置
        CarrierState キャリア
        long 次に付けるコマンドの番号
        long 累計の走行距離
        AgvState 状態
    }
    class TravelSection {
        <<区間：回転と前後の切り替えで区切った並び>>
        TravelCommand[] 指示
        PanelId[] パネル
        Pose 終わりの姿勢
    }
    class TravelCommand {
        <<前進・後退・回転・自由な回転・特殊な回転>>
    }
    class AgvCommand {
        <<AGV に渡すコマンド：番号つき>>
        long Number
    }
    class PanelReservations {
        <<全台で共有：パネルごとの予約>>
    }
    class PassingOrderGate {
        <<パネルごとの通る順番を守らせる>>
    }
    class PlanAddition {
        <<1台だけ足せるかの判断>>
    }
    class FleetPlanOrder {
        <<全台の計画での役と、計画する順番>>
    }
    class PlanningRole {
        <<enumeration>>
        Participant
        HeldByPerson
        Escaping
        ResettingPosition
        Stopped
    }
    class WaitGraphs {
        <<待ちのグラフと、待っているわけ>>
    }
    class WaitCycles {
        <<待ちの輪を見つける>>
    }
    class Escapes {
        <<逃がす AGV と待機パネルを選ぶ>>
    }
    class ChargingJudge {
        <<充電しているかを決める>>
    }
    class AgvState {
        <<enumeration>>
        Unregistered
        ResettingPosition
        Idle
        Moving
        EmergencyStopped
        Error
    }
    class CarrierState {
        <<enumeration>>
        Raised
        Lowering
        Lowered
        Raising
    }
    class ControlStatus {
        <<enumeration>>
        Auto
        AssignmentPaused
        Manual
        Locked
        Detached
    }
    class AgvChargingStatus {
        <<enumeration>>
        Unknown
        Charging
        NotCharging
        Failed
    }
    class AgvView {
        <<公開する様子>>
        AgvPosition 位置
        AgvPosition 止まれる最初の位置
        AgvState 状態
        BatteryLevel 充電残量
        AgvChargingStatus 充電しているか
        PanelId[] 予約しているパネル
        PanelId[] 走る予定の経路
        ManualActivity マニュアルで走らせているもの
        AgvWaiting 待っているわけ
    }

    AgvEntry --|> AgvOperation
    AgvOperation "1" *-- "1" AgvTravel
    AgvOperation --> ControlStatus
    AgvTravel --> AgvState
    AgvTravel --> CarrierState
    AgvTravel "1" *-- "*" TravelSection : まだ渡していない区間
    AgvTravel "1" *-- "*" AgvCommand : 渡すために用意したコマンド
    TravelSection "1" *-- "*" TravelCommand
    AgvCommand ..> TravelCommand : 動作コマンドの中身
    AgvTravel ..> PanelReservations : 区間を予約して渡す
    AgvTravel ..> PassingOrderGate : 自分の番か
    PlanAddition ..> AgvTravel : 残りの経路を見る
    FleetPlanOrder ..> AgvOperation : 役を決めて並べる
    FleetPlanOrder --> PlanningRole
    WaitGraphs ..> AgvOperation : 待ちのグラフ
    WaitGraphs ..> PanelReservations
    WaitGraphs ..> PassingOrderGate
    WaitCycles ..> WaitGraphs : 輪を探す
    Escapes ..> WaitCycles : 輪の中から選ぶ
    ChargingJudge ..> AgvChargingStatus
    AgvOperation ..> AgvView : 様子にする
    AgvView --> AgvChargingStatus
```

- `AgvTravel` の状態（`AgvState`）は、位置、異常、緊急停止、位置リセット待ち、区間の有無から決めます（優先はこの順）。
- 区間は、自分の番（`ITurnGate`）で、区間のパネルを **すべて予約できたとき** だけ渡します（`TryDispatchNext`）。マニュアルの1つずつの動作と、逃がしている AGV は、通る順番を待たず、予約だけで守ります。
- AGV からの通知の照合の結果は `NotificationOutcome` です。無視したわけ（`IgnoredReportReason`）への読み替えは `ReportJudgement` にあります。
- **通知の連番**（2026-12-16。docs/agv-protocol.md「通知の連番」）：`AgvReport.Sequence`（`AgvReportSequence`：連番なし `Unnumbered`・連番 `Numbered`）。判断は Domain の `AgvReportSequences`（AGV ごとの覚え。受けた充電残量・エラー・エラーを解いた通知の連番）で、`AgvEntry.ReportSequences` にメモリーだけで持ちます。エラーと充電残量の、同じ連番・古い連番を捨て（`AgvReportIgnored`。種類は `AgvReportKind.Error`・`Battery`、番号の代わりに連番）、アラームクリア・位置リセットの完了を受けたら、その連番を覚えます（それより前に送られたエラーを捨てる）。連番 1 の通知と、`lastReceived=-1` でコマンドを取りに来たら、覚えを捨てて数え直します。連番のない通知は、今までどおり受けます。
- 充電しているか（`ChargingJudge`）：AGV が知らせていなければ「わからない」、充電していると知らせたら「充電している」です。充電していないと知らせ、充電ピンのあるパネルに決まった時間以上止まっていて、残量が 100 % 未満なら「充電できていない」、ほかは「充電していない」です。

## オブジェクト

AG0001 が D1 へ向かって区間を1つ走っていて、AG0002 が順番待ちをしていて、AG0003 が充電ピンのあるパネル C1 で充電できていない瞬間です（値は例）。

```mermaid
classDiagram
    direction LR

    class op1["AG0001 : AgvOperation"] {
        コントロールステータス = Auto
        充電残量 = 72
        行き先 = D1
        計画の結果 = Planned
        搬送がある = true
    }
    class tr1["AG0001 : AgvTravel"] {
        位置 = P2, 90
        キャリア = Raised
        状態 = Moving
        次に付けるコマンドの番号 = 13
    }
    class cmd["コマンド12 : MotionCommand"] {
        前進 P3、前進 P4、回転 180
    }
    class sec["残りの区間 : TravelSection"] {
        P4 → P5 → D1
    }
    class op2["AG0002 : AgvOperation"] {
        コントロールステータス = Auto
        行き先 = ST
        計画の結果 = Planned
    }
    class tr2["AG0002 : AgvTravel"] {
        位置 = P6, 0
        状態 = Moving
    }
    class sec2["残りの区間 : TravelSection"] {
        P6 → P4 → P7
    }
    class op3["AG0003 : AgvOperation"] {
        コントロールステータス = Auto
        充電残量 = 40
        充電しているかの知らせ = NotCharging
    }
    class tr3["AG0003 : AgvTravel"] {
        位置 = C1, 0
        状態 = Idle
    }
    class res["予約 : PanelReservations"] {
        AG0001 = P2, P3, P4
        AG0002 = P6
        AG0003 = C1
    }
    class gate["通る順番 : PassingOrderGate"] {
        P4 = AG0001, AG0002
    }
    class view2["AG0002 の様子 : AgvView"] {
        状態 = Moving
        待っているわけ = 順番待ち（AG0001 が P4）
    }
    class view3["AG0003 の様子 : AgvView"] {
        状態 = Idle
        充電しているか = Failed
    }

    op1 *-- tr1
    tr1 *-- cmd
    tr1 *-- sec
    op2 *-- tr2
    tr2 *-- sec2
    op3 *-- tr3
    tr1 ..> res
    tr2 ..> res
    tr3 ..> res
    tr1 ..> gate
    tr2 ..> gate
    op2 ..> view2
    op3 ..> view3
```

- AG0002 は、まだ渡していない区間があるので、状態は走行中（Moving）です。次の区間のパネル P4 を AG0001 が予約していて、通る順番も AG0001 が先なので、区間を渡してもらえずに待っています。
- AG0003 は、充電ピンのあるパネルに 30 秒以上止まっていて、充電していないと知らせているので、「充電できていない」です（`AgvChargingFailed` を1回知らせます）。

## テスト

テストは [tests/FlowHub.Traffic.Tests](../../tests/FlowHub.Traffic.Tests) にあります。流し方は、次のとおりです。

```
dotnet test --project tests/FlowHub.Traffic.Tests
```

- DB を使うテスト（`TrafficStoreTests`）は、メモリ上の SQLite で流します。PostgreSQL での確かめは、統合テスト（`tests/FlowHub.IntegrationTests`）です。
- 時刻とタイマーは、テストの中の `TimeProvider`（時刻を手で進めるもの）で動かします。
- 窓口のテストは、`TrafficFactory.Create` で、本物のルーティングと全台の計画をつないだ `TrafficService` を作ります。全台の計画だけを差し替えるテストもあります。

| ファイル | 確かめること |
|---|---|
| `AgvTravelTests`、`AgvCarrierTests` | 1台の走行（番号、受け渡し、通知の照合、取り下げ、位置リセット）と、キャリアの上げ下げ。 |
| `AgvOperationTests` | だれが動かすか、計画でどう扱うかの決まり。 |
| `FleetPlanOrderTests` | 全台の計画での役（動かすか、どんなわけで障害物にするか）と、計画する順番。 |
| `PanelReservationsTests`、`PassingOrderGateTests`、`PlanAdditionTests` | 予約、通る順番、1台だけ足す判断。 |
| `TravelSectionBuilderTests`、`RouteGraphFactoryTests` | 区間への分け方、ルーティングの入力への変換。 |
| `WaitCycleTests`、`WaitCycleWatchTests` | 待ちの輪を見つける計算と逃がし方の判断、窓口での見張り（タイマー）。 |
| `ChargingStatusTests`、`ChargingPortReleaseTests` | 充電しているかの見分け方、充電ポートが空いた知らせ。 |
| `TrafficServiceTests`、`TrafficPlanningTests`、`TrafficStopHandlingTests`、`AgvStopTests` | 窓口の流れ（動かす、着く、止める）、全台の計画の使い方、緊急停止と異常の扱い。 |
| `ControlStatusTests`、`ManualCommandTests` | コントロールステータスの切り替え、マニュアルのコマンド。 |
| `SpecialTransferAccessTests`、`SpecialTransferMotionTests` | 特殊消耗品受け渡しパネルの出入りと回転。 |
| `AgvViewTests`、`AgvReportIgnoredTests`、`AgvSerialNumberTests` | 公開する様子、無視した通知の知らせ、シリアルナンバー。 |
| `RandomSiteTests` | ランダムなマップの現場（`RandomSite`。現物の AGV の代わりは `FieldAgv`）で、通知の遅れ・重なり・入れ替わり、応答の紛失、緊急停止、エラー、AGV とサーバーの再起動、コントロールステータスの切り替え（切り離しと戻すのも）、マニュアル、キャリアの上げ下げが混ざっても、現物が予約したパネルにだけいて、だまって止まる AGV がいないこと |
| `EscapeLimitTests` | 待ちの輪から逃がすのを、同じ行き先のあいだに 3回までにすること。 |
| `LostDestinationTests`、`StopWithPendingCommandTests`、`EscapeWhileMovingTests`、`MapReplacementTests`、`StoppedCarrierTests` | ランダムな現場で見つけた誤りの、固定のテスト（行き先の取り違え、止まったときの取り下げと予約、走っている途中に逃がす、止まっている AGV がいるときのマップの差し替え、キャリアの指示が残ったまま止める・切り離す） |
| `TrafficStoreTests` | AGV の種類と AGV の登録、コマンドの番号、コントロールステータスの保存。 |
| `CommandNumberSaveTests` | 処理の中で番号が進んだ AGV すべてのぶん、コマンドの番号を保存すること。 |
| `ContactLossTests` | 通信が切れているおそれの見張り（決めた時間、知らせは1回、また来たら解く、予約と行き先はそのまま）。 |
| `MotionNumberMemoryTests` | 区間の番号を直近の 1000 個だけ覚え、それより古い番号の完了を古い通知として捨てること。 |
| `TravelRestoreTests` | 再起動したとき、位置、予約、渡した区間を戻し、渡した区間を走り切れること。 |
| `AgvStateRestoreTests` | 再起動したとき、AGV の状態（異常、緊急停止中、位置リセット待ち）、キャリア、待っているコマンドを戻すこと。緊急停止中のまま戻した AGV は、起動した時刻から長引いたかを数え直すこと。切り離しから戻す位置リセットの完了で、残しておいた戻す先へ切り替わること。 |

- `AgvLink`（公開の形との間の写し）と、未登録の AGV の登録は、Gateway のテスト（`tests/FlowHub.Gateway.Tests`）で確かめています。
- 応答時間は、`tests/FlowHub.PerformanceTests`（[README](../../tests/FlowHub.PerformanceTests/README.md)）で測ります。
