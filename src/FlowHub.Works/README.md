# ワークの管理（FlowHub.Works）

ワークの設定（サイズ、フレームの種類、装置のワークの設定、ローダー、レシピ、ワークを運ぶキャリアの種類、入庫の指定をだれがするか）と、ワークの記録（入庫、指定、優先度、仮の ID、所在の移り変わりと手直し、取り除いた）を受け持ちます。装置とローダーの知らせ（受け入れできる、加工が終わった、取り出された）を覚え、知らせの予約を持ち、ワークの受け渡し（許可を出す、完了で所在を変える）と、加工のリクエストも行います。どのワークをどこへ運ぶかを選ぶのは、ワークの搬送計画（[FlowHub.WorkPlanning](../FlowHub.WorkPlanning/README.md)）です。2026-12-10 時点のコードから描いています。

- プロジェクト：本体 `FlowHub.Works`、公開の型 `FlowHub.Works.Contracts`
- DB：スキーマ `works`（テーブルは、下の「DB のテーブル」）
- 仕様：[docs/domain/works.md](../../docs/domain/works.md) の「ワーク搬送」（ワークの種類とサイズ、ローダーと入出庫、ワークを運ぶキャリア、レシピ、装置とのやり取り（ワーク））
- 未決事項：[docs/open-issues.md](../../docs/open-issues.md) の「ワーク搬送」（フレームの種類が増えたとき、置き場の使い方、装置との通信の形。上位システムがレシピを指定するやり取りの形は、2026-12-15 に決まりました：docs/domain/host-link.md「インテグレーテッドで上位と通信する（1台の装置として）」）
- 全体の中での位置（コンテキストの間の依存）：[docs/diagrams/README.md](../../docs/diagrams/README.md) と、リポジトリ直下の AGENTS.md

## システム構成

```mermaid
flowchart LR
    Api["FlowHub.Api<br/>（窓口 WorkEndpoints・WorkSettingsEndpoints、<br/>画面へ送る ConfigurationSnapshot・WorksSnapshot、<br/>購読者が知らせを文にする、<br/>装置とローダーの仮の相手 WorkEquipmentSimulator）"]
    Planning["FlowHub.WorkPlanning<br/>（運ぶ先と運ぶワークを選ぶ。<br/>知らせを予約してから搬送を頼む）"]
    HostLink["FlowHub.HostLink<br/>（上位との連携。セルとしての窓口が、<br/>上位システムの側からの指定、指定の取り消し、<br/>優先度の変更を頼む）"]

    subgraph works["FlowHub.Works"]
        Contracts["FlowHub.Works.Contracts<br/>IWorkSettings、IWorkTransfers、<br/>IWorkLedger（役割ごとの5つの口をまとめたもの）、<br/>IWorkProcessingGateway（ポート）、<br/>WorkTransferContents・WorkTransferred（受け渡しの中身）、<br/>設定・レシピ・ワークの記録の型、イベント"]
        Service["Application<br/>WorkSettingsService（設定、ローダー、レシピ）、<br/>WorkLedger（ワークの記録の窓口。ロックと後始末）、<br/>WorkTransferService（受け渡し、加工のリクエスト）、<br/>WorksSubscriptions"]
        Domain["Domain<br/>RecipeRules、<br/>WorkEntries・WorkDesignations・WorkCorrections・<br/>WorkSignals・WorkMovements（ワークの記録の判断）、<br/>WorkLedgerSnapshot・LedgerDecision（記録と、決めたこと）、<br/>AcceptorKind（受け入れる相手の種類ごとの扱い）"]
        Repo["Infrastructure<br/>DbWorkSettingsRepository、DbWorkLedgerRepository、<br/>WorksDatabase（入り口）"]
        Entry["直下<br/>InMemoryWorks（DB を使わない窓口を作る）、<br/>WorkTransfers（受け渡しの窓口を作る）"]
    end

    Equipment["FlowHub.Equipment.Contracts<br/>（IEquipmentRegistry：装置とローダーの登録、<br/>使っている相手、同じ種類の組。<br/>ITransferDesk：受け渡しの許可を送る）"]
    Dispatching["FlowHub.Dispatching.Contracts<br/>（IDispatchingService：受け渡しの完了を伝える。<br/>TransportId、CarrierTypeId）"]
    Map["FlowHub.Map.Contracts<br/>（PanelId）"]
    BB["FlowHub.BuildingBlocks"]
    DB[("スキーマ works")]

    Api -->|"IWorkSettings、IWorkLedger、IWorkTransfers"| Contracts
    Api -->|"WorksDatabase.OpenAsync、OpenLedgerAsync、<br/>WorkTransfers.Create"| Entry
    Api -.実装（仮の相手）.-> Contracts
    Planning -->|"IWorkRecords、IWorkReservations、<br/>IWorkSettings"| Contracts
    HostLink -->|"IWorkRecords、IWorkDesignationDesk、<br/>IWorkRecordDesk、IWorkSettings"| Contracts
    Contracts -.イベント（所在が変わった、ワークを外した、<br/>許可を出さなかった・送れなかった など）.-> HostLink
    Service -.実装.-> Contracts
    Entry --> Service
    Entry --> Repo
    Service --> Domain
    Service --> Equipment
    Service --> Dispatching
    Service --> Map
    Service --> BB
    Service --> Repo --> DB
    Repo --> Domain
    Dispatching -.イベント（許可がほしい、取りやめた）.-> Service
    Equipment -.イベント（受け渡しの完了）.-> Service
    Contracts -.イベント（待っているワークか知らせが変わった、<br/>ワークを外した）.-> Planning
    Contracts -.イベント（仮の ID、所在不明、食い違い、<br/>許可を出さなかった、加工のリクエストの失敗 など）.-> Api
```

