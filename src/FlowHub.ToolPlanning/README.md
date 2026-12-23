# 消耗品の搬送計画（FlowHub.ToolPlanning）

消耗品の搬送を、いつ・何を・どこからどこへ頼むかを決めます。優先度と必要時刻の計算、消耗品の種類でまとめること（1往復）、届ける元のステーションの選び方、返す先、積んだまま止まった AGV のものの行き先、プレートを頼む先と届け先、プレートの回収、頼んだ搬送の中身（画面の搬送の一覧のため）を受け持ちます。消耗品そのもの（在庫、所在、予約）は持たず、[消耗品の管理](../FlowHub.Consumables/README.md)に聞きます。2026-12-09 時点のコードから描いています。

- プロジェクト：本体 `FlowHub.ToolPlanning`、公開の型 `FlowHub.ToolPlanning.Contracts`
- DB：持ちません。頼んだ搬送の中身はメモリーにだけ持ち、再起動したら判断し直して頼み直します。
- 参照してよい相手は、[docs/architecture.md](../../docs/architecture.md) の依存の図にあります（決まりのもとは `tests/FlowHub.ArchitectureTests/ContextRules.cs`）。
- 全体の中での位置は [docs/diagrams/](../../docs/diagrams/README.md)、仕様は [docs/domain/dispatching.md](../../docs/domain/dispatching.md)（「搬送の考え方」「搬送の優先度」「配車」）と [docs/domain/consumables.md](../../docs/domain/consumables.md)（「必要時刻」「ステーション」）を見ます。ここには、このプロジェクトの中身だけを書きます。

## システム構成

```mermaid
flowchart LR
    Api["FlowHub.Api<br/>（出庫・手入力・指名の操作、<br/>画面の搬送の一覧、判断の理由をログに出す）"]

    subgraph planning["FlowHub.ToolPlanning"]
        Contracts["FlowHub.ToolPlanning.Contracts<br/>TransportDescription、TransportPurpose、<br/>TransportMethod、TransportPlate、PlanningDecided"]
        Service["Application<br/>ToolPlanningService、ToolPlanningSubscriptions、<br/>PlateTransportPlanning、CarriedTransportPlanning、<br/>RequestCleanup、TransportRequests"]
        Domain["Domain<br/>ConsumableNeeds、TripPlanner、StationChooser、TripBook、<br/>PlatePlanner、UnneededRequests、<br/>PlanningRules（NeedClock、TransportPriorities、<br/>CarriedPlanner、PlateRequestOrder など）"]
    end

    Consumables["FlowHub.Consumables.Contracts<br/>IConsumablesLayout、IConsumablesStock、<br/>IConsumableRecordDesk、IPlateTransports<br/>（不足と回収、在庫、予約、出す ID、プレート）"]
    Dispatching["FlowHub.Dispatching.Contracts<br/>IDispatchingService<br/>（搬送を頼む・取りやめる、距離、運転状態）"]
    Equipment["FlowHub.Equipment.Contracts<br/>（シリアルナンバー）"]
    Map["FlowHub.Map.Contracts<br/>（PanelId）"]
    BB["FlowHub.BuildingBlocks"]

    Api --> Service
    Service --> Domain
    Service -->|"聞く、予約する、頼む"| Consumables
    Service -->|"搬送を頼む・取りやめる"| Dispatching
    Service --> Equipment
    Service --> Map
    Service --> BB
    Consumables -.イベント（在庫が変わった）.-> Service
    Dispatching -.イベント（完了、取りやめ、割り当て前の取りやめ、スタート）.-> Service
    Contracts -.イベント（判断の理由）.-> Api
```

- 搬送の要求は、運ぶものに依存しない汎用の形（要求元 `consumables`、運ぶものの参照、優先度、必要時刻）で配車に渡します。配車は運ぶものを知りません。
- 外部（ステーション、上位システム）へは、自分では通信しません。消耗品の管理の口（出す ID を頼む、プレートを頼む、補充を頼む、出庫を頼む）を呼びます。受け渡しの許可と完了も、消耗品の管理と受け渡しの窓口（Equipment）の受け持ちです。
- ワークの搬送は、同じ立場の [FlowHub.WorkPlanning](../FlowHub.WorkPlanning/README.md) が受け持ちます。

