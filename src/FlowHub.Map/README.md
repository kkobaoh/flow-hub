# マップ（FlowHub.Map）

マップの編集（下書き）、検証、版の管理（スナップショット）、有効な版の公開と、受け渡しパネルのキャリアを下げる高さを受け持ちます。2026-12-09 時点のコードから描いています。

- プロジェクト：本体 `FlowHub.Map`、公開の型 `FlowHub.Map.Contracts`
- DB：スキーマ `map`（本番は PostgreSQL、テストとデバッグは SQLite の `map.db`）
- イベント：公開しません。購読もしません（`FlowHub.BuildingBlocks` は参照していますが、今は使っていません）。
- 仕様：[docs/domain/traffic.md](../../docs/domain/traffic.md) の「パネルとマップ」「パネルの種類」。コンテキストの間の依存は [AGENTS.md](../../AGENTS.md) の「プロジェクトの構成」、全体の図は [docs/diagrams/](../../docs/diagrams/README.md) にあります。

## システム構成

```mermaid
flowchart LR
    subgraph callers["使う側"]
        Api["FlowHub.Api<br/>（MapPublisher、マップの編集の窓口、<br/>初期データ、画面のマップ）"]
        Traffic["FlowHub.Traffic"]
        Dispatching["FlowHub.Dispatching"]
        Equipment["FlowHub.Equipment"]
        Consumables["FlowHub.Consumables<br/>FlowHub.ToolPlanning"]
        Works["FlowHub.Works<br/>FlowHub.WorkPlanning"]
        Gateway["FlowHub.Gateway"]
    end

    subgraph map["FlowHub.Map"]
        Contracts["FlowHub.Map.Contracts<br/>IMapStore、IMapEditor、MapSnapshot、MapDraft、<br/>PanelId、Heading、MapValidator（internal）、<br/>DraftCopies（internal。値の型 ⇔ 下書きの形）"]
        Entry["入り口<br/>MapDatabase.OpenAsync / InMemoryMap.Create"]
        Service["Application<br/>MapService、Mailbox（1件ずつ順に行う処理役）、<br/>IMapRepository（ポート）"]
        States["Domain<br/>MapState（NotPublishedState、PublishedState）、<br/>CarrierHeightChange"]
        Repo["Infrastructure<br/>DbMapRepository / InMemoryMapRepository、<br/>MapRows（下書きの形 ⇔ DB の行）"]
    end

    DB[("スキーマ map<br/>versions、panels、connections、<br/>drafts、carrier_heights")]

    Api -->|"IMapEditor：下書き、公開、手入力の高さ"| Contracts
    Api -->|"窓口を開く"| Entry
    Traffic -->|"IMapStore：今の版、AGV が測った高さ"| Contracts
    Dispatching -->|"IMapStore：今の版"| Contracts
    Equipment -->|"PanelId"| Contracts
    Consumables -->|"PanelId"| Contracts
    Works -->|"PanelId"| Contracts
    Gateway -->|"PanelId、Heading"| Contracts
    Entry --> Service
    Service -.実装.-> Contracts
    Service --> States
    Service --> Repo --> DB
```

- ほかのコンテキストは、公開された版（変更できないスナップショット）だけを読みます。走行中にマップが書き換わって、予約の前提が崩れないようにするためです。
- どの版で動くか（版の切り替えのタイミング）は、交通整理が受け持ちます。公開してよいか（停止中か、AGV が動いていないか、AGV や装置のいるパネルを消していないか）は、組み立て（FlowHub.Api の `MapPublisher`）が確かめます。マップは、言われた版を残して今の版にするだけです。
- 検証の最小の距離（`MapValidationOptions`）は、組み立てが設定（`Map:MinimumCrossDistanceMm`）から作って渡します。

## ユースケース

