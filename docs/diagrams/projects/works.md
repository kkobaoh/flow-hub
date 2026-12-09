# ワークの管理（FlowHub.Works）

ワークの設定（サイズ、フレームの種類、装置のワークの設定、ローダーのワークの設定）、レシピ、ワークの記録（入庫、指定、優先度、仮の ID、取り除いた）を受け持ちます。ワークを運ぶこと（ワークの搬送計画、装置とのやり取り）は、これからです。2026-12-08 時点のコードから描いています。

- プロジェクト：本体 `FlowHub.Works`、公開の型 `FlowHub.Works.Contracts`
- DB：スキーマ `works`
  - 設定：`work_sizes`、`frame_types`、`device_work_settings`、`loader_work_settings`、`recipes`、`recipe_step_devices`
  - 記録：`works`、`work_recipe_steps`（指定のときに写したレシピ）、`temporary_numbers`（最後に付けた仮の ID の通し番号）

## システム構成

```mermaid
flowchart LR
    Api["FlowHub.Api<br/>（窓口 WorkEndpoints・WorkSettingsEndpoints、<br/>画面へ送る ConfigurationSnapshot・WorksSnapshot、<br/>購読者が知らせを文にする）"]

    subgraph works["FlowHub.Works"]
        Contracts["FlowHub.Works.Contracts<br/>IWorkSettings、IWorkLedger、IWorkTransfers、<br/>WorkTransferContents・WorkTransferred（受け渡しの中身）、<br/>設定・レシピ・ワークの記録の型、イベント"]
        Service["Application<br/>WorkSettingsService（設定、ローダー、レシピ）、<br/>WorkLedger（ワークの記録、知らせ、予約）、<br/>WorkTransferService（受け渡し。2026-12-09）"]
        Domain["Domain<br/>RecipeRules、WorkDesignations"]
        Repo["Infrastructure<br/>DbWorkSettingsRepository、DbWorkLedgerRepository、<br/>WorksDatabase"]
    end

    Equipment["FlowHub.Equipment.Contracts<br/>（IEquipmentRegistry：装置の登録と種類、<br/>使っている相手、ローダーの登録）"]
    BB["FlowHub.BuildingBlocks"]
    DB[("スキーマ works")]

    Api -->|"IWorkSettings、IWorkLedger"| Contracts
    Api -->|"WorksDatabase.OpenAsync、<br/>OpenLedgerAsync"| Repo
    Service -.実装.-> Contracts
    Service --> Domain
    Service --> Equipment
    Service --> BB
    Service --> Repo --> DB
    Contracts -.イベント（仮の ID、置ける数を超えた、<br/>ローダーの登録と設定のずれ）.-> Api
```

- 使うのは、組み立て（FlowHub.Api）だけです。ローダーの「入庫した」（`ReportEnteredAsync`）は、まだ外からつないでいません。
- ワークの設定を持つ装置は、装置の登録（Equipment）で「使っている相手」（`works`）になり、消せなくなります。使っている相手は DB に残らないので、起動のたびに付け直します。装置の登録になければ、起動を止めます。
- ローダーは、先に Equipment の登録へ書き、ワークの設定を保存できなければ登録を取り消します。取り消せなければ、`LoaderRegistrationDiverged` で知らせます。
- ロックを取る順番は、ワークの管理 → Equipment です（依存の向きと同じ）。知らせ（イベント）は、ロックの外で出します。

## ユースケース

```mermaid
flowchart LR
    Admin["構成を編集する人（画面）"]
    Operator["ワークを扱う人（画面。運用から）"]
    LoaderA["ローダー（知らせ。これから）"]
    ApiA["組み立ての購読者"]

    subgraph works["FlowHub.Works"]
        U1(["サイズ・フレームの種類を登録する"])
        U2(["装置のワークの設定を決める<br/>（受け取る形、出す形、持てる数）"])
        U3(["ローダーを加える・変える・消す<br/>（入庫する形、出庫する形、置ける数）"])
        U4(["レシピを加える・直す・消す"])
        U5(["レシピの合わないところを確かめる"])
        U6(["入庫したワークを記録する<br/>（読めない・同じ ID は仮の ID）"])
        U7(["レシピ・サイズ・優先度を指定する"])
        U8(["優先度を変える・仮の ID を直す・<br/>取り除いたワークを外す"])
        U9(["仮の ID、置ける数を超えた、<br/>登録と設定のずれを知らせる"])
    end

    Admin --> U1
    Admin --> U2
    Admin --> U3
    Admin --> U4
    U4 -.include.-> U5
    LoaderA --> U6
    Operator --> U7
    Operator --> U8
    U6 -.include.-> U9
    U3 -.include.-> U9
    ApiA --> U9
```