## ユースケース

```mermaid
flowchart LR
    Events["消耗品の管理・配車（イベント）"]
    Operator["運用・保守（画面）"]
    Screen["画面の搬送の一覧"]

    subgraph planning["FlowHub.ToolPlanning"]
        U1(["判断をやり直す<br/>（在庫が変わった、スタートした、<br/>搬送を取りやめた：割り当てたあとも、<br/>画面などが割り当て前に取りやめたときも）"])
        U2(["不足を届ける搬送を頼む<br/>（届ける元を選び、1往復にまとめ、<br/>ステーションに出す ID を頼んでから）"])
        U3(["回収する搬送を頼む（返す先を選ぶ）"])
        U4(["積んだまま止まった AGV のものを<br/>要る装置へ届ける・ステーションへ返す"])
        U5(["プレートを頼む・届ける・届け先を決め直す"])
        U6(["要らなくなった搬送を取りやめる"])
        U7(["補充を頼む（足りないとき）"])
        U8(["出庫・手入力・指名の前に、<br/>割り当て前の搬送を取りやめて出し直す"])
        U9(["頼んだ搬送の中身を答える"])
        U10(["判断の理由を公開する"])
        U11(["装置の置き場所のプレートを回収する搬送を頼む"])
        U12(["頼めずに待っていること、<br/>ストッカーの詰まりを知らせてもらう"])
        U13(["完了した搬送を記録から消す"])
    end

    Events --> U1
    Events --> U13
    U1 -.include.-> U2
    U1 -.include.-> U3
    U1 -.include.-> U4
    U1 -.include.-> U5
    U1 -.include.-> U6
    U1 -.include.-> U11
    U1 -.extend.-> U7
    U1 -.extend.-> U12
    Operator --> U8
    U8 -.include.-> U1
    Screen --> U9
    U2 -.include.-> U10
    U3 -.include.-> U10
    U5 -.include.-> U10
    U11 -.include.-> U10
```

- 順番は、搬送の優先度（装置ごとの優先度。異常の復旧と取りやめの後始末は一番先）、次に必要時刻で決めます（基本の原則6）。
- ステーションが ID を返した届ける要求は、判断のやり直しで出し直しません（同じ不足でステーションへ何度も頼まないため。基本の原則3）。要らなくなったときだけ取りやめます。
- システムの運転状態が停止のあいだは、判断をやり直しません（スタートしたらやり直します）。運転状態は、`ReplanCoreAsync` の最初に、ロックの中で確かめます（出庫の指示・手入力・指名・指名の取り消し・取りやめの後始末から呼ばれても、同じく止まります）。
- 1回の判断（`ReplanCoreAsync`）は、次の順です。どの段も、様子を写す（聞く）→ Domain で決める → 実行する（予約して頼む、知らせる）の順に進めます。
  1. （`RequestCleanup`）割り当て前の要求を取りやめて予約を解く（届ける要求は残す）。まるごと要らなくなった要求を取りやめる。
  2. （`CarriedTransportPlanning`）積んだまま止まった AGV のものの行き先を決める（ステーションの在庫より先に使う）。返すときの候補は、積んでいるものの種類をすべて扱い、AGV から行けるステーションだけ。そのうち、積んでいるものをいちばん多く出したステーションへ返す（同じ数なら AGV から近いほう。出したステーションが候補になければ、AGV から一番近い候補。`StationChooser.ReturnCarriedTo`）。そうしたステーションがなければ（1種類でも）、積んだまま待ち、わけ（`TransportWaitReason.NoStationForAllKinds`）を知らせてもらう。扱うステーションはあるが行けないときは `ReturnStationUnreachable`（2026-12-10）。
  3. （`PlanConsumablesAsync`、`ConsumableNeeds`）装置ごとの様子を1回で写し、不足と回収と返す先を決める。詰まりと、返す先へ行けないもの（`ReturnStationUnreachable`）、回収するものの種類を扱うステーションがないもの（`NoStationForKind`。2026-12-10）を知らせてもらう。
  4. （`PlanConsumablesAsync`、`TripPlanner`）回収の往復を組み立てる（頼むのは、判断の終わりにプレートの搬送とまとめて1回で）。届ける往復を組み立てて、ステーションに出す ID を頼む列に入れる。足りないぶんは補充を頼む。
  5. （`PlateTransportPlanning`）プレート：設定が変わった搬送を取りやめる、できたプレートの届け先を決め直す、プレートを頼む、届ける搬送を頼む、回収する搬送を頼む。プレートを頼む前に、「確かめてください」の置き場所（消耗品の管理の `PlatePlacesAwaitingCheck`。プレートが所在不明になった）には頼まず、待っているわけ `PlateWaitReason.PlaceNeedsCheck` を知らせてもらう（人が装置の画面で解くまで。2026-12-11。RX-21）。
  6. ロックを外してから、ためた通信を送り、ステーションに出す ID を頼む。返ったらロックを取り直し、返った ID に予約を付けて搬送を頼む。