- 使うのは、組み立て（FlowHub.Api）と、ワークの搬送計画（FlowHub.WorkPlanning）、上位との連携（[FlowHub.HostLink](../FlowHub.HostLink/README.md)。上位と連携するモードの搬送の頼みの窓口と、インテグレーテッドで上位とつなぐときのセルとしての窓口）です。ほかのコンテキストは、Contracts だけを見ます。
- **ワークの管理は、モードも上位も知りません。** 上位システムの側からの指定の口（`IWorkDesignationDesk.DesignateAsUpstreamAsync`）と、指定の取り消しの口（`WithdrawDesignationAsync`）は、「どちらの側からの指定か」だけを受け取ります。だれの代わりに指定するか（上位の指定か、上位とつながっていないあいだの画面か）を決めるのは、呼ぶ側（上位との連携と、組み立て）です（2026-12-15）。
- 装置とローダーとの通信の形は未定なので、今は組み立ての仮の相手（`WorkEquipmentSimulator`）が、`IWorkSignals` の「入庫した」「受け入れできる」「加工が終わった」「取り出された」を呼び、`IWorkProcessingGateway` を実装しています。
- ワークの設定を持つ装置は、装置の登録（Equipment）で「使っている相手」（`works`）になり、消せなくなります。使っている相手と、レシピで同じ工程に並んだ装置の組（同じ種類でなければならない組）は DB に残らないので、起動のたびに付け直します。装置やローダーが登録になければ、起動を止めます。
- ローダーは、先に Equipment の登録へ書き、ワークの設定を保存できなければ登録を取り消します。取り消せなければ、`LoaderRegistrationDiverged` で知らせます。
- **上位の頼みで運ぶ搬送**（ワークの搬送が上位と連携しているとき＝モードがスタンダードかコネクテッドのとき。[FlowHub.HostLink](../FlowHub.HostLink/README.md)）の受け渡しも、`WorkTransferService` が行います。組み立てが、上位の頼みの搬送の要求元を `HostDirectedTransports` で渡します（`WorkTransfers.Create` の、それを受け取るほう）。その要求元の搬送では、装置で降ろしたあとの加工のリクエストを出さず、装置の上のワークは、加工中でも積ませます（加工の段階を知らないため。要確認のワークは積ませません）。渡さなければ、今までどおり、ワークの管理の要求元（`works`）の搬送だけを扱います。
- ワークの所在が変わったら、どの入り口から変えても、`WorkLocationChanged`（前の所在と今の所在）を出します（`WorkLedger` の、記録を変えるただ1つの包みで、変える前と後を比べて拾う。上位への報告のもと）。
- 受け渡しの許可は、Equipment の受け渡しの窓口（`ITransferDesk`）から送ります。完了は、Equipment のイベント（`TransferReported`）で届きます。受け渡しの相手の参照（`device:…`、`loader:…`）の読み方は、Equipment の `TransferPartnerReference` にだけあります。

## ユースケース

```mermaid
flowchart LR
    Admin["構成を編集する人（画面）"]
    Operator["ワークを扱う人（画面）"]
    LoaderA["ローダー（知らせ。今は仮の相手）"]
    DeviceA["装置（知らせ。今は仮の相手）"]
    PlanningA["ワークの搬送計画"]
    DispatchA["配車・受け渡す相手（イベント）"]
    ApiA["組み立ての購読者"]
    UpstreamA["上位システムの側<br/>（上位との連携のセルとしての窓口。<br/>上位とつながっていないあいだは、組み立て）"]

    subgraph works["FlowHub.Works"]
        U1(["サイズ・フレームの種類を登録する"])
        U2(["装置のワークの設定を決める<br/>（受け取る形、出す形、持てる数）"])
        U3(["ローダーを加える・変える・消す<br/>（入庫する形、出庫する形、置ける数）"])
        U4(["レシピを加える・直す・消す"])
        U5(["レシピの合わないところを確かめる"])
        U6(["キャリアの種類と、<br/>入庫の指定をだれがするかを決める"])
        U7(["入庫したワークを記録する<br/>（読めない・同じ ID は仮の ID）"])
        U8(["レシピ・サイズ・優先度を指定する"])
        U9(["優先度を変える・仮の ID を直す・<br/>取り除いたワークを外す"])
        U10(["異常のワークの所在を直す"])
        U11(["受け入れできるの知らせを覚える<br/>（知らせ1回で1個）"])
        U12(["加工が終わったを受けて、<br/>工程を1つ進める"])
        U13(["取り出されたワークを外す"])
        U14(["知らせを予約する・予約を解く"])
        U15(["受け渡しの許可を出す<br/>（記録と合うときだけ）"])
        U16(["完了で所在を変えて、配車に伝える"])
        U17(["加工をリクエストする・出し直す"])
        U18(["取りやめで、受け渡しの途中の<br/>ワークを所在不明にする"])
        U19(["食い違いと異常を知らせる"])
        U20(["上位システムの側から、<br/>レシピ・サイズ・優先度を指定する<br/>（画面で指定する現場では断る）"])
        U21(["まだ運び始めていないワークの指定を取り消して、<br/>「指定を待っている」に戻す"])
    end

    Admin --> U1
    Admin --> U2
    Admin --> U3
    Admin --> U4
    Admin --> U6
    U4 -.include.-> U5
    LoaderA --> U7
    LoaderA --> U11
    LoaderA --> U13
    DeviceA --> U11
    DeviceA --> U12
    Operator --> U8
    Operator --> U9
    Operator --> U10
    Operator --> U17
    PlanningA --> U14
    DispatchA --> U15
    DispatchA --> U16
    DispatchA --> U18
    U16 -.include.-> U17
    U7 -.include.-> U19
    U3 -.extend.-> U19
    U11 -.extend.-> U19
    U15 -.extend.-> U19
    U16 -.extend.-> U19
    U17 -.extend.-> U19
    ApiA --> U19
    UpstreamA --> U20
    UpstreamA --> U21
    UpstreamA --> U9
```

- 画面の操作は、操作ごとのパーミッションで分けます（構成の画面のワークの設定、「ワーク」の画面の指定・優先度・手直し）。画面の中身は [docs/screens.md](../../docs/screens.md) です。
- **指定するのは、設定で決めた側だけ** です（ぶつからないように）。入庫の指定をするのが上位システムの現場（`DesignationSource.Upstream`）では、画面からの指定（`DesignateAsync`）を断ります（`DesignationResult.DesignatedByUpstream`）。画面で指定する現場（`DesignationSource.Screen`）では、上位システムの側からの指定（`DesignateAsUpstreamAsync`。2026-12-15 に追加）を断ります（`DesignationResult.DesignatedOnScreen`）。ほかの確かめ（レシピとサイズがあるか、もう指定してあるか、形が合うか、入庫のもと）は、どちらの口も同じです（判断は `WorkDesignations.Designate` の1つで、どちらの側かを引数 `by` で受ける）。
  - 上位システムの側からの指定の口を呼ぶのは、上位との連携のセルとしての窓口（上位の指定を当てるとき）と、上位の代わりに画面で指定するとき（上位とつながない設定、上位との通信が切れているあいだ）の組み立てです。仕様は docs/domain/host-link.md「インテグレーテッドで上位と通信する（1台の装置として）」。
- **指定の取り消し**（`WithdrawDesignationAsync`。2026-12-15 に追加。判断は `WorkDesignations.Withdraw`）：まだ運び始めていないワークの指定を取り消して、「指定を待っている」に戻します（待ち始めた時刻は、今。`WorkWaitingChanged` で知らせる）。結果は `DesignationWithdrawal`（取り消した `Withdrawn`、そのワークがない `WorkNotFound`、まだ指定を待っている `NotDesignated`、もう運び始めた `AlreadyMoving`）。
  - **「運び始めた」の境目は、運ぶ先の知らせを予約したとき**（搬送を頼むところ）です。取り消せるのは、ローダーの上にあって、終わった工程がなく、知らせの予約がないワークだけです。予約がある、AGV の中、装置の上、工程を終えた、所在不明は、`AlreadyMoving` で断ります。
- 直せる所在は、ローダーの上か、装置の上で加工中・加工が終わった、だけです。直せるワークは、異常のワーク（所在不明、AGV の中、装置の上で要確認）だけです。
- 許可を出さない・送れない、約束と違う ID、加工のリクエストの失敗は、どれも推測で直さず、知らせて人の確認を待ちます（基本の原則2・3・5）。

