# 構成を比べるシミュレーション（FlowHub.LayoutSimulator）

マップの作り、AGV の台数、ステーションの台数を変えた案を、早送りで流して、数字で比べる開発の道具です（コンテキストではありません）。本物と同じシステム（FlowHub.Api の組み立て）を、1つのプロセスの中で、仮の時刻で動かします。AGV の動き、装置が消耗品を使う動き、ワークの入庫と指定をつなぎ、案ごとの数字を、コンソールと報告のファイルに出します。ワークの搬送のモード（スタンダード、コネクテッド）を選んで流し、2つのモードを比べる数字も出せます（下の「ワークの搬送のモードを比べる（スタンダードとコネクテッド）」）。2026-12-16 時点のコードから描いています。

- プロジェクト：`FlowHub.LayoutSimulator`（`tools/`。実行できる形）
- DB：流すたびに、一時フォルダに SQLite のファイルを作って、終わったら消します。
- 参照するのは、組み立て（`FlowHub.Api`）と、AGV のシミュレーター（[FlowHub.AgvSimulator](../FlowHub.AgvSimulator/README.md)）です。
- 使い方（引数、終わりの値、シナリオと案の項目、ワークの動き、数字の数え方）は、下の「使い方」にあります。

## システム構成

```mermaid
flowchart LR
    Dev["開発者"]
    ScenarioFile["シナリオのファイル（JSON）"]
    BaseFile["もとの構成のファイル<br/>（初期データと同じ形）"]

    subgraph tool["FlowHub.LayoutSimulator"]
        Program["LayoutSimulatorProgram<br/>（入り口。案を順に流す）"]
        Arguments["Arguments<br/>（引数）"]
        Scenario["ScenarioFile ／ Scenario<br/>（読む、確かめる、案に広げる）"]
        Base["BaseConfiguration<br/>（ステーションと充電ピンのパネルを読む、<br/>使わないステーションを外す）"]
        Run["SimulationRun<br/>（1つの案を早送りで流す）"]
        Clock["VirtualClock<br/>（仮の時刻。TimeProvider）"]
        Bridge["AgvBridge<br/>（AGV の動きを、交通整理の窓口につなぐ）"]
        Demand["DeviceDemand<br/>（装置が消耗品を使う動き）"]
        Works["WorkDemand<br/>（ワークの入庫と指定）"]
        Metrics["RunMetrics<br/>（数字を集める）"]
        Watch["ErrorWatch<br/>（エラーのログを見張る）"]
        Report["ReportText ／ ComparisonReport<br/>（文、Markdown、CSV にする）"]
        ModeRun["ModeRun<br/>（1つの案を、スタンダードかコネクテッドで流す）"]
        Host["HostRole<br/>（上位の役：搬送を頼む決まり）"]
        Floor["WorkFloor<br/>（ワークの装置とローダーの動き）"]
        ModeMetrics["ModeMetrics<br/>（モードを比べる数字を集める）"]
        ModeReport["ModeComparison<br/>（スタンダード／コネクテッド／差の表）"]
    end

    System["本物と同じシステム<br/>（FlowHub.Api の FlowHubSystem。<br/>装置・ステーション・上位システムと、<br/>ワークの仮の相手を含む）"]
    Agv["SimulatedAgv<br/>（FlowHub.AgvSimulator）"]
    Console["コンソール（要約）"]
    Files["layout-report.md、layout-report.csv"]

    Dev --> Program
    Program --> Arguments
    Program --> Scenario
    ScenarioFile --> Scenario
    BaseFile --> Base
    Scenario --> Base
    Program --> Run
    Run --> Clock
    Run --> System
    Run --> Bridge
    Bridge --> Agv
    Bridge <-->|"コマンドと通知（AgvLink）"| System
    Run --> Demand
    Demand -->|"取り込んだ、戻した、廃棄リクエスト"| System
    Run --> Works
    Works -->|"入庫した、指定"| System
    System -->|"イベントと、今の様子"| Metrics
    System -->|"ログ"| Watch
    Run --> Metrics
    Run --> Watch
    Program --> Report
    Report --> Console
    Report --> Files
    Program -->|"--work-mode のとき"| ModeRun
    ModeRun --> Clock
    ModeRun -->|"HostLink:WorkMode と<br/>仮の上位で組み立てる"| System
    ModeRun --> Bridge
    ModeRun --> Host
    ModeRun --> Floor
    Host -->|"搬送の頼み（仮の上位の口から）"| System
    System -->|"受け渡しの許可"| Floor
    Floor -->|"受け渡しの完了、装置とローダーの知らせ"| System
    Floor -->|"入庫した、加工が終わった、運び出された"| Host
    Floor --> ModeMetrics
    System -->|"AGV の様子、コネクテッドの判断の知らせ"| ModeMetrics
    Program --> ModeReport
    ModeReport --> Console
    ModeReport --> ModeFiles["mode-comparison.md、mode-comparison.csv"]
```

- システムには、仮の時刻（`VirtualClock`）を `TimeProvider` として渡します。システムの中のタイマーと待ちは、時刻を進めたときにだけ動きます。
- AGV は HTTP を通しません。`AgvBridge` が、交通整理の AGV の窓口（`AgvLink`）からコマンドを取り出して `SimulatedAgv` に渡し、出た通知を窓口へ知らせます。
- 装置・ステーション・上位システムと、ワークの装置とローダーは、システムの中の仮の相手（`FlowHub.Simulator`、`WorkEquipmentSimulator`）が受け持ちます。この道具が足すのは、装置が消耗品を使う動きと、ワークの入庫と指定（人の代わり）です。
- **ワークの搬送のモード（スタンダード、コネクテッド）で流すとき**（`--work-mode`）は、流し方が変わります。システムは、設定の `HostLink:WorkMode` と仮の上位（`Simulator:UseHost`）で組み立て、運ぶ先は、この道具の中の上位の役（`HostRole`）が決めて、仮の上位の口から頼みます。ワークの装置とローダーは、この道具の中のもの（`WorkFloor`）に差し替えます。中身は、下の「ワークの搬送のモードを比べる（スタンダードとコネクテッド）」。

## ユースケース

```mermaid
flowchart LR
    Dev["開発者"]

    subgraph tool["FlowHub.LayoutSimulator"]
        U1(["シナリオを書いて、案を並べて流す"])
        U2(["流す前に、すべてのシナリオを読んで確かめる<br/>（書き間違いがあれば、1つも流さない）"])
        U3(["案ごとに、使う AGV の台数と、<br/>使うステーションを変える"])
        U4(["本物と同じシステムを、仮の時刻で早送りする"])
        U5(["装置に消耗品を使わせる<br/>（使う時間は、平均 ± 幅）"])
        U6(["ワークを入庫して、すぐ指定する<br/>（入庫の間隔は、平均 ± 幅）"])
        U7(["ならしの時間を除いて、数字を数える<br/>（搬送、装置、AGV の使われ方、混み合う場所、ワーク）"])
        U8(["システムがエラーのログを出したら、<br/>その案を失敗にして、数字を出さない"])
        U9(["要約をコンソールに出し、<br/>案を並べた報告を Markdown と CSV に書く"])
        U10(["同じシナリオと同じ乱数の種なら、<br/>同じ結果にする"])
        U11(["ワークの搬送のモードを選んで流す<br/>（スタンダード、コネクテッド。上位の役が搬送を頼む）"])
        U12(["同じ現場・同じ仕事量・同じ種で、<br/>スタンダードとコネクテッドを続けて流して比べる<br/>（上位の反応の遅れと、賢い・素朴を変える）"])
    end

    Dev --> U1
    Dev --> U9
    Dev --> U11
    U11 -.include.-> U4
    U11 -.extend.-> U12
    U12 -.include.-> U10
    U1 -.include.-> U2
    U1 -.include.-> U3
    U1 -.include.-> U4
    U4 -.include.-> U7
    U4 -.extend.-> U5
    U4 -.extend.-> U6
    U4 -.extend.-> U8
    U4 -.include.-> U10
```

- マップを変えた案は、別のもとの構成とシナリオのファイルにし、一緒に渡すと、同じ表に並びます。
- ワークの数字は、シナリオに `works` を書いた案にだけ出します。

## ドメインモデル

