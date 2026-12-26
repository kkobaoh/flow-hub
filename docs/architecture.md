<!-- AGENTS.md から移した、構成のくわしい決まり。要点は AGENTS.md「プロジェクトの構成」。 -->

# プロジェクトの構成（モジュラモノリス）

将来、既存の AGV 搬送システムと統合し、ルート計算を置き換える可能性があります。このため、サーバーサイドは **コンテキストごとにプロジェクトを分けたモジュラモノリス** にし、ルーティングを取り外したり差し替えたりできるようにします。

## コンテキスト

| コンテキスト | プロジェクト | 責務 | 状態 |
|---|---|---|---|
| マップ | `FlowHub.Map` | マップの編集、検証、版の管理（スナップショット）、有効な版の公開 | 持つ |
| ルーティング | `FlowHub.Routing` | 1台の経路探索、移動コストの計算。マップは引数で受け取る | 持たない（計算だけ） |
| 全台の経路の計画 | `FlowHub.PathPlanning` | 全台の経路をまとめて計画する（時刻つきで先の AGV を避ける、パネルごとの通る順番）。AGV の位置などは引数で受け取る | 持たない（計算だけ） |
| 交通整理 | `FlowHub.Traffic` | パネルの予約、デッドロックの防止、走行の指示の分割と送信、位置の追跡、緊急停止 | 持つ |
| 配車 | `FlowHub.Dispatching` | 搬送の要求の受け付け、要求の間の調停（優先度の順、同じなら必要時刻の順）、AGV の割り当て、搬送の実行（状態遷移）、充電の判断、システムの運転状態（停止とスタート）、空の AGV を受け渡しパネルの手前へ「寄せておく」頼み（`IAgvApproaches`：見積もり、頼み、取りやめ。寄せた AGV は割り当ての候補のまま。上位との連携の先回りが使う）。**運ぶものを知りません** | 持つ |
| 受け渡す相手 | `FlowHub.Equipment` | AGV がものを受け渡す相手（装置、ステーション、ローダー）の登録（シリアルナンバー、受け渡しパネル、装置の種類）と、受け渡しのやり取り（搬送の許可を出す、完了を受ける）。受け渡しパネルが相手の間で重ならないことを、まとめて守る。装置を「使っている相手」（ワークの管理など）がいるあいだは、装置を消させない。消耗品の管理とワークの管理が参照する。受け渡しのやり取りは、**通信の口（受け渡しの窓口 `TransferDesk` とポート `ITransferGateway`）を Equipment が持ち**、許可を相手へ送って、完了を許可を出した要求元へイベント（`TransferReported`）で届ける。何を許可するかの判断と、完了で所在を変えることは、消耗品の管理とワークの管理が受け持つ（2026-12-09 に決定。WK-6） | 持つ |
| 消耗品の搬送計画 | `FlowHub.ToolPlanning` | 消耗品の搬送の優先度と必要時刻の計算、消耗品の種類でまとめること、届ける順番、頼んだ搬送の中身（画面の搬送の一覧のため） | 持つ |
| 消耗品の管理 | `FlowHub.Consumables` | 消耗品、在庫、所在、ストッカーの設定、不足と設定外の判断、段取り替え。消耗品のスタンダードの入れ物の記録（`ContainerLedger`。入れ物の ID・種類・所在と、許可に ID を添え完了で照合する受け渡し。2026-12-16） | 持つ |
| 利用者とロール | `FlowHub.Identity` | ログイン、利用者、ロールとパーミッション、操作がないままログインしておける時間、最初の管理者。画面とサーバーの通信で、ログインとパーミッションを確かめるもとになる | 持つ |
| 画面のメッセージ | `FlowHub.Notifications` | 画面で知らせるメッセージを残し、新しいほうから決まった件数を出す。何を知らせるか（イベントを文にすること）は組み立て（FlowHub.Api）の購読者が決める | 持つ |
| ワークの管理 | `FlowHub.Works` | ワーク、所在と進み具合、レシピ、装置のワークの設定（受け取る形と出す形、持てる数）、ローダー、装置とのやり取り（受け入れできる、加工が終わった、加工のリクエスト）、ワークの受け渡し（許可を出す、完了を受ける）。2026-12-07 に置き場所を決定。中身は docs/domain/works.md「ワーク搬送」。装置とローダーとの通信の形は未定なので、今は仮の相手（組み立ての `WorkEquipmentSimulator`）とやり取りする | 持つ |
| ワークの搬送計画 | `FlowHub.WorkPlanning` | ワークの搬送の優先度と必要時刻の計算、運ぶ先の装置と運ぶワークの選び方。知らせ（受け入れできる）を予約してから配車に頼む（受け渡しはワークの管理が受け持つ） | 持つ |
| 上位との連携 | `FlowHub.HostLink` | 上位システム（MES など）からの搬送の頼みの受け付けと、上位システムへの報告。搬送計画と同じ「頼み手」の層（2026-12-14 に決定）。種類ごと（ワーク、消耗品）のモードの型（`HostLinkMode`）と、**ワークのスタンダード**（受けた頼み、報告の帳面、AGV の警報と一覧）、**ワークのコネクテッドの「知らせを受けて待たせる」**（装置とローダーの知らせを受けるだけ受けて覚える、搬送先の装置が受け入れできない頼みと搬送元の装置の加工が終わっていない頼みを待たせる）と **先回り**（装置ごとの加工の時間の実績から終わる時刻を見積もり、配車へ、空の AGV を寄せておく頼みを出す。装置の待ち時間の実績）を持つ。**ワークのインテグレーテッドで上位とつなぐ、セルとしての窓口**（2026-12-15。設定 `HostLink:WorkHost` が `Linked` のとき。このシステムを1台の装置に見立て、上位からワークごとのレシピ・サイズ・優先度の指定を受けて、ワークの記録の窓口を呼び、ワークの入りと出・工程の進み具合・搬送の様子・警報・全体の状態を報告する。運転のスタートと停止は、ポート `IHostOperationSwitch` で、組み立てが配車の運転状態につなぐ。何をどこへ運ぶかは、ワークの搬送計画のまま）も持つ。**消耗品のスタンダード**（2026-12-16。入れ物（プレート）の搬送の頼みの受け付け・取りやめ・外へ出た知らせ・問い合わせ・報告。入れ物の記録と受け渡しは、消耗品の管理が持つ）も持つ。ワークと消耗品の窓口は、ロックの包み（`HostLinkLock`）、頼みの共通の決まり、進み具合の決まり、報告の帳面（`HostReportChannel`。連番を1つにつなげる）を分け合う。消耗品のコネクテッドと、インテグレーテッドの消耗品が上位と通信する口は、まだない（インテグレーテッドで上位とつながないときは、上位との連携を組み込まない）。中身は docs/domain/host-link.md「上位システムとの連携のモード（スタンダード、コネクテッド、インテグレーテッド）」「インテグレーテッドで上位と通信する（1台の装置として）」。通信の形（JSON、HTTP）は Gateway にある（docs/host-protocol.md。上位との連携は、通信の形を知らない） | 持つ |

