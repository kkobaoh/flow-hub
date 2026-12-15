# 構成を比べるシミュレーション（FlowHub.LayoutSimulator）

マップの作り、AGV の台数、ステーションの台数を変えた案を、早送りで流して、数字で比べる開発の道具です（コンテキストではありません）。本物と同じシステム（FlowHub.Api の組み立て）を、1つのプロセスの中で、仮の時刻で動かします。AGV の動き、装置が消耗品を使う動き、ワークの入庫と指定をつなぎ、案ごとの数字を、コンソールと報告のファイルに出します。2026-12-09 時点のコードから描いています。

- プロジェクト：`FlowHub.LayoutSimulator`（`tools/`。実行できる形）
- DB：流すたびに、一時フォルダに SQLite のファイルを作って、終わったら消します。
- 参照するのは、組み立て（`FlowHub.Api`）と、AGV のシミュレーター（[FlowHub.AgvSimulator](../FlowHub.AgvSimulator/README.md)）です。
- 使い方（引数、終わりの値、シナリオと案の項目、ワークの動き、数字の数え方）は、[docs/development.md](../../docs/development.md) の「構成を比べるシミュレーション（tools/FlowHub.LayoutSimulator）」の節にあります。

## システム構成

```mermaid
flowchart LR
    Dev["開発者"]
    ScenarioFile["シナリオのファイル（JSON）"]
    BaseFile["もとの構成のファイル<br/>（初期データと同じ形）"]

    subgraph tool["FlowHub.LayoutSimulator"]
        Program["LayoutSimulatorProgram<br/>（入り口。案を順に流す）"]
        Arguments["Arguments<br/>（引数）"]
        Scenario["Scenario ／ ScenarioVariant<br/>（読む、確かめる、案に広げる）"]
        Base["BaseConfiguration<br/>（ステーションと充電ピンのパネルを読む、<br/>使わないステーションを外す）"]
        Run["SimulationRun<br/>（1つの案を早送りで流す）"]
        Clock["VirtualClock<br/>（仮の時刻。TimeProvider）"]
        Bridge["AgvBridge<br/>（AGV の動きを、交通整理の窓口につなぐ）"]
        Demand["DeviceDemand<br/>（装置が消耗品を使う動き）"]
        Works["WorkDemand<br/>（ワークの入庫と指定）"]
        Metrics["RunMetrics<br/>（数字を集める）"]
        Watch["ErrorWatch<br/>（エラーのログを見張る）"]
        Report["ReportText ／ ComparisonReport<br/>（文、Markdown、CSV にする）"]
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
```

- システムには、仮の時刻（`VirtualClock`）を `TimeProvider` として渡します。システムの中のタイマーと待ちは、時刻を進めたときにだけ動きます。
- AGV は HTTP を通しません。`AgvBridge` が、交通整理の AGV の窓口（`AgvLink`）からコマンドを取り出して `SimulatedAgv` に渡し、出た通知を窓口へ知らせます。
- 装置・ステーション・上位システムと、ワークの装置とローダーは、システムの中の仮の相手（`FlowHub.Simulator`、`WorkEquipmentSimulator`）が受け持ちます。この道具が足すのは、装置が消耗品を使う動きと、ワークの入庫と指定（人の代わり）です。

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
    end

    Dev --> U1
    Dev --> U9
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
        ScenarioVariant の並び Variants
        StationChoice Stations
        Load（ファイル）
        Expand（案に広げる）
        Validate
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

    Scenario "1" *-- "*" ScenarioVariant
    Scenario "1" *-- "*" AgvPlacement
    Scenario --> StationChoice
    Scenario --> DemandSettings
    Scenario --> WorkDemandSettings
    WorkDemandSettings --> TimeSpread
    SimulationRun ..> Scenario : 流す
    SimulationRun --> VirtualClock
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

- `Scenario` は、ファイルに書く形と、案に広げたあとの「流す1回ぶん」の、両方に使います。使うステーション（`Stations`）は、案に広げたときに決まり、ファイルには書きません。
- `Observation` は、システムの今の様子を、数えるための形に写したものです。`RunMetrics` は、システムの型を直接は読まず、`Observation` とイベントの知らせだけで数えます。
- AGV の使われ方（`AgvActivity`）は、`AgvActivities.Of` が、止まっているわけを先に見て分けます。

## オブジェクト

