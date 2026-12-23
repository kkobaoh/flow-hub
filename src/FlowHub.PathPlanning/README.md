# 全台の経路の計画（FlowHub.PathPlanning）

全台の AGV の経路を、時刻つきでまとめて計画します（先の AGV を避ける、パネルごとの通る順番を決める）。状態を持たない計算で、ほかのコンテキストにも BuildingBlocks にもルーティングにも依存しません。2026-12-09 時点のコードから描いています。

- プロジェクト：本体 `FlowHub.PathPlanning`、公開の型 `FlowHub.PathPlanning.Contracts`
- DB：持ちません。イベントとロックもありません。
- 仕様と決めごと：[AGENTS.md](../../AGENTS.md) の「プロジェクトの構成」（ほかに依存しない理由、通る順番を守らせるのは交通整理であること）、[docs/domain/system.md](../../docs/domain/system.md) の「応答時間」。全体の図は [docs/diagrams/](../../docs/diagrams/README.md) にあります。

## システム構成

```mermaid
flowchart LR
    subgraph callers["使う側"]
        Traffic["FlowHub.Traffic<br/>（マップを計画専用の形に変え、全台の計画を頼み、<br/>通る順番を守らせる）"]
        Api["FlowHub.Api<br/>（PrioritizedPlanner を作って渡す）"]
    end

    subgraph planning["FlowHub.PathPlanning"]
        Contracts["FlowHub.PathPlanning.Contracts<br/>IPathPlanner、PlanningRequest、PlanningResult"]
        Planner["PrioritizedPlanner<br/>（順番を付けて先の AGV から計画し、<br/>寄り道で輪を解き、決まった時間だけ<br/>順番の入れ替えで改善する）"]
        Domain["Domain<br/>MotionGraph、Occupancy、SafeIntervalSearch、LatestDepartures、<br/>Timeline、PlanScore、MutualBlocks"]
    end

    Clock["TimeProvider<br/>（改善と寄り道の試しにかける時間を測る）"]

    Traffic -->|"IPathPlanner.Plan"| Contracts
    Api --> Planner
    Planner -.実装.-> Contracts
    Planner --> Domain
    Planner --> Clock
```

- 交通整理が、AGV の位置、すでに渡した動作（取り消せない）、止まっている AGV（障害物）、AGV ごとの入れないノードなどを引数で渡して呼びます。
- 計画から取り出した「パネルごとの通る順番」を守らせるのは、交通整理です。安全は、交通整理の予約で守ります。
- 応答時間の目標：AGV 100台で 1秒以内。測るテストと結果は [tests/FlowHub.PerformanceTests](../../tests/FlowHub.PerformanceTests/README.md) にあります。
- [ルーティング](../FlowHub.Routing/README.md) は使いません。動き方の決まり（前進と後退、行き止まり、一方通行、回転の候補）は、`MotionGraph` に、ルーティングと同じ中身でもう一度持っています。

## ユースケース

```mermaid
flowchart LR
    TrafficA["交通整理"]

    subgraph planning["FlowHub.PathPlanning"]
        U1(["全台の経路を、時刻つきで計画する<br/>（頼みの並び順に、先の AGV を避ける）"])
        U2(["パネルごとの通る順番を出す"])
        U3(["通り道を塞いでいる AGV を繰り上げて先に計画する<br/>（行き先がなく動かせるなら、待機パネルへどかす）"])
        U4(["互いを塞いで行けない AGV の1台を<br/>待機パネルに寄り道させる（選んだ理由つき）"])
        U5(["順番を入れ替えて改善する<br/>（決まった時間まで）"])
        U6(["計画できない AGV のわけを返す<br/>（経路がない、塞がれていて行けない、塞いでいる相手）"])
        U7(["AGV ごとの入れないノードを避ける"])
    end

    TrafficA --> U1
    U1 -.include.-> U2
    U1 -.include.-> U7
    U1 -.extend.-> U3
    U1 -.extend.-> U4
    U1 -.extend.-> U5
    U1 -.extend.-> U6
```

計画の決まり（`PrioritizedPlanner`）：

