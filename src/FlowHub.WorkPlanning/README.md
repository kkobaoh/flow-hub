# ワークの搬送計画（FlowHub.WorkPlanning）

ワークの搬送を、どのワークを・どこからどこへ頼むかを決めます。運ぶ先と運ぶワークの選び方、優先度と必要時刻、運ぶキャリアの種類、頼めずに待っているわけの知らせを受け持ちます。ワークの記録、知らせの予約、受け渡し（許可を出す、完了で所在を変える）は、ワークの管理（[FlowHub.Works](../FlowHub.Works/README.md)）が受け持ちます。2026-12-10 時点のコードから描いています。

- プロジェクト：本体 `FlowHub.WorkPlanning`、公開の型 `FlowHub.WorkPlanning.Contracts`
- DB：持ちません。頼んだ搬送はメモリーにだけ持ちます。知らせの予約はワークの管理が持ち、これも DB に残しません。再起動したら、知らせはまだ使っていないに戻り、選び直して頼み直します。
- 仕様：[docs/domain/works.md](../../docs/domain/works.md) の「ワークの搬送の選び方と順番」「ワークを運ぶキャリア」「ローダーと入出庫」
- 全体の中での位置（コンテキストの間の依存、配車に渡す搬送の要求の形）：[docs/diagrams/README.md](../../docs/diagrams/README.md) と、リポジトリ直下の AGENTS.md

## システム構成

```mermaid
flowchart LR
    Api["FlowHub.Api<br/>（組み立て、判断の理由のログ、<br/>待っているわけの知らせ）"]

    subgraph planning["FlowHub.WorkPlanning"]
        Contracts["FlowHub.WorkPlanning.Contracts<br/>WorkTransports、WorkTransportRequested、<br/>WorkTransportWaiting"]
        Service["Application<br/>WorkPlanningService、WorkPlanningSubscriptions"]
        Domain["Domain<br/>WorkReplanner（選び直しの判断）、<br/>WorkTripPlanner（運ぶ先と運ぶワーク）、<br/>DestinationKind（運ぶ先の種類ごとの扱い）"]
    end

    Works["FlowHub.Works.Contracts<br/>IWorkRecords、IWorkReservations、IWorkSettings<br/>（ワーク、知らせ、予約、キャリアの種類）"]
    Equipment["FlowHub.Equipment.Contracts<br/>IEquipmentDirectory、TransferPartnerReference<br/>（受け渡しパネル、相手の参照）"]
    Dispatching["FlowHub.Dispatching.Contracts<br/>IDispatchingService<br/>（搬送を頼む・取りやめる、距離、運転状態）"]
    Map["FlowHub.Map.Contracts<br/>（PanelId）"]
    BB["FlowHub.BuildingBlocks"]

    Api --> Service
    Service --> Domain
    Domain --> Works
    Domain --> Equipment
    Service --> Works
    Service --> Equipment
    Service --> Dispatching
    Service --> Map
    Service --> BB
    Works -.イベント（待っているワークか知らせが変わった、<br/>ワークを外した）.-> Service
    Dispatching -.イベント（スタート、取りやめ、完了）.-> Service
    Contracts -.イベント（判断の理由、待っているわけ）.-> Api
```

- 搬送の要求は、運ぶものに依存しない汎用の形（要求元 `works`、運ぶものの参照はワークの変わらない内部の番号（`WorkNumber.CargoRef`）、優先度、必要時刻）で配車に渡します。
- 予約・予約を解くこと・頼んだ搬送の記録（`_trips`、`ActiveTrips`）・待っていることを知らせた記録（`_noticed`）は、ワークを変わらない内部の番号で覚えます。搬送の途中で仮の ID を本当の ID に直しても、取りやめで予約を解く、ワークが外れたら取りやめる、が止まりません。選び方の判断（`WorkReplanner`、`WorkTripPlanner`）は、1回の選び直しの中だけなので、ID で見分けます。
- 受け渡しの相手の参照（`device:…`、`loader:…`）の書き方は、Equipment の `TransferPartnerReference` にだけあります。
- 配車の「許可がほしい」と、受け渡しの完了は、ワークの管理の受け渡しの窓口（`WorkTransferService`）が受けます。ここでは受けません。