## ドメインモデル

```mermaid
classDiagram
    class TripBook {
        <<頼んだ搬送の記録>>
        積んだまま止まっている搬送
    }
    class Trip {
        TripKind 届ける／回収する
        DeviceSerialNumber 装置
        StationSerialNumber ステーション
        CarrierLoad 運び方と1往復の個数
        ConsumableId[] 運ぶもの
        TransportPriority 優先度
        DateTimeOffset 必要時刻
        TransportMethod 方式
        string 選んだわけ
        PickCount[] ステーションに出してもらう数
        ConsumableId[] 指名したもの
    }
    class CarriedTrip {
        <<積んだまま止まった AGV のもの>>
        TransportId 積んだ搬送
        CarriedDestination 届ける／返す
    }
    class PlateRecoveryTrip {
        <<装置の置き場所のプレートを回収する>>
    }
    class Shortage {
        DeviceSerialNumber 装置
        VarietyId 品種
        int 個数
        優先度と見つけた時刻
    }
    class Recovery {
        DeviceSerialNumber 装置
        DeviceRecovery 回収するもの
        StationChoice 返す先と選んだわけ
        優先度と判断した時刻
    }
    class ConsumableNeeds {
        <<判断：不足、回収と返す先、詰まり、聞く距離>>
    }
    class TripPlanner {
        <<判断：往復のまとめ方と在庫の割り振り>>
    }
    class DeliveryPlan {
        Trip[] 届ける往復
        品種ごとの足りない数（補充）
        行けないステーションにある指名したもの
    }
    class StationChooser {
        <<判断：届ける元と返す先とプレートを頼む先>>
        選び方は、近い順／古いものから
        返す先の候補は、返すものの種類をすべて扱うステーション
    }
    class StationTraffic {
        <<ステーションごとの、これから積むか降ろす搬送>>
        混んでいるか（ほかの装置のぶんが2件以上）
    }
    class CarriedPlanner {
        <<判断：積んだままのものを届けるか返すか>>
    }
    class PlatePlanner {
        <<判断：プレートの届け先、頼むステーション、回収の返す先、待つわけ>>
    }
    class UnneededRequests {
        <<判断：割り当て済みの要求を取りやめるか>>
    }
    class NeedClock {
        <<不足と回収を見つけた時刻（必要時刻）>>
    }
    class TransportPriorities {
        <<判断：搬送の優先度>>
    }
    class TransportDescription {
        TransportPurpose 目的
        TransportMethod 方式
        CargoCount[] 品種ごとの数
        ConsumableId[] 運ぶもの
        TransportPlate プレート
    }
    class TransportMethod {
        <<enumeration>>
        Kanban
        OneTimeKanban
        AbnormalRecovery
    }

    TripBook "1" *-- "*" Trip : 搬送の番号ごと
    TripBook "1" *-- "*" CarriedTrip
    TripBook "1" *-- "*" PlateRecoveryTrip
    ConsumableNeeds ..> Shortage : 返す
    ConsumableNeeds ..> Recovery : 返す
    ConsumableNeeds ..> StationChooser
    ConsumableNeeds ..> StationTraffic : 混み具合を聞く
    ConsumableNeeds ..> NeedClock
    TripPlanner ..> Shortage
    TripPlanner ..> Recovery
    TripPlanner ..> StationChooser
    TripPlanner ..> DeliveryPlan : 返す
    DeliveryPlan "1" *-- "*" Trip
    CarriedPlanner ..> Shortage
    PlatePlanner ..> StationChooser
    UnneededRequests ..> Trip : 確かめる
    NeedClock ..> Shortage : 見つけた時刻
    TransportPriorities ..> Shortage : 優先度
    Trip ..> TransportDescription : 画面へ
    TransportDescription --> TransportMethod
```