- 画面の操作は、操作ごとのパーミッションで分けます（構成の画面のワークの設定、「ワーク」の画面の指定・優先度・手直し）。

## ドメインモデル

```mermaid
classDiagram
    class WorkSettingsService {
        <<集約：ワークの設定>>
        サイズ・フレームの種類
        装置のワークの設定
        ローダーのワークの設定
        レシピ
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
    class Recipe {
        RecipeId 名前
        RecipeStep[] 工程（運ぶ順）
    }
    class RecipeStepDevice {
        DeviceSerialNumber 装置
        DeviceDataName デバイスデータの名前
    }
    class RecipeRules {
        <<判断：レシピの合わないところ>>
    }
    class RecipeProblem {
        <<DeviceNotHandlingWorks・DeviceKindsDiffer・FormsDisconnected>>
        int 工程
    }
    class WorkLedger {
        <<集約：ワークの記録>>
        最後に付けた仮の ID の通し番号
    }
    class WorkRecord {
        WorkId Id
        WorkIdOrigin 読んだ／仮の ID
        WorkForm 今の形
        WorkLocation 所在
        LoaderSerialNumber EntryLoader
        入庫した時刻・待ち始めた時刻
        WorkStage 進み具合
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
    class WorkDesignations {
        <<判断：形が合うか、仮の ID>>
    }

    WorkSettingsService "1" *-- "*" DeviceWorkSetting
    WorkSettingsService "1" *-- "*" LoaderEntry
    WorkSettingsService "1" *-- "*" Recipe
    LoaderEntry --> LoaderWorkSetting
    DeviceWorkSetting --> WorkForm
    Recipe "1" *-- "*" RecipeStepDevice : 工程ごとに1台以上
    RecipeRules ..> Recipe
    RecipeRules ..> DeviceWorkSetting
    RecipeRules ..> RecipeProblem : 返す
    WorkLedger "1" *-- "*" WorkRecord
    WorkRecord --> WorkStage
    WorkStage <|-- WorkDesignated
    WorkDesignated --> Recipe
    WorkDesignations ..> Recipe
    WorkDesignations ..> DeviceWorkSetting
    WorkLedger ..> WorkSettingsService : 設定を読む
```

- 判断（レシピの合わないところ、指定の形が合うか、仮の ID の作り方）は Domain の純粋な関数で行い、保存、Equipment への書き込み、イベントの公開は Application が行います。
- 指定のときにレシピを写して持つので、あとでレシピを直しても、指定済みのワークは変わりません。
- 優先度は `RankedPriority`（1 が一番先）か `UnrankedPriority`（順位なし）で表し、`null` を使いません。

## オブジェクト

ローダー LD0001 に2個入庫し、1個は指定済み、1個は ID を読めず仮の ID で指定を待っている瞬間です（値は例）。

```mermaid
classDiagram
    direction LR

    class ld1["LD0001 : LoaderWorkSetting"] {
        入庫する形 = Framed
        出庫する形 = Framed
        置ける数 = 10
    }
    class dev1["AA0001 : DeviceWorkSetting"] {
        受け取る形 = Framed
        出す形 = Framed
        持てる数 = 2
    }
    class r1["R-12 : Recipe"] {
        工程1 = AA0001（data-12A）
    }
    class w1["W-0001 : WorkRecord"] {
        ID = 読んだ ID
        所在 = OnLoader(LD0001)
        進み具合 = WorkDesignated
        サイズ = 12インチ
        優先度 = 1
        終わった工程 = 0
    }
    class w2["TMP-000001 : WorkRecord"] {
        ID = 仮の ID（読めなかった）
        所在 = OnLoader(LD0001)
        進み具合 = AwaitingDesignation
    }

    w1 ..> ld1 : EntryLoader
    w2 ..> ld1 : EntryLoader
    w1 ..> r1 : 写したレシピ
    r1 ..> dev1
```
