# FlowHub の画面（フロントエンド）

React + TypeScript で作り、Vite でビルドします。見た目は Tailwind CSS で書き、テストは Vitest で書き、画面を本物のブラウザーで開いて確かめる E2E テストは Playwright で書きます。部品は Storybook で、1つずつ確かめながら作ります。画面の仕様は [docs/screens.md](../docs/screens.md) にあります。

## 使い方

このディレクトリ（`frontend/`）で実行します。Node.js **v24.14.1** が要ります（`.nvmrc`。v24.15.0 は Windows で落ちることがあるので使いません。docs/development.md「Node の版」）。

| やること | コマンド |
|---|---|
| 初めに、パッケージを入れる | `npm ci` |
| E2E テストのブラウザー（Chromium）を入れる（初めてのときだけ） | `npx playwright install chromium` |
| 開発用のサーバーで画面を開く（先に、サーバーの Api を起こしておく。下の「サーバーとのつながり」） | `npm run dev` |
| サーバーなしで画面を開く（通信の部品をモックにする。下の「通信の部品とモック」） | `npm run dev:mock` |
| 型を確かめる | `npm run typecheck` |
| テストを流す | `npm test`（変更を見張って流し続けるときは `npm run test:watch`） |
| E2E テストを流す（サーバーの Api と開発用のサーバーは、テストが自分で起こす。.NET が要る） | `npm run e2e` |
| サーバーなしで E2E テストを流す（通信の部品をモックにする。.NET は要らない） | `npm run e2e:mock` |
| 文書（リポジトリの `.md`）の Mermaid の図が描けるかを確かめる | `npm run docs:diagrams` |
| ビルドする（`dist/` に出る） | `npm run build` |
| Storybook を開く（http://localhost:6006） | `npm run storybook` |
| Storybook をビルドする（`storybook-static/` に出る） | `npm run build-storybook` |

- Windows では、**ドライブ文字を大文字（`C:\`）にした場所** から流します。小文字の `c:\` から流すと、Vitest がすべてのテストで「suite not found」になって落ちます。VS Code の拡張機能（Vitest）から流すときも、リポジトリを `C:\` の形で開きます。
- VS Code では、上のコマンドをタスク（「画面: …」）からも流せます。デバッグの「Api + 画面」は、Api と開発用のサーバーを起こしてから、Edge で画面を開きます。

## ソースの構成

| フォルダー | 責務 |
| --- | --- |
| `src/app/` | アプリの組み立て、URL のルーティング、共通レイアウト |
| `src/pages/` | URL に対応する画面の構築 |
| `src/features/` | 搬送、AGV、地図、消耗品、アラーム、権限、ユーザー管理、運転状態 |
| `src/shared/` | 業務機能に依存しない UI 部品、ユーティリティー、通信処理 |
| `src/testing/` | テストのセットアップ、描画ヘルパー、通信の偽物 |
| `src/styles/` | グローバルスタイル |
| `e2e/` | Playwright による E2E テスト |

## サーバーとのつながり

画面は、サーバー（`src/FlowHub.Api`）と SignalR と HTTP でつながります（決まりは [docs/screens.md](../docs/screens.md) の「画面とサーバーの通信」）。

- 開発のときは、リポジトリの一番上で `dotnet run --project src/FlowHub.Api` を起こしてから、`npm run dev` で画面を開きます。開発用のサーバー（Vite）が、`/hubs`、`/system`、`/transports`、`/agvs`、`/agv-types`、`/agv-registrations`、`/configuration`、`/map/`、`/devices`、`/consumables` を Api（既定は `http://localhost:5020`）へ渡します。つなぐ先は、環境変数 `FLOWHUB_API_URL` で変えられます。
- Api を起こしていないときは、画面の下に「サーバーとつないでいます」の帯が出て、運転の切り替えは押せません。
- すべての画面が、サーバーとつないだデータで動きます。見本のデータ（`src/app/demo/`）は、Storybook とテストで使います。
- アプリの接続は `src/app/realtime/` で組み立てます。業務データの変換や操作の送信は各機能に置きます。テストや Storybook では `src/testing/` の `createFakeLink` を渡して動かします。
- E2E テストは、Api をポート 5199、開発用のサーバーを 5190 で起こします。Api の DB（SQLite）は `frontend/.e2e-data/` に置きます（開発用の DB とは分けている。git には入れない）。

## 通信の部品とモック

- 画面が外とやり取りする部品（ポート）は3つです。
  - `ServerLink`（`src/app/realtime/link.ts`）：画面の様子と、業務の操作
  - `IdentityClient`（`src/features/auth/identity.ts`）：本人情報、ログアウト、利用者とロールの管理
  - `SessionGuard`（同じ）：ログインが切れたときと、権限が足りなかったときの見張り