- 判断（往復のまとめ方、ステーションの選び方、積んだままのものの行き先、プレートの届け先と回収の返す先と待つわけ、割り当て済みの要求を取りやめるか、優先度、並べる順）は Domain の副作用のない関数です。距離や在庫は、引数か関数で受け取ります（距離は、Application が配車に聞いてから渡します。消耗品の不足と回収で聞く組は、`ConsumableNeeds` が先に挙げます）。
- 選んだわけ（`Trip.Reason`、`StationChoice.Reason`）は Domain の関数が文で返し、`TransportRequests` が `PlanningDecided` で公開します（ログに出すだけ。基本の原則5）。
- プレートを届ける搬送は、`TripBook` には搬送の番号と頼んだプレートの番号（`PlateRequestId`）だけを持ちます。中身は消耗品の管理の `PlateRequestRecord` です。

## オブジェクト

AA0001 で DR-5 が1個足りないと判断して、ST0001 から届ける搬送 #12 を頼んだ瞬間です（値は例）。

```mermaid
classDiagram
    direction LR

    class s1["AA0001 の不足 : Shortage"] {
        品種 = DR-5
        個数 = 1
        優先度 = Rank 1
        見つけた時刻 = 10:02
    }
    class trip["#12 : Trip"] {
        届ける
        装置 = AA0001
        ステーション = ST0001
        運ぶもの = T-0101（ステーションが選んだ）
        ステーションに出してもらう数 = DR-5 が 1個
        方式 = Kanban
        必要時刻 = 10:02
        選んだわけ = 近い順、装置まで 3200mm
    }
    class load["運び方 : CarrierLoad"] {
        キャリア = tool-carrier
        1往復 = 4個まで
    }
    class book["記録 : TripBook"]
    class desc["#12 の中身 : TransportDescription"] {
        目的 = Delivery
        方式 = Kanban
        DR-5 = 1個
        運ぶもの = T-0101
    }

    s1 ..> trip : もとにして
    trip --> load
    book *-- trip
    trip ..> desc
```

## 主な型と入り口

### Application（`FlowHub.ToolPlanning/Application`）

入り口は `ToolPlanningService` の1つだけです。ロック、購読、段取り（どの順に判断するか）を持ち、中身は次のクラスに任せます（2026-12-22 に分けた。どれも、入り口のロックの中で呼ばれ、自分ではロックを取りません）。

| クラス | 受け持ち |
|---|---|
| `PlateTransportPlanning` | プレートの搬送の計画：設定が変わった搬送の取りやめ、届け先の決め直し、ステーションへの頼み、届ける・回収する搬送の頼みを作る、積んだまま止まったプレートの行き先 |
| `CarriedTransportPlanning` | 積んだまま止まった AGV の消耗品の行き先（届けるか、ステーションへ返すか） |
| `RequestCleanup` | 出した要求の取りやめ：割り当て前のもの、要らなくなったもの、人が変える消耗品の入ったもの |
| `TransportRequests` | 配車に頼む・取りやめる（予約してから頼み、頼めなければ予約を戻す）、台帳に覚える、選んだわけを残す |
| `DistanceCache` | 1回の判断のあいだの、経路の距離の覚え（まとめて聞く） |