依存の向き：

- **依存の向きの決まりのもとは、`tests/FlowHub.ArchitectureTests/ContextRules.cs` だけです。** プロジェクトごとに、役割（コンテキスト、BuildingBlocks、つなぎ、組み立て）と、参照してよい相手を書いてあります。アーキテクチャテストは、これをもとに、アセンブリが実際に使っている相手を確かめます。
- 依存の向きを変えるときは、構成の決めごとなので、ユーザーに確認してから `ContextRules.cs` を直します。文書に同じ表を写しません（ずれるため）。
- 下の図は、読むための絵です。決まりのもとではないので、`ContextRules.cs` と違っていたら図を直します。

```mermaid
flowchart TD
    Api["FlowHub.Api<br/>（組み立てとエントリーポイント。すべてを参照する。<br/>Simulator、Gateway、Notifications、Identity のほかは線を省略）"]
    Simulator["FlowHub.Simulator<br/>（装置・ステーション・上位システムの代わり）"]
    Gateway["FlowHub.Gateway<br/>（外部との窓口：AGV、上位システム、装置、ステーション）"]
    Client["clients/FlowHub.Client<br/>（配る DLL。DTO を持つ。netstandard2.0）"]
    ToolPlanning["ToolPlanning<br/>消耗品の搬送計画"]
    Consumables["Consumables<br/>消耗品の管理"]
    Works["Works<br/>ワークの管理"]
    WorkPlanning["WorkPlanning<br/>ワークの搬送計画"]
    HostLink["HostLink<br/>上位との連携"]
    Equipment["Equipment<br/>受け渡す相手"]
    Dispatching["Dispatching<br/>配車"]
    Traffic["Traffic<br/>交通整理"]
    Routing["Routing<br/>ルーティング"]
    PathPlanning["PathPlanning<br/>全台の経路の計画"]
    Map["Map<br/>マップ"]
    Notifications["Notifications<br/>画面のメッセージ"]
    Identity["Identity<br/>利用者とロール"]

    Api --> Simulator
    Api --> Gateway
    Gateway --> Traffic
    Gateway --> Map
    Gateway --> Consumables
    Gateway --> Dispatching
    Gateway -->|"DTO だけを使う"| Client
    Gateway -->|"上位との通信の形を写す"| HostLink
    Gateway --> Works
    Gateway --> Equipment
    Api -->|"購読者がイベントを文にして渡す"| Notifications
    Api -->|"ログインとパーミッションを確かめる"| Identity
    Simulator --> Consumables
    Simulator --> Dispatching
    Simulator --> Equipment
    Simulator -->|"仮の上位"| HostLink
    Simulator --> Works
    ToolPlanning --> Consumables
    Consumables --> Equipment
    ToolPlanning --> Equipment
    WorkPlanning --> Works
    WorkPlanning --> Equipment
    WorkPlanning --> Dispatching
    WorkPlanning --> Map
    HostLink --> Works
    HostLink --> Consumables
    HostLink --> Equipment
    HostLink --> Dispatching
    HostLink -->|"AGV の警報と AGV の一覧"| Traffic
    HostLink --> Map
    Works --> Equipment
    Works --> Dispatching
    Works --> Map
    Equipment --> Dispatching
    Equipment --> Map
    ToolPlanning --> Dispatching
    ToolPlanning --> Map
    Consumables --> Dispatching
    Consumables --> Map
    Dispatching --> Traffic
    Dispatching --> Map
    Traffic --> Routing
    Traffic --> PathPlanning
    Traffic --> Map
```