## ユースケース

```mermaid
flowchart LR
    Events["ワークの管理・配車（イベント）"]

    subgraph planning["FlowHub.WorkPlanning"]
        U1(["選び直す<br/>（知らせ、加工が終わった、指定、優先度、<br/>予約を解いた、スタートした）"])
        U2(["運ぶ先と運ぶワークを選ぶ<br/>（ワークの順に、一番近い受け入れできる運ぶ先）"])
        U3(["知らせを予約してから、搬送を頼む"])
        U4(["頼めなかったら、予約を戻す"])
        U5(["割り当て前に取りやめたら、予約を解く"])
        U6(["頼めずに待っているわけを、<br/>待ち始めたときに1回知らせる"])
        U7(["判断の理由を公開する"])
        U8(["ワークが外れたら、<br/>積む前の搬送を取りやめる"])
        U9(["完了したら、頼んだ搬送の記録を消す"])
    end

    Events --> U1
    U1 -.include.-> U2
    U2 -.include.-> U3
    U3 -.extend.-> U4
    U1 -.extend.-> U6
    Events --> U5
    U3 -.include.-> U7
    Events --> U8
    Events --> U9
```

- 「受け入れできる」の知らせ1回で、ワークを1個運びます。停止中は選びません（スタートしたら選びます）。
- 知らせるわけは、キャリアの種類を決めていない、行ける運ぶ先がない、いる場所か運ぶ先が登録にない、の3つです。受け入れできる運ぶ先がないだけの待ちは、知らせません。わけが変わったら、また知らせます。待たなくなったら忘れます。
- 積んだあとの取りやめでは、頼んだ搬送の記録だけを消し、予約は解きません（ワークは AGV の中に残り、人が所在を直すと、ワークの管理が予約を解きます）。
- ワークが外れたとき、外す前の所在が AGV の中なら、搬送は取りやめません。
- ワークが外れて取りやめを頼んだとき、配車が「取りやめた」か「知らない搬送」（もう配車にない搬送）と返したら、頼んだ搬送の記録と取りやめの印を消します（取りやめ・完了の知らせが来ないため）。

## ドメインモデル

```mermaid
classDiagram
    class WorkPlanningService {
        <<窓口：ワークの搬送計画>>
        頼んだ搬送と、運んでいるワーク
        待っていることを知らせたワークと、そのわけ
    }
    class WorkReplanner {
        <<判断：選び直し>>
        Prepare() 運べるかの仕分け
        Decide() 選んだ搬送と待つわけ
        ToNotice() 前に知らせたかの差分
    }
    class ReplanInput {
        MovableWork[] 運べるワーク
        DestinationPull[] 予約のない知らせ
        WaitingReason[] 運べないわけ
        DistanceQueries() 見積もる距離
    }
    class ReplanDecision {
        PlannedWorkTrip・MovableWork[] 頼む搬送
        WaitingReason[] 待つわけ
    }
    class MovableWork {
        WorkRecord ワーク
        CarrierTypeId キャリアの種類
        TransferPlace いる場所
    }
    class DestinationKind {
        <<運ぶ先の種類ごとの扱い：装置・ローダー>>
        SerialNumber
        PlaceIn() 受け渡しパネルと相手の参照
        At() ワークのいる場所の相手
    }
    class WorkTripPlanner {
        <<判断：運ぶ先と運ぶワーク>>
    }
    class WaitingWork {
        WorkId ワーク
        WorkPriority 優先度
        DateTimeOffset 待ち始めた時刻
        DateTimeOffset 入庫した時刻
        WorkAcceptor[] 運ぶ先の候補
    }
    class DestinationPull {
        WorkAcceptor 運ぶ先
        DateTimeOffset 知らせた時刻
    }
    class WorkTripPlan {
        PlannedWorkTrip[] 頼む搬送
        UnplannedWork[] 運ばなかったワーク
    }
    class PlannedWorkTrip {
        WorkId ワーク
        WorkAcceptor 運ぶ先
        TransportPriority 優先度
        DateTimeOffset 必要時刻
        int 距離
        DateTimeOffset 運ぶ先が知らせた時刻
    }
    class UnplannedWork {
        WorkId ワーク
        WorkNotPlannedReason わけ
    }
    class WorkNotPlannedReason {
        <<enumeration>>
        NoDestinationAccepting
        DestinationsUnreachable
    }
    class WorkTransportWaitingReason {
        <<enumeration>>
        CarrierNotSet
        DestinationsUnreachable
        PlaceNotRegistered
    }

    WorkPlanningService ..> WorkReplanner : 判断させる
    WorkPlanningService ..> DestinationKind : 受け渡しパネルを調べる
    WorkReplanner ..> ReplanInput : そろえる
    WorkReplanner ..> ReplanDecision : 返す
    ReplanInput "1" *-- "*" MovableWork
    WorkReplanner ..> DestinationKind : いる場所の相手
    WorkReplanner ..> WorkTripPlanner : 選ばせる
    WorkReplanner ..> WorkTransportWaitingReason : 待つわけ
    WorkTripPlanner ..> DestinationKind : 並べ順
    WorkTripPlanner ..> WaitingWork
    WorkTripPlanner ..> DestinationPull
    WorkTripPlanner ..> WorkTripPlan : 返す
    WorkTripPlan "1" *-- "*" PlannedWorkTrip
    WorkTripPlan "1" *-- "*" UnplannedWork
    UnplannedWork --> WorkNotPlannedReason
```