`ToolPlanningService` の入り口は、次のとおりです。

| 入り口 | 呼ぶ人 | すること |
|---|---|---|
| `ReplanAsync` | 購読者（`StockChanged`、`OperationStarted`） | 判断をやり直す。停止のあいだは何もしない |
| `OnTransportCanceledAsync` | 購読者（`TransportCanceled`） | 予約を解き、積んだまま止まった搬送を覚えて、判断をやり直す。受け渡しの途中で中断した搬送（`CargoLost`）なら、判断の前に消耗品の管理の `AbandonTransferAsync` でその受け渡しのものを所在不明にしてもらい、プレートの届け・回収も頼み直さない（消耗品の管理の購読と、どちらが先に届いても同じ結果。システムからは回収に行かない） |
| `OnTransportCanceledBeforeAssignmentAsync` | 購読者（`TransportCanceledBeforeAssignment`） | 画面などが、割り当て前の搬送を取りやめた。頼んだ搬送の覚えを消して予約を解き、プレートを届ける搬送・回収する搬送は「また頼む」に戻して、判断をやり直す（割り当てたあとに、積まずに取りやめたときと同じ）。この窓口が取りやめを頼んで、もう覚えを消した搬送と、同じ知らせの2回目は、何もしない（2026-12-14。それまでは購読しておらず、画面で取りやめると、覚えと予約を持ち続けて、頼み直さなかった） |
| `OnTransportCompletedAsync` | 購読者（`TransportCompleted`） | 記録から消す |
| `RequestShipmentAsync`、`EditManuallyAsync`、`DeleteManuallyAsync`、`CancelDesignationAsync` | 画面（組み立て） | その消耗品が入った要求を、割り当て前なら取りやめてから消耗品の管理を呼び、判断をやり直す。割り当て済みなら断る（`InAssignedTransport`） |
| `DesignateAsync` | 画面（組み立て） | 指名を記録して、判断をやり直す |
| `DescribeTransports` | 画面（組み立て） | 頼んだ搬送の中身を、搬送の番号ごとに返す |

- `ToolPlanningSubscriptions`（`Subscriptions.cs`）：購読の登録。要求元が `consumables` でない搬送のイベントは、扱いません。
- 中に持つ状態：`TripBook`（頼んだ搬送）、`NeedClock`（見つけた時刻）、ステーションに ID を頼んでいる途中の往復（`_pendingPicks`）。

### Domain（`FlowHub.ToolPlanning/Domain`）

| 型 | 受け持ち |
|---|---|
| `ConsumableNeeds`、`RecoveryPlan` | 1回で写した様子から、不足、回収と返す先（行けない・扱うステーションがないものは分けて挙げる）、詰まり、装置の空きを決める。要る距離の組も挙げる（2026-12-22 に Application から出した） |
| `TripPlanner`（`PlanDeliveries`、`PlanRecoveries`、`TripReason`）、`StockPool` | 不足と回収から、1往復ぶんずつの要求を組み立てる。同じ装置・ステーション・消耗品の種類ごとに、キャリアに入る個数で分ける |
| `StationChooser`（`SupplyOrder`、`HandlingAll`、`ReturnTo`、`ReturnCarriedTo`、`PlateStation` と、わけの文） | 届ける元、返す先、プレートを頼む先を選ぶ。行けないステーションは選ばない。返す先の候補は、返すものの種類をすべて扱うステーション（`HandlingAll`）。積んだまま止まったものは、候補のうちいちばん多く出したステーションへ（`ReturnCarriedTo`）。回収は、出したステーションが混んでいるときだけ、混んでいない一番近いところへ（`ReturnTo`） |
| `StationTraffic` | ステーションごとの、これからそこで積むか降ろす消耗品の搬送。回収したものを返す先が混んでいるか（ほかの装置のぶんが2件以上）を答える（2026-12-23） |
| `TripBook`、`CarriedTrip`、`PlateRecoveryTrip`、`TripCancellation` | 頼んだ搬送の記録と、取りやめ・完了のときの変わり方 |
| `NeedClock` | 不足と回収を最初に見つけた時刻。続いているあいだは変えない |
| `TransportPriorities`、`Carriages`、`CargoCounts` | 優先度の決め方、運び方の読み方、搬送の中身の数え方 |
| `PlateRequestOrder`、`PlateDestinationOrder` | プレートを頼む順、届け先を選ぶ順 |
| `CarriedPlanner`、`CarriedDecision` | 積んだまま止まった AGV のものを、届けるか返すか |
| `PendingPicks` | ステーションに出す ID を頼んでいる途中の往復のぶんを、装置の不足から引く（同じ不足に二重に頼まない。2026-12-21 に Application から出した） |
| `PlatePlanner`、`HeldPlateDecision`、`PlateRecoveryDecision` | プレートの届け先（頼む順で行ける最初の置き場所）、積んだまま止まったプレートを届けるか返すか待つか、頼むステーション（行けるところから選び方で）、回収するプレートを返すステーションと待つわけ |
| `UnneededRequests`、`RequestCheck` | 割り当て済みの要求を確かめるか（積み込んだ回収と、降ろし終えた届ける要求は取りやめない）と、その要求のぶんを数えずに判断してまだ要るか |