- 図の矢印は「参照してよい」向きです。イベントは、矢印と逆の向き（参照される側から、参照する側へ）に届きます。
- BuildingBlocks への線は、図では省いています（参照してよい相手は `ContextRules.cs`）。Notifications と Identity は、組み立て（FlowHub.Api）だけが参照します。

- **配車は、運ぶもの（消耗品やワーク）を知りません。** 搬送の要求は、運ぶものに依存しない汎用の形で受け取ります。
  - 要求には、要求元、運ぶものの参照（配車にとっては中身のわからない ID）、搬送元と搬送先、必要なキャリアの種類、まとめてよい組を表すキー、量、**優先度** と **必要時刻** を持たせます。
  - 要求の順は、**優先度**（生産を止めないための順位。1 が一番先）と **必要時刻**（いつまでに必要か）の2つで決め、**優先度を先に** 比べます。優先度が同じなら、必要時刻が早い順です。どちらも、運ぶものが違っても同じ尺度で比べられる値にします。配車は、この順に、移動コストも考えて割り当てます。
  - 優先度と必要時刻の計算は、運ぶものの事情を知っている **搬送計画のコンテキスト** が行います（消耗品では、優先度はストッカーの設定の装置ごとの優先度）。
  - 配車が公開するイベントには要求元を入れ、各コンテキストは自分が頼んだ搬送のイベントだけを処理します。
- **消耗品の管理を、ワーク管理に入れ替えたり、両立させたりできる** 構成にします。ワークを扱うときは、ワークの管理（`FlowHub.Works`）と `FlowHub.WorkPlanning` を加えるだけで、配車から下（交通整理、ルーティング、マップ）には手を入れずに済むようにします。

- Routing と PathPlanning 以外のコンテキストは、**`FlowHub.BuildingBlocks`** を参照してかまいません。**ルーティングと PathPlanning は BuildingBlocks にも依存しません。**
  - BuildingBlocks に入れるのは、**コンテキストの間のやり取りに使う技術的な部品だけ** です（`IIntegrationEvent`、`IEventSubscriber<T>`、`IEventPublisher`、イベントのメタデータ）。DDD の「設計の構成要素（Building Blocks）」とは別の意味です。
  - **ドメインの概念は入れません。** ID の型も、その概念を持つコンテキストの `Contracts` に置きます（`PanelId` はマップ、`AgvSerialNumber` は交通整理、`TransportId` は配車、`DeviceSerialNumber`・`StationSerialNumber`・`LoaderSerialNumber` は Equipment、`ConsumableId` は消耗品の管理、`WorkId` はワークの管理）。コンテキストの間では、この ID だけで指し合い、相手の内部の型は持ちません。
  - BuildingBlocks は、どのコンテキストも参照しません。

- **全台の経路の計画（PathPlanning）も、ほかのコンテキストに依存しません**（BuildingBlocks にも、ルーティングにも依存しません）。ルーティングと同じく、状態を持たない計算に限り、自分専用の入力の形（ノードと辺のグラフ、AGV の姿勢など）を持ちます。ルーティングを既存システムのルート計算に差し替えても、影響を受けないようにするためです。
  - 交通整理が、AGV の位置、渡した指示、止まっている AGV などを引数で渡して呼びます。計画から取り出した「パネルごとの通る順番」を守らせるのは、交通整理です。
- **ルーティングは、ほかのコンテキストに依存しません。** マップのコンテキストにも依存せず、マップは引数で受け取ります。状態を持たない計算に限ることで、予約や位置などの状態を一緒に移さずに取り外せるようにします。
  - ルーティングは自分専用の入力の形（ノードと辺のグラフ）を持ちます。マップのスナップショットからこの形に変換するのは、呼び出す側の役割です。
- **安全（AGV 同士の衝突の防止）は、ルーティングに頼りません。** 交通整理が、経路上のパネルを **すべて予約できたときだけ** 走行の指示を出すことで保証します。ルーティングは効率にだけ関わります。
  - ルーティングを何に置き換えても、安全は崩れず、効率が変わるだけで済むようにするためです（既存システムのルート計算は、予約済みのパネルを避ける入力を受け取れません）。
  - ルーティングの入力に「避けるパネル」は含めません。避けたいパネルがあるときは、呼び出す側がグラフから取り除いてから渡します。