- 選び直しの判断は、Domain の純粋な関数です。`WorkReplanner.Prepare` が運べるワークと運べないわけを分けて見積もる距離を決め、`WorkReplanner.Decide` が選んで（`WorkTripPlanner.Plan`）行けないわけを足し、`WorkReplanner.ToNotice` が前に知らせた待つわけとの差分を返します。`WorkPlanningService` は、距離の見積もり、予約、配車への依頼、イベントの公開だけを行います。
- 運ぶ先（装置、ローダー）の種類ごとの扱い（シリアルナンバー、受け渡しパネル、ワークのいる場所の相手）は、`DestinationKind` だけにあります。置き場（未決事項 #4）のように受け入れる相手の種類が増えたら、このファイルに種類を1つ足します。
- `WorkTripPlanner.Plan` は、副作用のない計算です。ワークを順（優先度 → 待ち始めた時刻 → 入庫した時刻 → ID）に並べ、先のワークから、受け入れできる候補のうち一番近いもの（同じなら先に知らせたもの、それも同じならシリアルナンバーの順）を選びます。使った知らせは、次のワークには使いません。
- 距離は、呼び出す側（`WorkPlanningService`）が先に配車に見積もらせて、関数で渡します。行けない運ぶ先は選びません。
- 必要時刻は、ワークが待ち始めた時刻と、運ぶ先が知らせた時刻の、早いほうです。優先度は、ワークの優先度をそのまま搬送の優先度にします（順位なしは、順位なし）。
- 選んだ理由（距離、運ぶ先が知らせた時刻）は `PlannedWorkTrip` が持ち、`WorkPlanningService` が `WorkTransportRequested` に入れて公開します（基本の原則5）。

## オブジェクト

ローダー LD0001 に入庫したワーク W-1（レシピ R1、優先度 2）を、受け入れできると知らせた FR0001 へ運ぶ搬送 #3 を頼んだ瞬間です（値は例）。

```mermaid
classDiagram
    direction LR

    class w1["W-1 : WaitingWork"] {
        優先度 = Rank(2)
        待ち始めた時刻 = 09:00
        運ぶ先の候補 = FR0001
    }
    class pull["FR0001 : DestinationPull"] {
        知らせた時刻 = 09:05
    }
    class trip["#3 : PlannedWorkTrip"] {
        運ぶ先 = FR0001
        優先度 = Rank(2)
        必要時刻 = 09:00
        距離 = 3200 mm
    }
    class reservation["予約 : WorkReservation"] {
        ワーク = W-1
        相手 = FR0001
    }
    class active["頼んだ搬送"] {
        搬送 3 = 内部の番号 1（W-1）
    }

    w1 ..> trip : もとにして
    pull ..> trip
    trip ..> reservation : 頼む前に取る
    trip ..> active : 頼めたら覚える
```