- 動かせない AGV（障害物）と、すでに渡した動作は、一番先に固定します。
- まだ計画していない AGV の今いるノードは、「ずっと塞がれている」とみなします（仮の予約）。そのせいで行けなければ、塞いでいる AGV の順番を繰り上げて、先に計画します。
- 行き先に着いた AGV と、行き先のない AGV は、そのノードに止まり続けるものとします。
- どかす先と寄り道の先は、移動コストが一番近い、空いている待機パネルです（同じ近さなら ID の順）。空いているとは、どの AGV も使わず、誰の行き先でもないことです。
- 寄り道させる AGV は、互いを塞いでいる輪の中から、搬送のない移動を先に、必要時刻の遅い順、同じなら ID の順に試し、計画できた AGV が増えたものを選びます。
- 寄り道で解けなければ、行き先へ行けないまま、ほかの行けない AGV を塞いでいる AGV（`MayYield` のものだけ）を、待機パネルへ退かせます。計画できた AGV が増えるときだけです。退く先には、そこから行き先へ出られない待機パネル（ほかの AGV がいなくても行けないもの）を選びません。退いたあとに行き先へ行ければ向かわせ、行けなければ `Blocked` のまま、待機パネルまでの動作と `DetourVia` を返します（2026-12-22）。
- 経路の探索は、着く時刻に、行き先までの移動時間の下限（回転と待ちを除く）を足したものが早い順に調べます（A*）。行き先を、ほかの AGV がずっと使うなら、探さずに「行けない」とします。空いている待機パネルは、1回の探索で近い順に見つけます。グラフと下限は、1つの頼みの中で使い回します（2026-12-22。100台の負荷試験で、探索の手間の6割が、行けないとわかるだけの探索だったため）。
- 少し調べても着かなければ、行き先の側から逆にたどって、着けるかを確かめます（`LatestDepartures`。行き先の周りが塞がれていれば、すぐにわかる）。着けないとわかったら、そこでやめます。結果は変わりません（2026-12-23。塞がれて行けない探索が、件数では1割でも、手間の8割近くを占めていたため）。
- 寄り道と、退かせる試しは、行けない AGV の数が今の計画に並んだところでやめます（よくならないとわかるため）。寄り道の候補を試す時間には上限があり（`DetourBudget`）、打ち切ったら、続きの位置を `DetourTrials` で返します。次の頼みの `FirstDetourCandidate` に渡すと、そこから試します（2026-12-23）。
- 1台の経路は、一番早く着くものを選びます。同じ時刻なら回転の少ないほう、それも同じなら後退の少ないほう、それも同じなら ID の早いノードを通るほうです（マップを渡した順には頼りません。2026-12-23。途中で待つときは、回転や後退が最少とは限りません）。
- 改善は、順番の隣り合う2台の入れ替えを前から試します。よさは、計画できなかった AGV の数、必要時刻に対する遅れの合計、到着時刻の合計の順に比べます（どれも小さいほどよい）。`KeepOrder` の AGV と、行き先のない AGV どうしは入れ替えません。
- 計画する時間の長さの上限（`Horizon`）までに着けなければ、計画できないとします。

## ドメインモデル

```mermaid
classDiagram
    class IPathPlanner {
        <<interface>>
        Plan(PlanningRequest) PlanningResult
    }
    class PrioritizedPlanner
    class PlanningRequest {
        PlanningMap Map
        TimeSpan ImprovementBudget 改善にかける時間
        TimeSpan DetourBudget 寄り道の候補を試す時間
        TimeSpan Horizon 計画する先の長さ
    }
    class PlanningMap {
        <<マップから変えた、計画専用のグラフ>>
    }
    class PlanningNode {
        string Id
        bool CanRotate
        bool ForwardEntryOnly
        bool BackwardExitOnly
        bool IsStandby 待機パネル
    }
    class PlanningEdge {
        string From
        string To
        int DistanceMm
        int Heading
        bool OneWay
    }
    class PlanningAgent {
        string Id
        AgentPose Pose 今の姿勢
        AgentMotion Motion 速さ
        PlanningGoal Goal 行き先（NoGoal か AgentGoal）
        AgentAction[] Committed 渡した動作
        bool Movable どかしてよいか
        DueTime Due 必要時刻までの残り（NoDueTime か DueIn）
        bool KeepOrder 順番を入れ替えない
        string[] ForbiddenNodes 入れないノード
        bool MayYield 行けないまま塞いでいたら退かせてよい
    }
    class PlanningObstacle {
        string AgentId
        string[] OccupiedNodes 塞いでいるノード
    }
    class PlanningResult {
        パネルごとの通る順番
    }
    class AgentPlan {
        string AgentId
        PlanStatus Status
        string[] BlockedBy 塞いでいる相手
        PlanDetour Detour 寄り道（NoDetour か DetourVia）
    }
    class TimedAction {
        AgentAction Action
        TimeSpan Start
        TimeSpan End
    }
    class AgentAction {
        <<MoveAction か RotateAction>>
    }
    class PlanStatus {
        <<enumeration>>
        Planned
        Stays
        NoRoute
        Blocked
    }
    class MotionGraph {
        <<動き方の決まりを入れたグラフ>>
    }
    class Occupancy {
        <<ノードと時間帯の予約。仮の予約を持てる>>
    }
    class SafeIntervalSearch {
        <<空いている時間帯をたどる、1台の探索>>
    }
    class Timeline {
        <<渡した動作の時刻と、動作のあとの姿勢>>
    }
    class PlanScore {
        <<計画のよさ：計画できなかった数、遅れ、到着時刻>>
    }
    class MutualBlocks {
        <<互いを塞いでいる輪と、寄り道を試す順、退かせる AGV>>
    }

    PrioritizedPlanner ..|> IPathPlanner
    PlanningRequest --> PlanningMap
    PlanningMap "1" *-- "*" PlanningNode
    PlanningMap "1" *-- "*" PlanningEdge
    PlanningRequest "1" *-- "*" PlanningAgent
    PlanningRequest "1" *-- "*" PlanningObstacle
    PlanningResult "1" *-- "*" AgentPlan
    AgentPlan "1" *-- "*" TimedAction
    TimedAction --> AgentAction
    AgentPlan --> PlanStatus
    PrioritizedPlanner ..> MotionGraph
    PrioritizedPlanner ..> Occupancy
    PrioritizedPlanner ..> SafeIntervalSearch
    PrioritizedPlanner ..> Timeline
    PrioritizedPlanner ..> PlanScore : 改善と寄り道の採否
    PrioritizedPlanner ..> MutualBlocks : 寄り道の候補
    Timeline ..> MotionGraph
    SafeIntervalSearch ..> MotionGraph
    SafeIntervalSearch ..> Occupancy
```