## ドメインモデル

```mermaid
classDiagram
    class WorkSettingsService {
        <<集約：ワークの設定>>
        サイズ・フレームの種類
        装置のワークの設定
        ローダーのワークの設定
        レシピ
        形ごとのキャリアの種類
        DesignationSource 指定するのはだれか
    }
    class DeviceWorkSetting {
        DeviceSerialNumber 装置
        WorkForm 受け取る形
        WorkForm 出す形
        int 持てる数
    }
    class LoaderWorkSetting {
        WorkForm 入庫する形
        WorkForm 出庫する形
        int 置ける数
    }
    class LoaderEntry {
        LoaderRegistration 登録（Equipment）
        LoaderSettingState 設定があるか
    }
    class WorkForm {
        <<enum>>
        Framed
        Bare
    }
    class WorkCarrier {
        <<WorkCarrierSet か WorkCarrierNotSet>>
    }
    class Recipe {
        RecipeId 名前
        RecipeStep[] 工程（運ぶ順）
    }
    class RecipeStepDevice {
        DeviceSerialNumber 装置
        DeviceDataName デバイスデータの名前
    }
    class RecipeRules {
        <<判断：レシピの合わないところ、同じ種類の組>>
    }
    class RecipeProblem {
        <<DeviceNotHandlingWorks・DeviceKindsDiffer・FormsDisconnected>>
        int 工程
    }
    class WorkLedger {
        <<窓口：ワークの記録。ロックと後始末>>
        ChangeAsync() 決めて、保存して、入れ替えて、知らせる
    }
    class WorkLedgerSnapshot {
        <<集約：ワークの記録（変えられないまとまり）>>
        最後に付けた仮の ID の通し番号
    }
    class LedgerDecision {
        結果
        WorkLedgerSnapshot 次の記録
        LedgerWrite[] 保存すること
        LedgerNotice[] 知らせること
    }
    class rules["判断の関数"] {
        <<判断：WorkEntries・WorkDesignations・WorkCorrections・WorkSignals・WorkMovements>>
    }
    class AcceptorKind {
        <<受け入れる相手の種類ごとの扱い：装置・ローダー>>
        Correlation
        Delivered() 降ろしたあとの所在
        CanLoad() 積めるか
        Partner() 受け渡しの相手
    }
    class WorkRecord {
        WorkNumber Number 変わらない内部の番号
        WorkId Id
        WorkIdOrigin 読んだ／仮の ID
        PreviousWorkIds 直す前の ID
        WorkForm 今の形
        WorkLocation 所在
        WorkEntrySource EntrySource 入庫のもと
        入庫した時刻・待ち始めた時刻
        WorkStage 進み具合
        NextAcceptors() 運ぶ先の候補
    }
    class WorkEntrySource {
        <<EnteredAtLoader（入庫したローダー）か ReportedOnDevice（上位が知らせた装置）>>
    }
    class WorkLocation {
        <<OnLoader・OnDevice・InAgv・WorkLocationUnknown>>
    }
    class DeviceWorkPhase {
        <<enum>>
        Processing
        Finished
        NeedsCheck
    }
    class WorkStage {
        <<AwaitingDesignation か WorkDesignated>>
    }
    class WorkDesignated {
        Recipe 写したレシピ
        WorkSizeId サイズ
        WorkPriority 優先度
        int 終わった工程の数
    }
    class WorkAcceptor {
        <<DeviceAcceptor か LoaderAcceptor>>
    }
    class AcceptanceSignal {
        WorkAcceptor 相手
        DateTimeOffset 知らせを受けた時刻
    }
    class WorkReservation {
        WorkId ワーク
        WorkAcceptor 相手
    }
    class WorkDesignations {
        <<判断：形が合うか、仮の ID>>
        Designate(…, by) 指定（どちらの側からか）
        Withdraw(current, work, now) 指定の取り消し
    }
    class DesignationSource {
        <<enum。入庫の指定をするもと。指定する側>>
        Screen 画面
        Upstream 上位システム
    }
    class DesignationWithdrawal {
        <<enum。指定の取り消しの結果>>
        Withdrawn
        WorkNotFound
        NotDesignated
        AlreadyMoving
    }
    class WorkCorrections {
        <<判断：所在を直してよいか、直したあとの形>>
    }
    class WorkTransferService {
        <<窓口：ワークの受け渡し>>
        許可を出して完了を待っている受け渡し
        完了を扱った搬送
    }
    class IWorkProcessingGateway {
        <<ポート：加工のリクエスト>>
    }

    WorkSettingsService "1" *-- "*" DeviceWorkSetting
    WorkSettingsService "1" *-- "*" LoaderEntry
    WorkSettingsService "1" *-- "*" Recipe
    WorkSettingsService --> WorkCarrier : 形ごとに
    LoaderEntry --> LoaderWorkSetting
    DeviceWorkSetting --> WorkForm
    Recipe "1" *-- "*" RecipeStepDevice : 工程ごとに1台以上
    RecipeRules ..> Recipe
    RecipeRules ..> DeviceWorkSetting
    RecipeRules ..> RecipeProblem : 返す
    WorkLedger --> WorkLedgerSnapshot : 今の記録
    WorkLedger ..> rules : 判断させる
    rules ..> LedgerDecision : 返す
    rules ..> AcceptorKind
    LedgerDecision --> WorkLedgerSnapshot
    WorkLedgerSnapshot "1" *-- "*" WorkRecord
    WorkLedgerSnapshot "1" *-- "*" AcceptanceSignal : 相手ごとに1つまで
    WorkLedgerSnapshot "1" *-- "*" WorkReservation : ワークごとに1つまで
    WorkRecord --> WorkLocation
    WorkRecord --> WorkEntrySource
    WorkLocation --> DeviceWorkPhase : 装置の上のとき
    WorkRecord --> WorkStage
    WorkStage <|-- WorkDesignated
    WorkDesignated --> Recipe
    AcceptanceSignal --> WorkAcceptor
    WorkReservation --> WorkAcceptor
    WorkDesignations ..> Recipe
    WorkDesignations ..> DeviceWorkSetting
    WorkDesignations ..> DesignationSource : 設定のもとと、指定する側を比べる
    WorkDesignations ..> DesignationWithdrawal : 返す
    WorkDesignations ..> WorkReservation : 予約があれば、運び始めた
    WorkCorrections ..> WorkRecord
    WorkLedger ..> WorkSettingsService : 設定を読む
    WorkTransferService ..> WorkLedger : 所在を変える（IWorkTransferLedger の口だけ）
    WorkTransferService ..> AcceptorKind : 許可を出す相手
    WorkTransferService ..> IWorkProcessingGateway : 加工をリクエストする
```