`NeedClock` から `PendingPicks` までは、`PlanningRules.cs` にあります。

- 「まだ要るか」の判断に使う様子（その要求のぶんの予約を外した装置の不足と回収、運ぶものの所在と品種）は、消耗品の管理の `EvaluateWithoutRequest` が1回のロックで写します（予約を外して判断し、元のとおりに戻す。途中で例外になっても戻す。2026-12-21。R1）。予約を解いてから付け直すまでのあいだに、予約のない在庫がほかから見えることはありません。
- 1回の判断に要る装置ごとの様子（受け渡し口、不足と回収、優先度）と、ステーション、消耗品の種類の設定と品種の種類、消耗品を出したステーションは、消耗品の管理の `ReadPlanningSnapshot` で1回で写します（`PlanningSnapshot`。2026-12-21。R1 の #89）。積んだまま止まった AGV のものを決めるときは、前の AGV のぶんの予約で変わるので、AGV ごとに写します。ステーションの在庫と指名、プレートの様子は、判断の途中で予約を付けると変わるので、その都度聞きます。プレートを運ぶキャリアの種類は、判断の最初に1回だけ読みます（#90）。
- 画面の搬送の一覧（`DescribeTransports`）は、ロックで待たずに、最後にロックを外したときの要求の写しを読みます（判断は、配車の答えを待つあいだもロックを持つため。2026-12-21。R17）。距離は、聞くループの前に配車の `EstimateDistancesAsync` でまとめて聞いて覚えます。

## 公開しているもの（Contracts）

- **画面に出す形**：`TransportDescription`（目的 `TransportPurpose`、方式 `TransportMethod`、品種ごとの数 `CargoCount`、運ぶ消耗品の ID、プレート `TransportPlate`）
- **イベント**：`PlanningDecided`（何を頼んだかと、そう選んだわけ。組み立てがログに出す）
- ほかのコンテキストから呼ぶ窓口のインターフェースは、ありません。`ToolPlanningService` を、組み立て（`FlowHub.Api`）だけが使います。
- **購読するイベント**：消耗品の管理の `StockChanged`、配車の `TransportCompleted`・`OperationStarted`・`TransportCanceled`・`TransportCanceledBeforeAssignment`

## ロックと後始末