- 部品は、起動のときに `src/app/services/loadServices.ts` が **1か所で組み立て**、画面へ渡します（`ServerLink` は `App` の引数、ほかの2つは `IdentityContext`）。画面の部品は、本物かモックかを知りません。
- どちらを組み立てるかは、Vite の mode で選びます。
  - `npm run dev`・`npm run e2e`：本物（`createRealServices`。FlowHub.Api とつなぐ）
  - `npm run dev:mock`・`npm run e2e:mock`：モック（`.env.mock` の `VITE_SERVICES=mock`。`src/app/services/mock/`）
- モックは、画面の中だけの見本の世界（`mockWorld.ts`）を持ち、操作を受け付けるとその世界を変えて、サーバーと同じ形の様子を送り直します。管理者としてログインしたことになり、ログインの画面は通りません。読み込み直すと、はじめの見本に戻ります。
  - AGV が走る、搬送が進む、不足を判断する、といったサーバーの判断は真似ません（行き先を指定すると、すぐ着いたことにする）。
  - 本物の窓口や様子の形を変えたら、モックも合わせて直します（`src/app/services/mock/*.test.ts` と `e2e-mock/` で確かめる）。
- モックは本番のビルドには入りません（ビルドのときに `VITE_SERVICES` が決まり、読み込みが消えるため）。
- `npm run e2e:mock` は、モックの画面をポート 5191 で起こし、`e2e-mock/*.spec.ts` を流します。テストごとにページを開き直すので、はじめの見本から始まります。

## 決まりごと

- サードパーティーのライブラリは、基本的に使いません（サーバー側と同じ方針。AGENTS.md の「サードパーティーのライブラリ」を参照）。
- パッケージのバージョンは、`package.json` に **決まった版** で書きます（`^` や `~` を付けません）。
- Storybook のテレメトリ（利用状況の送信）は止めています（`.storybook/main.ts`）。
- テストを先に書きます（TDD）。テストのファイルは、テストする部品の隣に `*.test.tsx` で置きます。
  - テストは jsdom（ブラウザーの代わり）の中で動きます。部品を描いて押すときは、`src/testing/render.tsx` の `render`、`click`、`pressKey`、`hover` を使います（Testing Library は入れていません）。
  - 描く位置や状態の判断（標示灯の色など）は、部品から切り離した関数にして、そちらを細かくテストします。
- E2E テストは `e2e/*.spec.ts` に置きます。ふだんの `npm test` には含めません。画面をまたぐ流れ（メニューで移る、確かめる画面、URL に覚えたもの）、マップの操作（ドラッグ、拡大・縮小、カード、一覧）、スマートフォンの幅（`phone.spec.ts`。横にはみ出さない、下から出す欄）と、ブラウザーでエラーが出ないことを確かめます。
- 色と字は、デザインの試作の値を `src/styles/global.css` の `@theme` にまとめています。部品の中に色の値（`#23262B` など）を直接書かず、`bg-paper`、`text-graphite` のように名前で使います。

## 図（システム構成、ユースケース、ドメインモデル、オブジェクト）

運用・保守・管理者が使う画面です（React + TypeScript、Vite、Tailwind CSS）。様子はサーバーから SignalR で受け取り、操作は HTTP の窓口へ送ります。画面の仕様は [screens.md](../docs/screens.md) にあります。2026-12-08 時点のコードから描いています。

- 置き場所：`frontend/`
- サーバーなしで動かすモック（`npm run dev:mock`）を持ちます。モックは本番のビルドに入りません。

### システム構成

```mermaid
flowchart LR
    User["利用者（ブラウザー）"]

    subgraph frontend["frontend"]
        Main["main.tsx"]
        App["app<br/>App、router、screens、layouts（AppHeader、MainLayout、<br/>ConnectionBanner、StaleNotice）"]
        Realtime["app/realtime<br/>ServerLink（ポート）、signalRLink、useServer"]
        Services["app/services<br/>loadServices（本物かモックかを1か所で決める）、mock"]
        Pages["pages<br/>Map・Dispatch・Devices・Station・Consumables・Works・<br/>MapEdit・Fleet・ToolSettings・Users・ログイン・初期設定"]
        Features["features<br/>alarm・auth・dispatch・fleet・routing・<br/>system・tool・user-management・work"]
        Shared["shared<br/>api（CSRF つきの送り方）、components、realtime、utils"]
    end

    subgraph server["FlowHub.Api"]
        Http["HTTP の窓口"]
        Hub["/hubs/screen（SignalR）"]
    end

    Vite["Vite の開発用サーバー<br/>（/hubs、/system、/transports、/works … を Api へ渡す）"]

    User --> Main --> App
    App --> Pages --> Features --> Shared
    App --> Realtime
    App --> Services
    Realtime -->|"様子を受け取る"| Hub
    Features -->|"操作を送る"| Http
    Vite -.開発のとき.-> server
```

- 画面の部品は、通信が本物かモックかを知りません（`ServerLink` を `App` の引数で受け取る）。
- 届いた様子は、形を確かめてから使います。使えなければ前の様子のまま出し、上の帯の下に「表示は最新ではありません」と出します。