- AGV が使うノード：止まっているときと回転中は、そのノード。隣へ動いている間は、出発したノードと着くノードの両方です。
- `AgentPlan.Actions` には、すでに渡した動作も入ります。時刻は、計画を立てた時点からの経過時間です。
- `Blocked`（塞がれていて行けない）は、マップの上に経路はあるのに、今は行けないことです。`NoRoute` は、マップの上にそもそも経路がないことです。

## オブジェクト

十字路で、AG0001（N から S へ）と AG0002（E から W へ）を計画したときです（値は例。AG0001 が先に十字路の M を通る）。

```mermaid
classDiagram
    direction LR

    class req["頼み : PlanningRequest"] {
        ImprovementBudget = 200ms
        Horizon = 10分
    }
    class a1["AG0001 : PlanningAgent"] {
        Pose = N, 180
        Goal = S
        Due = 5分
    }
    class a2["AG0002 : PlanningAgent"] {
        Pose = E, 270
        Goal = W
        Due = 15分
    }
    class res["結果 : PlanningResult"] {
        通る順番 M = AG0001, AG0002
    }
    class p1["AG0001 の計画 : AgentPlan"] {
        Status = Planned
        Detour = NoDetour
    }
    class p2["AG0002 の計画 : AgentPlan"] {
        Status = Planned
        Detour = NoDetour
    }
    class t1["AG0001 : TimedAction"] {
        前進 N → M（0〜1.6秒）
    }
    class t2["AG0002 : TimedAction"] {
        前進 E → M（3.2〜4.8秒）
    }

    req *-- a1
    req *-- a2
    res *-- p1
    res *-- p2
    p1 *-- t1
    p2 *-- t2
```

## 主な型と入り口

| 置き場 | 型 | 役割 |
|---|---|---|
| 本体の直下 | `PrioritizedPlanner(TimeProvider? clock)`（public） | `IPathPlanner` の実装。時計を省略すると、システムの時計を使います。中に、1回の計画（`Run`）を持ちます。`Run` は段階ごとのメソッドに分けています：障害物を固定する（`ReserveObstacles`）→ すでに渡した動作を固定する（`FixCommitted`）→ 寄り道させる AGV を待機パネルへ動かす（`TrySendAside`）→ 頼みの並び順に計画する（`PlanInOrder`。塞いでいる AGV は繰り上げ、行き先がなければどかす）→ 寄り道させた AGV を行き先へ向かわせる（`TrySendOnward`）→ 結果にまとめる（`Collect`）。 |
| Domain | `MotionGraph`（internal） | 動き方の決まり。進める動作、回転の候補、動作にかかる時間（tick）、マップの上で着けるか。 |
| Contracts | `Angles`（internal） | 角度の計算（範囲の確かめ、逆向き、近い回りの差）。ルーティングにある同じ名前の型とは、互いに参照しない決まりなので別に持ちます。 |
| Domain | `Occupancy`、`Reservation`（internal） | ノードごとの使う時間帯。空いている時間帯、通る順番、止まり続ける AGV を出します。動作の並びが使う時間帯の予約（`ReserveTimeline`）もここです。 |
| Domain | `Timeline`（internal） | すでに渡した動作に時刻を付ける（`Schedule`）、動作のあとの姿勢（`After`）。 |
| Domain | `PlanScore`（internal） | 計画のよさ（計画できなかった数、遅れの合計、到着時刻の合計）と比べ方。改善と寄り道の採否に使います。 |
| Domain | `MutualBlocks`、`Detour`（internal） | 互いを塞いでいる輪の中の AGV から、寄り道を試す順に並べる（選んだ理由つき）。行けないまま塞いでいて、退かせる AGV も選ぶ（`YieldCandidates`）。 |
| Domain | `SafeIntervalSearch`（internal） | 1台の、時刻つきの探索。必要ならその場で待って進みます。作業領域は `ScratchPool` で使い回します。 |
| Domain | `LatestDepartures`（internal） | 行き先の側から時刻を逆にたどって、着けるかを確かめます（向きは考えないので、「着けない」だけが確か）。 |
| Contracts | `PlanningRequest`、`PlanningMap`、`PlanningAgent`、`PlanningObstacle` など | 入力。作るときに確かめます（ノードの重複、ないノード、同じ AGV が二度、角度、速さ、時間の範囲）。 |
| Contracts | `PlanningResult`、`AgentPlan`、`TimedAction`、`PlanStatus`、`PlanDetour`、`DetourTrials` | 出力。 |

