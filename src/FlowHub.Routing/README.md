# ルーティング（FlowHub.Routing）

1台の AGV の経路探索と、移動コスト（所要時間）の計算だけを受け持ちます。状態を持たない計算で、ほかのコンテキストにも BuildingBlocks にも依存しません。2026-12-09 時点のコードから描いています。

- プロジェクト：本体 `FlowHub.Routing`（`RoutePlanner` の1ファイルだけ）、公開の型 `FlowHub.Routing.Contracts`
- DB：持ちません。イベント、ロック、時計も持ちません。
- 仕様と決めごと：[AGENTS.md](../../AGENTS.md) の「プロジェクトの構成」（ルーティングを取り外せるようにする理由、安全は予約で守ること）、[docs/domain/traffic.md](../../docs/domain/traffic.md) の「パネルの種類」。全体の図は [docs/diagrams/](../../docs/diagrams/README.md) にあります。

## システム構成

```mermaid
flowchart LR
    subgraph callers["使う側"]
        Traffic["FlowHub.Traffic<br/>（RouteGraphFactory でグラフを作り、<br/>経路と移動コストを求める）"]
        Api["FlowHub.Api<br/>（RoutePlanner を作って渡すだけ）"]
    end

    subgraph routing["FlowHub.Routing"]
        Contracts["FlowHub.Routing.Contracts<br/>IRoutePlanner、RouteGraph、RouteRequest、RouteResult、<br/>Pose、MotionProfile、GoalHeading"]
        Planner["RoutePlanner<br/>（姿勢を状態にした最小コストの探索）"]
    end

    Traffic -->|"IRoutePlanner.Plan"| Contracts
    Api --> Planner
    Planner -.実装.-> Contracts
```

- マップは引数で受け取ります。マップのスナップショットからルーティング専用のグラフ（`RouteGraph`）に変えるのは、呼び出す側（交通整理の `RouteGraphFactory`）です。
- 「避けるパネル」は入力に含めません。避けたいパネルは、呼び出す側がグラフから取り除いてから渡します。安全は、交通整理の予約で守ります（ルーティングは効率にだけ関わる）。
- 既存システムのルート計算に差し替えられるように、`IRoutePlanner` の形で受け渡します。本物（`RoutePlanner`）は、組み立て（FlowHub.Api）が作って交通整理に渡します。
- 全台の経路の計画（[FlowHub.PathPlanning](../FlowHub.PathPlanning/README.md)）は、ルーティングを使いません。同じ動き方の決まりを、自分の中にもう一度持っています。

## ユースケース

```mermaid
flowchart LR
    TrafficA["交通整理"]

    subgraph routing["FlowHub.Routing"]
        U1(["今の姿勢から行き先までの経路を求める<br/>（着いたときの向きの指定つき）"])
        U2(["経路の移動コスト（所要時間）を求める"])
        U3(["同じコストの経路から1つを選ぶ<br/>（回転の少ないほう、次に後退の少ないほう）"])
        U4(["経路が見つからないわけを返す<br/>（知らないノード、経路がない）"])
    end

    TrafficA --> U1
    U1 -.include.-> U2
    U1 -.include.-> U3
    U1 -.extend.-> U4
```

- 移動コスト ＝ 前進の距離 ÷ 前進速度 ＋ 後退の距離 ÷ 後退速度 ＋ 回転の角度（近い回り）÷ 回転速度。
- 移動コストが同じなら、回転の少ないほう、それも同じなら後退の少ないほうを選びます。小数の誤差で「同じ」を見落とさないように、動作ごとに tick（100ナノ秒）の整数にしてから足します。
- 出発地がゴール（向きも合っている）なら、動作が空でコスト 0 の「見つかった」を返します。

## ドメインモデル

```mermaid
classDiagram
    class IRoutePlanner {
        <<interface>>
        Plan(RouteRequest) RouteResult
    }
    class RoutePlanner
    class RouteRequest {
        RouteGraph Graph
        Pose Start
        string GoalNodeId
        GoalHeading GoalHeading
        MotionProfile Motion
    }
    class RouteGraph {
        <<マップから変えた、ルーティング専用のグラフ>>
        ノードごとの進める先
        ノードごとの回転の候補の角度
    }
    class RouteNode {
        string Id
        bool CanRotate
        bool ForwardEntryOnly
        bool BackwardExitOnly
    }
    class RouteEdge {
        string From
        string To
        int DistanceMm 1以上
        int Heading 0〜359
        bool OneWay
    }
    class Pose {
        string NodeId
        int Heading 0〜359
    }
    class MotionProfile {
        double 前進の速さ mm/秒
        double 後退の速さ mm/秒
        double 回転の速さ 度/秒
    }
    class GoalHeading {
        <<AnyGoalHeading か ExactGoalHeading>>
        Accepts(int heading) bool
    }
    class RouteResult {
        bool Found
        TimeSpan Cost
        RouteFailure Failure
    }
    class RouteFailure {
        <<enumeration>>
        None
        UnknownNode
        NoRoute
    }
    class RouteStep {
        <<MoveStep か RotateStep>>
        Pose After
    }
    class MoveStep {
        MoveDirection 前進／後退
        string From
        string To
        int DistanceMm
    }
    class RotateStep {
        string NodeId
        int ToHeading
    }

    RoutePlanner ..|> IRoutePlanner
    IRoutePlanner ..> RouteRequest
    IRoutePlanner ..> RouteResult
    RouteRequest --> RouteGraph
    RouteRequest --> Pose : Start
    RouteRequest --> GoalHeading
    RouteRequest --> MotionProfile
    RouteGraph "1" *-- "*" RouteNode
    RouteGraph "1" *-- "*" RouteEdge
    RouteResult "1" *-- "*" RouteStep
    RouteResult --> RouteFailure
    RouteStep <|-- MoveStep
    RouteStep <|-- RotateStep
```

