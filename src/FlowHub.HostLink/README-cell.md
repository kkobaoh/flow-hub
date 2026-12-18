# 上位との連携：セルとしての窓口（インテグレーテッドで上位とつなぐ）

[FlowHub.HostLink の README](README.md) から分けたファイルです（2026-12-16）。コンテキスト全体の説明、DB のテーブル、設定、テストは README にあります。

ワークのモードがインテグレーテッドで、上位とつなぐ設定（`HostLink:WorkHost=Linked`）のときに、組み立てが、搬送の頼みの窓口（`HostWorkLinkService`）の代わりに組み込む窓口（`HostCellLinkService`。`IHostCellLink`）です（2026-12-15。M7）。このシステムを製造セル（1台の大きな装置）に見立てます。仕様は docs/domain/host-link.md「インテグレーテッドで上位と通信する（1台の装置として）」、通信の形は [docs/host-protocol.md](../../docs/host-protocol.md) の「セルとしての窓口」です。

- セルの中（何をどこへ運ぶか、加工のリクエスト）は、ワークの管理とワークの搬送計画が、今までどおり回します。**この窓口は、搬送を頼まず、装置に指示を出しません。** 指定・優先度の変更・取り消しは、ワークの記録の窓口（`IWorkLedger`）を呼びます。ワークの管理と配車は、モードも上位も知りません。
- 報告の仕組み（報告の帳面 `HostReportBook`、ポート `IHostReportSink`、連番、送り直し、確かめ、切れたかの判断）は、搬送の頼みの窓口と同じものを使います。
- 搬送の頼みの窓口とは、どちらか片方だけを組み込みます（購読の登録も、`HostLinkSubscriptions` か `HostCellSubscriptions` のどちらか）。コネクテッドの部品（知らせの覚え、待たせる、先回り、時間の実績）は、使いません。

## システム構成（セルとしての窓口）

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

## ユースケース（セルとしての窓口）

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

- **入庫の指定**（判断は `HostDesignationRules.Decide`）：確かめる順は、同じコマンド ID の覚え（同じ中身なら前の答え、違えば `CommandIdReused`）、入庫の指定をするもと（「画面」なら `DesignatedOnScreen`）、レシピがあるか（`RecipeNotFound`）、サイズがあるか（`SizeNotFound`）、もう指定してあるか（指定の済んだワーク。`AlreadyDesignated`）、仮の ID のワークか（`TemporaryWorkId`。2026-12-16）、入庫を待って覚えた指定のあるワークか（まだ入庫していない ID のとき。`AlreadyDesignated`）です。入庫しているワークには、ワークの記録の「上位システムの側からの指定」の口（`IWorkLedger.DesignateAsUpstreamAsync`）で当てます（形と入庫のもとの確かめは、ワークの記録がします。断ったわけは `HostDesignationRules.RefusalOf` で通信の言葉にする）。まだ入庫していない ID なら、覚えます（答えは `HostDesignationState.AwaitingEntry`）。断った指定は、覚えません。
- **仮の ID を直したとき**（`OnWorkTemporaryIdReplacedAsync`。ワークの管理の `WorkTemporaryIdReplaced` を購読。2026-12-16）：「ID を直した」（`HostWorkRenamedReport`）を報告し、入庫の前に覚えた直したあとの ID の指定があれば、入庫したときと同じ口（`ApplyRememberedAsync`）で当てます（当てたら `HostWorkDesignatedReport`、当てられなければ `HostDesignationRefusedReport`。覚えた指定は使い終わり）。
- **入庫したとき**（`OnWorkEnteredAsync`）：覚えた指定があれば当て、「入庫した（指定済み）」と「指定を受けた」を報告します。当てられなければ、「入庫した（指定を待っている）」と「指定を断った」（`HostDesignationRefusedReport`）を報告して、覚えた指定を使い終わりにします（`HostDesignationStatus.RefusedAtEntry`）。覚えた指定がなければ、「入庫した（指定を待っている）」だけです。仮の ID を付けたワークは、仮の ID で報告し、覚えた指定は当てません。
- **指定の取り消し**（判断は `HostDesignationRules.DecideCancel`）：入庫の指定をするもとが「画面」の現場では断ります。入庫を待って覚えた指定があれば捨て（`HostDesignationStatus.Canceled`）、なければ、ワークの記録に取り消しを頼みます（`IWorkLedger.WithdrawDesignationAsync`。もう運び始めていたら `AlreadyMoving`）。
- **運転のスタートと停止**（判断は `HostOperationRules`）：だれが止めたか（`HostOperationHold`：`Running`・`StoppedByPerson`・`StoppedByHost`）を、メモリーにだけ持ちます（起動のときは、人が止めたもの）。上位からのスタートは、人が止めたものなら断ります（`HostStartResult.StoppedByPerson`）。上位が止めたあとに人が画面で停止を押したら、人が止めたものにします。スタートから停止に変わったときだけ、全体の状態として報告します。スタートの知らせ（配車のイベント）が届く前に停止になったら、先に「スタート → 停止」と報告し、遅れて届いた知らせでは重ねません（覚えは、スタンダードの窓口と同じ Domain の `HostOperationReportOrder`。README.md）。
- **画面からの指定**（判断は Contracts の `HostScreenDesignationRules.Decide`。組み立ても、上位とつながないときの判断に使うので、公開しています）：結果は `HostScreenDesignation`（画面で指定する `OnScreen`、上位が指定する `ByHost`、上位の代わりに画面で指定できる `StandingIn`）。上位の代わりに指定するときは、ワークの記録の「上位システムの側からの指定」の口を使います。指定できたら、「指定を受けた（画面で）」と報告します（切れているあいだは、帳面にたまります）。
- **報告にする決まり**（`HostCellReports.OfMove`）：ワークの所在（装置の上の加工の段階も）が変わったら、搬送の様子（積んだ、降ろした）、所在の変化、工程の進み具合（始まった、終わった）か出庫できる、警報（要確認、所在不明）の順に報告にします。搬送の終わり（終わった、中断した、取りやめた）は、積んだと報告した搬送だけを、同じ搬送の番号とワークの ID で報告します（積む前に終わった搬送は、報告しません）。同じイベント（同じ `EventId`）がもう一度届いても、報告を重ねません。
- 判断のわけは、イベント（`HostCellDecided`。種類は `HostCellDecisionKind`）に添え、組み立てがログに残します。

## ドメインモデル（セルとしての窓口）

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
        Decide(source, connection) OnScreen・ByHost・StandingIn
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

## オブジェクト（セルとしての窓口）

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