- **マップは、変更できないスナップショットとして公開します。** 走行中にマップが書き換わって、予約の前提が崩れないようにするためです。版の編集と管理はマップのコンテキストが、どの版で動くか（版の切り替えのタイミング）は交通整理が受け持ちます。
- **AGV の状態（位置、充電残量、エラー）は交通整理が持ちます。** 配車は、交通整理からの通知を受けて参照します。充電に行かせるかどうかの判断は配車が行い、充電ポートまで動かすのは交通整理です。
- **ステーション** は仕様が変わりやすいため、仕様が固まるまでは消耗品の管理の中で、切り離して差し替えられる形にしておきます。独立したコンテキストにはしません。

## 新しい機能をどこに置くか

- 新しい機能を、別のプロジェクト（コンテキスト）に分けるか、既存のプロジェクトに足すかは、[docs/development.md](development.md) の「新しい機能をどこに置くか」の指標で決めます。
- 分けるか足すかは、構成の決めごとなので、ユーザーに確認してから決めます。

## ルール

- **1つのコンテキストを、1つのディレクトリ（`src/FlowHub.<コンテキスト>/`）と、その下の2つのプロジェクト** にします。
  - **本体（`FlowHub.<コンテキスト>`）**：`Domain`、`Application`、`Infrastructure` と、直下の入り口。中の型を置きます。
  - **Contracts（`FlowHub.<コンテキスト>.Contracts`）**：ほかのコンテキストに見せる型だけを置きます。本体を参照しません。
  - **ほかのコンテキストと、つなぎ（Gateway、Simulator）は、相手の Contracts だけを参照します。** 相手の入り口や窓口は、Contracts のインターフェース（`IRoutePlanner`、`IConsumablesStock`、`IAgvLink` など）で受け取り、本物は組み立て（`FlowHub.Api`）が作って渡します。本体まで参照する例外は、今はありません。例外を作るときは、ユーザーに確認してから `ContextRules.cs` に書きます。
  - Contracts の中の `internal`（外から作らせないコンストラクターなど）は、`InternalsVisibleTo` で本体とテストにだけ見せます。名前から決まる相手（自分のテストと、Contracts なら本体）は `src/Directory.Build.props` がまとめて付けます。csproj に書くのは、ほかに見せる相手（統合テストなど）だけです。
- ほかのコンテキストに公開するインターフェースと DTO だけを `public` にし、**それ以外は `internal`** にします。テストからは `InternalsVisibleTo` で参照します。
- コンテキストの中は、**`Contracts`（Contracts のプロジェクト）と、`Domain`、`Application`、`Infrastructure`（本体のプロジェクトのフォルダ）の名前空間** に分けます。層の間の依存の向きは「クリーンアーキテクチャ」の節に従います。
  - **`Contracts`**：ほかのコンテキストに見せる型（ID などの値の型、公開する形、窓口のインターフェース、イベント、ポート）。ドメインの型のうち、外に渡すと決めたものだけを置き、軽々しく変えません。
    - Contracts の型は、本体の型（`Domain` など）を使えません。値の型を作るときの検証に要る部品は、Contracts に `internal` で置きます（例：`MapValidator`）。
  - **`Domain`、`Application`**：中の型（`internal`）。自由に直せます。
  - **`Infrastructure`**：DB や通信の実装（`internal`）。外に見せるのは、DB を開く入り口（`…Database`）だけです。
  - **本体の直下（`FlowHub.<コンテキスト>`）**：入り口など、技術的に要るものだけ（DB を使わない窓口を作るクラス、計算を始めるクラスなど）。
  - Contracts と直下、Infrastructure の公開の決まりは、アーキテクチャテストで守らせます。
