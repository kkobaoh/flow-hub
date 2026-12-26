# FlowHub の画面（フロントエンド）

React + TypeScript で作り、Vite でビルドします。見た目は Tailwind CSS で書き、テストは Vitest で書き、画面を本物のブラウザーで開いて確かめる E2E テストは Playwright で書きます。部品は Storybook で、1つずつ確かめながら作ります。画面の仕様は [docs/screens.md](../docs/screens.md) にあります。

## 使い方

このディレクトリ（`frontend/`）で実行します。Node.js **v24.14.1** が要ります（`.nvmrc`。v24.15.0 は Windows で落ちることがあるので使いません。docs/development.md「Node の版」）。

| やること | コマンド |
|---|---|
| 初めに、パッケージを入れる | `npm ci` |
| E2E テストのブラウザー（Chromium）を入れる（初めてのときだけ。入れられない環境では、入っている Chromium の場所を環境変数 `PLAYWRIGHT_CHROMIUM_PATH` に置く。docs/development.md） | `npx playwright install chromium` |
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
| `src/features/` | 搬送、AGV、地図、消耗品、ワーク、アラーム、権限、ユーザー管理、運転状態 |
| `src/shared/` | 業務機能に依存しない UI 部品、ユーティリティー、通信処理 |
| `src/testing/` | テストのセットアップ、描画ヘルパー、通信の偽物 |
| `src/styles/` | グローバルスタイル |
| `e2e/` | Playwright による E2E テスト（本物の Api とつなぐ） |
| `e2e-mock/` | Playwright による E2E テスト（通信の部品をモックにする） |