- ロックは `ToolPlanningService` の `_gate`（`SemaphoreSlim`）の1つだけです。入り口は `LockedAsync` を通ります（`DescribeTransports` と `OnTransportCompletedAsync` は、記録を読む・消すだけなので、自分でロックを取ります）。
- ロックの中から、消耗品の管理と配車を呼びます。ロックを取る順番は、搬送計画 → 消耗品の管理 → 配車です（逆の向きには呼ばれません。イベントは、ためてから届くので、ロックの中から公開しても自分には戻りません。これは公開の口 `IEventPublisher` の約束です。2026-12-21）。
- 外部への通信は、ロックの中では `OutboundCalls` にためるだけにして、ロックを外してから送ります。処理が途中で失敗しても、ためた通信は送ります（消耗品の管理は、もう頼んだものとして状態を進めているため）。
- ステーションに出す ID を頼むのは、ロックを外してからです。頼んでいる途中の往復（`_pendingPicks`）のぶんは、次の判断で在庫と空きから引いて数え、同じ不足に二重に頼みません。返ったらロックを取り直し、消耗品の管理が確かめ直してから予約を付けます。失敗したら、頼んでいる途中の往復を忘れて、次の判断でまた頼みます。
- `DescribeTransports` は、記録を写してからロックを外し、そのあとで消耗品の管理に品種を聞きます。
- 回収とプレートの搬送は、頼み（`PlannedRequest`）を集めて、判断の終わりにまとめて1回で頼みます（配車は、頼まれるたびに全台の割り当てをやり直すため）。届ける往復は、ステーションが答えたものから1件ずつ頼みます（2026-12-21 にユーザーが決定。R17）。
- 往復の要求（`TransportRequests.RequestAsync`）は、消耗品を予約してから配車に頼みます。配車に頼めなかったら（例外）、束の全部の予約を戻して（`ReleaseReservations`）から、例外をそのまま返します（2026-12-17。ワークの搬送計画と同じ。次の判断で、また頼む）。配車は、受け付けたあとの割り当ての失敗では例外を返さないので、戻すのは受け付けられなかったときだけです。
  - 予約そのものを残せなかったときも、同じく、その往復の予約を戻してから例外を返します（ステーションに出す ID を頼んだときに付けた予約も戻る。2026-12-21。推奨で決定。覆せます）。

## 再起動

- DB を持たないので、頼んだ搬送の記録、見つけた時刻、積んだまま止まっている搬送は、再起動で消えます。
- 配車の搬送も残らないので、スタートしたとき（`OperationStarted`）に判断し直して頼み直します。不足と回収の必要時刻は、判断し直した時刻になります（プレートの要るようになった時刻は、消耗品の管理が DB に残しています）。
- AGV の中にあった消耗品は、消耗品の管理が所在不明にします（人の確認を待ちます）。

## テスト

`tests/FlowHub.ToolPlanning.Tests` にあります。

- 搬送計画には、本物の消耗品の管理を `Interceptor`（テストの道具。.NET 標準の `DispatchProxy`）で包んで渡します。差し替えなければ本物と同じに動き、決めた口だけを失敗させたり、違う答えを返させたりできます（口を手で全部写さずに済む。R3。2026-12-21）。包むのは、在庫と予約の口（`Intercept`）とプレートの口（`InterceptPlates`）です。

```
dotnet test --project tests/FlowHub.ToolPlanning.Tests
```

- Domain の関数（I/O なし）：`ConsumableNeedsTests`（`ConsumableNeeds`）、`PlanningRulesTests`（`TripBook`、`NeedClock`、優先度、数え方、並べる順、`CarriedPlanner`）、`PlanningReasonsTests`（選んだわけの文、`StationChooser`、`TripPlanner`）、`PlatePlannerTests`（`PlatePlanner`）、`UnneededRequestsTests`（`UnneededRequests`）
- 窓口：`ToolPlanningServiceTests`（判断のやり直し、届ける・回収する、出す ID、ロック）、`ToolPlanningCancelTests`（取りやめと積んだままのもの）、`ToolPlanningPlateRequestTests`（プレート）、`ToolPlanningStationChoiceTests`（ステーションの選び方）、`ToolPlanningSubscriptionsTests`（購読）
- 窓口のテストは、本物の `ConsumablesService`（DB なし）と、偽物の配車（`FakeDispatching`）・ステーション（`NoStations`）・上位システム（`RecordingReplenishment`）を組み合わせて流します。偽物は `TestDoubles.cs` にあります。
- 時刻は 公式の `FakeTimeProvider` で進めます。