- コンテキストの間の依存と、層の間の依存は、**アーキテクチャテストで機械的に守らせます**。
- DB は、**コンテキストごとに PostgreSQL のスキーマを分けます**。ほかのコンテキストのテーブルは直接読みません。
- DB とのやり取りには **EF Core** を使います。本番は **PostgreSQL**、テストとデバッグは **SQLite** で、設定で切り替えます。
  - 例外は、**どのサーバーが主か** を残すスキーマ `server` です。どのコンテキストのものでもないので、組み立て（`FlowHub.Api` の `Redundancy/`）が持ちます。PostgreSQL では、コンテキストの DB はすべて、主だけがつなげるつなぎの元（`PrimaryFence`）を通して開きます（2026-12-26）。
  - SQLite にはスキーマがないので、**コンテキストごとに別の DB ファイル** にします。
  - マイグレーションは **PostgreSQL 用だけ** 作ります。SQLite は、今のモデルからテーブルを作ります（`EnsureCreated`）。
    - **本番の DB に入れるまでは、ふだんの作業ではマイグレーションを作りません**（モデルだけを直す。ユーザーが決定、2026-12-19）。コンテキストごとに、今のモデルから作る **最初の1本（`Initial<コンテキスト>`）だけ** を持ちます（当てた DB がなければ、履歴に意味がないため。2026-12-08）。
    - 最初の1本を作り直すのは、**PostgreSQL の統合テストを流す前** と、**本番に入れる前** です。統合テストの `MigrationsUpToDateTests` が、モデルとマイグレーションのずれ（`HasPendingModelChanges()`）をコンテキストごとに確かめるので、落ちたコンテキストだけ作り直します。作り直したら、統合テストで確かめます。
    - **本番に入れたあとは、足すだけ** にし、まとめ直しません。本番に入れた版を出したときに `scripts/freeze-migrations.ps1` で固め、`ReleasedMigrationsTests` で守ります（足し方は docs/update.md。2026-12-22）。
    - PostgreSQL のマイグレーションは、**起動では当てません**。`FlowHub.Api --migrate`（`Database/DatabaseMigrations.cs`）で、全部のコンテキストに当てます。DB を持つコンテキストを足したら、`DatabaseMigrations` の一覧にも足します（足し忘れはテストが見つける）。
    - SQLite の開発用の DB は、モデルを変えたら作り直します（前の版の DB を移す処理は書きません）。
    - マイグレーションを作る道具（`dotnet-ef`）は、リポジトリのローカルツールです（初めて使うときは `dotnet tool restore`）。
    - 作り直し方（コンテキストごと。リポジトリのルートで）：
      1. `src/FlowHub.<コンテキスト>/FlowHub.<コンテキスト>/Infrastructure/Migrations/` を消し、`dotnet build src/FlowHub.Api` でビルドし直す（消す前のビルドが残っていると、古いマイグレーションを見てしまう）。
      2. `dotnet ef migrations add Initial<コンテキスト> --project src/FlowHub.<コンテキスト>/FlowHub.<コンテキスト> --startup-project src/FlowHub.Api --context <コンテキスト>DbContext --output-dir Infrastructure/Migrations --no-build`
      3. コード分析の指摘（CA1861。定数の配列を引数に渡す）が出たら、配列を `private static readonly string[]` の欄に出します（振る舞いは同じ）。
    - **エンティティの設定は、属性と Fluent API で分担します**（ユーザーが決定、2026-12-21）。
      - 行のクラスの属性：テーブル名 `[Table]`、主キー `[Key]`・`[PrimaryKey]`、列の長さ `[MaxLength]`、番号を自動で振らない `[DatabaseGenerated(DatabaseGeneratedOption.None)]`、索引 `[Index]`、同時に書き換えた検出 `[ConcurrencyCheck]`。
      - `OnModelCreating`：スキーマ `HasDefaultSchema`、表のつながり（外部キーと削除のときの扱い。行のクラスは相手への参照を持たないので、属性では書けない）、既定値、初期データ、値の変換。
      - 同じ設定を両方に書きません（両方にあると Fluent API が優先され、どちらが効いているか読み取りにくいため）。
    - DbContext は、コンテキストの `Infrastructure` に `internal` で置きます。組み立て側には、DB の設定を受け取って開く入り口（例：`MapDatabase.OpenAsync`）と、作りだけを見る・当てるために開く入り口（`OpenSchema`）だけを公開します。
  - DB に頼む検索は単純に保ちます（DB の種類による違いを避けるため）。
  - DB を使うテストは、基本的に **SQLite** で流します。テストは、できるだけ **軽く、たくさん回せる** ように保ちます。
  - **ローカルの PostgreSQL** を使うのは、**最後の統合テストだけ** です。
    - 統合テストは `tests/FlowHub.IntegrationTests` に置きます。ふだんの `dotnet test` には **含めません**（PostgreSQL なしで軽く回せるようにするため）。
    - 流すときは `dotnet test --project tests/FlowHub.IntegrationTests -p:RunIntegrationTests=true` とします（`scripts/check.ps1 -Integration` でも流せます）。DB の部分（テーブルの作り）を変えたとき、push する前に、最初の1本を作り直してから流します。
    - **社内の CI では必ず流します**（2026-12-22 にユーザーが決定）。`scripts/integration-tests.ps1` が、使い捨ての PostgreSQL を一時フォルダーに作って流し、終わったら消します（CI の機械には PostgreSQL のプログラムだけを入れておく。Docker もパスワードも要らない）。手元でも同じものを使えます。
    - 接続文字列は **ユーザーシークレット** に置きます（リポジトリに入れないため）。雛型は `tests/FlowHub.IntegrationTests/secrets.template.json`、使い方は同じディレクトリの `README.md` にあります。環境変数があれば、そちらを優先します。
      - 設定のしかた：`dotnet user-secrets set "Postgres:ConnectionString" "Host=localhost;..." --project tests/FlowHub.IntegrationTests`
  - **応答時間を測るテスト**（`tests/FlowHub.PerformanceTests`）も、ふだんの `dotnet test` には含めません。全台の計画や AGV・画面の処理を変えたとき、push する前に `dotnet test --project tests/FlowHub.PerformanceTests -c Release -p:RunPerformanceTests=true` で流します（目標は docs/domain/system.md の「応答時間」）。