```mermaid
flowchart LR
    Maintainer["保守（画面）"]
    Composer["組み立て<br/>（MapPublisher、初期データ）"]
    TrafficA["交通整理"]
    Others["配車・受け渡す相手・<br/>消耗品・ワーク・Gateway"]

    subgraph map["FlowHub.Map"]
        U1(["下書きを読む・保存する<br/>（番号で、同時の保存を見分ける）"])
        U2(["下書きを検証してスナップショットにする<br/>（値、パネル、つながり、行き止まり、<br/>行き来できるか、描く情報、十字の間隔）"])
        U3(["版を公開する<br/>（次の番号の版として残し、今の版にする）"])
        U4(["下書きを消す（公開したあと）"])
        U5(["受け渡しパネルのキャリアの高さを、<br/>手入力で決める・空にする"])
        U6(["AGV が測ったキャリアの高さを残す<br/>（新しい日時のものを使う）"])
        U7(["今の版と版の番号を読む"])
        U8(["キャリアの高さを読む"])
        U9(["公開中の版から下書きを作る"])
    end

    Maintainer --> U1
    Maintainer --> U5
    Maintainer --> U2
    Composer --> U2
    Composer --> U3
    Composer --> U4
    Composer --> U9
    TrafficA --> U6
    TrafficA --> U7
    TrafficA --> U8
    Others --> U7
```

- 下書きは検証しないで保存します（ラインを引いている途中は、成り立たない形になるため）。検証するのは、画面の「検証」と、公開するときです。どちらも `MapDraft.ToSnapshot` を通ります。
- 公開の流れ（下書きの番号の照合 → 停止中か → 検証 → `Publish` → `DeleteDraft` → 交通整理へ知らせる）は、組み立ての `MapPublisher` に書いてあります。マップの中にはありません。

## ドメインモデル

```mermaid
classDiagram
    class MapSnapshot {
        <<公開した版：検証済みで変更できない>>
        EntryHeadingOf(PanelId) Heading
        AllowsHeadingAt(PanelId, Heading) bool
    }
    class Panel {
        PanelId Id
        PanelType 種類
        bool 充電ピン
        LoweringHeading キャリアを下ろす角度
        bool IsDeadEnd 行き止まりか
    }
    class Connection {
        PanelId From
        PanelId To
        int 距離mm
        Heading 向き
        bool 一方通行
    }
    class MapDrawingState {
        <<Undrawn か Drawn>>
    }
    class MapDrawing {
        int パネルの一辺mm
        CrossPoint(PanelId) 十字の交点
    }
    class PanelPlacement {
        GridPosition 格子の位置
        CrossOffset 十字のずれ
        PanelOutline 装置・ステーションの外形
    }
    class PanelType {
        <<enumeration>>
        Normal 通常
        Transfer 受け渡し
        Standby 待機
        SpecialTransfer 特殊消耗品受け渡し
    }
    class MapDraft {
        <<下書き：届いたままの文字と数。検証しない>>
        int パネルの一辺mm
        DraftPanel[] パネル
        DraftConnection[] つながり
        FromSnapshot(MapSnapshot) MapDraft
        ToSnapshot(MapValidationOptions) MapSnapshotResult
    }
    class MapDraftState {
        int 番号
        DraftContent 保存してある下書き（ないこともある）
    }
    class MapSnapshotResult {
        bool IsValid
        MapValidationError[] 違反
    }
    class DraftCopies {
        <<写し：Contracts の internal>>
        ToDraft(Panel, PanelPlacement) DraftPanel
        ToPanel(DraftPanel) Panel
        ToPlacement(DraftPanel) PanelPlacement
        ToDraft(Connection) DraftConnection
        ToConnection(DraftConnection) Connection
    }
    class MapValidator {
        <<検証：Contracts の internal>>
        MapValidationOptions 離れ島を許すか、十字の最小の間隔
    }
    class CarrierHeightState {
        <<NoCarrierHeight か CarrierHeightSetting>>
    }
    class CarrierHeightSetting {
        int 高さmm
        CarrierHeightSource 出どころ（Measured／Manual）
        設定した日時
    }
    class CurrentMap {
        <<NoPublishedMap か PublishedMap>>
    }

    MapSnapshot "1" *-- "*" Panel
    MapSnapshot "1" *-- "*" Connection
    MapSnapshot "1" *-- "1" MapDrawingState
    MapDrawingState <|-- MapDrawing : Drawn
    MapDrawing "1" *-- "*" PanelPlacement : パネルごと
    Panel --> PanelType
    MapDraftState "1" *-- "0..1" MapDraft
    MapDraft ..> MapSnapshotResult : ToSnapshot
    MapDraft ..> DraftCopies : 値の型との写し
    MapSnapshotResult ..> MapSnapshot : 違反がなければ持つ
    MapSnapshot ..> MapValidator : 作るときに必ず通る
    CurrentMap ..> MapSnapshot : 公開中なら持つ
    CarrierHeightState <|-- CarrierHeightSetting
    CarrierHeightSetting ..> Panel : 受け渡しパネルごと
```