```mermaid
classDiagram
    class Scenario {
        string Name
        string InitialData
        AgvPlacement の並び Agvs
        double WarmUpMinutes
        double MeasureMinutes
        DemandSettings? Demand
        WorkDemandSettings? Works
        int Seed
        AgvSimulatorOptions Agv
        StationChoice Stations
        Validate
    }
    class ScenarioFile {
        Scenario Base
        ScenarioVariant の並び Variants
        Load（ファイル）
        Expand（案に広げる）
    }
    class ScenarioVariant {
        string Name
        int? AgvCount
        string の並び Stations
    }
    class AgvPlacement {
        string SerialNumber
        string Panel
        int Heading
    }
    class StationChoice {
        <<AllStations か OnlyStations>>
    }
    class DemandSettings {
        double UseMinutes
        double SpreadMinutes
        DemandOverride の並び Overrides
        Sample（装置、品種、乱数）
    }
    class WorkDemandSettings {
        TimeSpread Entry
        string の並び Loaders
        WorkDesignationSetting の並び Designations
        TimeSpread Processing
        WorkProcessingOverride の並び ProcessingOverrides
        TimeSpread TakeOut
        ProcessingTime（装置、乱数）
        ChooseDesignation（乱数）
    }
    class TimeSpread {
        <<平均 ± 幅。需要とワークの動きで共通>>
        double Minutes
        double SpreadMinutes
        IsValid
        Sample（乱数）
    }
    class SlotChoice {
        <<装置の動きの選び方。副作用なし>>
        NextNew（スロット、品種）
        ReturnSlot（スロット、元のスロット）
    }
    class SimulationRun {
        <<1つの案を流す>>
        RunAsync（Scenario）
    }
    class VirtualClock {
        <<仮の時刻>>
        GetUtcNow
        NextDue
        AdvanceTo
    }
    class SimulatedTime {
        <<時刻の進め方>>
        AdvanceToNextAsync
        AdvanceToAsync
    }
    class AgvBridge {
        TakeCommandsAsync
        AdvanceAsync
        NextDue
    }
    class DeviceDemand {
        StepAsync
        NextDue
        StarvedDevices
        int Used
    }
    class WorkDemand {
        StepAsync
        NextDue
        int Entered
    }
    class RunMetrics {
        Observe（時刻、Observation）
        Completed
        Canceled
        WaitCycleDetected
        Escaped
        Finish（終わりの時刻）
    }
    class Observation {
        <<ある時刻に見た様子>>
        TransportObservation の並び
        AgvObservation の並び
        止まっている装置
        WorkObservation の並び
        ワークを待っている装置
    }
    class RunReport {
        <<数えた結果>>
        搬送の数字
        装置が止まった時間
        AGV の使われ方ごとの時間
        パネルごとの予約待ち
        ワークの数字
    }
    class RunOutcome {
        <<RunSummary か RunFailed>>
        string Name
    }
    class ErrorWatch {
        First
        Record
    }
    class ComparisonReport {
        Markdown
        Csv
    }
    class ModeRun {
        <<1つの案を、スタンダードかコネクテッドで流す>>
        RunAsync（Scenario、モード、HostRoleSettings）
    }
    class HostRoleSettings {
        TimeSpan ReactionDelay
        bool ChecksVacancy
    }
    class HostRole {
        <<上位の役。副作用なし>>
        Entered（時刻、ワーク、ローダー）
        Finished（時刻、装置、ワーク）
        PickedUp（時刻、装置）
        Take（時刻）
        NextDue
    }
    class HostOrder {
        string Command
        string Work
        HostSpot Source
        HostSpot Destination
    }
    class WorkFloor {
        <<ワークの装置とローダーの動き>>
        Grant（相手、搬送、積むか降ろすか、ワーク）
        StepAsync
        NextDue
        ProcessingTime（装置、ワークの通し番号、工程）
    }
    class ModeMetrics {
        Entered、Arrived、Finished、PickedUp、Shipped
        Observe（時刻、AgvSample の並び）
        Prepositioned、PrepositionEnded、HeldBack、Released
        Finish（終わりの時刻）
    }
    class ModeReport {
        <<数えた結果>>
        装置ごとの取り待ち・空き・加工の時間
        入庫と出庫の数
        AGV の走った距離と、待った時間
        ConnectedExtras（先回り、待たせた頼み）
    }
    class ModeOutcome {
        <<ModeSummary か ModeFailed>>
        string Name
        HostLinkMode Mode
    }
    class ModeCase {
        <<比べる1組>>
        string Name
        HostRoleSettings Host
        ModeOutcome の並び Outcomes
    }
    class ModeComparison {
        Rows（スタンダード、コネクテッド）
        Lines
        Markdown
        Csv
    }

    ModeRun ..> Scenario : 流す
    ModeRun --> VirtualClock
    ModeRun --> SimulatedTime : 時刻を飛ばす
    ModeRun --> AgvBridge
    ModeRun --> HostRole
    ModeRun --> WorkFloor
    ModeRun --> ModeMetrics
    ModeRun --> ErrorWatch
    ModeRun ..> ModeOutcome : 返す
    HostRole --> HostRoleSettings
    HostRole ..> HostOrder : 決める
    WorkFloor --> WorkDemandSettings
    WorkFloor --> HostRole : 知らせる
    WorkFloor --> ModeMetrics : 知らせる
    ModeMetrics ..> ModeReport : まとめる
    ModeOutcome ..> ModeReport : ModeSummary が持つ
    ModeCase "1" *-- "*" ModeOutcome
    ModeCase --> HostRoleSettings
    ModeComparison ..> ModeCase
    ScenarioFile "1" *-- "*" ScenarioVariant
    ScenarioFile --> Scenario : もとにして、案ごとに広げる
    Scenario "1" *-- "*" AgvPlacement
    Scenario --> StationChoice
    Scenario --> DemandSettings
    Scenario --> WorkDemandSettings
    WorkDemandSettings --> TimeSpread
    SimulationRun ..> Scenario : 流す
    SimulationRun --> VirtualClock
    SimulationRun --> SimulatedTime : 時刻を飛ばす
    SimulatedTime --> VirtualClock
    SimulationRun --> AgvBridge
    SimulationRun --> DeviceDemand
    SimulationRun --> WorkDemand
    SimulationRun --> RunMetrics
    SimulationRun --> ErrorWatch
    SimulationRun ..> RunOutcome : 返す
    DeviceDemand --> DemandSettings
    DeviceDemand ..> SlotChoice : 選ぶ
    DemandSettings ..> TimeSpread : 決め方と確かめ方
    WorkDemand --> WorkDemandSettings
    RunMetrics ..> Observation : 見る
    RunMetrics ..> RunReport : まとめる
    RunOutcome ..> RunReport : RunSummary が持つ
    ComparisonReport ..> RunOutcome
```

- `Scenario` は「流す1回ぶん」、`ScenarioFile` はファイルの形（もとのシナリオと、案の並び）です。使うステーション（`Stations`）は、案に広げたときに決まり、ファイルのもとのシナリオには書きません。
- `Observation` は、システムの今の様子を、数えるための形に写したものです。`RunMetrics` は、システムの型を直接は読まず、`Observation` とイベントの知らせだけで数えます。
- AGV の使われ方（`AgvActivity`）は、`AgvActivities.Of` が、止まっているわけを先に見て分けます。

## オブジェクト

見本のシナリオ（`Scenarios/sample.json`）を、案「AGV 1台」に広げて流し、終えた瞬間です（結果の値は例）。

```mermaid
classDiagram
    direction LR

    class file["sample.json : ScenarioFile"] {
        Name = 初期データ
        Agvs = AG0001、AG0002
        WarmUpMinutes = 30
        MeasureMinutes = 240
        Seed = 1
    }
    class v1["案 : ScenarioVariant"] {
        Name = AGV 1台
        AgvCount = 1
    }
    class v2["案 : ScenarioVariant"] {
        Name = AGV 2台
        AgvCount = 2
    }
    class run["流す1回ぶん : Scenario"] {
        Name = 初期データ／AGV 1台
        Agvs = AG0001（SB、270度）
        Stations = AllStations
    }
    class demand["需要 : DemandSettings"] {
        UseMinutes = 10
        SpreadMinutes = 2
    }
    class works["ワークの動き : WorkDemandSettings"] {
        Entry = 12分 ± 3分
        Designations = R-STD、12インチ
        Processing = 6分 ± 1分
        BB0001 の加工 = 8分 ± 2分
        TakeOut = 2分
    }
    class clock["仮の時刻 : VirtualClock"] {
        今 = 2026-01-01 04:30:00
    }
    class summary["結果 : RunSummary"] {
        Name = 初期データ／AGV 1台
        Simulated = 270分
        ConsumablesUsed = 61
        WorksEntered = 19
    }
    class report["数えた結果 : RunReport"] {
        Measured = 240分
        Delivered = 142
        AverageWait = 95秒
        WorksIncluded = true
        WorksShipped = 17
    }

    file *-- v1
    file *-- v2
    file ..> run : Expand
    run --> demand
    run --> works
    run ..> clock : 流す
    run ..> summary : 流した結果
    summary *-- report
```

## 使い方

マップの作り、AGV の台数、ステーションの台数を変えた **案** を、早送りで流して、数字で比べる道具です。本物と同じ配車・交通整理・搬送計画・消耗品の管理・ワークの管理のコードを、1つのプロセスの中で、仮の時刻で動かします（8時間ぶんが 10〜30秒ほど）。消耗品だけ、ワークだけ、両方を混ぜて、のどれでも流せます。

```powershell
dotnet run -c Release --project tools/FlowHub.LayoutSimulator -- tools/FlowHub.LayoutSimulator/Scenarios/sample.json --out reports
dotnet run -c Release --project tools/FlowHub.LayoutSimulator -- a.json b.json --out reports   # マップを変えた案は別のファイルにし、一緒に渡すと同じ表に並ぶ
```

```mermaid
flowchart LR
    Scenario["シナリオ（JSON）<br/>もとの構成、置く AGV、需要、<br/>ワークの動き、流す時間、案の一覧"] --> Tool
    Base["もとの構成<br/>（初期データと同じ形）"] --> Tool
    subgraph Tool["FlowHub.LayoutSimulator（案ごとに1回流す）"]
        direction TB
        Clock["仮の時刻<br/>（次に何かが起きる時刻まで飛ばす）"]
        System["本物と同じシステム<br/>（FlowHub.Api の組み立て。DB は流すたびに作って消す SQLite）"]
        Agv["AGV の動き<br/>（AGV のシミュレーターの SimulatedAgv。HTTP は通さない）"]
        Devices["装置・ステーション・上位システム<br/>（FlowHub.Simulator）と、装置が消耗品を使う動き、<br/>ワークの装置とローダーの仮の相手と、入庫と指定"]
        Metrics["数字を集める"]
        Clock --> System
        Agv <--> System
        Devices <--> System
        System --> Metrics
    end
    Tool --> Console["コンソール（要約）"]
    Tool --> Markdown["layout-report.md<br/>（案を並べた表と、案ごとの数字）"]
    Tool --> Csv["layout-report.csv<br/>（案・項目・対象ごとに1行）"]
```