- **プルリクエストの前に `scripts/check.ps1` を流します**（サーバーのビルドとテスト、画面の型チェック・テスト・ビルド・E2E（モック）、文書の図が描けるか）。社内の CI ができたら、プルリクエストのときに同じスクリプトを呼びます。くわしくは docs/development.md の「プルリクエストの前の確かめ」。
- `FlowHub.Api` は、各コンテキストの組み立てとエントリーポイントだけを担当します。
- `FlowHub.Simulator` は、本物の通信ができるまで、装置・ステーション・上位システムのポートを仮に実装するシミュレーターです（コンテキストではありません）。搬送の頼みと報告の相手の、仮の上位（`HostSimulator`。設定の `Simulator:UseHost`）も持ちます。参照するのは `FlowHub.Api` だけです（参照してよい相手は `ContextRules.cs`）。
- `FlowHub.Gateway` は、**外部との窓口**（AGV、上位システム、装置、ステーション）です（コンテキストではありません）。通信の形（`clients/FlowHub.Client` の DTO、JSON）を、コンテキストの公開の形（交通整理の `AgvLink`、上位との連携の `IHostWorkLink` など）に写して渡し、ポートの本物の実装（上位へ報告を送る `HttpHostReportSink` など）を持ちます。参照するのは `FlowHub.Api` だけです（参照してよい相手は `ContextRules.cs`）。
  - 上位システムとの通信の形は docs/host-protocol.md、AGV との通信の形は docs/agv-protocol.md にあります。
  - コンテキストは、外の通信の形（DTO、JSON）を知りません。交通整理は、AGV とやり取りするための公開の形（`AgvOutgoingCommand`、`AgvReport` など）と入り口（`AgvLink`）だけを見せ、内部の型は出しません。
  - 受け付けなかった通信（読めない通知など）は、Gateway が決めた口（`IGatewayAlerts`）で知らせます。ログに残すことと画面で知らせる文は、組み立て（`FlowHub.Api` の `GatewayAlerts`）が受け持ちます。Gateway は画面のメッセージ（Notifications）を参照しません。
- **`clients/`** には、AGV と装置に配る DLL（`FlowHub.Client`。1つの DLL で、使うメソッドで AGV 用か装置用かを分ける）を置きます。
  - **今はまだ取り込んでいません**（置き場とビルドの設定だけを用意しています）。それまでは、Gateway の `AgvMessages` が AGV の JSON を読み書きしています。
  - フレームワークは **netstandard2.0** です。配るのは DLL のファイルです。
  - **DTO はクライアントが持ちます**。サーバーは `FlowHub.Gateway` だけが `FlowHub.Client` を参照し、DTO だけを使います（クライアントの実装は使いません）。
  - 既存のクライアントを取り込むので、**既存の決まりのまま** ビルドします。`clients/Directory.Build.props` と `clients/Directory.Packages.props` で、このリポジトリの共通の設定（警告をエラーにする、コード分析、パッケージのバージョンの一元管理）を受け継がないようにしています。
  - `clients/` は `src/` を参照しません（アーキテクチャテストで守らせます）。

### コンテキストの中（配車の例）

どのコンテキストも、ディレクトリの下に、本体と Contracts の2つのプロジェクトを持ち、同じフォルダ（名前空間）に分けます。配車を例にします。

```
FlowHub.Dispatching/              コンテキストのディレクトリ
  FlowHub.Dispatching.Contracts/    Contracts のプロジェクト：ほかのコンテキストに見せる型（public）
    TransportId.cs                    ID などの値の型
    TransportOrder.cs                 外に渡すと決めた形
    IDispatchingService.cs            窓口のインターフェース
    DispatchingEvents.cs              イベント
  FlowHub.Dispatching/              本体のプロジェクト
    Domain/                           中の判断と計算（internal）
      Transport.cs
    Application/                      中の窓口とポート。ロック、後始末、決まりごと
      DispatchingService.cs
    Infrastructure/                   DB の実装（internal）。外に見せるのは DispatchingDatabase だけ
      Migrations/
```

- 相手の入り口や窓口を、Contracts のインターフェースで受け取る例（本物は組み立てが作って渡す）：
  - 交通整理は、経路の計算を `IRoutePlanner`、`IPathPlanner` で受け取る（本物は `RoutePlanner`、`PrioritizedPlanner`）。
  - 消耗品の搬送計画は、消耗品の管理を、役割ごとに分けた4つの口で受け取る：構成（`IConsumablesLayout`）、不足と回収の判断・在庫・予約（`IConsumablesStock`）、人の操作（`IConsumableRecordDesk`）、プレート（`IPlateTransports`）。本物は、どれも `ConsumablesService`。
  - ワークの記録も、役割ごとに分けた5つの口で受け取る：読むだけ（`IWorkRecords`）、装置とローダーの知らせ（`IWorkSignals`）、指定（`IWorkDesignationDesk`）、記録を直す（`IWorkRecordDesk`）、知らせの予約（`IWorkReservations`）。まとめた `IWorkLedger` は、作る側と組み立てだけが使う。
  - Gateway は、交通整理の AGV とのやり取りの入り口を `IAgvLink` で受け取る（本物は `AgvLink`）。
  - Simulator は、通知を送る先を自分のポート（`ISimulationTarget`）で受け取る（消耗品の管理に渡す部品は、組み立ての `ConsumablesSimulationTarget`）。