- `MapSnapshot` は、`MapSnapshot.Create`（検証つき）でしか作れません。違反はすべて集めて `MapSnapshotResult.Errors` で返します（例外にしません）。
- 行き止まりのパネル（受け渡し、待機）は、つながりが1本だけで、隣は通常パネル、一方通行にできません。特殊消耗品受け渡しパネルは行き止まりではなく、キャリアを下ろす角度が要り、充電ピンは置けません。
- 一方通行のせいで入れるのに出られない区画は、いつも違反にします。離れ島は、オプション（`RequireConnected`）を指定したときだけ違反にします。
- 描く情報があるときは、位置のないパネル、同じ格子の重なり、受け渡しパネルでないパネルの外形、十字の交点の間隔（位置から計算した距離と、つながりの距離の両方。ちょうどの値はよい）を確かめます。
- 公開した版で受け渡しパネルでなくなったパネルの高さは、公開のときに消します（あとで同じ ID の受け渡しパネルを置き直したときに、前の高さを使わないため）。
- AGV が測った高さは、今の設定より古い日時なら捨てます。手入力の高さは、日時を比べずにすぐ使います。

## オブジェクト

公開した版3と、下書きを保存したあとの、ある瞬間です（値は例）。

```mermaid
classDiagram
    direction LR

    class current["今の版 : PublishedMap"]
    class v3["版3 : MapSnapshot"] {
        パネル = 13枚
        つながり = 13本
    }
    class p6["P6 : Panel"] {
        種類 = Normal
        充電ピン = false
    }
    class d1["D1 : Panel"] {
        種類 = Transfer
        キャリアを下ろす角度 = 指定なし
    }
    class sb2["SB2 : Panel"] {
        種類 = Standby
        充電ピン = true
    }
    class c1["P6-D1 : Connection"] {
        距離mm = 1000
        向き = 180
        一方通行 = false
    }
    class pl1["D1 の描き方 : PanelPlacement"] {
        格子 = 列2、行3
        十字のずれ = 0、0
        外形 = 2000 × 1600
    }
    class h1["D1 の高さ : CarrierHeightSetting"] {
        高さmm = 320
        出どころ = Measured
        設定した日時 = 2026-12-05 09:12
    }
    class state["今の下書き : MapDraftState"] {
        番号 = 7
    }
    class draft["保存してある下書き : SavedMapDraft"] {
        保存した日時 = 2026-12-06 10:30
    }

    current --> v3
    v3 *-- p6
    v3 *-- d1
    v3 *-- sb2
    v3 *-- c1
    c1 --> p6 : From
    c1 --> d1 : To
    pl1 ..> d1
    h1 ..> d1
    state --> draft
```

## 主な型と入り口

| 置き場 | 型 | 役割 |
|---|---|---|
| 本体の直下 | `InMemoryMap.Create()` | DB に残さない窓口を作ります（テストと、DB を使わない組み立て）。 |
| Infrastructure | `MapDatabase.OpenAsync(configure, initialize, token)` | DB に残す窓口を開きます。DB を使える状態にしてから、一番新しい版とキャリアの高さを読みます。スキーマ名は `MapDatabase.Schema`。 |
| Application | `MapService`（internal） | `IMapEditor` の実装。今の版、版の番号、キャリアの高さを手元に持ちます。 |
| Application | `IMapRepository`（internal のポート） | 残す先。決まりごとは `MapService` が受け持ち、ここは読み書きだけです。 |
| Infrastructure | `DbMapRepository`、`InMemoryMapRepository`、`MapDbContext` | 残す先の実装（internal）。 |
| Contracts | `MapValidator`、`MapDrawingValidator`（internal） | 検証。`MapSnapshot.Create` から呼びます。 |
| Contracts | `DraftCopies`（internal） | パネル・描き方・つながりの、値の型と下書きの形（`DraftPanel`、`DraftConnection`）との写し。`MapDraft.FromSnapshot`・`ToSnapshot` と、DB の読み書きが使います。 |
| Infrastructure | `MapRows`（internal） | 下書きの形と DB の行（`PanelRow`、`ConnectionRow`）との写し。 |