フォルダーごとのくわしい責務は、下の「[フォルダーごとの責務](#フォルダーごとの責務)」にあります。

## サーバーとのつながり

画面は、サーバー（`src/FlowHub.Api`）と SignalR と HTTP でつながります（決まりは [docs/screens.md](../docs/screens.md) の「画面とサーバーの通信」）。

- 開発のときは、リポジトリの一番上で `dotnet run --project src/FlowHub.Api` を起こしてから、`npm run dev` で画面を開きます。開発用のサーバー（Vite）が、`/identity/`、`/hubs`、`/system`、`/transports`、`/agvs`、`/agv-types`、`/agv-registrations`、`/configuration`、`/map/`、`/devices`、`/consumables`、`/works`、`/messages` を Api（既定は `http://localhost:5020`）へ渡します。つなぐ先は、環境変数 `FLOWHUB_API_URL` で変えられます。
- Api を起こしていないときは、画面の下に「サーバーとつないでいます」の帯が出て、運転の切り替えは押せません。
- すべての画面が、サーバーとつないだデータで動きます。見本のデータ（`src/app/demo/`）は、Storybook とテストで使います。
- アプリの接続は `src/app/realtime/` で組み立てます。業務データの変換や操作の送信は各機能に置きます。テストや Storybook では `src/testing/` の `createFakeLink` を渡して動かします。
- E2E テストは、Api をポート 5199、開発用のサーバーを 5190 で起こします。Api の DB（SQLite）は `frontend/.e2e-data/` に置きます（開発用の DB とは分けている。git には入れない）。Api のログは、テストの出力には出さず、`frontend/.e2e-logs/api.log` に書き出します（流すたびに書き直す。git には入れない）。E2E がたまに落ちたときは、その回のログをここで読みます（設定の保存を版で断ったかなど。2026-12-20）。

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
  - はじめの見本は、インテグレーテッドの現場です。URL に `?host=standard` を付けると、ワークの搬送が上位と連携している現場（スタンダード。ワークの中身は送らず、上位の役割の操作は `hostRole` で断る。中断した上位の頼みの搬送 #21 があり、やり直しは `hostRequested` で断って、取りやめは受ける）、`?host=standardDisconnected` を付けると、そのうえで上位との通信が切れている見本で動きます（`mockWorld.ts` の `MockHost`。例：`http://localhost:5173/?host=standard#/works`）。`?host=consumableStandard` を付けると、消耗品の搬送がスタンダードの現場です（入れ物 3つ：ステーション、AGV の中、所在不明。入れ物の搬送 #31。様子 `containers`）。`?host=connected` を付けると、ワークの搬送がコネクテッドの現場です（加工中で、終わる見込みのある装置。加工が終わって取りに来るのを待っているワーク。待たせている上位の頼み（行の「取りやめ」で取りやめられる）。先回りで寄せている AGV。待ち時間の実績。様子 `workWatch`）。`?host=cell` を付けると、上位とつなぐインテグレーテッドの現場です（1台の装置として上位と通信する。入庫の指定は上位がするので、画面からの指定は断る。上位が入庫の前に指定したワーク W-0302、だれが運転を止めたか）。`?host=cellDisconnected` は、そのうえで上位との通信が切れている見本です（切れているあいだだけ、画面で指定できる）。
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
- E2E テストは `e2e/*.spec.ts` に置きます。ふだんの `npm test` には含めません。**サーバーの状態（設定、記録、運転状態、AGV）を変える spec は、1つずつ流します**（`playwright.config.ts` の `changes`。新しい spec が状態を変えるなら、そこに足す。見るだけのものは並べて流す。2026-12-23）。敵対するテスト（`adversarial.spec.ts`。競合と連打、通信の異常、不正な入力と権限、現場からの変な知らせ）は、ほかの E2E が使わないタブ（ワークのサイズ）だけを使い、ファイルの中は順に流します（2026-12-20）。画面をまたぐ流れ（メニューで移る、確かめる画面、URL に覚えたもの）、マップの操作（ドラッグ、拡大・縮小、カード、一覧）、スマートフォンの幅（`phone.spec.ts`。横にはみ出さない、下から出す欄）と、ブラウザーでエラーが出ないことを確かめます。
- 色と字は、デザインの試作の値を `src/styles/global.css` の `@theme` にまとめています。部品の中に色の値（`#23262B` など）を直接書かず、`bg-paper`、`text-graphite` のように名前で使います。

## 文と言語

画面は日本語と英語で切り替えられます（仕様と英語の用語は [docs/screens.md](../docs/screens.md) の「言語」）。`src/shared/i18n/language.ts` の関数を使い、文は使う所に2つ並べて書きます（文に名前を付けた辞書のファイルは作りません。日本語を直すときに、英語も同じ所で目に入るようにするため）。

- `say({ ja: '停止中', en: 'Stopped' })`：今の言語の文にします。片方を書かなければ、型の誤りになります。**描くとき（関数の中）に呼びます。** ファイルを読み込むときに呼ぶと、前の言語のまま残ります。
- `sayEach({ stopped: { ja: '停止中', en: 'Stopped' }, … })`：ファイルの先頭に置く表に使います。読むたびに、そのときの言語の文になります。
- `noted(名前, 補足)`・`labeled(名前, 中身)`・`together(…)`・`listSeparator()`：かっこ、コロン、区切りを、言語に合わせて書きます。
- サーバーから届く言語ごとの文（`{ "ja", "en" }`）は、`parseLocalizedText` で読みます。
- 今の言語は `App.tsx` が本人情報から決めます。変わったら画面をはじめから作り直すので、中の部品は、言語が変わることを考えなくてかまいません。
- 文を、値の見分けや判断に使いません（`'new'` のような値で持ち、出すときに名前にする）。
- `src/shared/i18n/translated.test.ts` が、英語のない日本語の文と、ファイルを読み込むときに決めた文を見つけます。作りの誤りの例外（画面に出さない）と、サーバーの値を読むときの名前（`wire.ts` に渡すもの）は、日本語だけでかまいません。

## 図（システム構成、ユースケース、ドメインモデル、オブジェクト）

運用・保守・管理者が使う画面の、くわしい説明です。様子はサーバーから SignalR で受け取り、操作は HTTP の窓口へ送ります。画面の仕様は [screens.md](../docs/screens.md) にあります。2026-12-10 時点のコードから描いています。

- 置き場所：`frontend/`
- 流し方は「[使い方](#使い方)」、サーバーとのつなぎ方は「[サーバーとのつながり](#サーバーとのつながり)」、本物とモックの切り替えは「[通信の部品とモック](#通信の部品とモック)」にあります。ここでは、中の作りを書きます。

### システム構成

```mermaid
flowchart LR
    User["利用者（ブラウザー）"]

    subgraph frontend["frontend/src"]
        Main["main.tsx<br/>（/setup、/login、業務の画面のどれを開くかを選ぶ）"]
        Services["app/services<br/>loadServices（本物かモックかを1か所で決める）、<br/>mock（mockLink、mockWorld、mockSnapshots、mockIdentity）"]
        App["app<br/>App、ScreenContent、MapEditScreen、hooks、router、screens、lazyPages、layouts（AppHeader、<br/>MainLayout、ConnectionBanner、StaleNotice）"]
        Realtime["app/realtime<br/>ServerLink（ポート）、snapshotKinds（様子の種類の表）、<br/>signalRLink、useServer"]
        Pages["pages<br/>Map・Dispatch・Devices・Station・Consumables・Works・<br/>MapEdit・Fleet・ToolSettings（タブは features の settings）・<br/>UserDirectory（Users）・UserLogin・Setup（FirstAdministrator）"]
        Features["features<br/>alarm・auth・dispatch・fleet・routing・<br/>system・tool・user-management・work"]
        Shared["shared<br/>api（CSRF つきの送り方、ログインの見張り）、<br/>components、realtime（番号つきの様子）、utils"]
    end

    subgraph server["FlowHub.Api"]
        Http["HTTP の窓口<br/>（/system、/transports、/agvs、/works、/identity … ）"]
        Hub["/hubs/screen（SignalR）"]
    end

    Vite["Vite の開発用サーバー<br/>（/hubs、/system、/transports、/works … を Api へ渡す）"]

    User --> Main
    Main -->|"部品を組み立てる"| Services
    Main --> App
    Services -->|"本物のとき"| Realtime
    App --> Pages
    App -->|"様子を持つ、操作を渡す"| Realtime
    Pages --> Features
    Realtime -->|"parse と送り方を使う"| Features
    Features --> Shared
    Realtime -->|"様子を受け取る"| Hub
    Shared -->|"操作を送る"| Http
    Vite -.開発のとき.-> server
```

- 画面の部品は、通信が本物かモックかを知りません（`ServerLink` を `App` の引数で、`IdentityClient` と `SessionGuard` を `IdentityContext` で受け取る）。
- 届いた様子は、形を確かめてから使います。使えなければ前の様子のまま出し、上の帯の下に「表示は最新ではありません」と出します。
- 最初に開くマップの画面のほかは、開いたときに読み込みます（`app/lazyPages.ts`。「ワーク」の画面も、2026-12-11 から開いたときに読みます）。

#### フォルダーごとの責務

フォルダーの一覧は「[ソースの構成](#ソースの構成)」にあります。ここでは、それぞれが何を受け持ち、何を知らないかを書きます。

| フォルダー | 受け持つこと | 知らないこと |
| --- | --- | --- |
| `app/` | 組み立て。`App.tsx` が、本人情報を読み、`useServer` で様子を持ち、開いている画面を出します。`hooks/` は、様子を画面の引数の形に直すこと（`useScreenData`）と、メッセージ、運転の切り替え、AGV への操作、言語の選択、ログアウトを、1つずつ受け持ちます。`ScreenContent.tsx` は、マップのほかの画面へ様子を渡し、画面の操作を `ServerLink` へつなぎます。`MapEditScreen.tsx` は、マップの下書きを読んで保存します。`router.ts` は URL の `#` のあとを画面に直し、`screens.ts` は画面のキー・題・開くためのパーミッションを持ちます。 | 画面の中の見た目と、入力の確かめ |
| `pages/` | 画面1枚ぶんの部品。引数で様子と `permissions` と `offline` を受け取り、操作は `Promise<string \| null>`（断られた理由の文。受け付けたら null）を返す関数で受け取ります。ダイアログを開いているか、送っている途中か、などの画面の中の状態を持ちます。大きな画面は、下のフォルダーに部品を分けます（消耗品の構成のタブごとの部品は、`features/tool/settings/` と `features/work/settings/`）。 | 通信（`ServerLink`）。ユーザーとロールの管理だけは、`IdentityContext` のポートを自分で呼びます。 |
| `features/` | 業務ごとの部品と判断。`api/` に、サーバーの形の読み方（`parse…`）、操作の送り方（`send…`、`…Request`）、結果の文（`…Notice`）を置きます。その外に、描かずに試せる判断の関数（`config.ts`・`workConfig.ts` の「保存できない理由」、`work.ts` のワークの入力の読み方、`agv.ts` の標示灯の色、`viewport.ts` の拡大と位置など）と、業務の部品（`AgvCard`、`MapCanvas`、`MessageRail` など）を置きます。 | `app/` と `pages/`（参照しません） |
| `shared/` | 業務に関わらない部品。`api/`（CSRF のトークンを付けて送る `postCommand.ts`、GET で読む `serverTarget.ts`、届いた JSON の値を確かめる `wire.ts`、ログインが切れたのを見張る `screenSession.ts`）、`components/`（ダイアログの枠 `DialogFrame`、`FormDialog` と `FormFooter`、`ConfirmDialog`、`Choice`、`TextField`、`RowActions`、一覧の表の枠 `DataTable`、断られたわけなどの知らせ `Notice`、タブ `Tabs`）、`i18n/`（画面の文を日本語と英語で切り替える。上の「文と言語」）、`realtime/versioned.ts`（番号つきの様子）、`realtime/revisions.ts`（設定のタブごとの版。保存のときに `X-FlowHub-Revision` で添える）、`utils/`（送って断られたら理由を出す `useCommand.ts`、整数の入力の確かめ `numberInput.ts`、日時の形 `dateTime.ts` など）。 | `features/`（参照しません） |
| `testing/` | テストと Storybook の道具（`render.tsx`、`fakeLink.ts`、`setup.ts`）。 | － |

- `features/` の中の業務の名前は、サーバーのコンテキストとおおよそ対応します（`dispatch`：配車、`fleet`：AGV、`routing`：マップ、`tool`：消耗品と構成、`work`：ワーク、`alarm`：メッセージ、`system`：運転状態と上位システムとの連携、`auth` と `user-management`：利用者とロール）。
- 例外が1つあります。マップの画面（`pages/MapPage.tsx`）は、マップを画面いっぱいに描くので、`MainLayout` を使わず、`app/layouts/AppHeader` を自分で並べます。

#### マップの描き方

マップ（`features/routing/`）は、形の計算と、描く部品を分けています。

- **形**：`mapGeometry.ts` が、床の形（`drawing.ts`）と描く範囲（`unplaced.ts`）を求めます。画面いっぱいのマップでは `MapViewport` が求めて `MapLayers` へ渡し、マップの編集では `MapCanvas` が求めます。装置の札の置き方は `equipmentShape.ts`、大きさの割合は `mapScale.ts` にあります。
- **層**：`MapLayers` が、`layers/` の部品を下から順に重ねます（パネル → 予約 → ライン → 経路 → 充電ピン・穴・番号 → 装置 → AGV → 位置がわからない AGV）。床の3つは、マップが変わるまで描き直しません（`memo`）。
- **見え方**：拡大と位置の状態は `useMapView.ts`、指とホイールの操作は `useMapGestures.ts`、その計算は `viewport.ts` にあります。
- **押せるもの**（AGV、装置、ステーション）：押す・キーで選ぶ・マウスを乗せるの扱いは、`layers/pressable.ts` 1つです。

#### 大きい画面の分け方

`pages/` の部品は、欄とダイアログを並べて、操作を渡すだけにします。欄とダイアログの中身は、業務の `features/` に置きます。

| 画面 | 中身を置くところ |
| --- | --- |
| 搬送の一覧 | `features/dispatch/`（`HostWaitingList`） |
| 装置とストッカー | `features/tool/stocker/`（装置の中、品種ごとの設定、置き場所ごとの設定。変え始める・やめる・保存するは `useSettingDraft`） |
| ステーションの在庫 | `features/tool/inventory/`（品種ごとの数、プレート、消耗品の一覧） |
| 消耗品の検索と手入力 | `features/tool/consumable/`（所在と指名、これまでの動き、廃棄した記録、手入力） |
| ワーク | `features/work/WorkDialogs.tsx`（指定、優先度、ID、所在） |
| マップの編集 | `features/routing/edit/`（格子、パネルの欄。押したときの判断は `mapTool.ts`） |
| AGV と AGV の種類の登録 | `features/fleet/registration/`（AGV、AGV の種類） |
| ユーザーとロールの管理 | `features/user-management/`（ユーザー、ロール、パーミッションの表、仮のパスワード） |
| 消耗品の構成 | `features/tool/settings/` と `features/work/settings/`（タブごと） |

#### 様子の受け方

サーバーは、様子を **種類ごとの丸ごと（スナップショット）** で送ります。種類は 13 個です（`SnapshotKind`）。

種類は、`app/realtime/snapshotKinds.ts` の **表（`SNAPSHOT_KINDS`）1つ** にまとめています。種類ごとに、読み方（`parse…`）、画面に出す名前（「最新ではない」の知らせ）、ログに出す名前を持ちます。受け取り（`signalRLink`、モック）、持ち方（`useServer`）、知らせ（`StaleNotice`）、偽物のつながり（`createFakeLink` の `emit…`）は、この表を回します。種類を足すときは、表と `SnapshotTypes` に1行ずつ足し、`ServerView` を使う画面を直します。受け取り口の名前は、種類の名前から決まります（`agvs` なら `onAgvs`。`ServerView` では、運転状態だけ `status` の名前で持ちます）。

| 種類 | 中身 | 読み方（`features/`） | 主に使う画面 |
| --- | --- | --- | --- |
| `systemStatus` | 運転状態 | `system/api/systemStatusSnapshot.ts` | 上の帯、運転の切り替え |
| `hostLink` | 上位システムとの連携（ワークと消耗品それぞれの今のモード、上位との通信が切れているか、ワークのインテグレーテッドで上位とつないでいるか `workHost`、だれが運転を止めたか `stoppedBy`、サーバーが決めた連携の判定 `workLinked`・`consumableLinked`・`workCellLinked`・`sendsReports`） | `system/api/hostLinkSnapshot.ts` | 上の帯、ワーク、消耗品の構成 |
| `agvs` | AGV の位置、状態、充電しているか、搬送、待っているわけ | `fleet/api/agvSnapshots.ts` | マップ |
| `messages` | 画面のメッセージ | `alarm/api/messages.ts` | メッセージの列 |
| `map` | 公開中のマップと、装置・ステーションの外形 | `routing/api/mapSnapshot.ts` | マップ |
| `equipment` | 装置とステーションの中 | `tool/api/equipmentStatus.ts` | 装置とストッカー、ステーションの在庫 |
| `transports` | 搬送の一覧（消耗品とワーク） | `dispatch/api/transportsSnapshot.ts` | 搬送の一覧 |
| `consumables` | 消耗品ごとの記録 | `tool/api/consumablesSnapshot.ts` | 消耗品の検索と手入力 |
| `fleet` | AGV と AGV の種類の登録 | `fleet/api/fleetSnapshot.ts` | AGV と AGV の種類の登録 |
| `configuration` | 消耗品の構成と、ワークの設定 | `tool/api/configurationSnapshot.ts` | 消耗品の構成 |
| `works` | ワークの一覧と、指定や手直しで選べるもの | `work/api/worksSnapshot.ts` | ワーク |
| `workWatch` | ワークのコネクテッドの見える化（装置とローダーの様子、待たせている上位の頼み、先回りで寄せている AGV、装置の待ち時間の実績）。コネクテッドでなければ、どれも空 | `work/api/workWatch.ts` | ワーク、搬送の一覧、マップ |
| `containers` | 消耗品のスタンダードの入れ物の一覧（ID・種類・所在）。インテグレーテッドなら空 | `tool/api/containers.ts` | 消耗品の検索と手入力（消耗品のスタンダードのとき） |

届いてから画面に出るまでの流れです。

1. `signalRLink.ts` が、ハブ（`/hubs/screen`）から種類の名前ごとに受け取り、`deliverSnapshot`（`snapshotKinds.ts`）へ渡します。
2. その種類の `parse…` が、形を確かめて、画面の型にします（日時は `Date` に、言葉は決まった候補だけに）。形が正しくなければ例外にします。
3. 例外になったら、その様子は使わず、ログに残して、`onUnreadable(種類)` で知らせます。`useServer` が「最新ではない種類」に加え、`StaleNotice` が帯の下に出します。同じ種類の正しい様子が届いたら外します。
4. 正しければ、`useServer` が `receiveSnapshot`（`shared/realtime/versioned.ts`）で差し替えます。
   - **番号（`version`）が今のもの以下なら捨てます**（届く順が入れ替わっても、重なって届いても崩れない）。
   - つながりが切れたら、最後の様子を「古いもの（`stale`）」にして出し続けます。つなぎ直したあとは、番号にかかわらず届いた様子を使います（サーバーが起動し直すと、番号は 1 から始まるため）。
5. `useScreenData`（`app/hooks/`）が、様子を画面の引数の形に直し、`App.tsx` と `ScreenContent.tsx` が画面へ渡します（`toAgvDetails`、`toTransports`、`deviceInsideOf` など）。まだ一度も届いていない（`waiting`）あいだは、「〜を読み込んでいます」を出します。

- 様子で届かないものが3つあります。マップの下書きと、消耗品のこれまでの動きは、画面を開いたときに HTTP で読みます（`loadMapDraft`、`loadConsumableHistory`）。メッセージをどこまで見たか（ログインした人ごとにサーバーに残す）は、つながったとき（つなぎ直したときも）に読み、「すべて見たことにする」で進めます（`loadSeenMessages`、`markMessagesSeen`。`alarm/api/seenMessages.ts`）。ブラウザーには覚えません。
- 本人情報（ユーザー ID、ロール、パーミッション）と、ユーザーとロールの一覧も、様子ではなく `IdentityClient` が HTTP で読みます。

#### 操作の送り方

1. 画面の部品が、引数の関数（`onOperate`、`onCancel` など）を呼びます。
2. `ScreenContent.tsx`（マップの画面は `App.tsx`）が、`ServerLink` の操作（`operateWorks`、`operateConfiguration`、`cancelTransport` など）へ、操作の中身（`WorkCommand` などの `kind` つきの型）を渡します。
3. 本物（`signalRLink.ts`）は、その業務の `send…`（`features/*/api/`）を呼びます。`…Request` が操作を URL と JSON に直し、`shared/api/postCommand.ts` が送ります。届いた JSON の値は `shared/api/wire.ts` の関数で確かめ、画面で「送って、断られたら理由を出す」ところは `shared/utils/useCommand.ts` を使います。確かめる画面・入力の画面の相手は、`shared/utils/useOpenTarget.ts` で ID だけを覚え、描くたびに今の様子から引き直します（なくなったら、送らずに閉じて知らせます）。送れないときに実行を止めるのは `ConfirmDialog` の `blocked` が受け持つので、画面で二重に確かめません。欄が複数ある画面（AGV の登録、ステーションの在庫）は、`useAreaCommands` で、どこかの欄で送っているあいだはどの欄も押せなくし、断られた理由を操作した欄に出します。
   - 先に `/identity/user/session` からトークンを読み、`X-FlowHub-CSRF` のヘッダーに付けて POST します。
   - 待つのは 10 秒まで（`COMMAND_TIMEOUT_MS`）です。**やり直しません**（基本の原則3）。
4. サーバーの答え（`{ "result": "…" }`）は、決まった言葉だけを受け付けます。知らない言葉や、応答がないときは `failed`、権限がないとき（403）は `forbidden` にします。
5. `…Notice` が、結果を画面に出す文にします（受け付けたら null）。画面は、文があれば `role="alert"` で出します。
   - 断りの文は、「わけ ＋（何も変えていません）＋ 表示を確かめてください。」の形にそろえます（docs/screens.md「断りの文の形」。2026-12-16）。組み立ては `shared/api/postCommand.ts` の `refusalNotice`（わけ、次にすること）で、400・404・403 の文（`invalidText`、`notFoundText`、`forbiddenText`）と、ほかの人が先に保存していたときの文（`staleText`）も、これを通します。応答がないときの文は `noReplyText` です。わけだけで次にすることが明らかなもの（入力の形の誤り、ほかの名前や ID を選ぶ、など）は、「表示を確かめてください。」の代わりに直し方を渡します。応答がない（`failed`）、装置やステーションの答え（加工のリクエストを断った、許可をまた断った）は、断りの文ではないので、この形にしません。

- **表示は、操作の答えでは変えません。** 受け付けたあとにサーバーが送り直す様子で変わります（画面は、サーバーの様子の写しに徹する）。
- 送っているあいだは、同じ画面の操作を押せなくします（AGV の操作は AGV ごと。緊急停止のほかは）。
- つながっていない（`offline`）あいだは、操作を押せなくして、理由を出します。 理由の文は、`shared/utils/sendBlocked.ts`（権限 `needsPermission`、つながり `offlineText`、送っている途中 `WAITING_TEXT`、この順に1つ選ぶ `sendBlockedReason`）で作り、画面ごとに書きません。
- 入力の画面（`FormFooter`）と確かめる画面（`ConfirmDialog`）には、今は送れないわけを `blocked` で必ず渡します。開いたあとに送れなくなっても画面は閉じず、保存を押せなくして、入れた値を残します（全部の画面を `app/inputDialogs.test.tsx` で確かめる）。
- 例外の文を画面に出すときは、`shared/utils/errorText.ts` を通します（通信が届かないときの英語の文を出さない）。
- 確かめる画面と入力の画面は、相手（搬送、消耗品、AGV、ワーク、ロール、構成の項目など）を ID だけで持ち、描くたびと送るときに今の様子から引き直します。相手がなくなっていたら、送らずに閉じて知らせます（docs/screens.md「どの画面にも共通の決まり」）。ステーションの在庫で補充の待ちを 0 に戻す確かめる画面は、品種の名前だけを持ち、待ちの数を引き直して出し、待ちがなくなっていたら閉じて知らせます。消耗品の構成のタブでは、`features/tool/settings/parts.tsx` の `useEditDialog`（入力の画面）と `useDeleteConfirm`（消す確かめる画面）を使います。
- マップの下書きの POST（キャリアの高さ、保存、検証、公開）も、ほかの操作と同じ送り口（`sendPost`）を通り、400・403・404 はそれぞれの文にします。
- 送り口（`shared/api/postCommand.ts`）は、200 の `{ "result": "notFound" }` も 404 と同じ「知らない相手」として読みます。AGV の操作（`features/fleet/api/agvCommands.ts`）は、200 の `notAllowed` を「今の状態では受け付けられない（refused）」として読みます。運転のスタートは、200 の `started` で受け付け、断りのわけ（`mapPublishing` など）も 200 で届きます（サーバーの断りの形を上位の窓口にそろえた。2026-12-21）。
- 利用者の管理（`features/user-management/api/userDirectory.ts`）と初期設定（`features/auth/api/setupRequests.ts`）の送り口も、成功と断りを 200 の `result` で読みます（`duplicate`・`notFound`・`lastAdministrator`・`completed` など。2026-12-21）。

#### モックの作り

本物とモックの切り替え方は「[通信の部品とモック](#通信の部品とモック)」にあります。ここでは、モック（`src/app/services/mock/`）の中を書きます。

| ファイル | 受け持つこと |
| --- | --- |
| `mockWorld.ts` | 画面の中だけの世界（`MockWorld`）と、はじめの見本（`createMockWorld`。引数で、インテグレーテッド・スタンダード・スタンダードで通信が切れている・コネクテッド・消耗品のスタンダード・上位とつなぐインテグレーテッド（通信が届いている・切れている）、を選ぶ）。運転状態、上位システムとの連携、マップと下書き、AGV、消耗品、搬送、メッセージ、消耗品の構成、ワークの設定、ワーク、入れ物を持ちます。 |
| `mockLink.ts` | `ServerLink` の実装。操作を受けると世界を変え（`operateWorks`、`operateConfiguration` など、操作の `kind` ごとの `switch`）、受け付けたら **すべての種類の様子を、番号を1つ進めて送り直します**（`publish`）。送るときは、本物と同じ `deliverSnapshot` で、種類ごとの `parse…` に通します。 |
| `mockSnapshots.ts` | 世界から、**サーバーと同じ形の様子の JSON** を作る関数（`snapshotsOf`。項目の名前はサーバーと同じ `serialNumber` など、日時は文字列）。 |
| `mockIdentity.ts` | `IdentityClient` の実装。管理者 `admin01` としてログインしたことにし、ユーザーとロールを画面の中だけで持ちます。 |
| `mockServices.ts` | 上の部品をまとめて、`AppServices` にします。URL の `?host=` を読んで、見本の世界の上位との連携を選びます。 |

- モックが送る様子は、**サーバーと同じ形の JSON** で、本物と同じく `parse…` を通してから画面へ渡します（文字にして読み直すので、日時などもただの JSON になります）。
- 操作の答え（HTTP）も同じです（R4。2026-12-21）。モックは、本物と同じ送る関数（`sendWorkCommand`、`loadMapDraft` など）を使い、送り先に、サーバーの URL の代わりに「見本のサーバー」（`LocalServer`。`shared/api/serverTarget.ts`）を渡します。見本のサーバーは、世界を変えた結果を、サーバーと同じ形の答え（`200` と `{ "result": … }`、断りは `400`・`403`、今は受け付けないは `notAllowed`）にして返し、本物と同じ読み方（結果の候補、断りのわけ、`parse…`）を通ります。モックの答えの形がサーバーとずれると、読めずに `failed` になるので、モックのテストで見つかります。このため、モックと本物で、様子の読み方はずれません。ただし、JSON の形は `parse…` に合わせて書いているので、サーバーの JSON の形と `parse…` の食い違いは、本物の Api とつなぐ E2E（`e2e/`）と、`parse…` のテストで確かめます。
- 世界（`mockWorld.ts`）の中は、操作で変えやすいように、画面の型（`AgvWire`、`TransportData`、`WorkView` など）で持ちます。JSON にするのは送るときだけです。
- モックは、何を変えてもすべての様子を送り直します。サーバーが「ある操作のあとに、ある種類の様子を送り忘れる」不具合も、モックでは見つかりません。
- 権限は確かめません（どの操作も `forbidden` を返しません）。

#### テストの場所と流し方

流すコマンドは「[使い方](#使い方)」、書き方の決まりは「[決まりごと](#決まりごと)」にあります。

| 種類 | 場所 | 確かめること |
| --- | --- | --- |
| 関数のテスト | 対象の隣の `*.test.ts` | 描かずに試せる判断。`parse…` と `…Request` と `…Notice`、「保存できない理由」、拡大と位置、番号つきの様子の差し替えなど |
| 部品のテスト | 対象の隣の `*.test.tsx` | 部品を jsdom に描いて押す。画面（`pages/`）は、引数に `vi.fn()` を渡して、呼ばれた操作を確かめます |
| 組み立てのテスト | `src/app/App.test.tsx`、`useServer.test.tsx` | 偽物のつながり（`createFakeLink`）で様子を送り、画面への出方と、送られた操作を確かめます。画面は、`lazyPages` をすぐ読む形に差し替えます |
| モックのテスト | `src/app/services/mock/*.test.ts` | モックが操作で世界を変え、様子を送り直すこと。世界から作った JSON が、どの種類も `parse…` を通ること |
| Storybook | 対象の隣の `*.stories.tsx` | 部品の見た目を、見本のデータ（`src/app/demo/`）で1つずつ |
| E2E（本物） | `e2e/*.spec.ts` | 本物の Api とつないだ流れ。はじめに `setup.spec.ts` が最初の管理者を作ってログインし、ほかのテストはそのログインを使います |
| E2E（モック） | `e2e-mock/*.spec.ts` | サーバーなしで、画面だけの流れ |

- 偽物は2種類あります。`createFakeLink`（`src/testing/`）は、テストが手で様子を送り、送られた操作を覚えるだけのものです。モック（`createMockLink`）は、操作で世界が変わる、動く見本です。
- 部品のテストで、ボタン・タブ・表の行・入力欄を探すときは、`src/testing/queries.ts` の関数を使います（`byText`、`tab`、`row`、`input`、`select`。見つからなければ、何がないかわかる例外にする。出していないことを確かめるときは `queryByText`、`queryRow`、`queryInput`）。
- E2E（本物）は、すべてのテストが1つの Api と1つの DB を使います。DB は、流すたびに消してから始めます。テストどうしが同じデータを触らないように書きます（別の ID を使う、ほかのテストが見るものを変えない。わけはテストのコメントにあります）。

### ユースケース

```mermaid
flowchart LR
    Viewer["閲覧のみ"]
    Operator["運用"]
    Maintainer["保守"]
    Admin["管理者"]

    subgraph frontend["画面"]
        U1(["全体の様子（マップ）と AGV のカードを見る"])
        U2(["搬送の一覧を見る（消耗品とワーク）"])
        U3(["装置とストッカー、ステーションの在庫、<br/>消耗品の記録を見る"])
        U4(["ワークの一覧を見る"])
        U5(["メッセージを見る"])
        U6(["ログインする・パスワードを変える・ログアウトする"])
        U7(["運転状態を切り替える・緊急停止する"])
        U8(["搬送を取りやめる・やり直す・<br/>許可を頼み直す"])
        U9(["段取り替えをする（ストッカーの設定）"])
        U10(["消耗品を出庫する・頼みを取り消す・要確認を直す・<br/>指名する・指名を取り消す・<br/>補充の待ちを 0 に戻す"])
        U11(["入庫したワークに指定する・優先度を変える<br/>（ワークが上位と連携していれば、出さない）"])
        U12(["ワークを手直しする（仮の ID を直す、所在を直す、<br/>取り除いた、加工のリクエストを出し直す。<br/>上位と連携していれば、出し直しは出さない）"])
        U21(["入れ物の一覧を見て、所在を直す・取り除く<br/>（消耗品のスタンダード）"])
        U13(["AGV をオートと割り当て停止に切り替える"])
        U14(["AGV を操作する（マニュアル・ロック・切り離し、<br/>アラームクリア、位置リセット、マニュアル操作）"])
        U15(["在庫を手入力で登録する・直す・消す、<br/>置き場所の確かめてくださいを解く"])
        U16(["マップを編集・検証・公開する、<br/>キャリアの高さを入れる"])
        U17(["AGV と AGV の種類を登録する"])
        U18(["消耗品の構成を編集する（加工の種類、消耗品の種類、<br/>プレートの種類、品種、装置、ステーション）"])
        U19(["ワークの設定を編集する（装置のワーク、ローダー、<br/>レシピ、ワークのサイズ、フレームの種類。<br/>ワークが上位と連携していれば、レシピは出さない）"])
        U20(["ユーザーとロールを管理する"])
    end

    Viewer --> U1
    Viewer --> U2
    Viewer --> U3
    Viewer --> U4
    Viewer --> U5
    Viewer --> U6
    Operator --> U7
    Operator --> U8
    Operator --> U9
    Operator --> U10
    Operator --> U11
    Operator --> U12
    Operator --> U21
    Operator --> U13
    Maintainer --> U14
    Maintainer --> U15
    Admin --> U16
    Admin --> U17
    Admin --> U18
    Admin --> U19
    Admin --> U20
```

- 図は、最初から用意する4つのロールです（`features/auth/permissions.ts` の `initialRoles`）。上のロールは、下のロールができることもできます（運用は閲覧のみの、保守は運用の、管理者は保守のぶんを含む）。閲覧のみも、設定の画面を開いて見ることはできます。
- ロールごとのパーミッションは変えられます。本物のパーミッションは、サーバーから受け取ります（`initialRoles` は、Storybook とテストの見本）。
- ワークの画面（`WorksPage`。画面のキーは `works`、パーミッションは `viewWorks`）は、ワークの一覧と操作を受け持ちます。ワークの設定は、消耗品の構成の画面（`ToolSettingsPage`）のタブ（装置のワーク、ローダー、レシピ、ワークのサイズ、フレームの種類）で編集します。
- 消耗品の構成の画面は、タブを選ぶことと、送っている途中か・断られた理由を持つだけです。タブの中身（表とダイアログ）は、タブごとの部品にあります。消耗品のタブ（`ProcessTab`、`KindTab`、`PlateTab`、`VarietyTab`、`DeviceTab`、`StationTab`）と、どのタブも使う部品（`parts.tsx`、`tabs.ts`）は `features/tool/settings/`、ワークのタブ（`DeviceWorkTab`、`LoaderTab`、`RecipeTab`、名前だけを登録する `NamesTab`）は `features/work/settings/` です。操作は、どのタブも `ConfigurationCommand` と、添えるタブの版を `onOperate` で送ります（`App` は `operateConfiguration` をそのまま渡す）。版は、ダイアログでは開いたとき（`useEditDialog`・`useDeleteConfirm` が覚える）、その場で決める操作では押したときのものです。
- 入庫したワークへの指定を、画面でするか（「指定する」を出すか）は、サーバーが送る `works` の `screenDesignation`（`onScreen`・`byHost`・`standingIn`）で決めます（`WorksPage` の `screenDesignation`。設定の `designationSource` では決めません）。
  - `byHost`（上位システムが指定する）では、「指定する」を出しません。`standingIn`（上位の代わりに画面で指定できる：上位との通信が切れているあいだ、または、上位とつないでいない設定）では、「指定する」を出し、わけを1行添えます（わけの文は、`hostLink` の `workHost` が `linked` かで選びます。`WorksPage` の `workHostLinked`）。
  - 読み方は `worksSnapshot.ts` の `parseWorks` です。項目がない（項目を足す前のサーバー）ときは、`designationSource` から今までどおりに決め（`standingIn` にはしません）、`designationSource` と食い違う値は、読めない様子（例外）にします。
- **上位システムと連携するとき**（docs/domain/host-link.md「上位と連携するときの画面」。様子 `hostLink`。読み方は `features/system/api/hostLinkSnapshot.ts`、判定は `features/system/hostLink.ts`）
  - 上位と連携しているか・上位とつないでいるか・頭にモードを出すかは、**サーバーが送る判定**（`workLinked`・`consumableLinked`・`workCellLinked`・`sendsReports`。サーバーの `HostLinkProfile`）だけで決めます。画面は、モードの言葉（`workMode`・`consumableMode`）を比べません（モードは、頭に出す名前のためだけに使う。2026-12-16。B7）。判定が届かない・真偽でない様子は、読めない様子（例外）にします。見本（`mockSnapshots.ts`）は、サーバーの代わりに、同じ決め方で判定を作って送ります。
  - 上の帯（`AppHeader`）に、今のモードを「ワーク：スタンダード」「消耗品：インテグレーテッド」のように出します。ワークも消耗品もインテグレーテッドのときは、何も足しません。上位との通信が切れているあいだは、帯のすぐ下に赤い知らせを出します。
  - **ワークのインテグレーテッドで上位とつないでいるとき**（docs/domain/host-link.md「インテグレーテッドで上位と通信する（1台の装置として）」。`hostLink` に増えた `workHost` が `linked`。判定は `workHostLinked`）は、上の帯に「ワーク：インテグレーテッド（上位とつないでいる）」（`hostLinkWorkText`）と消耗品のモードを出します。運転状態が停止中なら、運転状態のとなりに、だれが止めたか（`hostLink` に増えた `stoppedBy`。`stoppedByText`）を「画面で停止（上位システムからは、スタートできません）」「上位システムが停止」と出します。`workHost` と `stoppedBy` の項目がない（項目を足す前のサーバー）ときは、`none` とみなします（今までの見た目のまま）。見本（`mockWorld.ts`）は、どれも `workHost: none`・`stoppedBy: none` です。
  - ワークの搬送が上位と連携しているとき（スタンダード・コネクテッド。`workHostRole`）は、上位の役割の画面と操作を出しません。ワークの画面（`WorksPage` の `hostRole`）は、レシピ・進み具合・サイズ・優先度の列と、指定・優先度の変更・加工のリクエストの出し直しを出さず、所在の手直しは所在だけを選んで送ります（`WorkCommand` の `place`）。消耗品の構成の画面（`ToolSettingsPage` の `workHostRole`）は、レシピのタブを出しません（`tabs.ts` の `shownTabs`）。
  - 上位とつながないインテグレーテッドでは、レシピのタブの「入庫したワークに指定するのは」で「上位システム」を押せない選択肢にし、わけを1行出します（構成の様子の `upstreamDesignation` が `noHostLink`。古い形で項目がなければ `selectable`。`Choice` の `disabledOptions`）。サーバーの断り `noHostLink` は、`configurationNotice` が文にします（2026-12-16）。
  - 今のモードが届くまでは、出す操作が決まらないので、ワークの画面と消耗品の構成の画面は「読み込んでいます」のままにします。
  - サーバーが、上位の役割の操作を断った結果（`hostRole`。入庫の指定を、上位が指定する現場で断ったときも同じ）は、`workNotice` と `configurationNotice` が文にします（古い画面や競合のため）。
  - **サーバーは、上位と連携しているとき、ワークの中身を送りません**（docs/domain/host-link.md「モードごとの原則に合わせて決めたこと」の 2。送る形は `src/FlowHub.Api/README.md`）。画面は、その形を、型と読み方で受けます。
    - `works`（`worksSnapshot.ts`）：一覧の印 `contentsHeldByHost`、ワークの `stage` の `heldByHost`（指定 `designation` は null）、装置の上の `phase` の `notTracked`（`locationText` は、場所だけ「装置 FR0001」を出す。要確認は、そのまま）、入庫の指定をするもとの `heldByHost` を読みます。印と、ワークの段階・入庫の指定をするもとが食い違う一覧は、読めない様子（例外）にします。印の項目がない（印を足す前のサーバー）ときは、false とみなします。
    - コネクテッドの例外：`watchedLocation` が、装置が「加工が終わった」と知らせたワーク（`workWatch` の装置の `finished`）だけを「（加工が終わった）」にします。ほかは、場所だけのままです。
    - `transports`（`transportsSnapshot.ts`）：運んでいるワークの印 `contentsHeldByHost` を読み、印があれば、運ぶものを「ワーク W-1」と ID だけにします。AGV のカードの搬送は、もともとワークの ID だけです。
    - `configuration`（`configurationSnapshot.ts`）：入庫の指定をするもとの `heldByHost` を読みます（レシピは空で届く）。
    - `App` は、今のモード（`workHostRole`）に加えて、届いた様子が「上位に任せている」（`works` の `contentsHeldByHost`、`configuration` の `workDesignationSource` の `heldByHost`）なら、出さない側にそろえます（モードの様子と入れ違いに届いたときに、上位の役割の操作を出さないため）。
    - 見本（`mockSnapshots.ts`）も、上位と連携している見本では、サーバーと同じ形にして送ります（世界の持ち方は変えず、送る形にするときに中身を落とす）。
  - **中断した上位の頼みの搬送**（サーバーが送る搬送の `hostRequested`）は、やり直せない中断（`TransportStatus` の `retry: 'hostRequested'`。`transportsSnapshot.ts` の `statusOf`）にします。搬送の一覧（`DispatchPage`）は、その行に「やり直す」を出さず（`transports.ts` の `hostRequestedSuspension`）、取りやめだけを出して、上位システムの次の頼みを待つ旨を出します。サーバーがやり直しを断った結果（`hostRequested`）は、`interruptedNotice` が文にします。
  - **消耗品のスタンダード**（`hostLink` の `consumableMode` が `standard`。判定は `consumableHostRole`。2026-12-16。文は docs/screens.md）：消耗品の検索と手入力の画面（キー `consumables`）は、消耗品の記録の代わりに、入れ物の一覧（`pages/ContainersPage.tsx`。様子 `containers`、読み方と送り方は `features/tool/api/containers.ts`）を出します。所在不明か AGV の中の入れ物の所在を直す（ステーションか装置を選ぶ）、取り除いた、を `ServerLink` の `operateContainers` で送ります（`POST /consumables/containers/{id}/location`・`remove`。パーミッションは `consumableCorrect`）。装置とストッカー・ステーションの在庫の画面は、上位が受け持つことだけを出します。消耗品の構成の画面は、品種のタブを出しません（`ToolSettingsPage` の `consumableHostRole`、`shownTabs`）。モードが届くまでは、消耗品の検索と手入力の画面は「読み込んでいます」のままです。搬送の一覧は、入れ物の搬送（`purpose: 'container'`）を「入れ物」の種類で、運ぶもの「入れ物 P-1（種類）」で出します（`transportsSnapshot.ts`）。見本は `?host=consumableStandard`。
- **ワークのコネクテッドの見える化**（docs/domain/host-link.md「コネクテッドの中身」の「見える化」。様子 `workWatch`。読み方と文の作り方は `features/work/api/workWatch.ts`。2026-12-15）
  - `workWatchOf` は、届く前も、空のものとして返します。どの画面も、中身がなければ何も足しません（スタンダード・インテグレーテッドの見た目を変えない）。
  - ワークの画面（`WorksPage` の `watch`）は、一覧の上に「装置とローダーの様子」の欄（`features/work/DeviceWatch.tsx` の `DeviceWatchSection`）を出します。装置のカードのあとに、ローダーのカード（`LoaderWatchSummary`：出庫を受け入れできるか、入庫して運ばれるのを待っているワーク、知らせをまだ受けていないこと。様子の札は `loaderConditions`）を並べます（2026-12-15。ローダーは、マップに描いていないので、地図には出しません）。1台ぶんの中身（`DeviceWatchSummary`：様子の札（`deviceConditions`。知らせをまだ受けていないことは、装置の `acceptSignals`・`finishSignals` から、知らせの種類ごとに出す。説明の文は `neverHeardNotes`）、加工中と取り待ちのワーク、加工が終わる見込み、先回りの AGV、待ち時間の実績）は、地図の装置のカード（`EquipmentCard` の `work`）でも同じものを使います。一覧の所在は、装置が「加工が終わった」と知らせたワークだけ、装置の知らせに合わせます（`watchedLocation`。ほかは、場所だけ）。
  - 搬送の一覧（`DispatchPage` の `waiting`）は、「待ち行列」のタブに「上位の頼み（待っている）」を、ふつうの搬送と分けて並べます。行の「取りやめ」で、確かめてから、コマンド ID で取りやめます（`ServerLink` の `cancelHeldRequest` → `sendCancelHeldRequest` が `POST /transports/held/cancel` へ送る。結果の文は `heldCancelNotice`。押せない理由は `transports.ts` の `heldCancelBlockedReason` で、パーミッションは搬送の取りやめと同じ `transportCancel`）。確かめているあいだに、その頼みが待っている一覧から消えたら、送らずに閉じて知らせます。Vite の設定は、`/transports` をもう通しているので、足していません。
  - 地図は、装置に様子の短い札（`equipmentDetails` が `conditionTags` を付け、`MapCanvas` が描く）、先回りの AGV に「AA0001 へ先回り」の札（`withPrepositions` が AGV の ID で突き合わせ、`placedAgvs` が `prepositionFor` を付ける）を出します。AGV のカード（`AgvCard`）には「先回り」の行を出します。
  - 「あと何分」（`FinishForecast`）は、画面の時計で減らします。時計は `shared/utils/clock.tsx` の `ClockContext`（差し替えなければ端末の時計）で、`useNow` が 1秒ごとに読み直します。テストと Storybook では、`ClockContext.Provider` で時計を差し替えます。
- 最初の管理者を作る画面（`/setup`）は、設置先のパスワードで入ります。ロールとは別です。

#### 権限の扱い

- **パーミッションの名前** は、`features/auth/permissions.ts` の `Permission` にまとめています（サーバーが返す名前と同じ言葉）。もとは、画面に出す名前と並べた一覧（`permissionLabels`）の1か所で、型はそこから引きます。サーバーの `PermissionName.cs` とそろっていることは、`permissions.test.ts` で確かめます。本人情報は `features/auth/account.ts` の `parseAccount` で確かめて受けます（この画面が知らないパーミッションは外す）。
- **本人情報** は、`useCurrentAccount` が `IdentityClient.loadAccount` で読みます。読み直すのは、画面を移ったとき、つなぎ直したとき、操作が権限不足（403）で断られたときです。権限が変わったら画面を作り直しますが、編集中のもの（`shared/utils/editing.ts` の `useEditing` で知らせる。`FormDialog` は開いているだけで編集中）があれば、確かめるまで前の画面のままにします。
- **画面を開けるか** は、`app/screens.ts` の `pagePermission`（画面のキー → `view…` のパーミッション）で決めます。メニューには、開ける画面だけを並べます。開けない画面の URL を開いたら、「この画面を閲覧する権限がありません」と、開ける画面のボタンを出します。
- **操作できるか** は、画面の部品が `permissions.has('…')` で確かめ、できないボタンを押せなくします。消耗品の構成のタブは、タブごとの「加える・変える・消す」のパーミッションを表（`features/tool/settings/tabs.ts` の `TAB_PERMISSIONS`）で持ち、`tabActions` で決めます。
- 本人情報を読み直しているあいだは、メニューは前のパーミッションで出したまま、操作は押せなくします（前のパーミッションで操作を送らないため）。
- **最後に確かめるのはサーバー** です。画面のボタンが押せても、サーバーが 403 を返せば、結果は `forbidden` になり、理由の文を出して、本人情報を読み直します。
- ログインが切れた（401）ら、`SessionGuard` が画面を閉じて、ログインの画面（`/login`）へ移します。
- ユーザーかパーミッションが変わったら、`App` が業務の画面を作り直します（サーバーともつなぎ直す）。

### ドメインモデル

画面の中の主な型です（サーバーから届いた形を、画面で使う形にしたもの）。

```mermaid
classDiagram
    class AppServices {
        <<loadServices が組み立てる>>
        ServerLink link
        IdentityClient identity
        SessionGuard session
    }
    class ServerLink {
        <<interface：ポート>>
        connect(handlers)
        startSystem・stopSystem
        operateAgv・operateConsumables・
        operateConfiguration・operateWorks・operateContainers・
        operateAgvTypes・operateAgvRegistrations
        cancelTransport・retryTransport・
        cancelInterruptedTransport・retryTransferPermission・
        cancelHeldRequest
        loadMapDraft・saveMapDraft・validateMapDraft・
        publishMapDraft・saveCarrierHeight
        loadConsumableHistory
        loadSeenMessages・markMessagesSeen
    }
    class ServerHandlers {
        onConnection
        onSystemStatus・onHostLink・onAgvs・onMessages・onMap・
        onEquipment・onTransports・onConsumables・
        onFleet・onConfiguration・onWorks・
        onWorkWatch・onContainers
        onUnreadable
    }
    class ServerView {
        <<useServer が持つ様子>>
        ConnectionState つながり
        SnapshotView 種類ごとの様子（13 種類）
        SnapshotKind[] 最新ではない種類
    }
    class SnapshotView {
        <<waiting・live・stale>>
        version 番号
    }
    class AgvDetail {
        AgvId・位置（マップの上・外・わからない）・
        状態（動き・充電しているか・キャリアの昇降）・
        コントロールステータス・搬送・充電残量・
        待っているわけ
    }
    class Transport {
        番号・状態（queued・running・suspended）・
        種類（届ける・回収する・ワーク など）と方式・
        搬送元から搬送先・運ぶもの・必要時刻・
        AGV・段階・許可を断ったわけ
        （中断は、やり直せるか：allowed・
        duringTransfer・hostRequested）
    }
    class WorksSnapshot {
        <<features/work/api/worksSnapshot>>
        version 番号
        WorkView[] ワークの一覧
        指定に使えるレシピとサイズ
        所在を直すときに選べるローダーと装置
        designationSource 指定するのはだれか
        screenDesignation 画面からの指定の扱い
        （onScreen・byHost・standingIn）
        contentsHeldByHost 中身を上位が持つか
    }
    class WorkView {
        id・temporary 仮の ID か
        location 所在（loader・device・agv・unknown。
        装置の上で、場所だけなら notTracked）
        form 形（framed・bare）
        entrySource 入庫のもと（loader・device と番号）
        designation 指定（レシピ・サイズ・優先度・
        終わった工程の数。指定がなければ null）
        enteredAt・waitingSince
    }
    class WorkCommand {
        <<kind で分ける>>
        designate・priority・rename・
        remove・location・place（上位と連携して
        いるときの、所在だけの手直し）・retryProcessing
    }
    class HostLinkSnapshot {
        workMode・consumableMode
        （standard・connected・integrated）
        hostConnection
        （notLinked・connected・disconnected）
        workHost 上位とつないでいるか（none・linked）
        stoppedBy だれが運転を止めたか
        （none・screen・host）
        連携の判定（workLinked・consumableLinked・
        workCellLinked・sendsReports）
    }
    class ConfigurationSnapshot {
        加工の種類・消耗品の種類・プレートの種類・
        品種・装置・ステーション・ステーションの選び方
        ワークのサイズ・フレームの種類・装置のワーク・
        ローダー・レシピ・ワークを運ぶキャリア・
        指定するのはだれか
    }
    class ContainersSnapshot {
        <<features/tool/api/containers>>
        version 番号
        ContainerData[] 入れ物（id・kind・place）
        place：station・device・agv（搬送）・lost（わけ）
    }
    class ContainerCommand {
        <<kind で分ける>>
        place（ステーションか装置）・remove
    }
    class Account {
        userId・roleName
        Permissions パーミッションの集まり
    }
    class Route {
        screen 画面（ScreenKey）
        target 選んだもの（#/devices/BB0001 など）
    }

    AppServices *-- ServerLink
    ServerLink ..> ServerHandlers : 届いたものを渡す
    ServerHandlers ..> ServerView : useServer
    ServerView "1" *-- "*" SnapshotView
    SnapshotView ..> AgvDetail : toAgvDetails
    SnapshotView ..> Transport : toTransports
    SnapshotView ..> WorksSnapshot : parseWorks
    SnapshotView ..> ConfigurationSnapshot : parseConfiguration
    WorksSnapshot "1" *-- "*" WorkView
    WorkCommand ..> ServerLink : operateWorks
    SnapshotView ..> HostLinkSnapshot : parseHostLink
    SnapshotView ..> ContainersSnapshot : parseContainers
    ContainerCommand ..> ServerLink : operateContainers
    Route ..> Account : 開けるかを pagePermission で確かめる
```

- 型は2段あります。サーバーの形に近い型（`AgvWire`、`TransportData`、`DeviceStatus` など。`parse…` が返す）と、画面に出す形の型（`AgvDetail`、`Transport`、`DeviceInside` など。`to…` や `…Of` が作る）です。ワークと消耗品の構成は、`parse…` が返す型（`WorkView`、`ConfigurationSnapshot`）を、そのまま画面で使います。
- AGV の「充電しているか」は、サーバーが決めたものを受け取ります（`charging`・`failed`・`unknown`）。画面では、標示灯の色に使います（充電できていないは紫）。
- ワークの搬送は、搬送の一覧では種類が「ワーク」で、運ぶものに、ワークの ID・レシピ・工程を出します。AGV のカードの搬送にも、ワークの ID を出します。
- 操作の結果は、業務ごとの言葉の集まりです（`WorkResult`、`ConfigurationResult` など）。サーバーの言葉に、画面で足す `forbidden`（権限がない）と `failed`（応答がない）を加えたものです。

### オブジェクト

運用の operator01 が「ワーク」の画面を開いていて、AGV の様子だけ読めなかった瞬間です（値は例）。

```mermaid
classDiagram
    direction LR

    class view["様子 : ServerView"] {
        つながり = connected
        最新ではない = agvs
    }
    class agvs["AGV の様子 : SnapshotView"] {
        kind = live（前の様子のまま）
        版 = 56
    }
    class transports["搬送の一覧 : SnapshotView"] {
        kind = live
        版 = 23
    }
    class works["ワークの一覧 : SnapshotView"] {
        kind = live
        版 = 8
        指定するのはだれか = screen
    }
    class t14["#14 : Transport"] {
        状態 = running
        種類 = ワーク
        運ぶもの = ワーク W-0104（レシピ R-STD、工程 2/2）
        段階 = 搬送先へ移動
    }
    class w103["W-0103 : WorkView"] {
        所在 = 装置 BB0001（要確認）
        形 = フレームに載っている
        進み具合 = 工程 2 / 全 2
        優先度 = 1
    }
    class w104["W-0104 : WorkView"] {
        所在 = AGV の中（搬送 #14）
        進み具合 = 工程 2 / 全 2
        優先度 = 順位なし
    }
    class tmp["TMP-000001 : WorkView"] {
        仮の ID = はい
        所在 = ローダー LD0001
        進み具合 = 指定を待っている
    }
    class route["今の画面 : Route"] {
        screen = works
    }
    class account["operator01 : Account"] {
        roleName = 運用
        viewWorks、workDesignate、workPriority、
        workCorrect、workProcessingRetry、…
    }

    view *-- agvs
    view *-- transports
    view *-- works
    transports ..> t14
    works ..> w103
    works ..> w104
    works ..> tmp
    w104 ..> t14 : 運ばれている
    route ..> account : viewWorks があるので開ける
```

- 帯の下には「AGV の様子を読めなかったので、表示は最新ではありません。読み込み直してください。」と出ます。ワークの画面は、ワークの一覧の様子だけを使うので、そのまま操作できます。
- W-0103 の行には「優先度を変える」「所在を直す」「加工のリクエストを出し直す」「取り除いた」が出ます（要確認なので、所在を直せる）。
- W-0104 の行には「優先度を変える」「所在を直す」「取り除いた」が出ます（AGV の中のワークも、異常のワークとして所在を直せる）。
- TMP-000001 の行には「指定する」「ID を直す」「取り除いた」が出ます。

消耗品のスタンダードの現場（`?host=consumableStandard`）で、保守の人が「消耗品の検索と手入力」の画面を開いた瞬間です（値は例）。

```mermaid
classDiagram
    direction LR
    class host["上位との連携 : HostLinkSnapshot"] {
        consumableMode = standard
    }
    class list["入れ物の一覧 : ContainersSnapshot"] {
        版 = 3
    }
    class p1["P-0001 : ContainerData"] {
        所在 = ステーション ST0001
    }
    class p3["P-0003 : ContainerData"] {
        所在 = 所在不明（ID の照合が合わなかった）
    }
    class t31["#31 : Transport"] {
        種類 = 入れ物
        運ぶもの = 入れ物 P-0002（BLADE-PLATE）
    }
    host ..> list : standard なので入れ物の一覧を出す
    list *-- p1
    list *-- p3
```

- P-0001 の行には「取り除いた」、P-0003 の行には「所在を直す」「取り除いた」が出ます。