- ワークの記録の判断は、すべて Domain の純粋な関数です。今の記録（`WorkLedgerSnapshot`）を受け取り、結果・次の記録・保存すること（`LedgerWrite`）・知らせること（`LedgerNotice`）を `LedgerDecision` で返します。
  - `WorkEntries`：入庫（ID の決め方、仮の ID、置ける数を超えたか）、取り出された、取り除いた、再起動（AGV の中のワークを所在不明に）
  - `WorkDesignations`：指定（断るわけの順、どちらの側からの指定か、形が合うか）、指定の取り消し（まだ運び始めていないか）、優先度、仮の ID を直す、仮の ID の作り方
  - `WorkCorrections`：所在の手直し（直してよいか、直したあとの形、予約を解く）
  - `WorkSignals`：受け入れできる（持てる数との食い違い）、加工が終わった、予約してよいか、予約を解く
  - `WorkMovements`：受け渡しの許可を出してよいか、積んだ（上位の頼みの搬送では、形も搬送元の設定に合わせる）・降ろした・要確認・加工中・所在不明、加工のリクエストに使うデバイスデータの名前
- 受け入れる相手（装置、ローダー）の種類ごとの扱い（降ろしたあとの所在、積めるか、そこから出る形、受け渡しの相手、知らせの流れの ID、相手の参照の読み方）は、`AcceptorKind` だけにあります。置き場（未決事項 #4）のように受け入れる相手の種類が増えたら、このファイルに種類を1つ足します（DB に残す形は、`DbWorkLedgerRepository` にも足します）。
- 保存、Equipment への書き込み、通信、イベントの公開は Application が行います。
- 指定のときにレシピを写して持つので、あとでレシピを直したり消したりしても、指定済みのワークは変わりません。
- 優先度は `RankedPriority`（1 が一番先）か `UnrankedPriority`（順位なし）、キャリアの種類は `WorkCarrierSet` か `WorkCarrierNotSet` で表し、`null` を使いません。
- ワークには、ID（`WorkId`。仮の ID から本当の ID に直ることがある）とは別に、**変わらない内部の番号**（`WorkNumber`）を、入庫した順に 1 から付けます。配車への頼み（運ぶものの参照 `CargoRef`）、知らせの予約と予約を解くこと（`ReserveAsync`、`ReleaseAsync`）、受け渡しの窓口の覚え（`_pending`、`_retrying`）、ワークの搬送計画の覚えは、この番号でワークを覚えます。搬送の途中で ID を直しても、頼んだ搬送や出した許可は止まりません。出した許可は変えず（相手は、許可で伝えた ID で完了を知らせる）、これからの許可と加工のリクエストから新しい ID を伝えます。番号は DB に残し、再起動のときは、残した最後の番号と、残っているワークの番号の大きいほうから続けます（外したワークの番号も、使い直さない）。
- ID を直したら、**直す前の ID**（`WorkRecord.PreviousIds`。`PreviousWorkIds`）も覚え、DB に残します（`work_previous_ids`）。装置の「加工が終わった」とローダーの「取り出された」は、伝えられた ID で届くので、今の ID のワークを先に探し、なければ直す前の ID のワークとして受けます（`WorkLedgerSnapshot.FindReported`）。画面からの頼み（指定、優先度、取り除く、所在を直す、など）は、今の ID だけで探します。直す前の ID と同じ ID の別のワークがいるときに今の ID を先に見るのは、実装で選んだ扱いです（確認待ちをまとめて推奨で決定とした 2026-12-17 に、これも推奨で決定。覆せます）。ただし、2026-12-17 から、仮の ID の頭（`WorkId.TemporaryPrefix`＝`TMP-`。大文字と小文字は区別しない）で始まる読んだ ID は読めなかったのと同じに扱い（`ReadWorkId.Of` が `Unreadable` を返す）、人が直すときにも断る（`ReplaceTemporaryIdAsync` が `ArgumentException`）ので、直す前の仮の ID と同じ ID の別のワークは、もうできません。
- 運ぶ先の候補（`WorkRecord.NextAcceptors()`）は、ローダーの上でまだ工程が終わっていなければ最初の工程の装置、装置の上で加工が終わっていれば次の工程の装置（すべて終わったら入庫したローダー）です。ほかは空で、運びません。
- **入庫のもと**（`WorkRecord.EntrySource`。`WorkEntrySource`）は、ローダーに入庫した（`EnteredAtLoader`）か、上位が「この装置の上にある」と知らせた（`ReportedOnDevice`）かです。後者は、上位と連携しているとき（ワークの搬送のモードがスタンダードかコネクテッドのとき）に、知らない ID に搬送元の装置を添えた頼みを受けたときに、`IWorkRecordDesk.ReportFoundOnDeviceAsync`（判断は `WorkEntries.FoundOnDevice`）で作ります。形は装置の出す形、所在は装置の上で加工中、指定は待っているままです。同じ ID のワークがあれば、仮の ID は付けずに断ります（`FoundOnDeviceResult.AlreadyRegistered`）。
  - 上位が、知らない ID に搬送元の **ローダー** を添えた頼みを出したときは、`IWorkRecordDesk.ReportFoundOnLoaderAsync`（判断は `WorkEntries.FoundOnLoader`。結果は `FoundOnLoaderResult`）で、ローダーの「入庫した」と同じ記録（形はローダーの入庫する形、入庫のもとはそのローダー）を作ります。ローダーの「入庫した」（`ReportEnteredAsync`）と違い、**置ける数を見ず、超えても知らせず**（`LoaderOverfilled` を出さない）、仮の ID も付けません（運ぶものと置く場所は上位が決めるため。2026-12-15 に決定。docs/domain/host-link.md「モードごとの原則に合わせて決めたこと」）。
  - 入庫のもとが装置のワークは、**このシステムが運ぶ先を決めるとき（インテグレーテッド）、入庫の指定を断ります**（`DesignationResult.EntrySourceNotLoader`。戻すローダーが決まらないため。2026-12-14 に決定）。残りは、2026-12-15 に、推奨で決定（docs/domain/host-link.md「モードを変えたとき」）：すべての工程が終わったあとの運ぶ先（`NextAcceptors()`）は例外にしています（指定を断るので、ふつうは起きません）。装置を離れたあとは、その装置を「使っている」に数えません（戻るローダーも持ちません）。
- ワークの所在の移り変わり：

```mermaid
stateDiagram-v2
    state "ローダーの上" as OnLoader
    state "AGV の中" as InAgv
    state "装置の上で加工中" as Processing
    state "装置の上で加工が終わった" as Finished
    state "装置の上で要確認" as NeedsCheck
    state "所在不明" as Unknown

    [*] --> OnLoader : 入庫した
    OnLoader --> InAgv : 積んだ
    InAgv --> Processing : 装置で降ろした
    Processing --> Finished : 加工が終わった
    Processing --> NeedsCheck : 加工のリクエストを断られた・返事がない
    NeedsCheck --> Processing : 出し直して、装置が受けた
    Finished --> InAgv : 積んだ
    InAgv --> OnLoader : ローダーで降ろした
    InAgv --> Unknown : 約束と違う ID、受け渡しの途中の取りやめ、再起動
    OnLoader --> Unknown : 約束と違う ID、受け渡しの途中の取りやめ
    Finished --> Unknown : 約束と違う ID、受け渡しの途中の取りやめ
    Unknown --> OnLoader : 人が直す
    Unknown --> Processing : 人が直す
    Unknown --> Finished : 人が直す
    OnLoader --> [*] : 取り出された・取り除いた
```

