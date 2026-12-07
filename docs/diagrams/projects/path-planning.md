# 全台の経路の計画（FlowHub.PathPlanning）

全台の AGV の経路を、時刻つきでまとめて計画します（先の AGV を避ける、パネルごとの通る順番を決める）。状態を持たない計算で、ほかのコンテキストにも BuildingBlocks にもルーティングにも依存しません。2026-12-06 時点のコードから描いています。

- プロジェクト：本体 `FlowHub.PathPlanning`、公開の型 `FlowHub.PathPlanning.Contracts`
- DB：持ちません。

## システム構成

```mermaid
flowchart LR
    subgraph callers["使う側"]
        Traffic["FlowHub.Traffic<br/>（全台の計画を立てる、1台を足す、<br/>通る順番を守らせる）"]
        Api["FlowHub.Api<br/>（PrioritizedPlanner を作って渡す）"]
    end

    subgraph planning["FlowHub.PathPlanning"]
        Contracts["FlowHub.PathPlanning.Contracts<br/>IPathPlanner、PlanningRequest、PlanningResult"]
        Planner["PrioritizedPlanner<br/>（順番を付けて先の AGV から計画し、<br/>決まった時間だけ順番の入れ替えで改善する）"]
        Domain["Domain<br/>MotionGraph、Occupancy、SafeIntervalSearch"]
    end

    Clock["TimeProvider<br/>（改善にかける時間を測る）"]

    Traffic -->|"IPathPlanner.Plan"| Contracts
    Api --> Planner
    Planner -.実装.-> Contracts
    Planner --> Domain
    Planner --> Clock
```

- 交通整理が、AGV の位置、すでに渡した動作（取り消せない）、止まっている AGV（障害物）などを引数で渡して呼びます。
- 計画から取り出した「パネルごとの通る順番」を守らせるのは、交通整理です。安全は、交通整理の予約で守ります。
- 応答時間の目標：AGV 100台で 1秒以内（`tests/FlowHub.PerformanceTests`）。

## ユースケース

```mermaid
flowchart LR
    TrafficA["交通整理"]

    subgraph planning["FlowHub.PathPlanning"]
        U1(["全台の経路を、時刻つきで計画する<br/>（先の AGV を避ける）"])
        U2(["パネルごとの通る順番を出す"])
        U3(["通り道を塞いでいる、行き先のない AGV を<br/>待機パネルへどかす計画を入れる"])
        U4(["必要時刻に遅れないよう、順番を入れ替えて改善する<br/>（決まった時間まで）"])
        U5(["計画できない AGV のわけを返す<br/>（経路がない、塞がれていて行けない）"])
    end

    TrafficA --> U1
    U1 -.include.-> U2
    U1 -.extend.-> U3
    U1 -.extend.-> U4
    U1 -.extend.-> U5
```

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
        PlanningGoal Goal 行き先
        AgentAction[] Committed 渡した動作
        bool Movable どかしてよいか
        DueTime Due 必要時刻までの残り
        bool KeepOrder 順番を入れ替えない
        string[] ForbiddenNodes 入れないノード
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
    class Occupancy {
        <<ノードと時間帯の予定>>
    }
    class SafeIntervalSearch {
        <<空いている時間帯を探す>>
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
    PrioritizedPlanner ..> Occupancy
    PrioritizedPlanner ..> SafeIntervalSearch
```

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
    }
    class p2["AG0002 の計画 : AgentPlan"] {
        Status = Planned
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