- 予約（`WorkReservation`）は、ワークの管理が持ちます。ここが持つのは、頼んだ搬送とワークの組だけです。

## 主な型と入り口

| 型 | 場所 | 役割 |
|---|---|---|
| `WorkPlanningService` | `Application/WorkPlanningService.cs` | 窓口。`ReplanAsync`（選び直して頼む）、`OnTransportCanceledAsync`（頼んだ搬送の記録を消す。積む前の取りやめなら予約も解く）、`OnTransportCompletedAsync`（頼んだ搬送の記録を消す）、`OnWorkRemovedAsync`（積む前の搬送を取りやめる）、`ActiveTrips`（頼んだ搬送とワーク。ロックで待たずに、変えたときに置き直す写しを返す。距離は配車の `EstimateDistancesAsync` でまとめて1回で頼む。2026-12-21。R17） |
| `WorkPlanningSubscriptions` | `Application/Subscriptions.cs` | 購読の登録 |
| `WorkReplanner` | `Domain/WorkReplanner.cs` | 選び直しの判断の純粋な関数。`Prepare`（運べるかの仕分け、見積もる距離）、`Decide`（選んだ搬送と待つわけ）、`ToNotice`（前に知らせた待つわけとの差分） |
| `WorkTripPlanner` | `Domain/WorkTripPlanner.cs` | 運ぶ先と運ぶワークを選ぶ純粋な関数（`Plan`）。入力は `WaitingWork` と `DestinationPull`、出力は `WorkTripPlan` |
| `DestinationKind` | `Domain/DestinationKind.cs` | 運ぶ先の種類ごとの扱い（`Of`、`At`、`SerialNumber`、`PlaceIn`）。受け入れる相手の種類を足すときは、ここだけを直す |

- 組み立て（`FlowHub.Api` の `FlowHubSystem`）が `new WorkPlanningService(ワークの記録を読む口, 知らせを予約する口, ワークの設定, 受け渡す相手の登録, 配車, イベントの公開, TimeProvider)` で作り、`WorkPlanningSubscriptions.Register` で購読をつなぎます。入り口のクラス（`InMemory…`、`…Database`）はありません。
- `ReplanAsync` の流れ：
  1. 停止中なら、何もしません。
  2. ワークの管理から、ワーク、予約、知らせを読み、`WorkReplanner.Prepare` で、運ぶのを待っていて予約のないワークを、運べるもの（形からキャリアの種類、いる場所から受け渡しパネルがわかる）と、待っているわけに分けます。知らせは、予約のないものだけを使います。
  3. 受け入れできる運ぶ先にだけ（`ReplanInput.DistanceQueries`）、配車に距離を見積もらせます。
  4. `WorkReplanner.Decide` で選び（`WorkTripPlanner.Plan`）、行けないワークを待っているわけに足します。
  5. 選んだ搬送ごとに、知らせを予約してから、配車に頼みます。予約できなければ（選んだあとに変わった）、飛ばします。頼めなければ、そこでやめ、予約を戻して、例外を伝えます。
  6. 判断の理由と、新しく待ち始めたわけ（`WorkReplanner.ToNotice`）を、ロックを外してから公開します。

## 公開しているもの（FlowHub.WorkPlanning.Contracts）

| 名前 | 種類 | 中身 |
|---|---|---|
| `WorkTransports.Requester` | 決まりごと | ワークの搬送の要求元（`works`。ワークの管理の `WorkTransportRequests.Requester` と同じ値） |
| `WorkTransportRequested` | イベント | 搬送を頼んだ。ワーク、搬送、搬送元と運ぶ先（`From`、`To`。受け渡す相手の参照）、そう選んだわけの値（距離 `DistanceMillimeters`、運ぶ先が知らせた時刻 `PulledAt`）を持つ。組み立てが文にしてログに出す（画面では知らせない） |
| `WorkTransportWaiting` | イベント | 搬送を頼めずに待っている（待ち始めたときに1回）。わけは `WorkTransportWaitingReason`。組み立てが画面とログで知らせる |