- AGV の中と、装置の上で要確認のワークも、人が直せます（図では、所在不明からの矢印だけを描いています）。人が取り除くのは、どの所在からでもできます。

## オブジェクト

ローダー LD0001 に2個入庫し、1個（W-0001）は指定が済んで FR0001 の知らせを予約し、搬送 #3 の AGV が積んで、FR0001 に降ろす許可を出したところ、1個は ID を読めず仮の ID で指定を待っている瞬間です（値は例）。

```mermaid
classDiagram
    direction LR

    class ld1["LD0001 : LoaderWorkSetting"] {
        入庫する形 = Bare
        出庫する形 = Framed
        置ける数 = 10
    }
    class dev1["FR0001 : DeviceWorkSetting"] {
        受け取る形 = Bare
        出す形 = Framed
        持てる数 = 1
    }
    class r1["R-12 : Recipe"] {
        工程1 = FR0001（data-12A）
        工程2 = DC0001（data-12B）
    }
    class w1["W-0001 : WorkRecord"] {
        内部の番号 = 1
        ID = 読んだ ID
        今の形 = Bare
        所在 = InAgv（搬送 3）
        進み具合 = WorkDesignated
        サイズ = 12インチ
        優先度 = 1
        終わった工程 = 0
    }
    class w2["TMP-000001 : WorkRecord"] {
        内部の番号 = 2
        ID = 仮の ID（読めなかった）
        所在 = OnLoader(LD0001)
        進み具合 = AwaitingDesignation
    }
    class sig["FR0001 : AcceptanceSignal"] {
        知らせを受けた時刻 = 09:05
    }
    class res["予約 : WorkReservation"] {
        ワーク = W-0001
        相手 = FR0001
    }
    class pend["#3 : 完了を待っている受け渡し"] {
        ワーク = 内部の番号 1
        許可で伝えた ID = W-0001
        向き = Unload
        相手 = FR0001
    }

    w1 ..> ld1 : EntrySource（入庫したローダー）
    w2 ..> ld1 : EntrySource（入庫したローダー）
    w1 ..> r1 : 写したレシピ
    r1 ..> dev1
    res ..> w1
    res ..> sig : 取っておく
    pend ..> w1
```

- FR0001 で降ろし終えると、W-0001 は「装置の上で加工中」になり、予約した知らせを使い切り（消し）、FR0001 に加工をリクエストします（デバイスデータの名前は data-12A）。

## 主な型と入り口

| 型 | 場所 | 役割 |
|---|---|---|
| `WorksDatabase` | `Infrastructure/DbWorkSettingsRepository.cs` | DB に残す窓口を開く入り口。`OpenAsync`（ワークの設定）、`OpenLedgerAsync`（ワークの記録。設定を開いたあとに呼ぶ） |
| `InMemoryWorks` | 直下 | DB に残さない窓口を作る（`Create`、`CreateLedger`） |
| `WorkTransfers` | 直下 | 受け渡しの窓口を作る（`Create`。DB に残すワークの記録にも、残さない記録にも使う）。`HostDirectedTransports` を受け取るほうは、上位の頼みの搬送の受け渡しも扱う窓口を作る |
| `WorkSettingsService` | `Application`（3つのファイルに分けた partial） | `IWorkSettings` の実装。サイズ・フレームの種類・装置のワークの設定・キャリアの種類・指定するのはだれか（本体）、ローダー（`.Loaders.cs`）、レシピ（`.Recipes.cs`） |
| `WorkLedger` | `Application/WorkLedger.cs` | `IWorkLedger` の実装。入庫、指定（画面から `DesignateAsync`、上位システムの側から `DesignateAsUpstreamAsync`）、指定の取り消し（`WithdrawDesignationAsync`）、優先度、仮の ID、取り除いた、取り出された、所在の手直し、知らせ、加工が終わった、予約。受け渡しの窓口のための口（`CheckTransfer`、`LoadedAsync`、`UnloadedAsync`、`MarkLostAsync`、`InterruptTransferAsync` など。`internal`）も持つ。判断は Domain に任せ、ロックと保存と知らせだけを行う（`ChangeAsync`） |
| `WorkTransferService` | `Application/WorkTransferService.cs` | `IWorkTransfers` の実装。配車の「許可がほしい」で許可を出し、完了で所在を変えて配車に伝え、装置に加工をリクエストする。取りやめも受ける。ワークの記録は、受け渡しに使う口（`IWorkTransferLedger`。internal）だけを通して使う |
| `WorksSubscriptions` | `Application/Subscriptions.cs` | 購読の登録（配車の `TransferPermissionRequested`・`TransportCanceled`、Equipment の `TransferReported`） |
| `RecipeRules` | `Domain` | レシピの合わないところ（`Problems`）、同じ種類でなければならない装置の組（`KindGroups`） |
| `WorkLedgerSnapshot`、`LedgerDecision`、`LedgerWrite`、`LedgerNotice` | `Domain/WorkLedgerState.cs` | ワークの記録のまとまりと、判断が返す「決めたこと」（結果、次の記録、保存すること、知らせること） |
| `WorkEntries` | `Domain` | 入庫（`Enter`）、上位が知らせた装置の上のワークの記録（`FoundOnDevice`）とローダーの上のワークの記録（`FoundOnLoader`。置ける数を見ない）、取り出された（`TakeOut`）、取り除いた（`Remove`）、再起動（`Restart`） |
| `WorkDesignations` | `Domain` | 指定（`Designate`。どちらの側からの指定かを `by` で受け、設定のもとと違えば断る）、指定の取り消し（`Withdraw`）、指定の形が合うか（`FormsFit`）、優先度（`ChangePriority`）、仮の ID を直す（`ReplaceTemporaryId`）、仮の ID（`TemporaryId`。`TMP-` と6桁の通し番号） |
| `WorkCorrections` | `Domain` | 所在を直してよいかと、直したあとの形（`Check`）、手直し（`Correct`）。上位の頼みで運ぶワーク（レシピを持たない）の、所在だけの手直し（`CorrectPlace`：異常のワークを、ローダーの上か、装置の上で加工中に直す。形は、装置の出す形・ローダーの入庫する形。進み具合は見ず、変えない。窓口は `IWorkRecordDesk.CorrectPlaceAsync`。2026-12-14） |
| `WorkSignals` | `Domain` | 受け入れできる（`RecordAcceptance`、`RecordDeviceAcceptance`）、加工が終わった（`FinishProcessing`）、予約（`Reserve`、`Release`） |
| `WorkMovements` | `Domain` | 受け渡しの許可を出してよいか（`CheckTransfer`）、受け渡しと加工のリクエストで所在を変える（`Loaded`、`Unloaded`、`MarkProcessingNeedsCheck`、`MarkProcessing`、`MarkLost`、受け渡しの途中の取りやめ `InterruptTransfer`）、デバイスデータの名前（`DeviceDataFor`） |
| `AcceptorKind` | `Domain` | 受け入れる相手の種類ごとの扱い。受け入れる相手の種類を足すときは、ここだけを直す |
| `IWorkSettingsRepository`、`IWorkLedgerRepository` | `Application` | 保存先（`internal`）。DB の実装は `Infrastructure`、何も残さない実装は `InMemoryWorks` の中 |