## 公開しているインターフェース

- `IPathPlanner.Plan(PlanningRequest) : PlanningResult` だけです。イベントとポートはありません。
- `PlanningResult.Plans` は、頼みの並び順です（改善で順番を入れ替えても、結果の並びは変わりません）。`PassingOrder` は、ノードごとの、使い始めの順の AGV の ID です。
- 失敗の伝え方：頼みの誤り（入力の型の確かめ、渡した動作が AGV の位置からつながっていない）は例外です。計画できないことは、AGV ごとの `PlanStatus` と `BlockedBy` で返します。
- 判断の理由：寄り道させた AGV と待機パネルを選んだ理由は、`DetourVia.Reason` の文で返します（ログに出すのは交通整理です）。
- ID はただの文字列、角度はただの整数です。マップやルーティングの型は使いません。変えるのは、呼び出す側（交通整理）です。

## 時計とロック

- 時計（`TimeProvider`）を使うのは、改善と寄り道の試しにかけた時間を測るところだけです。計画の中の時刻は、計画を立てた時点を 0 にした tick で、時計とは関係ありません。
- `ImprovementBudget` が 0 か、AGV が1台以下で、`DetourBudget` に上限がなければ、結果は入力だけで決まります。
- 改善をするときと、寄り道の試しに上限があるときは、時間の上限で打ち切るので、同じ入力でも、かかった時間によって結果が変わることがあります。
- ロックと共有の状態はありません。`Plan` は、呼ぶたびに自分の `Occupancy` とグラフを作ります。

## テスト

- 場所：`tests/FlowHub.PathPlanning.Tests`
- 流し方：`dotnet test --project tests/FlowHub.PathPlanning.Tests`

| ファイル | 確かめること |
|---|---|
| `PrioritizedPlannerTests` | 1台の経路、渡した動作の続き、先の AGV を待つ、通る順番、繰り上げ、経路なし、塞がれている相手、時間の上限、行き止まり、一方通行 |
| `EvacuationTests` | 通り道を塞いでいる AGV を待機パネルへどかす |
| `DetourTests` | 互いを塞いでいる AGV の寄り道と、選び方 |
| `YieldTests` | 行き先へ行けないまま塞いでいる AGV を、待機パネルへ退かせる |
| `PlanImprovementTests` | 順番の入れ替えでの改善 |
| `ForbiddenNodeTests` | AGV ごとの入れないノード |
| `TieBreakTests` | 同じ時刻に着く経路の選び方 |
| `PlanningInputTests` | 入力の型の確かめ |
| `OccupancyTests` | 空いている時間帯の求め方（重なり、ちょうど接する、仮の予約） |
| `SafeIntervalSearchTests` | 1台の、時刻つきの探索 |
| `TimelineTests` | 渡した動作の時刻の付け方、動作のあとの姿勢、動作の並びが使う時間帯の予約（`Timeline`、`Occupancy.ReserveTimeline`） |
| `RandomFleetPlanTests` | ランダムなマップと AGV（`RandomFleet`）で、どの計画も決まりを守ること（パネルを同時に使わない、できる動作だけ、時刻、結果の種類、通る順番）、改善で悪くならないこと、1台なら総当たりと同じよさで着くこと |
| `RandomSafeIntervalSearchTests` | ランダムに塞がれた時間帯で、1台の時刻つきの探索が、総当たりと同じ時刻に着くこと |
| `PlanScoreTests` | 計画のよさの数え方と比べ方 |
| `MutualBlocksTests` | 互いを塞いでいる輪の見つけ方と、寄り道を試す AGV の並べ方 |

- 計画の決まりは `PrioritizedPlanner.Plan` を通して、`Domain` の型は直に確かめています。
- 応答時間は、`tests/FlowHub.PerformanceTests/FleetPlanningTimeTests.cs` で測ります（ふだんは流しません）。