動き方の決まり（`RoutePlanner` が次の動作を作るところ）：

- 前進は向いている方向へ、後退はその逆へ進みます。動いても向きは変わりません。
- `BackwardExitOnly` のノードからは前進で出られません。`ForwardEntryOnly` のノードへは後退で入れません（行き止まりのパネル）。
- 一方通行は、動く方向で決まります（後退でも逆向きには通れません）。
- 回転は、`CanRotate` のノードでだけします。向く候補は、そのノードにつながる辺の向きと、その逆向きです。ゴールのノードでは、指定されたゴールの向きも候補に入れます。

## オブジェクト

AGV が P1 で東（90度）を向いていて、D1 へ行く経路を求めたときです（値は例。800mm 進むのに 1.6秒、90度回るのに 1秒）。

```mermaid
classDiagram
    direction LR

    class req["頼み : RouteRequest"] {
        GoalNodeId = D1
    }
    class start["今の姿勢 : Pose"] {
        NodeId = P1
        Heading = 90
    }
    class goal["着いたときの向き : AnyGoalHeading"]
    class motion["速さ : MotionProfile"] {
        前進 = 500
        後退 = 250
        回転 = 90
    }
    class result["結果 : RouteResult"] {
        Found = true
        Cost = 4.2秒
        Failure = None
    }
    class s1["1 : MoveStep"] {
        前進 P1 → P2（800mm）
    }
    class s2["2 : RotateStep"] {
        P2 で 180度へ
    }
    class s3["3 : MoveStep"] {
        前進 P2 → D1（800mm）
    }

    req --> start
    req --> goal
    req --> motion
    result *-- s1
    result *-- s2
    result *-- s3
```

## 主な型と入り口

| 置き場 | 型 | 役割 |
|---|---|---|
| 本体の直下 | `RoutePlanner`（public） | `IRoutePlanner` の実装。姿勢（ノードと向き）を状態にして、コストに行き先までの移動時間の下限を足したものの小さい順に広げる探索（A*）です。中の `PathCost`（tick、回転の回数、後退の回数）で比べ、すべて同じなら、出発から順に、動作のあとにいるノードの ID（同じなら向き）を比べて、はじめに違うところで小さいほうを選びます（辺を渡した順に頼らない）。 |
| Contracts | `IRoutePlanner` | 窓口。`Plan(RouteRequest)` だけです。 |
| Contracts | `RouteGraph`、`RouteNode`、`RouteEdge` | 入力のグラフ。作るときに、ノードの重複と、ないノードを指す辺を例外にします。 |
| Contracts | `RouteRequest`、`Pose`、`MotionProfile`、`GoalHeading` | 頼み。角度は 0〜359、速さと距離は正の値だけを作れます。 |
| Contracts | `RouteResult`、`RouteStep`（`MoveStep`、`RotateStep`）、`RouteFailure` | 結果。見つからないのは例外ではなく、`Failure` で返します。 |
| Contracts | `Angles`（internal） | 角度の計算（範囲の確かめ、逆向き、近い回りの差）。 |

## 公開しているインターフェース

- `IRoutePlanner.Plan(RouteRequest) : RouteResult` だけです。イベントとポートはありません。
- 失敗の伝え方：頼みの誤り（範囲の外の角度、0 以下の速さや距離、重複したノード、ないノードを指す辺）は例外です。経路がない、出発かゴールがグラフにない、は `RouteFailure` で返します。
- ID はただの文字列（ノードの ID）、角度はただの整数です。マップの型（`PanelId`、`Heading`）は使いません（マップに依存しないため）。変えるのは、呼び出す側です。
- ルーティングの型（`Pose`、`MotionProfile` など）を使うのは、交通整理の中だけです（2026-12-19。backlog #14）。交通整理の公開の形は、自前の速さ（`AgvMotion`）とマップの型（`PanelId`、`Heading`）で表し、交通整理の中で写します。配車はルーティングを参照せず、組み立ては `RoutePlanner` を作って交通整理に渡すだけです。ルーティングを差し替えても、配車から上は影響を受けません。

## ロックと後始末

- ありません。行き先までの移動時間の下限だけは、グラフ（`RouteGraph`）が行き先と速さごとに覚えます（同時に呼んでもよい辞書）。`RoutePlanner` はフィールドを持たず、`Plan` は呼ぶたびに自分の辞書と優先度つきキューを作ります。どのスレッドから同時に呼んでもかまいません。
- `RouteGraph` は、作ったあと変わりません。同じグラフを何度も使い回せます。

## テスト

- 場所：`tests/FlowHub.Routing.Tests`
- 流し方：`dotnet test --project tests/FlowHub.Routing.Tests`

| ファイル | 確かめること |
|---|---|
| `RoutePlannerTests` | 経路と移動コスト（前進、回転、後退、行き止まり、一方通行、ゴールの向き、経路なし、知らないノード）と、同じコストの経路の選び方 |
| `RandomMapRouteTests` | ランダムなマップで、経路のよさ（所要時間、回転、後退）が総当たりと同じこと、できる動作だけであること、つながりの順によらないこと |
| `RouteModelTests` | 値の型（角度、速さ、距離、グラフの重複と、ないノード） |

- どれも、I/O も時計も使わない、入力と出力だけのテストです。
- マップからグラフへの変え方のテストは、交通整理の側（`tests/FlowHub.Traffic.Tests/RouteGraphFactoryTests.cs`）にあります。