- ほかのコンテキストに見せる窓口のインターフェースと、ポートはありません。`WorkPlanningService` は、組み立てだけが使います。

### 購読しているイベント

| イベント | どこから | すること |
|---|---|---|
| `WorkWaitingChanged` | ワークの管理 | 選び直す（`ReplanAsync`） |
| `WorkRemoved` | ワークの管理 | 積む前の搬送を取りやめる |
| `OperationStarted` | 配車 | 選び直す |
| `TransportCanceled` | 配車 | 要求元が `works` で、積む前なら、予約を解く |
| `TransportCanceledBeforeAssignment` | 配車 | 要求元が `works` なら、頼んだ搬送の記録を消して、予約を解く（画面で、割り当て前の搬送を取りやめたとき。予約を解いたイベントで、選び直す。2026-12-14） |
| `TransportCompleted` | 配車 | 要求元が `works` なら、頼んだ搬送の記録を消す |

## ロックと後始末の作り

- `WorkPlanningService` は `SemaphoreSlim` を1つ持ち、選び直しと、頼んだ搬送の記録の出し入れを、1つずつ順に行います。
- ロックの中で、ワークの管理の予約（`ReserveAsync`）と、配車（距離の見積もり、搬送を頼む）を呼びます。ロックを取る順番は、ワークの搬送計画 → ワークの管理、ワークの搬送計画 → 配車です（依存の向きと同じ）。
- 予約を解くこと（`ReleaseAsync`）、搬送の取りやめ（`CancelAsync`）、イベントの公開は、ロックを外してから行います。
- ワークが外れて搬送を取りやめるとき、頼んだ搬送の記録は、取りやめられた（`Canceled`）ときだけ消します。取りやめの途中（`Canceling`）、最後まで終える（`Completing`）、取りやめられない（`NotCancelable`）ときは残し、取りやめか完了のイベントで消します。取りやめを頼んだ搬送には印を付け（ロックの中で）、同じイベントが重なって届いても、取りやめを重ねて頼みません。頼めなかった（例外）ときは印だけを外します。
- 予約は、搬送を頼む前に取ります。頼めなかったら予約を戻すので、「予約だけが残る」ことはありません。選んだあとにワークや知らせが変わっていたら、予約が断られるので、その搬送は頼みません（変わったことのイベントで、また選び直します）。
- 同じイベントが2回届いても、予約のあるワークと知らせは選ばないので、二重に頼みません。
- 再起動したら、頼んだ搬送の記録と、待っていることを知らせた記録は消えます。予約も消えるので、選び直して頼み直します。

## テスト

- 場所：`tests/FlowHub.WorkPlanning.Tests`
- 流し方：`dotnet test --project tests/FlowHub.WorkPlanning.Tests`

| ファイル | 確かめていること |
|---|---|
| `WorkTripPlannerTests.cs` | 選び方と順番（純粋な関数を、そのまま呼ぶ）、優先度の写し方、呼び出し側の誤り |
| `WorkReplannerTests.cs` | 選び直しの判断（運べるかの仕分け、見積もる距離、行けないわけ、知らせる差分）と、運ぶ先の種類ごとの扱い（純粋な関数を、そのまま呼ぶ） |
| `WorkPlanningServiceTests.cs` | 予約してから頼むこと、二重に頼まないこと、停止中、待っているわけの知らせ、頼めなかったときの予約、取りやめ、完了、ワークが外れたとき |
| `WorkRenameDuringTransportTests.cs` | 搬送の途中で仮の ID を直しても、積む許可・積んだ完了・降ろす許可・加工のリクエスト・取りやめ・予約を解く・ワークが外れたときの取りやめが止まらないこと（ワークの管理の受け渡しの窓口と、本物の購読でつなぐ） |

- `WorkPlanningServiceTests` は、ワークの管理と Equipment の DB に残さない本物（`InMemoryWorks`、`InMemoryEquipment`）と、配車の偽物（テストのファイルの中の `FakeDispatching`）で組み立てます。
- 時刻は `TimeProvider` を渡します（テストでは、手で進める時計）。