### ユースケース

```mermaid
flowchart LR
    Viewer["閲覧のみ"]
    Operator["運用"]
    Maintainer["保守"]
    Admin["管理者"]

    subgraph frontend["画面"]
        U1(["全体の様子（マップ）と AGV のカードを見る"])
        U2(["搬送の一覧を見る・取りやめる・やり直す・<br/>許可を頼み直す"])
        U3(["装置とストッカーを見る・段取り替えをする"])
        U4(["ステーションの在庫を見る・出庫する・<br/>要確認を直す"])
        U5(["消耗品を探す・指名する・手入力する"])
        U6(["運転状態を切り替える・緊急停止する"])
        U7(["AGV を操作する（コントロールステータス、<br/>復旧、マニュアル）"])
        U8(["マップを編集・公開する"])
        U9(["AGV と種類を登録する"])
        U10(["消耗品の構成を編集する"])
        U11(["ユーザーとロールを管理する"])
        U12(["メッセージを見る"])
        U13(["ワークの一覧を見る"])
        U14(["入庫したワークに指定する・優先度を変える・<br/>仮の ID を直す・取り除いたにする"])
        U15(["ワークの設定を編集する（装置のワーク、ローダー、<br/>レシピ、ワークのサイズ、フレームの種類）"])
    end

    Viewer --> U1
    Viewer --> U12
    Viewer --> U13
    Operator --> U2
    Operator --> U3
    Operator --> U4
    Operator --> U5
    Operator --> U6
    Operator --> U14
    Maintainer --> U7
    Maintainer --> U8
    Maintainer --> U9
    Admin --> U10
    Admin --> U11
    Admin --> U15
```

- ロールごとのパーミッションは変えられます。押せないボタンには、押せない理由を出します。
- ワークの画面（`WorksPage`。画面のキーは `works`、パーミッションは `viewWorks`）は、ワークの一覧と操作を受け持ちます。ワークの設定は、消耗品の構成の画面（`ToolSettingsPage`）のタブ（装置のワーク、ローダー、レシピ、ワークのサイズ、フレームの種類）で編集します。

### ドメインモデル

画面の中の主な型です（サーバーから届いた形を、画面で使う形にしたもの）。

```mermaid
classDiagram
    class ServerLink {
        <<interface：ポート>>
        connect(handlers)
        startSystem・stopSystem
        operateAgv・operateConsumables・
        operateConfiguration・operateWorks
        cancelTransport・retryTransport・
        retryTransferPermission …
    }
    class ServerHandlers {
        onConnection
        onSystemStatus・onAgvs・onMessages・onMap・
        onEquipment・onTransports・onConsumables・
        onFleet・onConfiguration・onWorks
        onUnreadable
    }
    class ServerView {
        <<useServer が持つ様子>>
        ConnectionState つながり
        SnapshotView 種類ごとの様子
        SnapshotKind[] 最新ではない種類
    }
    class SnapshotView {
        <<waiting・live・stale>>
        version 番号
    }
    class AgvDetail {
        AgvSerialNumber・位置・状態・コントロール・
        搬送・充電残量・待っているわけ
    }
    class Transport {
        番号・状態（queued・running・suspended）・
        種類と方式・搬送元から搬送先・必要時刻・
        AGV・段階・許可を断ったわけ
    }
    class WorksSnapshot {
        <<features/work/api/worksSnapshot>>
        version 番号
        WorkView[] ワークの一覧
        指定に使えるレシピとサイズ
    }
    class Permissions {
        <<パーミッションの集まり>>
    }
    class Route {
        screen 画面
        target 選んだもの（#/devices/BB0001 など）
    }

    ServerLink ..> ServerHandlers : 届いたものを渡す
    ServerHandlers ..> ServerView : useServer
    ServerView "1" *-- "*" SnapshotView
    SnapshotView ..> AgvDetail : toAgvDetails
    SnapshotView ..> Transport : toTransports
    SnapshotView ..> WorksSnapshot : parseWorks
```

### オブジェクト

運用の operator01 が搬送の一覧を開いていて、AGV の様子だけ読めなかった瞬間です（値は例）。

```mermaid
classDiagram
    direction LR

    class view["様子 : ServerView"] {
        つながり = connected
        最新ではない = agvs
    }
    class agvs["AGV の様子 : SnapshotView"] {
        版 = 56（前のまま）
    }
    class transports["搬送の一覧 : SnapshotView"] {
        版 = 23
    }
    class t13["#13 : Transport"] {
        状態 = running
        段階 = 搬送先で受け渡し中
        許可を断ったわけ = 空いているスロットが足りない
    }
    class route["今の画面 : Route"] {
        screen = transports
    }
    class perms["operator01 : Permissions"] {
        viewTransports、transportCancel、…
    }

    view *-- agvs
    view *-- transports
    transports ..> t13
```