| 置き場 | 置くもの | 公開 | 変えるとき |
|---|---|---|---|
| Contracts のプロジェクト | ほかのコンテキストに見せる型：ID などの値の型、外に渡すと決めた形、窓口のインターフェース、イベント、組み立てが差すポート | public | 使う側への影響を考える（軽々しく変えない） |
| `Domain/` | 判断と計算（副作用なし） | internal | 自由に直せる |
| `Application/` | 窓口の実装、ロック、後始末、残す先のポート | internal（組み立てが作る窓口だけ public） | 自由に直せる |
| `Infrastructure/` | DB や通信の実装 | internal（DB を開く入り口 `…Database` だけ public） | 自由に直せる |
| 本体の直下 | 入り口（DB を使わない窓口を作るクラス、DB を使わないときの実装、計算を始めるクラス） | public | 使う側への影響を考える |

配車コンテキストでは、次のように型を参照します。矢印は、参照する側から参照される側へ向かいます。

```mermaid
flowchart LR
    Caller["ほかのコンテキスト"]
    subgraph Dispatching["配車コンテキスト"]
        I["Infrastructure<br/>DB への読み書き"]
        A["Application<br/>処理の進行と保存の指示"]
        D["Domain<br/>業務上の判断と状態遷移"]
        C["Contracts<br/>公開窓口・ID・データ型・イベント"]
        I -->|"保存用インターフェースを実装する"| A
        A -->|"搬送の状態遷移を依頼する"| D
        A -->|"公開窓口を実装する"| C
        D -->|"搬送 ID などを使う"| C
        I -->|"公開する型を使う"| C
    end
    Caller -->|"公開窓口を使う"| C
```

実行時には、Application の `DispatchingRegistry` が `IDispatchingRegistryRepository` を通して保存を依頼し、Infrastructure が DB に書き込みます。保存用インターフェースを Application が定義するため、コードの依存は図のとおり Infrastructure から Application に向かいます。

- 名前空間は、プロジェクトとフォルダに合わせます（例：`FlowHub.Map.Contracts`、`FlowHub.Map.Application`）。
- Routing と PathPlanning は、状態を持たない計算だけなので、`Application/` と `Infrastructure/` を持ちません。本体の直下の `RoutePlanner`、`PrioritizedPlanner` が計算を始める入り口で、中の部品は `Domain/` に置きます（Routing とマップは、今は `Domain/` に置く部品がありません）。
- アーキテクチャテストで、次を守らせます。
  - コンテキストのディレクトリには、本体と Contracts の2つのプロジェクトだけを置く
  - Contracts の名前空間の型は、Contracts のプロジェクトにだけ置く
  - 参照してよいのは、相手の Contracts だけ（例外は `ContextRules.cs` に書いた相手）
  - 本体の直下の公開の型は入口のクラスだけ（インターフェース、record、enum、struct は Contracts に置く）
  - `Infrastructure/` が公開するのは、DB を開く入り口だけ
  - 使う側（`FlowHub.Api`、Gateway、Simulator）が使う `Infrastructure/` の型も、DB を開く入り口だけ
  - ほかのコンテキストに見せる値の型は struct にしない（`default` で検証を通らずに作れるため）
  - Contracts の型は、null で意味（「なし」「わからない」など）を表さない（null になりうる項目を置かず、状態ごとの型で表す）
  - 層の間の依存の向き
- 利用者とロール（Identity）は、管理の操作（管理者か確かめる → 重なりや最後の管理者を確かめる → 書き込む）を1つの DB のトランザクションにするため、**作業の単位のポート**（`Application/IIdentityRepository.cs` の `IIdentityWork`）を使います。
  - Application が `BeginAdministrationAsync` で作業を始め（トランザクションを開き、管理者のロールの行を押さえる）、読んで、決まりごとで判断し、書いて、`CommitAsync` で確定します。確定しないまま閉じたら、書いたものは捨てます。
  - 利用者の書き換えは、読んだときの版を確かめて書きます。ほかで書き換わっていたら（ログインの失敗の数え直しなど）、操作をはじめからやり直します。
  - 決まりごとは Application（`UserLoginService`、`FirstAdministratorService`）と Domain に、DB とのやり取りは Infrastructure（`DbIdentityRepository`）に置きます。

## コンテキストの間のやり取り

- **頼みごとは「呼び出し」で、結果の知らせは「イベント」で** 行います。
  - 依存している相手へは、公開インターフェースを呼び出します。
  - 依存されている相手へ知らせるとき（依存の向きの都合で呼び出せないとき）だけ、イベントを使います。**イベントは最小限** にし、それ以外は普通の呼び出しにします。