- 写しは、向きごとに1つの関数にまとめています。値の型 ⇔ 下書きの形は `DraftCopies`、下書きの形 ⇔ DB の行は `MapRows` だけが受け持ち、DB に残した版は「値の型 → 下書きの形 → 行」「行 → 下書きの形 → 値の型」と通します。パネルの項目を足すときは、`Panel`（か `PanelPlacement`）、`DraftPanel`、`PanelRow` と、この2つの型の写しの関数（4つ）を直します。全項目の往復は `MapCopyTests` で確かめます。

## 公開しているインターフェース

- **`IMapStore`**（読む側。交通整理、配車など）
  - `Current`：今の版（`NoPublishedMap` か `PublishedMap`）。`CurrentVersion`：版の番号（まだなら 0）。
  - `CarrierHeightOf(panel)`：キャリアの高さ（`NoCarrierHeight` か `CarrierHeightSetting`）。
  - `SetCarrierHeightAsync(panel, heightMm, setAt, ct)`：AGV が測った高さ。結果は `CarrierHeightSaveResult`（`Saved`、古い測定で使わなかった `Superseded`、`NotTransferPanel`、`NoMap`）。読む口（`Current`、`CurrentVersion`、`CurrentProblems`、`CarrierHeightOf`）は待たずに返し、書く口は非同期です（2026-12-21。ロックを使わない形）。
- **`IMapEditor`**（編集する側。組み立てだけ。`IMapStore` を含みます）
  - `PublishAsync(snapshot, ct)`：次の番号の版として残し、今の版にします。
  - `SetManualCarrierHeightAsync`、`ClearManualCarrierHeightAsync`：結果は `CarrierHeightSaveResult`（`Saved`、`NotTransferPanel`、`NoMap`。人が入れたものは、いつも使う）。
  - `ReadDraftAsync`、`SaveDraftAsync(expectedRevision, draft, savedAt, ct)`、`DeleteDraftAsync`：下書きは1つだけ。番号が違えば `Stale` で断ります。
  - 書く口に渡す `CancellationToken` は、始める前に取り消せば行いません。始めたあとは、最後まで行います（途中でやめると、残したものと手元がずれるため）。
  - DB を使わない入り口：`InMemoryMap.Create()`（まだ公開していない）、`InMemoryMap.Create(snapshot)`（その版を 1 番として公開してある。待たずに作れる。テストの下ごしらえ用）。
- **値の型**：`PanelId`、`Heading`、`Panel`、`Connection`、`MapSnapshot`、`MapDrawing`、`MapDraft` と下書きの部品、`MapValidationOptions`、`MapValidationError`（`MapValidationErrorCode` は21種類）。
- 時刻は、呼ぶ側が引数（`setAt`、`savedAt`）で渡します。マップは時計を持ちません。
- 下書き（`MapDraft`）は、画面との JSON と、DB の `drafts.Content` の JSON に、同じ形のまま使っています。DB には、形の版の印を付けて残します（`{"format":1,"draft":…}`。`Infrastructure/StoredDraft.cs`）。印のない前の形は版1として読み、知らない版は推測で読まずに例外にします（推奨で決定。2026-12-21。覆せます）。項目の名前を変えるときは、版を上げて、前の版を読む道を足します。

## DB のテーブル（スキーマ `map`）

| テーブル | キー | 中身 |
|---|---|---|
| `versions` | `Version` | 公開した版（すべて残します）。パネルの一辺（mm）。 |
| `panels` | `Version` + `PanelId` | 版ごとのパネル。並び順、種類（`PanelType` の名前）、充電ピン、キャリアを下ろす角度、格子の位置、十字のずれ、外形（4つの数。なければ null）。 |
| `connections` | `Version` + `Order` | 版ごとのつながり。両端のパネル、距離、向き、一方通行。 |
| `carrier_heights` | `PanelId` | 受け渡しパネルごとの高さ（版とは別）。高さ、出どころ（`CarrierHeightSource` の名前）、設定した時刻（UTC）。人が手入力の高さを空にしたパネルは、出どころ `Cleared`（高さは 0）の行に空にした時刻を残し、それより古い AGV の測定を捨てます（同じ時刻なら使う。受け渡しパネルでなくなったら行ごと消す。2026-12-21）。 |
| `drafts` | `Id`（いつも 1） | 下書き。番号、保存した時刻、中身（JSON。消したあとは null）。 |