指定が済んだワークの段階（`WorkDesignated`）は、終わった工程の数を 0 からレシピの工程の数までに限ります（作るときも `with` で変えるときも確かめ、外れたら `ArgumentOutOfRangeException`。呼び出し側の誤りとして扱う。推奨で決定（2026-12-21。覆せます））。

組み立て（`FlowHub.Api` の `FlowHubSystem`）は、`WorksDatabase.OpenAsync` → `OpenLedgerAsync` → `WorkTransfers.Create` の順に作り、`WorksSubscriptions.Register` で購読をつなぎます。

## 公開しているもの（FlowHub.Works.Contracts）

### 窓口とポート

| 名前 | 種類 | 中身 |
|---|---|---|
| `IWorkSettings` | 窓口 | ワークの設定を読む・変える。結果は `WorkSettingChangeResult`（レシピは `RecipeSaveResult` で、合わないところを返す） |
| `IWorkRecords`、`IWorkSignals`、`IWorkDesignationDesk`、`IWorkRecordDesk`、`IWorkReservations` | 窓口（役割ごと） | ワークの記録の口を、役割ごとに分けたもの：読むだけ、装置とローダーの知らせ、指定、記録を直す、知らせの予約（2026-12-22）。使う側は要る口だけを受け取る |
| `IWorkLedger` | 窓口（まとめ） | 上の5つをまとめたもの。作る側（`InMemoryWorks`、`WorksDatabase`）と組み立てだけが使う。中身：ワークの記録を読む・変える、ローダーと装置の知らせを受ける（`ReportEnteredAsync`、`ReportTakenOutAsync`、`ReportDeviceAcceptingAsync`、`ReportLoaderAcceptingAsync`、`ReportProcessingFinishedAsync`）、上位が知らせた装置の上のワークを記録する（`ReportFoundOnDeviceAsync`。結果は `FoundOnDeviceResult`）、上位が知らせたローダーの上のワークを記録する（`ReportFoundOnLoaderAsync`。結果は `FoundOnLoaderResult`。置ける数を見ない）、入庫したワークに指定する（画面から `DesignateAsync`、上位システムの側から `DesignateAsUpstreamAsync`。結果は `DesignationResult`。指定する側が設定のもとと違えば `DesignatedByUpstream`・`DesignatedOnScreen`）、まだ運び始めていないワークの指定を取り消す（`WithdrawDesignationAsync`。結果は `DesignationWithdrawal`）、まだ使っていない「受け入れできる」の知らせをすべて捨てる（`ForgetAcceptancesAsync`。ワークの搬送のモードを変えて再起動したときに、組み立てが上位との連携に渡して呼ばせる。2026-12-19）、知らせを予約する・解く（`ReserveAsync`、`ReleaseAsync`。ワークは変わらない内部の番号で指す）、記録から外したワークの外したときの ID（`RemovedWorks`。搬送の一覧に「（記録から外した）」を添えて出すため。名前の作り方は `WorkDisplayNames.Removed`） |
| `IWorkTransfers` | 窓口 | 受け渡しの完了を受ける（`ReportTransferCompletedAsync`）、加工のリクエストを出し直す（`RetryProcessingAsync`） |
| `IWorkProcessingGateway` | ポート | 装置に加工をリクエストする（ワークの ID と、その工程のデバイスデータの名前）。返事は `ProcessingAnswer`（受けた、断った）。本物は未定で、今は組み立ての仮の相手が実装する |
| `HostDirectedTransports` | 決まりごと | 上位の頼みで運ぶ搬送の要求元（上位との連携が決め、組み立てが受け渡しの窓口に渡す）。その搬送では、加工のリクエストを出さず、加工中の装置からも積ませ、積んだら形を搬送元の設定に合わせる |
| `WorkTransportRequests.Requester` | 決まりごと | ワークの搬送の要求元（`works`）。ワークの搬送計画と、受け渡しの窓口が、自分の搬送のイベントだけを扱うのに使う |
| `WorkTransferContents`、`WorkTransferred` | 受け渡しの中身 | Equipment の受け渡しの窓口に渡す許可の中身と、完了で届く中身（どちらもワークの ID） |

業務上の断りは、結果の型（enum か record）で返します。呼び出し側の誤り（知らない形、直せない所在を渡した、など）は例外です。

### イベント

| イベント | いつ出すか | だれが受けるか |
|---|---|---|
| `WorkWaitingChanged` | 運ぶのを待っているワークか知らせが変わった（知らせを受けた、加工が終わった、指定した、優先度を変えた、ID を直した、所在を直した、予約を解いた、所在不明にした（そのワークが記録にあったときだけ）、ワークを外した）。ワークを運ぶキャリアの種類を決めたとき（`WorkSettingsService.SetCarrierAsync`。残してから。2026-12-17）も出す | ワークの搬送計画（選び直す） |
| `WorkRemoved` | ワークを記録から外した（取り出された、人が取り除いた）。変わらない内部の番号と、外す前の所在を添える | ワークの搬送計画（積む前の搬送を取りやめる）、上位との連携（外へ出たと報告し、積む前の上位の頼みの搬送を取りやめる） |
| `WorkLocationChanged` | ワークの所在が変わった（積んだ、降ろした、所在不明にした、人が直した、加工が終わった、など。記録に加えたときと、外したときは出さない）。今の ID、変わらない内部の番号、前の所在と今の所在を添える | 上位との連携（所在の変化と、積んだ・降ろしたを、上位へ報告する） |
| `WorkGivenTemporaryId` | 入庫したワークに仮の ID を付けた | 組み立て（画面とログ） |
| `WorkTemporaryIdReplaced` | 人が、仮の ID を本当の ID に直した（保存してから。変わらない内部の番号、直す前と直したあとの ID を添える。2026-12-16） | 上位との連携（「ID を直した」と報告する。上位とつなぐインテグレーテッドでは、入庫の前に覚えた新しい ID の指定を当てる） |
| `LoaderOverfilled` | 置ける数を超えて入庫した（知らせを正として受け付けた） | 組み立て |
| `DeviceAcceptanceOverCapacity` | 持てる数の空きがないはずなのに「受け入れできる」が届いた（知らせを正として覚えた） | 組み立て |
| `TakenOutMismatched` | 「取り出された」が、そのローダーの上にないワークについて届いた（記録は変えない） | 組み立て |
| `ProcessingFinishedMismatched` | 「加工が終わった」が、記録と合わないワーク（記録にない、その装置の上にない）について届いた（記録は変えない。重なって届いたときは出さない。2026-12-21） | 組み立て |
| `WorkEntryFromUnknownLoader` | 登録がないか、ワークの設定がないローダーから「入庫した」が届いた（記録は作らない。2026-12-21） | 組み立て |
| `WorkTransferPermissionRepeated` | 許可を出して完了を待っている搬送に、同じ受け渡しの許可がもう一度頼まれた（2回は出さない。`WorkTransferNotGranted` とは分け、上位へは断りとして報告しない。2026-12-21） | 組み立て |
| `WorkLost` | ワークを所在不明にした（受け渡しの途中の取りやめ、AGV の中のまま再起動）。約束と違う ID のときは、`WorkTransferMismatched` で知らせる。出すのは `WorkLedger` だけ（Domain が返す知らせ `LedgerNotice.Lost` から。受け渡しの途中の取りやめは、搬送の流れの相関 ID） | 組み立て |
| `WorkTransferMismatched` | 完了で、約束と違うワークの ID が届いた（約束したワークは所在不明にした） | 組み立て |
| `WorkTransferNotGranted` | 記録と合わないので、許可を出さなかった（搬送は受け渡し待ちのまま止まる） | 組み立て |
| `WorkTransferGrantFailed` | 許可を送れなかった（送り直さない） | 組み立て |
| `ProcessingRequestFailed` | 加工のリクエストを断られたか、返事がなかったか、降ろしたあとにワークの記録がなく出せなかった（`WorkMissing`。2026-12-21）。ワークを要確認にした（記録がなければ知らせるだけ） | 組み立て |
| `LoaderRegistrationDiverged` | ローダーの登録と設定が、ずれたまま残った | 組み立て |