| 引数 | 中身 |
|---|---|
| シナリオのファイル（1つ以上） | 下の表の JSON。コメント（`//`）を書ける |
| `--out <フォルダ>` | 報告を書くフォルダ。書かなければ今のフォルダ。同じ名前のファイルは上書きする |
| `--verbose` | システムのログ（情報より上）をコンソールに出す |
| `--seed <種>`、`--warm-up <分>`、`--measure <分>` | 乱数の種、ならしの時間、数える時間（シナリオの `seed`・`warmUpMinutes`・`measureMinutes` の代わりに使う。2026-12-16） |
| `--work-mode <モード>` | ワークの搬送のモード（2026-12-16）。`integrated`（既定。今までどおり）、`standard`、`connected`、`compare`（スタンダードとコネクテッドを続けて流して、比べる表 `mode-comparison.md`・`mode-comparison.csv` を出す）。`standard`・`connected`・`compare` では、道具の中の「上位の役」が搬送を頼みます。上位の役の決まり、数える項目、見本の現場で比べた結果は、下の「ワークの搬送のモードを比べる（スタンダードとコネクテッド）」 |
| `--host-delay <秒,秒,…>`、`--host <naive\|smart\|both>` | 上位の役の、反応の遅れ（既定 `0,5,30`）と、運ぶ先の装置が空いているかを見てから頼むか（既定 `both`）。書いた組み合わせを、すべて流す（`--work-mode` が `standard`・`connected`・`compare` のとき） |
| `--load <台数>`、`--growth <分>` | 長時間の負荷試験（下の「[長時間の負荷試験](#長時間の負荷試験)」）。シナリオのファイルとは一緒に書けない |

終わりの値は、0（すべて流せた）、1（引数やシナリオが正しくない、止めた）、2（失敗した案がある、負荷試験で増え続けているものがある。報告は書く）です。どれか1つのシナリオに書き間違いがあれば、1つも流しません。

| シナリオの項目 | 中身 | 既定値 |
|---|---|---|
| `name` | 報告に出す名前 | ファイルの名前 |
| `initialData` | もとの構成（マップ、AGV、装置、ステーション）。[初期データ](../../docs/development.md#初期データ) と同じ形のファイル。シナリオのファイルの場所から見た道でよい | （必ず書く） |
| `agvs` | 置く AGV（`serialNumber`、`panel`、`heading`）。もとの構成に登録してある AGV を、パネルに位置リセットしてオートにする。行き止まりのパネルなら、向きは入ってくる向き | なし（置かない） |
| `warmUpMinutes` | ならしの時間（分）。この間の動きは数えない | 30 |
| `measureMinutes` | 数える時間（分） | 480 |
| `demand` | スロットのある装置が、消耗品1個を使い終わるまでの時間。`useMinutes`（平均）、`spreadMinutes`（平均 ± この幅で一様）、`overrides`（装置 `device` と品種 `variety` ごとの決まり。上から見て最初に当てはまったもの） | 書かなければ、装置は消耗品を使わない |
| `works` | ワークの動き（下の表）。もとの構成に、ワークの設定（装置のワークの設定、ローダー、レシピ、サイズ、キャリアの種類）が要る | 書かなければ、ワークは入庫しない |
| `spreadReplenishment` | 仮の上位が、補充を入れるステーションを、頼みごとに順に替えるか | `false`（いつも ID の順で一番目のステーション） |
| `improvePlans` | 全台の計画の改善をするか。改善にかけてよい時間は、仮の時刻では減らないので、早送りでは打ち切られずに最後まで試す。AGV が多いと時間がかかりすぎるので、そのときは `false` にする | `true` |
| `historyRetentionDays` | 消耗品のこれまでの動きを残す日数 | 365 |
| `seed` | 乱数の種。同じ種なら、同じ結果になる（消耗品の使う時間と、ワークの動きは、別の乱数。ワークを足しても、消耗品の使う時間の並びは変わらない） | 1 |
| `agv` | AGV の動き（走る速さなど。項目は [FlowHub.AgvSimulator](../FlowHub.AgvSimulator/README.md#使い方) の表） | AGV のシミュレーターの既定値 |
| `variants` | 比べる案の一覧（下） | 書かなければ、すべて使う1回だけ |

| 案の項目 | 中身 |
|---|---|
| `name` | 案の名前（報告では「シナリオの名前／案の名前」） |
| `agvCount` | 使う AGV の台数。`agvs` に書いた順に、先頭からその台数を置く。書かなければ、すべて置く。`agvs` より多ければ、エラーにして流さない |
| `stations` | 使うステーションのシリアルナンバー。ほかのステーションは、置かれていないものとして、もとの構成から外す（受け渡しパネルはマップに残る）。書かなければ、すべて使う。もとの構成にない ID は、エラーにして流さない |

| ワークの動き（`works`）の項目 | 中身 | 既定値 |
|---|---|---|
| `entry` | ローダーごとの入庫の間隔（`minutes` ± `spreadMinutes` で一様）。入庫してから、次の入庫まで。最初の入庫は、流し始めてから間隔が1回たったとき | 10分 |
| `loaders` | 入庫するローダーのシリアルナンバー。ワークの設定のないローダーを書いたら、その案は失敗にする（報告にわけを出し、ほかの案は続ける） | ワークの設定のあるローダーすべて |
| `designations` | 入庫したワークに、人の代わりにすぐ指定するもの（`recipe`、`size`、`priority`、`weight`）。複数書くと、`weight` の割合で選ぶ。`priority` を書かなければ順位なし | （1つ以上、必ず書く） |
| `processing` | 装置の加工の時間（`minutes` ± `spreadMinutes`） | 10分 |
| `processingOverrides` | 装置ごとの加工の時間（`device`、`minutes`、`spreadMinutes`） | なし |
| `takeOut` | ローダーに出庫したワークを、人が取り出すまでの時間（`minutes` ± `spreadMinutes`） | 1分 |

- **ワークの動き**：ローダーごとに、入庫の間隔がたったら、置ける数に空きがあれば、通し番号の ID（`W-000001`）で「入庫した」を知らせ、すぐレシピ・サイズ・優先度を指定します（本物では、人が画面で指定するところ）。空きがなければ、空くまで待って、空いたらすぐ入庫します。指定できなければ（レシピやサイズがない、ローダーの形と合わない）、その案は失敗にします。装置とローダーの知らせ（受け入れできる、加工が終わった、取り出された）は、ワークの仮の相手（[FlowHub.Api](../../src/FlowHub.Api/README.md) の `WorkEquipmentSimulator`。開発で使うものと同じ）が、シナリオの時間で出します。いつも頼んだとおりに終わり、加工のリクエストを断るなどの異常は起こしません。
- **3台以上を比べたいとき** は、AGV と待機パネルを足した、もとの構成のファイルを別に作ります（リポジトリの初期データは、AGV 2台・待機パネル2枚）。マップを変えた案も、別のもとの構成とシナリオにします。
- **装置の動き**：スロットのある装置は、ストッカーの設定にある品種ごとに、新品を1個ずつ加工部に取り込み、使う時間がたったら元のスロットに戻して廃棄リクエストを出し、すぐ次の新品を取り込みます。プレートに載ったまま置く装置（ダイシングブレード・プリカットボード）は、装置のシミュレーター（[FlowHub.Simulator](../../src/FlowHub.Simulator/README.md)）の動きのままです。

### 数字の数え方

数えるのは、ならしの時間を除いた、数える時間のぶんだけです。

| 数字 | 数え方 |
|---|---|
| 届いた搬送 | 搬送先で降ろし終えた時刻が、数える時間の中にある搬送。必要時刻がならしの時間でも数える |
| 必要時刻から届くまで | 必要時刻（不足を見つけた、回収を決めた時刻）から、降ろし終えるまで。配車に頼んだ時刻からは測らない（割り当て前の要求は、やり直しの判断のたびに出し直すため）。必要時刻は不足を見つけた時刻なので、「間に合わなかった数」は出さない |
| 届かなかった搬送 | 取りやめ（割り当てたあと）、流し終わりに中断のまま、流し終わりに残った、を別に数える。割り当て前の出し直しの回数も、別に出す |
| 装置が止まった時間 | スロットのある装置は、取り込める新品がない品種がある時間。プレートの装置は、設定のある置き場所にプレートが置かれていない時間 |
| AGV の使われ方 | 止まっているわけを先に見て、上から順に当てはめる。予約待ち（行き先があるのに進めず止まっている。塞がれて計画が立たないのも含む。載せていてもこちら）→ 充電（充電ピンのあるパネルに止まっている）→ 運んでいる（ものを載せている。受け渡し中を含む）→ 空で走っている → 待機。システムが動かせない状態（位置リセット中、緊急停止中、異常）は「そのほか」 |
| 搬送の内訳（ワークを流したとき） | 届いた搬送と、必要時刻から届くまでを、消耗品（プレートも含む）とワークに分ける（要求元で分ける）。ワークの必要時刻は、ワークが待ち始めた時刻と、運ぶ先が受け入れできると知らせた時刻の、早いほう |
| 入庫から出庫まで（ワーク） | 入庫した時刻から、すべての工程を終えてローダーに降ろし終えたのを見た時刻まで。出庫が、数える時間の中にあるワークを数える（入庫がならしの時間でも数える）。人が取り出すまでの時間は含めない |
| 加工を終えてから運び出されるまで（ワーク） | 装置の上で「加工が終わった」のを見てから、装置の上でなくなった（AGV が積み出した）のを見るまで。運び出されたのが、数える時間の中のものを数える。長ければ、AGV か、次の工程の装置が足りていない |
| 装置がワークを待った時間 | ワークを扱う装置ごとの、装置の上にワークがなく、向かっているワーク（予約）もない時間。長ければ、その装置は余っている（入庫が少ないか、前の工程が詰まっている） |
| 混み合う場所 | パネルごとの、予約待ちの回数（待ち始めた回数）と時間。塞がれて計画が立たない待ちは、パネルが決まらないので別に出す。待ちの輪を見つけて立て直した回数と、逃がした回数 |

- ワークの数字は、シナリオに `works` を書いた案にだけ出します。Markdown の表は、ワークを流した案が1つでもあればワークの列を足し、流していない案は「－」にします。
- **失敗した案**：システムがエラーのログを出したら、その案を流すのをやめ、報告に「失敗した」とわけを出します（数字は出しません。後始末の失敗などは、本番では例外にならずログと画面の知らせだけなので、気づかないまま数字を出さないため）。ほかの案は、続けて流します。
- **AGV を置けなかった案** も失敗にします（マップにないパネル、行き止まりに合わない向きなど、システムが位置リセットを断ったとき。どの AGV をどこに置けなかったかを出す。モードを比べる流しも同じ。同じパネルに2台置く書き間違いは、流す前に断る。1台少ないまま流すと、案と違う数字になるため。2026-12-23）。

### 長時間の負荷試験

大きな現場を何日ぶんも流して、**メモリーと DB の行の数が増え続けないか** を見ます（2026-12-22。もと backlog の製品化 P8）。

```powershell
dotnet run -c Release --project tools/FlowHub.LayoutSimulator -- --load 20 --out reports                   # 20台ずつを、3日ぶん
dotnet run -c Release --project tools/FlowHub.LayoutSimulator -- --load 100 --measure 1440 --growth 30 --out reports  # 100台ずつを、1日ぶん
```

- **流す現場**：AGV・装置・ステーションを、書いた台数ずつ置いた現場を、道具が作ります（`large-site.json`。`LargeSite`）。ローダーは、その10分の1です。通路は2列で、装置・ステーション・待機パネルは、すべて行き止まりです。待機パネルは AGV と同じ数だけあり、すべて充電ピンが付いているので、充電も入ります。装置は消耗品を1個60分（±15分）で使い、ワークはローダーごとに30分（±10分）で入庫します。
- **測るもの**：`--growth` の間隔（既定 60分。仮の時刻で）ごとに、片付けられるものを片付けたあとのメモリー、DB の表ごとの行の数、実際にかかった時間。
- **見立て**：最後の1日の平均を、その前の1日の平均と比べます。5% を超えて、かつ行は 50 行・メモリーは 1MB を超えて増えていれば、「増え続けている」とします。はじめの1日は、記録がたまる途中なので使いません。3日より短ければ、見立てません。
- **残す日数**：消耗品のこれまでの動きを残す日数は、1日にして流します（製品の既定は 365日）。古い記録がちゃんと消えて、増え続けないことを、短い時間で見るためです。
- **知らせ**：「待ちの輪の中のどの AGV も逃がせません」は、失敗ではなく、現場を見てほしいという知らせなので、数だけ数えて流し続けます。ほかのエラーのログが出たら、ふだんと同じく、そこでやめます。
- **固まったら失敗**：搬送が残っているのに、仮の2時間、1件も届かなければ、現場が固まったとして、そこでやめて失敗にします。固まった現場は記録も増えないので、そのままだと「増え続けていない」と見立ててしまうためです。緊急停止や異常で動かせなくなった AGV（充電切れなど。戻す人の役はいないので、終わりまで通路を塞ぎます）と、固まったときの全台の様子も、報告に書きます（`StallWatch`。2時間は推奨で決定。2026-12-22。覆せます）。
- **計画の改善はしません**（`improvePlans` が `false`）。だから、搬送にかかる時間の数字は、本物より少し悪く出ます。この道具の目的は、数字の良し悪しではなく、増え続けないかを見ることです。
- 数字（待ちの割合など）は、仮の1分ごとに見た様子から数えます（毎回見ると、道具のほうが重くなるため）。

#### 流した結果（2026-12-22）

クラウドの開発環境（4コア）で、いくつかの試験を同時に流しました。**流したのは、ブランチ `refactor/review-followups` を取り込んだ試しのビルド** です（同じ日のあとで、`feature/work-transport` にも取り込みました）。

| 台数 | 流した長さ | 届いた搬送 | 必要時刻から届くまで | 失敗 | 「逃がせません」の知らせ | 見立て |
|---|---|---|---|---|---|---|
| 20台ずつ | 3日ぶん | 6,592件（1時間に 91.6件） | 平均 257秒、最大 4,584秒 | なし | 1回 | **増え続けているものが2つ**（メモリー、`consumables.consumables`） |
| 20台ずつ（廃棄品の排出 #26 を作ったあと） | 3日ぶん | 6,591件（1時間に 91.5件） | 平均 255秒、最大 4,582秒 | なし | 0回 | **増え続けているものは、ない** |
| 35台ずつ（下の「固まる」を直す前） | 3日ぶん | 11,287件（1時間に 156.8件） | 平均 260秒、最大 4,643秒 | なし | 0回 | 20台と同じ2つ |
| 50台ずつ（直す前） | 8.6時間で **固まった** | 1,113件 | | **固まった**（残り 486件） | 3回 | － |
| 50台ずつ（直したあと） | 48.5時間ぶんまで（3日ぶんの途中で、流していたコンテナが再起動して止まった） | | | なし | | － |
| 50台ずつ（100台の計画を速くしたあと。2026-12-23） | 3日ぶん | 16,506件（1時間に 229.2件） | 平均 272秒、最大 5,194秒 | なし | 0回 | **増え続けているものは、ない** |
| 100台ずつ（下の「遅かった」を直したあと） | 2時間ぶん | 670件（1時間に 335件） | 平均 1,285秒、最大 5,997秒 | なし（残り 145件） | 0回 | － |

20台の、1日ごとの平均（#26 を作る前と、作ったあと）：

| もの | 作る前（前の1日 → 最後の1日） | 作ったあと（前の1日 → 最後の1日） | 中身 |
|---|---|---|---|
| `consumables.consumables` | 1,550行 → 2,506行（**増え続けている**） | 128行 → 128行 | 使い終えた消耗品の記録が、ステーションにあるまま残っていた。排出の知らせで、在庫から外れるようになった |
| `consumables.discarded_consumables` | － | 1,386行 → 1,415行 | 「廃棄した」記録。残す日数（この試験では1日）より古いものが、1日に1回消えている |
| メモリー | 14.2MB → 15.2MB（**増え続けている**） | 14.0MB → 14.7MB | 作ったあとの増えは、下の「メモリーが増えるわけ」の、上限のある覚えと、この道具自身の記録 |
| `consumables.consumable_history` | 14,564行 → 14,166行 | 15,972行 → 15,595行 | 残す日数（1日）より古いものが、1日に1回消えている |
| ほかの表 | 増え続けていない | 増え続けていない | 画面のメッセージは、上限の 200行 |

- **1時間ぶんを流すのにかかる時間が延びた**：はじめのころの 14〜17秒が、3日目の終わりには 49秒になりました。装置とステーションの今の様子を読むたびに、装置ごとに、すべての消耗品の記録（使い終えて残っているものも）を見ていたためです。消耗品の台帳に、装置ごと・ステーションごとの索引を持たせて直しました。直したあとは、56時間ぶんのところで 45秒が 27秒になりました（そのあとは、ほかの試験と重なって比べられていません）。直しをすべて入れて流し直した20台の3日ぶんは、全体で28分、1時間ぶんが14〜20秒から3日目に25〜33秒で、届いた搬送は 6,590件でした。#26 を作ったあとは、全体で18分、1時間ぶんは3日目の終わりまで 11〜17秒のままで、延びなくなりました（同時に流していた試験の数が違うので、全体の時間はそのまま比べられません）。
- **50台が固まった**：5時間ごろに充電切れの2台が通路で止まり、8.6時間のところで、2時間1件も届いていないとして止めました。わけと直しは次のとおりです。
  - 同じステーションの受け渡しパネルへ、20台ほどが同時に向かっていた。同じ受け渡しパネルへ向かわせる AGV に上限を設けた（[dispatching.md](../../docs/domain/dispatching.md)「AGV の割り当て」）。
  - 行き先へ行けない AGV が、ほかの AGV の行き先を塞いだまま待っていた。待機パネルへ退かせるようにした（[traffic.md](../../docs/domain/traffic.md)「行けないまま塞いでいる AGV」）。
  - 直したあとは、48.5時間ぶんのところまで固まらずに流れた。そのときは3日ぶんに届かなかったが、2026-12-23 に流し直して、3日ぶんを約58分で流し切った（残った搬送は4件。待ちの輪は、立て直し47回、逃がした6回で、どれも解けた。3時間ぶんにかかる時間は、はじめの 192秒のほかは 132〜153秒で、延びていない）。前に流したとき、塞がれている AGV はほとんどなく、充電切れで動かせなくなった AGV もいない。充電残量は、充電に向かう値（20%）を割ることがときどきあったが（5分ごとの記録 586回のうち 40回、同時に2台まで）、一番低くて 14% だった。
- **メモリーが増えるわけ**：20台を、取り込んだあとのビルドで流し直し、2・12・24・36・48・60・70時間のところで、メモリーに残っているもの（`dotnet-gcdump`）を写して比べました（全体は 12.7MB → 17.3MB。写しの数え方なので、上の表の値とは少し違います）。
  - **はじめの2日の増えの多くは、上限のある覚えが満杯になるまでの分** です。AGV の動作の番号（1台 1,000件。20台で 20,000件になって止まった）、終わった搬送（1,000件で止まった）、移動コストの見積もり（上限は 100,000件。まだ届いていないので、しばらくは少しずつ増える）。
  - **48時間から70時間までの増え（約 0.77MB）の半分ほどは、使い終えた消耗品の記録** です（869件増え、記録とその索引で1件あたり約 0.5KB）。同じ日に廃棄品の排出（#26）を作り、止まりました。
  - **残りの多くは、この道具自身の記録** です（届いた搬送の番号と、測るたびに残す表ごとの行数。本物のシステムにはない）。流した長さのぶん、わずかに増えます。
  - ほかに、増え続けるものは見つかりませんでした。
- **100台が遅かった**：直す前は、はじめの30分ぶんに約25分かかり、60分を過ぎると、30分ぶんが1時間以上たっても終わりませんでした（実際のサーバーなら、AGV の動きに間に合いません）。測って、時間を使っている所から直しました。計画の決まり（一番早く着く、近い待機パネルなど）は変えていません。同じよさの経路が複数あるときの選び方だけは、変わることがあります。

  | 流した時間 | 直す前 | 直したあと |
  |---|---|---|
  | 0〜30分 | 1,456〜1,504秒 | 236秒 |
  | 30〜60分 | 1,593秒 | 220秒 |
  | 60〜90分 | 1時間以上（止めた） | 734秒 |
  | 90〜120分 | － | 592秒 |
  | （50台の 0〜30分） | 577秒 | 83秒 |

  - 経路の探索：探索の手間の6割が、行けないとわかるだけの探索だった。行き先がふさがっていたら探さず、行き先に近いほうから調べ、空いている待機パネルは1回の探索で見つける。
  - 交通整理：変更のたびに全台の予約を読むのに、1台ごとにすべてのパネルを見ていた。AGV ごとの索引で引く。
  - 配車と搬送計画：パネル間の距離、特殊パネルを走れるか、種類を扱うステーションを、何度も求め直していた。覚えておく。
- **100台が渋滞したわけ（2026-12-23 に調べた）**：60〜90分の、行けない AGV（1分ごとに数えて、のべ 751台）の **95% は、同じ行き先への順番待ち** でした。行き先は、100か所あるステーションのうちの4か所（ST0001〜ST0004）に偏っていました。道の細さや台数の多さは、主なわけではありません。
  - 4か所に集まるわけは2つ。試験の始まりに、4つの品種の補充をまとめて頼むと、仮の上位が **1回の頼みの全量を1つのステーションに入れる**。そのあと、回収した消耗品は **出したステーションへ返す** 決まりなので（[consumables.md](../../docs/domain/consumables.md)「ステーション」）、使い終えたものも同じ4か所へ戻る。
  - 条件を1つずつ変えて、2時間ぶん（または途中まで）を流して比べた：

    | 変えたこと | 結果 |
    |---|---|
    | なし | 670件を運び、145件が残った |
    | 通路の組のつなぎを、3か所から6か所に増やす | 行けない AGV は 9〜20台で、ほとんど減らない（AGV の5〜7割は手すき） |
    | AGV を 60台に減らす | かえって残りが増える（2時間で 260件） |
    | **返す先を、装置に一番近いステーションにする**（試し。この決まりにはしていない） | **790件を運び、残りは 18件**。塞がれた時間は半分以下 |
    | 補充を1個ずつ、別々のステーションに入れる | 100台が一斉に走り、計画が間に合わなくなった（次の項目） |

- **混んでいるときだけ、ほかの近いステーションへ返す決まりにした（2026-12-23）**：100台を2時間ぶん流して、混んでいるとみなす件数（これからそこで積むか降ろす、ほかの装置のぶんの搬送）を比べました。どれも1回ずつ流した結果なので、2件と4件の小さな差は、たまたまかもしれません。

    | 返す先 | 運んだ数 | 残り | 必要時刻から届くまで（平均） | 塞がれて計画が立たない待ち（のべ） |
    |---|---|---|---|---|
    | いつも出したステーション（直す前） | 670件 | 145件 | 1,285秒 | 93,174秒 |
    | **2件以上で混んでいる（この決まりにした）** | 767件 | 13件 | 1,042秒 | 50,409秒 |
    | 4件以上で混んでいる | 761件 | 19件 | 1,057秒 | 62,170秒 |
    | いつも装置に一番近いステーション | 790件 | 18件 | 977秒 | 42,974秒 |

  - 20台の1日ぶん（2件以上）では、2,193件を運び、残りは 0件でした。動かせなくなった AGV は、どの台数でもありません。
- **100台が一斉に走ると、計画が間に合わなかった（2026-12-23 に直した）**：補充を1個ずつ別々のステーションに入れて、始めの5分に100台を一斉に走らせました。上の表の「直したあと」の速さは、手すきの AGV が多いときのもので、この条件では、本番と同じ「計画の改善」を入れると、最初の1分40秒ぶんに90秒かかり、その先はさらに遅くなっていました。

  | | 直す前 | 直したあと |
  |---|---|---|
  | 90秒で進んだ、仮想の時間（改善あり） | 約1分40秒 | 約3分50秒 |
  | 5分ぶんにかかった時間（改善あり） | 流し切れない | 143秒（実時間の約2倍の速さ） |
  | 全台の計画1回の、一番長い時間 | 2.5秒（途中まで直したとき） | 0.77秒（目標は1秒以内） |

  - 経路の探索：手間の77%が、結局行けないとわかるだけの探索だった。行き先の側から逆にたどって、早く見切る。
  - 渋滞したときの立て直し：1回の計画で、寄り道の候補を最大170回試していた。試す時間に上限（0.5秒）を設け、打ち切ったら続きから試す。道が空いたかもしれないときの立て直しと、計画の改善は、かかった時間に応じて休む（docs/domain/traffic.md「全台の経路の計画」）。
  - 計画の外：割り当てのたびの経路探索、消耗品の管理が読むだけのロックでも取っていた台帳の写し、待ちのグラフで同じ経路を何度も数えていたところを直した。
  - 決まりを変えたところのほかは、同じ条件で流した計画（600〜800回ぶん）が、直す前とすべて同じ結果になることを確かめた。

## くわしい説明

### 主なクラスの責務

| クラス | 責務 |
|---|---|
| `LayoutSimulatorProgram` | 入り口。引数を読み、すべてのシナリオを読んで案に広げてから、順に流します。要約をコンソールに出し、報告のファイルを書き、終わりの値を決めます。 |
| `Arguments` | 引数（`--verbose`、`--out`、シナリオのファイル）。 |
| `ScenarioFile`、`ScenarioVariant` | シナリオのファイルを読み（`Load`）、案ごとの「流す1回ぶん」に広げます（`Expand`）。 |
| `Scenario` | 流す1回ぶんのシナリオ。中身を確かめます（`Validate`）。 |
| `BaseConfiguration` | もとの構成のファイルから、ステーションと、充電ピンのあるパネルを読みます。使わないステーションを外した構成も作ります。 |
| `DemandSettings` | 消耗品1個を使い終わるまでの時間の決まり（平均 ± 幅。装置と品種ごとの決まり）。決め方と確かめ方は `TimeSpread` を使います。 |
| `WorkDemandSettings`、`TimeSpread` | ワークの動きの決まり（入庫の間隔、指定するもの、加工と取り出しの時間）。「平均 ± 幅」の決め方（`Sample`）と確かめ方（`IsValid`）は、需要もワークも `TimeSpread` の1か所です。 |
| `SimulationRun` | 1つの案を流します。システムを組み立て、AGV を置き、時刻を飛ばして落ち着くまで回すのを繰り返し、結果（`RunSummary` か `RunFailed`）を返します。システムの今の様子を `Observation` に写すのも、ここです。 |
| `VirtualClock` | 仮の時刻。自分では進まず、`AdvanceTo` で進めたぶんだけ進みます。タイマーは、期限の順に（同じ期限なら、期限を決めた順に）、進めた側のスレッドで呼びます。 |
| `SimulatedTime` | 時刻の進め方の決まり。時刻を飛ばしたら、仮の相手の知らせを終えるのを待ち、AGV を進めてから戻ります。流す側は、`VirtualClock` を直に進めず、ここを通します。 |
| `AgvBridge` | 1台の AGV の動き（`SimulatedAgv`）を、交通整理の窓口（`AgvLink`）につなぎます。コマンドと通知の形を、両方の型の間で写します。 |
| `DeviceDemand` | スロットのある装置が、消耗品を使う動き。新品を取り込み、使う時間がたったら戻して、廃棄リクエストを出します。どの新品を取り込むか、どのスロットへ戻すかは、副作用のない `SlotChoice` が選びます。 |
| `WorkDemand` | ワークの入庫と指定。ローダーごとに、入庫の間隔がたって、置ける数に空きがあれば、入庫してすぐ指定します。 |
| `RunMetrics`、`RunReport` | 数字を集めます。見た様子が、次に見るまで続いたものとして時間を足し、ならしの時間のあとだけを数えます。 |
| `ReportFingerprint` | 数えた結果を、同じかを比べるための文字にします。公開のプロパティをすべてたどるので、数字を足しても直しません。 |
| `ErrorWatch`、`WatchingLoggerFactory` | システムが出したエラーのログを見張ります。出たら、その案を流すのをやめます。負荷試験では、「どの AGV も逃がせません」の知らせだけは、数だけ数えて流し続けます。 |
| `LargeSite` | 負荷試験で流す、大きな現場（もとの構成のファイルとシナリオ）を、台数から作ります。 |
| `StallWatch` | 負荷試験で、現場が固まったか（搬送が届かなくなったか）と、動かせなくなった AGV を見張ります。 |
| `GrowthWatch`、`GrowthJudgement`、`GrowthReport` | 負荷試験で、メモリーと DB の行の数を測り、増え続けているかを見立て、報告にします。 |
| `ReportText`、`ComparisonReport` | 数えた結果を、コンソールの文、Markdown、CSV にします。 |
| `ModeRun` | 1つの案を、ワークの搬送のモード（スタンダードかコネクテッド）で流します。設定の `HostLink:WorkMode` と仮の上位で、本物と同じシステムを組み立て、上位の役の頼みを仮の上位の口から出し、結果（`ModeSummary` か `ModeFailed`）を返します。 |
| `HostRole`、`HostRoleSettings` | 上位の役（上位システムの代わり）の「搬送を頼む決まり」。副作用はなく、決めた頼み（`HostOrder`）を返すだけです。 |
| `WorkFloor` | モードを比べるときの、ワークの装置とローダーの動き（受け渡し、加工、入庫、取り出し）。どのモードでも同じに動き、上位の役と `ModeMetrics` に、起きたことを知らせます。 |
| `ModeMetrics`、`ModeReport` | モードを比べる数字を集めます（どのモードでも同じ決まり）。 |
| `ModeComparison`、`ModeCase` | 同じ条件で流したスタンダードとコネクテッドを、項目ごとに「スタンダード／コネクテッド／差」の表にします（コンソールの文、Markdown、CSV）。 |
| `EventDeliveryWatch` | ためたイベントを、すべて届け終えたかの見張り（上位への報告を裏のスレッドが送るモードで、仮の時刻だけが先へ飛ばないようにする）。 |
| `EventTap` | 起動の口で登録しておき、処理はあとでつなぐ購読（数え上げの入れ物は起動のあとに作るため。購読の登録は起動のときだけ。2026-12-21）。`EventDeliveryWatch` も、起動の口で `Subscribe` し、起動のあとで `Attach` する。 |

### 流れ（時刻を飛ばして、落ち着くまで回す）

```mermaid
flowchart TD
    Start["システムを組み立てる<br/>（仮の時刻、流すたびの SQLite）"] --> Place["AGV を置く（位置リセットしてオートへ）。<br/>装置の動きと、ワークの動きを用意する"]
    Place --> Settle["今の時刻のまま、落ち着くまで回す<br/>（後始末 → AGV にコマンドを渡す → すぐ出る通知を知らせる →<br/>装置に消耗品を使わせる → ワークを入庫する。<br/>どれかが動いたら、もう一度）"]
    Settle --> Failed{"エラーのログが<br/>出たか"}
    Failed -->|"出た"| Fail["RunFailed を返す<br/>（数字は出さない）"]
    Failed -->|"出ていない"| Observe["今の様子を Observation に写し、<br/>RunMetrics に見せる"]
    Observe --> IsEnd{"終わりの時刻か"}
    IsEnd -->|"終わり"| Finish["RunMetrics.Finish で<br/>RunSummary を返す"]
    IsEnd -->|"まだ"| Jump["次に何かが起きる時刻まで、時刻を飛ばす<br/>（AGV が動作を終える、装置が使い終わる、<br/>次の入庫、タイマーの期限のうち、一番早いもの）"]
    Jump --> Idle["システムの中の仮の相手が、<br/>知らせ終えるのを待つ<br/>（WhenSimulatorIdleAsync）"]
    Idle --> Advance["AGV の時刻を進め、<br/>終えた動作の完了を知らせる"]
    Advance --> Settle
```

- 時刻は、何かが起きる時刻にだけ止まります。何も起きない間は、まとめて飛ばすので、8時間ぶんが 10〜30秒ほどで終わります。
- 「落ち着くまで回す」の間は、時刻を進めません。AGV、装置、ワークのどれも動かなくなったら、落ち着いたとします。
- 仮の相手（装置・ステーション・上位システム、ワークの装置とローダー）の知らせは、待ち時間が明けると、別のスレッドで続きます。時刻を飛ばしたあとに、知らせ終えるのを待ってから先へ進むので、流す順が、流すたびに変わりません。
- AGV、装置、ワークは、ID の順など、決まった順に回します。乱数は、消耗品の使う時間（種）と、ワークの動き（種 + 1）で分けています。流し始める仮の時刻も、いつも同じ（2026-01-01 00:00 UTC）です。このため、同じシナリオは、同じ結果になります。
- 画面の操作と同じく、やり取り1つごとに、システムの後始末（イベントを届ける）を呼びます。後始末の失敗は、例外にならずエラーのログになるので、`ErrorWatch` で拾って、その案を失敗にします。

### ワークの搬送のモードを比べる（スタンダードとコネクテッド）

2026-12-16。ワークの搬送のモード（[docs/domain/host-link.md](../../docs/domain/host-link.md)）のうち、スタンダード（標準の MCS）とコネクテッド（装置の知らせを聞いて、積まずに待つ・先回りする）を、**同じ現場・同じ仕事量・同じ乱数の種・同じ上位の決まり** で続けて流し、項目ごとに「スタンダード／コネクテッド／差」の表を出します。インテグレーテッドの流し方（上の「流れ」）は、変えていません。

```powershell
# スタンダードとコネクテッドを比べる（上位の反応の遅れ 0・5・30秒 × 素朴な上位・賢い上位 × シナリオの案。報告は mode-comparison.md と mode-comparison.csv）
dotnet run -c Release --project tools/FlowHub.LayoutSimulator -- --work-mode compare --out reports tools/FlowHub.LayoutSimulator/Scenarios/work-modes.json

# 上位の決まり、種、時間を変える
dotnet run -c Release --project tools/FlowHub.LayoutSimulator -- --work-mode compare --host smart --host-delay 5,60 --seed 7 --warm-up 60 --measure 480 --out reports tools/FlowHub.LayoutSimulator/Scenarios/work-modes.json

# 片方のモードだけを流す（表のもう片方は「－」）
dotnet run -c Release --project tools/FlowHub.LayoutSimulator -- --work-mode connected --host naive --host-delay 0 tools/FlowHub.LayoutSimulator/Scenarios/work-modes.json
```

| 引数 | 中身 | 既定 |
|---|---|---|
| `--work-mode <モード>` | `integrated`（今までどおり）、`standard`、`connected`、`compare`（スタンダードとコネクテッドを続けて流す） | `integrated` |
| `--host-delay <秒,秒,…>` | 上位の役の、反応の遅れ（知らせを受けてから、頼みを出すまで）。書いたものを、すべて流す | `0,5,30` |
| `--host <naive\|smart\|both>` | 上位の役が、運ぶ先の装置が空いているかを見てから頼むか（`naive` ＝ 見ない素朴な上位、`smart` ＝ 見る賢い上位） | `both` |
| `--seed <種>` | 乱数の種（シナリオの `seed` の代わり）。同じ種なら、同じ結果になる | シナリオのまま |
| `--warm-up <分>`、`--measure <分>` | ならしの時間（数えない）と、数える時間（シナリオの `warmUpMinutes`・`measureMinutes` の代わり） | シナリオのまま |

- シナリオは、今までと同じ形です。モードを比べるときは、ワークの動き（`works`。`designations` は1つだけで、そのレシピを上位の役が使う。サイズは使わない）を書き、消耗品の需要（`demand`）は書きません（書いてあれば、流さずに終わりの値 1）。
- 流し方：`ModeRun` が、本番と同じ読み方（`FlowHubSettings.Read`）で、設定の `HostLink:WorkMode`（`Standard` か `Connected`）と `Simulator:UseHost`（仮の上位）を渡して、本物と同じシステムを組み立てます。上位の役が決めた頼みは、仮の上位（`HostSimulator`）の口から、上位との連携の窓口へ出します。
- 上位への報告は、裏のスレッドが送ります。時刻を進める前に、裏の処理（タイマーの処理、先回りの見直し、イベントを届けること、報告）を終えるまで待つので（`EventDeliveryWatch`）、同じ種なら、同じ結果になります。報告を DB に書くぶん、インテグレーテッドより遅く、8時間ぶんが 1〜3分ほどです。
- 上位の役の頼みを、システムが断ったら、数を数えて、最初の1件を報告に出します（頼み直しません）。システムがエラーのログを出したら、その回を失敗にして、数字を出しません。

#### 上位の役の決まり（シミュレーションの前提。製品の仕様ではありません）

スタンダードとコネクテッドでは、運ぶ先を上位が決めます。このため、道具の中に、上位システム（MES）の代わりの「上位の役」（`HostRole`）を置いています。**2つのモードで、まったく同じ決まりで頼みます。** 決まりは、標準的な MES の素直な動きにしました。

- ワークがローダーに **入庫したら**、レシピの最初の工程の装置へ運ぶ頼みを出します。
- 装置が **「加工が終わった」と知らせたら**（シミュレーションの中の装置の知らせを、上位の役も聞きます）、次の工程の装置へ運ぶ頼みを出します。最後の工程なら、入庫したローダーへ運ぶ頼み（出庫）を出します。
- どの頼みも、知らせを受けてから **反応の遅れ**（`--host-delay`）がたってから出します。
- **賢い上位**（`--host smart`）：運ぶ先の装置が空いているときだけ頼みます。「空いている」は、上位の役が自分で向かわせたワークが、その装置から運び出されたと知ってから（AGV が積み終えてから）、反応の遅れがたっていることです。空いている装置が複数あれば、**番号の小さい装置** にします。空いていなければ、頼まずに待ち、待っているワークは、知らせの早い順に頼みます。
- **素朴な上位**（`--host naive`）：空いているかを見ずに、すぐ頼みます。同じ工程の装置が複数あれば、番号の順に、**順番に回します**。
- ローダーへ運ぶ頼み（出庫）は、どちらの上位も待たせません。出庫したワークは、取り出すまでの時間（`works.takeOut`）のあとに、上位の役が「外へ出た」と知らせます。
- 頼みには、いつも搬送元を添えます。優先度と必要時刻は添えません。断られた頼みは、頼み直しません。取りやめもしません。

#### シミュレーションの中の装置とローダーの動き（シミュレーションの前提）

モードを比べるときは、ワークの装置とローダーを、組み立ての仮の相手（`WorkEquipmentSimulator`）から、この道具の中のもの（`WorkFloor`）に差し替えます（本番の組み立ての「外の相手の組」を渡す口を使います。本番のコードは変えていません）。差し替えるわけは、3つです。

1. 仮の相手は、スタンダードでは「加工が終わった」を知らせません（コネクテッドのときだけ、降ろし終えたら加工を始めます）。上位の役は、どちらのモードでも、加工の終わりを聞く必要があります。
2. 仮の相手は、装置の **持てる数を見ずに**、降ろす受け渡しを終えます（素朴な上位のスタンダードでは、持てる数 1 の装置に、2個めが降ろせてしまいます）。
3. 仮の相手は、知らせを裏のスレッドで待ちます。乱数で決める時間を、搬送の順に左右されずに、ワークと工程ごとに同じにするためです。

`WorkFloor` の動きは、次のとおりです。**どのモードでも同じに動き、同じ知らせを出します**（スタンダードでは、システムが装置とローダーの知らせを捨てます）。

- 受け渡しの許可を受けたら、受け渡しの時間（設定 `Simulator:DeviceTransferDelay` の既定の 10秒）のあとに、完了を知らせます。
- **装置は、持てる数までしかワークを受け取りません。** いっぱいの装置は、降ろす受け渡しを始めず（AGV は、積んだまま受け渡しパネルで待ちます）、ワークが運び出されて空いたら、待たせた順に始めます。
- 装置は、ワークを降ろし終えたら加工を始め、加工の時間のあとに「加工が終わった」を知らせます。AGV がワークを積み終えたら「受け入れできる」を知らせます。起動したときの「受け入れできる」は、仮の相手のものを、そのまま使います。
- ローダーは、入庫の間隔がたって、置ける数に空きがあれば（入庫して待っているワーク ＋ 出庫して取り出しを待っているワーク）、入庫を知らせます。
- **時間は、乱数の種と、ローダーごとの入庫の順番・ワークの通し番号・工程の番号だけで決まります。** モードや上位の決まりで搬送の順が変わっても、同じワークの同じ工程の加工の時間は同じです（同じ仕事量で比べるため。平均と幅は、運ばれた装置の決まり）。

#### 数える項目（どのモードでも、同じ決まりで数える）

数字は、`WorkFloor` が知っている現物の動き（降ろし終えた、加工が終わった、積み終えた、出庫した）と、時刻を進めるたびに見た AGV の様子から数えます。システムの中の覚え（モードで違う）は、使いません。ならしの時間のぶんは、数えません。

| 項目 | 数え方 |
|---|---|
| 取り待ち（回数、平均、真ん中の値、最大。装置ごとの平均も） | 装置が加工を終えてから、AGV が積み終えるまで。積み終えたのが、数える時間の中のもの |
| 装置が空いていた時間、装置の稼働率 | 空いていた時間は、装置の上にワークが1個もない時間（インテグレーテッドの「装置がワークを待った時間」`WorkDeviceIdle` に当たる）。稼働率は、加工していた時間 ÷ 数えた時間。残りは、加工が終わって取りに来るのを待っていた時間 |
| 入庫したワーク、出庫まで終わったワーク（個、個/時）、入庫から出庫まで | 出庫は、すべての工程を終えたワークを、AGV がローダーに降ろし終えたとき |
| 流し終わりに残っていたワーク、最後に出庫した時刻 | 止まったままになった回を読むため（最後に出庫した時刻が、流し終わりよりずっと前なら、止まっている） |
| AGV が走った距離（合計、空で） | 交通整理が数えた累計の距離の差。前に見たときに積んでいたかで分ける |
| AGV の予約待ち（空で、積んだまま） | 行き先があるのに、パネルが空かずに止まっていた時間（受け渡しパネルの手前で待つのも、ここ） |
| 受け渡しパネルで待った（搬送元で積むまで、搬送先で積んだまま） | 受け渡しの許可を頼んでから、完了するまで（受け渡しの時間の 10秒も含む。いっぱいの装置の前で待った時間は「搬送先で積んだまま」に入る） |
| 上位の役の頼みが断られた | システムの答えが「断った」だった数 |
| コネクテッドだけ：先回りで寄せた、積む頼みが来て役目を終えた、頼みが来ずにやめた、そのほかのわけで終えた | 先回りの判断の知らせ（`HostPrepositionChanged`）から。「寄せた」は、もう寄せる先にいた AGV を、寄せ終えたものとして覚えた回も数える。「そのほか」は、見込みの時刻までに寄せられなかった、どかされた、など。寄せた AGV を搬送に譲って寄せ直すと、1つの加工で 2回以上になる |
| コネクテッドだけ：積まずに待たせた頼み、待たせた時間、待たせる期限で運んだ、流し終わりに待たせていた頼み | 頼みを待たせた・配車へ頼んだの知らせ（`HostTransportHeldBack`・`HostTransportReleased`）から |

#### 見本の現場で比べた結果（2026-12-16 に流したもの）

見本のシナリオ（`Scenarios/work-modes.json`）を流した結果の表と、読み取れること・読み取れないこと・流していて気づいたことは、[results-work-modes.md](results-work-modes.md) に分けました。

### テスト

テストは `tests/FlowHub.LayoutSimulator.Tests` にあります。

```powershell
dotnet test --project tests/FlowHub.LayoutSimulator.Tests
```

| テスト | 確かめること |
|---|---|
| `SimulationRunTests`、`SimulationDemandRunTests`、`SimulationWorkRunTests`、`SimulationRepeatTests` | 本物と同じシステムを、初期データの構成で早送りして流します（搬送が終わる、同じ結果になる、使わないステーション、失敗した案、装置が使う動き、ワークの動き）。ほかのテストより時間がかかるので、並べて流せるようにクラスを分け、同じ流しは `TwoAgvsRuns` で使い回します。 |
| `RunMetricsTests` | 数字の数え方。`Observation` を手で作って見せるだけで、システムなしに試します。AGV の使われ方の分け方も、ここです。 |
| `VirtualClockTests` | 仮の時刻（タイマーを呼ぶ順、繰り返し、待ち、戻せないこと）。 |
| `ReportFingerprintTests` | 比べるための文字（辞書の順や言語の設定で変わらない、どの数字が違っても変わる）。 |
| `ScenarioVariantTests` | 案に広げること、シナリオのファイルを読むこと、もとの構成を読むこと。一時フォルダにファイルを作ります。 |
| `DemandSettingsTests`、`WorkDemandSettingsTests`、`TimeSpreadTests` | 時間の決まり（平均 ± 幅）、指定の選び方、値の確かめ。 |
| `SlotChoiceTests` | 装置の動きが選ぶ、取り込む新品と、使い終えたものを戻すスロット。 |
| `AgvBridgeTests` | AGV の動きが出すすべての種類の通知を、交通整理の窓口の形にできること（通知の種類を足して、写しを直し忘れたら落ちる）。 |
| `ReportTextTests`、`ComparisonReportTests` | コンソールの文、Markdown、CSV の形。 |
| `ArgumentsTests`、`ErrorWatchTests` | 引数の読み方、エラーのログの見張り。 |
| `GrowthTests` | 長時間の負荷試験（測る間隔、増え続けているかの見立て、報告、作った現場を短く流す通し）。 |
| `StallWatchTests` | 負荷試験で、現場が固まったかの見張り（届いたら数え直す、残っていない時間は数えない、動かせなくなった AGV を覚える）。 |
| `HostRoleTests` | 上位の役の決まり（入庫と加工の終わりで頼む、反応の遅れ、賢い上位は空くまで待つ、素朴な上位は見ずに順番に回す）。 |
| `WorkFloorTests` | モードを比べるときの装置とローダーの動き（入庫、加工の終わりの知らせ、いっぱいの装置は降ろす受け渡しを始めない、加工の時間は種・ワーク・工程で決まる）。知らせる先を記録して、システムなしに試します。 |
| `ModeMetricsTests`、`ModeComparisonTests` | モードを比べる数字の数え方と、比べる表の形（差の割合、コネクテッドだけの項目、Markdown、CSV）。 |
| `ModeRunTests`、`WorkModesScenarioTests` | 見本の現場を、スタンダードとコネクテッドで、短い時間ぶん流す通し（ワークが最後まで流れる、比べる表が出る、素朴な上位のコネクテッドは積まずに待たせる、同じ種なら同じ結果）。見本のシナリオが読めること。 |
| `WorkHostLinkRunTests` | **上位と連携するモード（ワークのスタンダードとコネクテッド）を、AGV を実際に走らせて通す確かめ** です（この道具の仕組みを借りた、システムの通しのテスト。下の「上位と連携するモードの通しのテスト」）。 |
| `WorkCellRunTests` | **インテグレーテッドで上位とつなぐ流れ（セルとしての窓口）を、AGV を実際に走らせて通す確かめ** です（同じ仕組み。下の「上位と連携するモードの通しのテスト」）。 |
| `ConsumableHostLinkRunTests` | **消耗品のスタンダード（入れ物を1つずつの ID で運ぶ）を、AGV を実際に走らせて通す確かめ** です（同じ仕組み。下の「上位と連携するモードの通しのテスト」）。 |

#### 上位と連携するモードの通しのテスト

組み立てのテスト（`tests/FlowHub.Api.Tests` の `FlowHubSystemWork…Tests`）は、AGV を走らせずに、配車の知らせ（積む許可、降ろす許可、完了）を直に流します。走行・パネルの予約・受け渡しを通した確かめは、`WorkHostLinkRunTests`（スタンダードとコネクテッド）と `WorkCellRunTests`（インテグレーテッドで上位とつなぐ。2026-12-15）に置いています。AGV を走らせる仕組み（`VirtualClock`、`SimulatedAgv`、`AgvBridge`）が、このプロジェクトにあるためです。

- **現場と流し方** は `WorkHostLinkSite` にあります。一時フォルダの SQLite に小さな現場（通路 P1〜P4、ローダー 3台、装置 1台、待機パネル 1枚）を入れ、設定の `HostLink:WorkMode` と `Simulator:UseHost`（仮の上位）で、本物と同じシステムを、仮の時刻で起動します。
  - インテグレーテッドで上位とつなぐ現場は、`WorkHostLinkSite.StartCellAsync` で起動します（設定の `HostLink:WorkHost=Linked` と仮の上位。運転はスタート）。ローダー LD0003 の代わりに、装置 AB0001 をパネル L3 に置き、レシピ R1（AA0001 → AB0001）とサイズを登録して、入庫の指定をするもとを「上位」にします。入庫は、テストが知らせます（`EnterAsync`。仮のローダーは、間隔ごとの入庫を出しません）。上位の指定と操作は、仮の上位のセルとしての口（`HostSimulator.DesignateAsync` など）から出します。
- **実時間では待ちません。** 条件が成り立つまで（`RunUntilAsync`）か、決めた長さだけ（`RunForAsync`）、次に何かが起きる時刻（AGV が動作を終える、タイマーの期限）まで、仮の時刻を飛ばします。進めてよい仮の時間には、上限を付けています（過ぎたら、今の様子とログを添えて失敗にします）。
- 上位への報告は、裏のスレッドが送り、送ったあとの後始末（イベントを届ける）もそのスレッドがします。仮の時刻だけが先へ飛ばないよう、目印のイベントを公開して「ためたイベントを、すべて届け終えた」ことを確かめてから、時刻を進めます（`WorkHostLinkSite` の `EventDeliveryWatch`）。
- システムがエラーのログを出したら、そこで失敗にします（`ErrorWatch`）。
- ほかの処理がイベントを届けている途中で重くなった形は、目印のイベントを届けている途中で待たせて作ります（`WorkHostLinkSite.HoldEventDeliveryAsync`。実時間には頼らない）。放すまで、そのあとに公開したイベントは届きません（2026-12-18）。

| テスト（`WorkHostLinkRunTests`） | 通すこと |
|---|---|
| スタンダード：運び終える | 仮の上位の頼み → AGV の割り当て → 搬送元（ローダー）へ走る → 積む → 搬送先（装置）へ走る → 降ろす → 完了。報告が「受けた → AGV を割り当てた → 積んだ → 降ろした → 終わった」と所在の変化の順に、連番どおりに届く。所在が、ローダー → AGV の中 → 装置の上と変わる |
| スタンダード：取りやめ | AGV が搬送元へ向かっている途中で上位が取りやめる → 「取りやめた」が届き、AGV は止まって空きに戻る（次の頼みを運び終える） |
| スタンダード：スタートの知らせが遅れたとき | イベントを届けるのが重くなっているあいだに、画面でスタートしてすぐ停止しても、全体の状態の報告が「スタート → 停止」の順に、1回ずつ届く（消耗品のスタンダードと、インテグレーテッドで上位とつなぐときも同じテストがある） |
| コネクテッド：待たせ方 | 装置が「受け入れできる」と知らせるまで、頼みを配車へ頼まず、AGV が動かない。知らせが来たら、走って運び終える |
| コネクテッド：先回り | 加工の実績が 3回たまった装置で、4回めの加工の見込みの時刻の前に、空の AGV が、受け渡しパネルの手前のパネルへ **走って着く**。上位の頼みが来たら、その AGV が積んで運ぶ |
| コネクテッド：どかされた AGV | 寄せた AGV が通り道をふさぎ、ほかの AGV の搬送のために待機パネルへどかされたら、先回りをやめて、寄せ直さない |
| コネクテッド：先回りで、もう受け渡しパネルにいる AGV | 降ろしたまま装置の受け渡しパネルに止まっている AGV は、4回めの加工の見込みの前になっても **動かず**（手前のパネルへ下がらない）、寄せ終えた先回りとして覚えられる。上位の積む頼みが来たら、入り直さずに、そのまま積んで運ぶ（積むまで、1 mm も走らない） |

| テスト（`WorkCellRunTests`） | 通すこと |
|---|---|
| 上位の指定から、取り出されるまで | 入庫したのに指定がないワークは、報告して待つ（AGV は動かない）。仮の上位が指定すると、このシステムが運ぶ先を決めて、ローダー → 装置 AA0001 → 装置 AB0001 → ローダーと運び、取り出される。入庫した、指定を受けた、工程の進み具合（始まった・終わった）、セルの中の搬送の様子、所在の変化、出庫できる、取り出されたが、起きた順に、連番どおりに届く |
| 入庫の前の指定 | まだ入庫していない ID への指定は、覚えるだけ（物は動かない）。入庫したら当たって、AGV が運び始める |
| 上位との通信が切れているあいだの画面からの指定 | 上位が指定する現場で、通信が切れているあいだだけ、画面で指定できて、運ぶ。つながったら、ためた報告（画面で指定したことも）が順に届き、画面からは、また指定できなくなる |
| 運転のスタートと停止 | 人が画面で止めたら、上位は指定できるがスタートできず、AGV は動かない。人がスタートすると運び始める。上位が止めたものは、上位からスタートでき、運びかけのワークを続きから運ぶ。全体の状態の報告が、起きた順に届く |

消耗品のスタンダード（2026-12-16。`ConsumableHostLinkRunTests`）は、`WorkHostLinkSite.StartConsumableAsync` で起動します（設定の `HostLink:ConsumableMode=Standard` と仮の上位。ワークはインテグレーテッド。マップはワークの現場と同じで、ローダーとワークの設定は入れず、ステーション ST0001 をパネル L に、プレートの置き場所を 2つ持つ装置 AA0001 をパネル D に置き、加工の種類、プレートの種類 BLADE、ダイシングブレードの種類、プレートを運ぶキャリアを登録する）。入れ物の頼みは、仮の上位の消耗品の口（`HostSimulator.RequestContainerTransportAsync` など）から出します。仮のステーションと仮の装置は、許可に添えた入れ物の ID で完了を知らせます（`FlowHubSystem.ReportContainerAs` で、取り違えさせられる）。

| テスト（`ConsumableHostLinkRunTests`） | 通すこと |
|---|---|
| ステーションから装置へ運び終える | 仮の上位の頼み（知らない入れ物の ID と、搬送元のステーション）→ 記録を作る → AGV がステーションへ走って積む → 装置へ走って降ろす → 完了。報告が「所在の変化（外 → ステーション）→ 受けた → AGV を割り当てた → 積んだ → 所在の変化（→ AGV）→ 降ろした → 所在の変化（→ 装置）→ 終わった」の順に、連番どおりに届く |
| 入れ物の ID の取り違え | ステーションが、積んだ入れ物の ID を取り違えて知らせると、約束した入れ物を所在不明にし、照合の結果と所在の変化を報告し、画面のメッセージで知らせる。装置へ降ろす許可は出さず（警報 `transferNotGranted`）、搬送は止まったまま |
| ステーションへ向かう途中の取りやめ | AGV が通路の途中まで来たところで上位が取りやめる → 「取りやめた」が届き、AGV は止まって空きに戻る。入れ物はステーションのまま |

ふだんの `dotnet test` に入っています。これだけを流すときは、次のとおりです。

```powershell
dotnet test --project tests/FlowHub.LayoutSimulator.Tests --filter-class "*WorkHostLinkRunTests"
dotnet test --project tests/FlowHub.LayoutSimulator.Tests --filter-class "*WorkCellRunTests"
dotnet test --project tests/FlowHub.LayoutSimulator.Tests --filter-class "*ConsumableHostLinkRunTests"
```