見本のシナリオ（`Scenarios/sample.json`）を、案「AGV 1台」に広げて流し、終えた瞬間です（結果の値は例）。

```mermaid
classDiagram
    direction LR

    class file["sample.json : Scenario"] {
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

## くわしい説明

### 主なクラスの責務

| クラス | 責務 |
|---|---|
| `LayoutSimulatorProgram` | 入り口。引数を読み、すべてのシナリオを読んで案に広げてから、順に流します。要約をコンソールに出し、報告のファイルを書き、終わりの値を決めます。 |
| `Arguments` | 引数（`--verbose`、`--out`、シナリオのファイル）。 |
| `Scenario`、`ScenarioVariant` | シナリオを読み（`Load`）、確かめ（`Validate`）、案ごとの「流す1回ぶん」に広げます（`Expand`）。 |
| `BaseConfiguration` | もとの構成のファイルから、ステーションと、充電ピンのあるパネルを読みます。使わないステーションを外した構成も作ります。 |
| `DemandSettings` | 消耗品1個を使い終わるまでの時間の決まり（平均 ± 幅。装置と品種ごとの決まり）。決め方と確かめ方は `TimeSpread` を使います。 |
| `WorkDemandSettings`、`TimeSpread` | ワークの動きの決まり（入庫の間隔、指定するもの、加工と取り出しの時間）。「平均 ± 幅」の決め方（`Sample`）と確かめ方（`IsValid`）は、需要もワークも `TimeSpread` の1か所です。 |
| `SimulationRun` | 1つの案を流します。システムを組み立て、AGV を置き、時刻を飛ばして落ち着くまで回すのを繰り返し、結果（`RunSummary` か `RunFailed`）を返します。システムの今の様子を `Observation` に写すのも、ここです。 |
| `VirtualClock` | 仮の時刻。自分では進まず、`AdvanceTo` で進めたぶんだけ進みます。タイマーは、期限の順に（同じ期限なら、期限を決めた順に）、進めた側のスレッドで呼びます。 |
| `AgvBridge` | 1台の AGV の動き（`SimulatedAgv`）を、交通整理の窓口（`AgvLink`）につなぎます。コマンドと通知の形を、両方の型の間で写します。 |
| `DeviceDemand` | スロットのある装置が、消耗品を使う動き。新品を取り込み、使う時間がたったら戻して、廃棄リクエストを出します。どの新品を取り込むか、どのスロットへ戻すかは、副作用のない `SlotChoice` が選びます。 |
| `WorkDemand` | ワークの入庫と指定。ローダーごとに、入庫の間隔がたって、置ける数に空きがあれば、入庫してすぐ指定します。 |
| `RunMetrics`、`RunReport` | 数字を集めます。見た様子が、次に見るまで続いたものとして時間を足し、ならしの時間のあとだけを数えます。 |
| `ErrorWatch`、`WatchingLoggerFactory` | システムが出したエラーのログを見張ります。出たら、その案を流すのをやめます。 |
| `ReportText`、`ComparisonReport` | 数えた結果を、コンソールの文、Markdown、CSV にします。 |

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

### テスト

テストは `tests/FlowHub.LayoutSimulator.Tests` にあります。

```powershell
dotnet test --project tests/FlowHub.LayoutSimulator.Tests
```

| テスト | 確かめること |
|---|---|
| `SimulationRunTests` | 本物と同じシステムを、初期データの構成で早送りして流します（搬送が終わる、同じ結果になる、需要とワークの動き、使わないステーション、失敗した案）。ほかのテストより時間がかかります。 |
| `RunMetricsTests` | 数字の数え方。`Observation` を手で作って見せるだけで、システムなしに試します。AGV の使われ方の分け方も、ここです。 |
| `VirtualClockTests` | 仮の時刻（タイマーを呼ぶ順、繰り返し、待ち、戻せないこと）。 |
| `ScenarioVariantTests` | 案に広げること、シナリオのファイルを読むこと、もとの構成を読むこと。一時フォルダにファイルを作ります。 |
| `DemandSettingsTests`、`WorkDemandSettingsTests`、`TimeSpreadTests` | 時間の決まり（平均 ± 幅）、指定の選び方、値の確かめ。 |
| `SlotChoiceTests` | 装置の動きが選ぶ、取り込む新品と、使い終えたものを戻すスロット。 |
| `AgvBridgeTests` | AGV の動きが出すすべての種類の通知を、交通整理の窓口の形にできること（通知の種類を足して、写しを直し忘れたら落ちる）。 |
| `ReportTextTests`、`ComparisonReportTests` | コンソールの文、Markdown、CSV の形。 |
| `ArgumentsTests`、`ErrorWatchTests` | 引数の読み方、エラーのログの見張り。 |
| `WorkHostLinkRunTests` | **上位と連携するモード（ワークのスタンダードとコネクテッド）を、AGV を実際に走らせて通す確かめ** です（この道具の仕組みを借りた、システムの通しのテスト。下の「上位と連携するモードの通しのテスト」）。 |
| `WorkCellRunTests` | **インテグレーテッドで上位とつなぐ流れ（セルとしての窓口）を、AGV を実際に走らせて通す確かめ** です（同じ仕組み。下の「上位と連携するモードの通しのテスト」）。 |

#### 上位と連携するモードの通しのテスト

組み立てのテスト（`tests/FlowHub.Api.Tests` の `FlowHubSystemWork…Tests`）は、AGV を走らせずに、配車の知らせ（積む許可、降ろす許可、完了）を直に流します。走行・パネルの予約・受け渡しを通した確かめは、`WorkHostLinkRunTests`（スタンダードとコネクテッド）と `WorkCellRunTests`（インテグレーテッドで上位とつなぐ。2026-12-15）に置いています。AGV を走らせる仕組み（`VirtualClock`、`SimulatedAgv`、`AgvBridge`）が、このプロジェクトにあるためです。

- **現場と流し方** は `WorkHostLinkSite` にあります。一時フォルダの SQLite に小さな現場（通路 P1〜P4、ローダー 3台、装置 1台、待機パネル 1枚）を入れ、設定の `HostLink:WorkMode` と `Simulator:UseHost`（仮の上位）で、本物と同じシステムを、仮の時刻で起動します。
  - インテグレーテッドで上位とつなぐ現場は、`WorkHostLinkSite.StartCellAsync` で起動します（設定の `HostLink:WorkHost=Linked` と仮の上位。運転はスタート）。ローダー LD0003 の代わりに、装置 AB0001 をパネル L3 に置き、レシピ R1（AA0001 → AB0001）とサイズを登録して、入庫の指定をするもとを「上位」にします。入庫は、テストが知らせます（`EnterAsync`。仮のローダーは、間隔ごとの入庫を出しません）。上位の指定と操作は、仮の上位のセルとしての口（`HostSimulator.DesignateAsync` など）から出します。
- **実時間では待ちません。** 条件が成り立つまで（`RunUntilAsync`）か、決めた長さだけ（`RunForAsync`）、次に何かが起きる時刻（AGV が動作を終える、タイマーの期限）まで、仮の時刻を飛ばします。進めてよい仮の時間には、上限を付けています（過ぎたら、今の様子とログを添えて失敗にします）。
- 上位への報告は、裏のスレッドが送り、送ったあとの後始末（イベントを届ける）もそのスレッドがします。仮の時刻だけが先へ飛ばないよう、目印のイベントを公開して「ためたイベントを、すべて届け終えた」ことを確かめてから、時刻を進めます（`WorkHostLinkSite` の `EventDeliveryWatch`）。
- システムがエラーのログを出したら、そこで失敗にします（`ErrorWatch`）。

| テスト（`WorkHostLinkRunTests`） | 通すこと |
|---|---|
| スタンダード：運び終える | 仮の上位の頼み → AGV の割り当て → 搬送元（ローダー）へ走る → 積む → 搬送先（装置）へ走る → 降ろす → 完了。報告が「受けた → AGV を割り当てた → 積んだ → 降ろした → 終わった」と所在の変化の順に、連番どおりに届く。所在が、ローダー → AGV の中 → 装置の上と変わる |
| スタンダード：取りやめ | AGV が搬送元へ向かっている途中で上位が取りやめる → 「取りやめた」が届き、AGV は止まって空きに戻る（次の頼みを運び終える） |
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

ふだんの `dotnet test` に入っています。これだけを流すときは、次のとおりです。

```powershell
dotnet test --project tests/FlowHub.LayoutSimulator.Tests --filter-class "*WorkHostLinkRunTests"
dotnet test --project tests/FlowHub.LayoutSimulator.Tests --filter-class "*WorkCellRunTests"
```