- イベントの `CorrelationId` は、`work:…`、`device:…`、`loader:…`、`transport:…`、`work-entry:…` の形の文字です。
- 1つの入庫で `WorkGivenTemporaryId` と `LoaderOverfilled` を両方出すときは、同じ相関 ID（`work-entry:…`）で、イベント ID は別々にします。
- 画面で知らせる文は、組み立て（`FlowHub.Api` の `Subscriptions.cs`）の購読者が作ります。

## DB のテーブル（スキーマ works）

| テーブル | 中身 | キー |
|---|---|---|
| `work_sizes` | 登録してあるサイズ | 名前 |
| `frame_types` | 登録してあるフレームの種類 | 名前 |
| `device_work_settings` | 装置のワークの設定（受け取る形、出す形、持てる数） | 装置のシリアルナンバー |
| `loader_work_settings` | ローダーのワークの設定（入庫する形、出庫する形、置ける数）。登録は Equipment が持つ | ローダーのシリアルナンバー |
| `work_carriers` | 形ごとの、ワークを運ぶキャリアの種類（決めた形だけ） | 形 |
| `work_options` | 現場の設定（入庫の指定をするのはだれか）。1行だけ | 決まった番号 |
| `recipes`、`recipe_step_devices` | レシピと、工程ごとの装置（工程の番号、工程の中の並び、デバイスデータの名前） | 名前／名前・工程・並び |
| `works` | ワークの記録（変わらない内部の番号、形、所在の種類と中身、入庫のもとの種類とシリアルナンバー、時刻、レシピの名前、サイズ、優先度の順位、終わった工程の数、ID の出どころ） | ワークの ID |
| `work_recipe_steps` | ワークに写したレシピ（レシピの表とは別。レシピを直しても変わらない） | ワークの ID・工程・並び |
| `work_previous_ids` | ワークの直す前の ID（直す前の ID で届いた知らせを受けるため） | ワークの ID・並び |
| `temporary_numbers` | 最後に付けた仮の ID の通し番号。1行だけ | 決まった番号 |
| `work_numbers` | 最後に付けた、ワークの変わらない内部の番号。1行だけ（`works` の `Number` は、重ならない索引） | 決まった番号 |
| `acceptance_signals` | まだ使っていない「受け入れできる」の知らせ（相手の種類、シリアルナンバー、時刻） | 相手の種類・シリアルナンバー |

- enum（形、装置の上の段階、所在不明のわけ、ID の出どころ）は、名前の文字で残します。所在の種類は `loader`、`device`、`agv`、`unknown`、入庫のもとの種類は `loader`（入庫したローダー）、`device`（上位が知らせた装置）、知らせの相手の種類は `device`、`loader` です。時刻は UTC の ticks です。
- 指定を待っているあいだは、`works` のレシピとサイズの列が null です（DB の行の中だけ。メモリでは `AwaitingDesignation`）。
- DB に残さないもの：知らせの予約、許可を出して完了を待っている受け渡し、完了を扱った搬送、装置を「使っている相手」、同じ種類の組、記録から外したワークの外したときの ID（新しいほうから 1000 件まで。`WorkLedgerSnapshot.RemovedWorks`。許可を出さなかった知らせ `WorkTransferNotGranted` の運ぶものにも、外したときの ID に「（記録から外した）」を添えて出す）。
- マイグレーション（PostgreSQL 用）は `Infrastructure/Migrations` の `InitialWorks` の1本です（本番に入れるまでは、最初の1本だけを持ちます）。SQLite は、今のモデルからテーブルを作ります。作り方は docs/architecture.md の「ルール」を見てください。

## ロックと後始末の作り