- DB に残す版は、描く情報を必ず持ちます（ないスナップショットを公開すると例外です）。
- マイグレーションは PostgreSQL 用だけで、今は `InitialMap` の1本です（`Infrastructure/Migrations`）。SQLite は今のモデルからテーブルを作ります。
- 開いたときは、一番新しい版だけを読み、もう一度検証します。今の検証の決まりに合わなくても、版は読み込みます（`MapSnapshot.Restore`）。合わないところは `IMapStore.CurrentProblems` で読めて、空でないあいだ、配車は運転をスタートさせません。公開し直すと空になります。交点の間隔は、公開したときの設定で確かめてあるので、読み直しでは確かめません（設定を変えても読めるように）。

## 1件ずつ行う作り（ロックを使わない）と後始末

- **ロックは使いません**（2026-12-21。ロックを使わない設計を Map で試したもの）。書き換えは、処理役（`Mailbox`。順番待ちの列から1件ずつ取り出して行う）が受け持ちます。版と高さの処理役と、下書きの処理役の2つがあり、下書きを残しているあいだも、版や高さを変えられます。
- 今の版、番号、キャリアの高さは、今の状態（`MapState`。ステートパターン）で持ちます。まだ公開していない（`NotPublishedState`。高さは `NoMap` で断る）か、公開した版がある（`PublishedState`。受け渡しパネルでなければ断り、古い測定は使わない）かで、判断を分けます。状態は変わらない値で、処理役が、残してから作り直したものと差し替えます。読む側は、今の状態をそのまま読み、待ちません。
- 残す先（`IMapRepository`）の版と高さの部分は版と高さの処理役だけが、下書きの部分は下書きの処理役だけが呼ぶので、メモリーの残す先もロックを持ちません。
- 処理役の仕事の中で、ほかの処理役やほかのコンテキストを待ちません（待ち合って止まらないように）。交通整理は、自分の処理の中で高さの書き込みを待ちますが、Map は交通整理を呼ばないので止まりません。

- **残してから、手元を変えます。** 残せなかったら（例外）、手元は変わりません。
- 公開では、受け渡しパネルでなくなったパネルの高さを1つずつ消してから、版を残します（2026-12-10 に決定）。高さを消せなければ、公開しません（版も番号も変えません。消せたぶんの高さは戻さず、測り直します）。この2つは1つのトランザクションではありません。途中で落ちたときの残りは、次に開いたとき（`MapService.LoadAsync`）に、今の版の受け渡しパネルでない高さを消して片づけます。
- ほかのコンテキストのロックは取りません。イベントも出しません。公開を交通整理へ知らせるのは、組み立ての `MapPublisher` です。
- 再起動のときは、DB から、一番新しい版、キャリアの高さ、下書きを戻します。

## テスト

- 場所：`tests/FlowHub.Map.Tests`
- 流し方：`dotnet test --project tests/FlowHub.Map.Tests`

| ファイル | 確かめること |
|---|---|
| `MapSnapshotTests`、`MapConnectivityTests`、`MapDrawingTests` | 検証の決まり（パネル、つながり、行き止まり、離れ島と一方通行、描く情報、十字の間隔） |
| `MapDraftValidationTests` | 下書きからスナップショットにするときの値の確かめ |
| `InMemoryMapTests` | 窓口（公開、版の番号、キャリアの高さ）。DB なし |
| `MapDatabaseTests`、`MapDraftStoreTests` | DB に残して開き直す（メモリ上の SQLite）。版、高さ、下書き |
| `HeadingTests`、`PanelIdTests` | 値の型 |

- PostgreSQL での確かめは `tests/FlowHub.IntegrationTests/MapDatabaseTests.cs` にあります（ふだんは流しません。流し方は [AGENTS.md](../../AGENTS.md)）。