- イベントは、**公開する側のコンテキストの公開インターフェースに定義** します。購読する側はもともと公開する側に依存しているので、参照は依存の向きのままで循環しません。
- **C# の `event`（デリゲート）は使いません。** イベントは過去形の名前の `record` にし、購読は `IEventSubscriber<TEvent>` を実装したクラスで行います。IDE の「実装へ移動」で購読者を、「すべての参照を検索」で公開している箇所を追えるようにするためです。
- **購読の登録は、DI の自動スキャンを使わず、コンテキストごとに1つのファイル（`Subscriptions.cs`）に明示的に書きます。** 登録は起動のときだけで、組み立てを終えたら固めます（`InProcessEvents.Freeze`。道具やテストが足したい購読は、起動の口 `FlowHubSystem.StartAsync` に渡す。2026-12-21）。
- **流れは1か所に書きます。** 搬送の流れは、配車の中で「搬送」の状態遷移として明示します。イベントは状態遷移への入力としてだけ使い、**イベントを受けて別のイベントを連鎖させる作りは避けます**。
- すべてのイベントに **`EventId`、`CorrelationId`（一連の流れの ID。例：搬送 ID）、`CausationId`（直接のきっかけの ID）** を持たせ、ログに出します。相関 ID は `CorrelationIds.Of`（BuildingBlocks）で作ります（文字を組み立てない。2026-12-21）。トレースには .NET 標準の `Activity` を使います。
- 届け方は、イベントの公開と購読をインターフェースで抽象化したうえで、**最初は「DB のコミット後に、プロセス内で届ける」実装** にします。必要になったら、失われない **アウトボックス方式** に差し替えます。公開する側の口は `IEventPublisher`、届ける側の口は `IEventDelivery` で、組み立ては届ける側の口だけを使います（差し替えるのは、この口の実装。2026-12-21）。
  - このため、**購読する側は、同じイベントが2回届いても結果が変わらないように（冪等に）** 作ります。
  - コンテキストをまたぐ更新は、1つのトランザクションにまとめず、**イベントによる結果整合** にします。
- アーキテクチャテストで、次のルールを守らせます。
  - 購読してよいのは、依存してよい相手のイベントだけ
  - イベントを公開できるのは `Application` の層だけ
  - 公開されているのに、誰も購読していないイベントがない

## ディレクトリとビルド

- ディレクトリの一覧は、[docs/development.md](development.md) の「ディレクトリ」にあります。コンテキストのプロジェクトは `src/FlowHub.<コンテキスト>/` の下の本体と Contracts、テストは `tests/FlowHub.<コンテキスト>.Tests`、画面は `frontend/` です。
- サーバーサイドは **ASP.NET（.NET 10）** です。
- テストフレームワークは **xUnit v3** を使います。テストの実行基盤は **Microsoft Testing Platform** です（`global.json` で指定）。`dotnet test` で全テストを実行します。
- テストがまだないテストプロジェクトには、csproj に `<AllowNoTests>true</AllowNoTests>` を付けます（0件でも失敗扱いにしないため）。**テストを書いたら外します。**
- 共通のビルド設定は `Directory.Build.props` に置きます（**警告はエラーとして扱います**）。テストプロジェクトの共通設定は `tests/Directory.Build.props` に置きます。イベントの公開先（`IEventPublisher`）の偽物は `tests/Shared/EventPublishers.cs` にあり、csproj で `UseSharedEventPublishers` を `true` にしたテストが取り込みます。ランダムなマップの生成器は `tests/Shared/RandomMaps.cs` にあり（本物のマップの型にするのは `RandomMapSnapshots.cs`。`UseSharedRandomMapSnapshots`）、同じように `UseSharedRandomMaps` で取り込みます（種から決まる、必ず正しいマップ。どのコンテキストの型も使わない）。ふだんは種 60 個で、多く試すときは環境変数 `FLOWHUB_RANDOM_MAPS` で数を決めます（例：`FLOWHUB_RANDOM_MAPS=2000 dotnet test --project tests/FlowHub.Routing.Tests`）。失敗したら、文に出る種とマップを、固定のテストに書き写します。
- NuGet パッケージのバージョンは、`Directory.Packages.props` で **一元管理** します。各プロジェクトには、バージョンを書きません。
- プロジェクトを足したり、依存の向きを変えたりしたときは、`ContextRules.cs` を直します（`src/` のプロジェクトがすべて載っていないと、アーキテクチャテストが落ちます）。
- フロントエンドは React + TypeScript で作り、ほかのサードパーティーのライブラリは基本的に使いません（サーバー側と同じ方針）。画面のリアルタイム更新には SignalR を使います。画面の仕様は docs/screens.md にまとめます。
  - フロントエンドは **`frontend/`** に置きます。ビルドは **Vite**、見た目は **Tailwind CSS**、テストは **Vitest**、E2E テストは **Playwright**、部品の確かめは **Storybook** です。使い方は `frontend/README.md` にあります。
  - 画面のデザインの試作は、Artifact の「FlowHub 画面デザイン」にあります（https://claude.ai/artifact/WCtJNB5UUes8dXfkJBKxXf）。実装は、この試作をもとに進めます。