- `WorkSettingsService`、`WorkLedger`、`WorkTransferService` は、それぞれ `SemaphoreSlim` を1つ持ち、変える操作を1つずつ順に行います。`WorkSettingsService` のロックは、`LockedAsync` の1か所で取ります（起動の読み込み、設定、レシピ、ローダー）。
- 設定と記録は、変えられないまとまり（`WorkSettingsSnapshot`、`WorkLedgerSnapshot`）をメモリに持ちます。変えるときは、**先に保存し、保存できたらまとまりを入れ替えます**（保存に失敗したら、メモリは変えません）。読む側（`Works()`、`Recipes()` など）は、ロックを取らずに、入れ替えたまとまりをそのまま読みます。
- `WorkLedger` でロックを取る入り口は、すべて1つの包み（`ChangeAsync`）を通します。包みは、ロックの中で Domain の関数に決めさせ（`LedgerDecision`）、保存することを決めた順に **1回で** 保存し（`IWorkLedgerRepository.SaveAsync`。DB では1つの DbContext と1回の `SaveChanges` なので、1つのトランザクション。降ろした：所在と知らせの削除、再起動：AGV の中にあった複数のワーク、入庫：通し番号とワーク、など。途中で失敗したら、どれも残しません）、記録を入れ替え、ロックを外してから知らせることを決めた順にイベントにして出します。
- イベントは、保存してから、ロックを外して出します。
- ロックを取る順番は、受け渡しの窓口（`WorkTransferService`）→ ワークの記録（`WorkLedger`）と、ワークの設定（`WorkSettingsService`）→ ワークの記録（`WorkLedger`）→ Equipment です。ワークの記録は、受け渡しの窓口とワークの設定のロックを取りません。ワークの記録は、ワークの設定をロックなしで、自分のロックの中で読みます（読んだときの写し。入庫のときのローダーの設定も）。
- 装置やローダーへの通信（許可を送る、加工をリクエストする）と、配車への知らせは、受け渡しの窓口のロックを外してから行います。通信には `ExternalCallTimeout`（既定は 10 秒。組み立ての設定で変える）を付けます。時間切れや失敗のときは、送り直さずに知らせます（基本の原則3）。
- 重なって届いた知らせの扱い：
  - 「受け入れできる」は、まだ使っていない同じ知らせがあれば1回とみなし、時刻も変えません（`AlreadyRecorded`）。
  - 「加工が終わった」は、もう終わったとしてあれば何もしません（`AlreadyFinished`）。
  - 受け渡しの完了は、扱った搬送を覚えておき（1000 件まで。古いものから忘れる）、2回目は何もしません（`AlreadyReported`）。受け渡しの窓口は同じ完了を届け直すので、向きも見ます（積み込みの完了が降ろしの許可のあとに届け直されても、降ろしの完了としない）。許可は、同じ搬送に2回出しません。
  - 完了で所在を書けてから、許可の覚え（`_pending`）を消して完了を覚えます（`_completed`）。書けなければ覚えはそのままにして例外を返し、配車にも伝えないので、同じ完了がもう一度届いたら、はじめから扱います（消耗品と同じ）。
  - 加工のリクエストの出し直しが同じワークに重なったら、2回目はリクエストを出さず、1回目の終わりを待って同じ結果（失敗なら同じ例外）を返します（`_retrying`。出し直している途中のものだけを覚える。中で await しないので `lock` で守る）。
- 使っているサイズを消させないために、ワークの記録が、ワークの設定に自分をつなぎます（`AttachToSettings`、`IWorkLedgerLock`）。ワークの設定は、ワークの記録の **ロックを取ったまま**、使っているかを確かめ（`WorkLedgerSnapshot.UsesSize`、`Uses`）、保存して、設定を入れ替えます（`ChangeCheckingWorksAsync`、`ChangeLoaderCheckingWorksAsync`）。確かめてから変え終えるまでに届いた入庫や指定は、変え終えたあとの設定で判断します（消したローダーへの入庫は「知らないローダー」、消したサイズの指定は「そのサイズがない」）。
- 同じ口で、「そのローダーか装置を使うワークがあるか」も確かめます（`WorkLedgerSnapshot.Uses`。判断は `AcceptorKind.IsUsedBy`）。ローダーは、そのローダーの上にいるか、そこから入庫した（戻る予定）ワーク。装置は、その装置の上にいるか、予約した運ぶ先か、写したレシピのまだ終わっていない工程にある（行く予定）ワーク。使うワークがあれば、ローダーを消す・入庫する形か出庫する形を変える、装置のワークの設定を外す・受け取る形か出す形を変えるを断ります（`UsedByWorks`。受け渡しパネルと、置ける数・持てる数は変えられる）。
  - **数え方（`WorkUsageCounting`）は、組み立てが渡します**（`WorksDatabase.OpenLedgerAsync` の引数。ワークの記録が `WorksInUse` に包んで、ワークの設定へ渡す。ワークの管理は、上位システムとの連携のモードを知りません。2026-12-15 に決定）。上の数え方は、予定も数える `PresentAndPlanned`（既定。このシステムが運ぶ先を決めるとき）です。今あるものと運んでいる途中だけの `PresentAndOnTheWay`（上位と連携しているとき）は、そのローダー・装置の上にいるワークと、予約した運ぶ先と、組み立てが渡した「まだ終わっていない搬送の搬送先」（上位の頼みの搬送。ロックを取らずに読める写し）だけを数え、戻る予定と行く予定は数えません。

### 再起動したとき

- ワークの設定、ワークの記録（変わらない内部の番号と、直す前の ID も）、仮の ID の通し番号、最後に付けた内部の番号、まだ使っていない知らせは、DB から戻します。
- 知らせの予約は残らないので、知らせは「まだ使っていない」に戻り、ワークの搬送計画が選び直します。
- 積んだ搬送は残らないので、AGV の中にあったワークは所在不明にして知らせます（`WorkLost`。基本の原則2）。
- 装置を「使っている相手」と、同じ種類の組は、起動のたびに付け直します。

## テスト

- 場所：`tests/FlowHub.Works.Tests`（PostgreSQL を使う統合テストは `tests/FlowHub.IntegrationTests` の `EquipmentAndWorksDatabaseTests`）
- 流し方：`dotnet test --project tests/FlowHub.Works.Tests`

| ファイル | 確かめていること |
|---|---|
| `WorkSettingsTests.cs` | サイズ、フレームの種類、キャリアの種類 |
| `DeviceWorkSettingTests.cs` | 装置のワークの設定と、使っている相手 |
| `LoaderTests.cs` | ローダーの登録と設定、ずれたまま残ったときの知らせ |
| `RecipeTests.cs` | レシピの値の決まり、合わないところ、同じ種類の組 |
| `WorkLedgerTests.cs` | 入庫、仮の ID、指定、優先度、ID の手直し、取り除いた、上位システムの側からの指定（上位システムが指定する現場でだけ受ける）と指定の取り消し |
| `WorkSignalTests.cs` | 受け入れできる、加工が終わった、運ぶ先の候補、予約、再起動 |
| `WorkDomainRulesTests.cs` | レシピの合わないところ、指定の形が合うか、所在を直してよいか（純粋な関数を、表で直に呼ぶ） |
| `WorkLedgerRulesTests.cs` | ワークの記録の判断（入出庫、指定、指定をするもとと違う側からの指定を断る、指定の取り消し（まだ運び始めていないワークだけ）、手直し、知らせと予約、受け渡しで所在を変える）と、受け入れる相手の種類ごとの扱い（純粋な関数を、直に呼ぶ。結果・次の記録・保存すること・知らせること） |
| `WorkTransferTests.cs` | 受け渡しの許可と完了、加工のリクエスト（出し直しの重なりも）、所在の手直し、取り出された、取りやめ、再起動 |
| `WorksInUseTests.cs` | ワークを使っているローダーと装置の設定（消す・形を変える・ワークの設定を外すを断る。確かめてから変え終えるまでの入庫と指定） |
| `WorksDatabaseTests.cs` | 開き直しても残ること（SQLite） |
| `HostDirectedTransferTests.cs` | 上位の頼みの搬送の受け渡し（加工のリクエストを出さない、加工中の装置からも積む、積んだら形を合わせる、取りやめ）と、所在が変わったことの知らせ |

- テストは、DB に残さない窓口（`InMemoryWorks`）と、DB に残さない Equipment（`InMemoryEquipment`）で組み立てます。保存先・配車・受け渡しの窓口・加工のリクエストの偽物は、テストのファイルの中にあります。
- 時刻は `TimeProvider` を渡します（テストでは、公式の `FakeTimeProvider`）。
