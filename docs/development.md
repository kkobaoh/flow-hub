# 開発の手引き

AGENTS.md から、ふだんは読まなくてよい、調べるときに見る部分を移したものです。決めごと（何をしてよいか）は AGENTS.md にあり、ここには表、図、手順を置きます。

## 使っているライブラリ

使ってよい条件（商用で使える OSS、コピーレフトでない、ユーザーに確認してから足す）は、AGENTS.md の「サードパーティーのライブラリ」にあります。

| パッケージ | 用途 | ライセンス |
|---|---|---|
| xunit.v3 | テスト | Apache-2.0 |
| Microsoft.Extensions.TimeProvider.Testing | テストの時計（`FakeTimeProvider`。時刻とタイマーを手で進める。.NET 公式。テストのプロジェクトだけが使う。2026-12-10 に追加） | MIT |
| Npgsql.EntityFrameworkCore.PostgreSQL | 本番の DB（PostgreSQL）とのやり取り（EF Core） | PostgreSQL |
| Npgsql | PostgreSQL のドライバー（上の部品が使う） | PostgreSQL |
| @microsoft/signalr（npm） | 画面のリアルタイム更新（SignalR のブラウザ側のクライアント。Microsoft 公式） | MIT |
| react、react-dom（npm） | 画面を作る | MIT |
| typescript（npm） | 画面の型の確かめ | Apache-2.0 |
| vite、@vitejs/plugin-react（npm） | 画面の開発用のサーバーとビルド | MIT |
| storybook、@storybook/react-vite（npm） | 画面の部品を1つずつ確かめる | MIT |
| @types/react、@types/react-dom（npm） | React の型 | MIT |
| tailwindcss、@tailwindcss/vite（npm） | 画面の見た目（CSS） | MIT |
| vitest（npm） | 画面のテスト | MIT |
| jsdom（npm） | 画面のテストで、ブラウザーの代わりをする | MIT |
| @playwright/test（npm） | 画面を本物のブラウザーで確かめる E2E テスト（Microsoft 製。依存の playwright、playwright-core も Apache-2.0） | Apache-2.0 |
| mermaid（npm） | 文書の Mermaid の図が描けるかを確かめる（`npm run docs:diagrams`。画面には入らない） | MIT |

- mermaid の依存の **elkjs は EPL-2.0 か GPL-3.0 の選択** です（EPL-2.0 を選ぶ。ファイル単位の弱いコピーレフト）。lightningcss と同じく、開発の道具の中でだけ動き、配る成果物には入らず、手を加えずに使うので、使ってよいことにしています（2026-12-06 に確認）。そのほかの依存は MIT、ISC、BSD、Apache-2.0、Unlicense、dompurify（MPL-2.0 か Apache-2.0 の選択）です。
- npm のパッケージは、依存しているものも含めてライセンスを確かめています。vite が CSS の処理に使う **lightningcss は MPL-2.0** です（ファイル単位の弱いコピーレフト）。ビルドの道具の中でだけ動き、配る成果物には入らず、手を加えずに使うので、使ってよいことにしています。
- @microsoft/signalr の依存先（Node.js で動かすときに使う ws、node-fetch、eventsource、fetch-cookie、tough-cookie など）も、MIT、BSD、Unlicense（パブリックドメイン相当）で、コピーレフトのものはありません。

## 開発の道具（VS Code）

- 開発は **VS Code** で行います。設定は `.vscode/`（`extensions.json`、`settings.json`、`launch.json`、`tasks.json`）と `.editorconfig` にあります。
  - デバッグは「Api + 画面」で、Api（http://localhost:5020）と画面（Vite の開発用のサーバー、http://localhost:5173 を Edge で）を一緒に起こします。
  - テスト、統合テスト、マイグレーションを作る、画面の型の確かめ・テスト・E2E・Storybook は、タスク（「タスクの実行」）から流せます。
  - `.editorconfig` には、書き方（字下げ、文字コード、行末の空白）だけを書きます。コード分析の指摘の重さやスタイルの規則は、ここで変えません（変えると、指摘を抑える特例と同じになるため）。
- 開発の道具にも、ライブラリと同じ条件（商用で使えること、商用の利用に条件がないこと）を当てはめます。
  - **C# Dev Kit（`ms-dotnettools.csdevkit`）は使いません**（商用の組織で使うには Visual Studio の契約が要るため）。C# のテストは、テストエクスプローラーではなく、タスクとターミナルから流します。
  - **Docker は使いません**（商用の利用に条件があるため）。統合テストの PostgreSQL は、ローカルに入れたものを使います。
  - TypeScript 7 の拡張機能（`typescriptteam.native-preview`）は、まだ試しの段階のため入れません。エディターの補完は VS Code に組み込みの TypeScript で、型の確かめは `npm run typecheck` で行います。

| 拡張機能 | 用途 | ライセンス |
|---|---|---|
| ms-dotnettools.csharp | C# の補完、デバッグ | MIT（同梱の言語サーバーとデバッガーは Microsoft のライセンス。VS Code などと一緒に使うこと、ほかへ配らないことが条件で、商用の開発に使えます） |
| ms-dotnettools.vscode-dotnet-runtime | .NET Install Tool（上の拡張機能と一緒に入る） | MIT |
| vitest.explorer | 画面のテストを、エディターから流す | MIT |
| ms-playwright.playwright | E2E テストを流す、デバッグする | Apache-2.0 |
| bradlc.vscode-tailwindcss | Tailwind のクラスの補完 | MIT |
| editorconfig.editorconfig | `.editorconfig` に従わせる | MIT |

開発のときのつながり：

```mermaid
flowchart LR
    subgraph dev["開発（デバッグの「Api + 画面」）"]
        Edge["Edge"] -->|"http://localhost:5173"| Vite["Vite の開発用のサーバー<br/>（frontend）"]
        Vite -->|"/hubs（SignalR）、/identity/、/system、<br/>/transports、/agvs、/agv-types、<br/>/agv-registrations、/configuration、<br/>/map/、/devices、/consumables、/works、<br/>/messages を渡す"| Api["FlowHub.Api<br/>http://localhost:5020<br/>（装置・ステーション・上位システムは<br/>中のシミュレーターが代わりをする）"]
        AGV["AGV"] -->|"/agv/{agvSerialNumber}/…（HTTP）"| Api
        Host["上位システム<br/>（上位と連携するモードのときだけ。<br/>開発では、仮の上位が代わりをして、<br/>この2本の道は使わない）"] -->|"/host/…（HTTP。キーつき）<br/>搬送の頼み、取りやめ、問い合わせ"| Api
        Api -->|"報告と確かめ（HTTP）<br/>設定の HostLink:HostUrl へ"| Host
        Api --> Sqlite[("SQLite<br/>src/FlowHub.Api/data/<br/>コンテキストごとに1ファイル")]
    end
    subgraph e2e["E2E テスト（npm run e2e）"]
        Chromium["Playwright<br/>（Chromium）"] --> ViteE2E["Vite<br/>:5190"] --> ApiE2E["FlowHub.Api<br/>:5199"] --> SqliteE2E[("SQLite<br/>frontend/.e2e-data/")]
    end
    subgraph it["統合テスト"]
        IntegrationTests["FlowHub.IntegrationTests"] --> Postgres[("ローカルの PostgreSQL<br/>接続文字列はユーザーシークレット")]
    end
```

## プルリクエストの前の確かめ（scripts/check.ps1）

プルリクエストを出す前に、確かめをまとめて流します。社内の CI のパイプラインができたら、**プルリクエストのときだけ**、同じスクリプトを呼びます（流す中身を CI とローカルでそろえるため）。

```powershell
./scripts/check.ps1                # ふだん
./scripts/check.ps1 -Integration   # DB の部分（マイグレーションやテーブル）を変えたとき
./scripts/check.ps1 -Install       # まっさらな環境（CI など）で、先に道具と部品を入れる
```

| 順 | 確かめ | 中身 |
|---|---|---|
| 1 | サーバーのビルド | `dotnet build`（警告はエラー） |
| 2 | サーバーのテスト | `dotnet test --no-build`（アーキテクチャテストを含む。PostgreSQL は使わない） |
| 3 | 画面の型チェック | `npm run typecheck` |
| 4 | 画面のテスト | `npm test`（Vitest） |
| 5 | 画面のビルド | `npm run build` |
| 6 | 画面の E2E（モック） | `npm run e2e:mock`（サーバーなし） |
| 7 | 文書の図 | `npm run docs:diagrams`（git で管理している `.md` の Mermaid の図を、Chromium で描いて確かめる） |
| 8 | 統合テスト | `-Integration` のときだけ。ローカルの PostgreSQL（接続文字列はユーザーシークレットか環境変数） |

- 1つでも失敗したら、そこで止めて 0 以外の終了コードを返します。最後に、確かめごとの結果と時間の表を出します。
- **PostgreSQL の統合テストは、CI では流しません**（社内で Docker を使えないため）。DB の部分を変えた人が、push する前にローカルで `-Integration` を付けて流します。
- 本物のサーバーを使う E2E（`npm run e2e`）と応答時間のテストは、時間がかかるので含めません。画面やサーバーの流れを大きく変えたときに、別に流します。
- Windows PowerShell 5.1 でも PowerShell 7 でも動きます。5.1 は BOM のない UTF-8 を読めないので、`.ps1` は BOM 付きの UTF-8 にします（`.editorconfig`）。
- Vitest は、ドライブ文字が小文字の場所から流すとテストを見つけられないので、スクリプトの中で大文字にそろえています。

## Node の版

- 画面の開発と確かめには、**Node.js v24.14.1** を使います（`frontend/.nvmrc`、`frontend/package.json` の `engines`）。
- **v24.15.0 は使いません。** Windows では、ときどきネイティブの異常（終了コード `0xC0000409`、メッセージなし）で落ちます。E2E の途中で Vite や Playwright のワーカーが止まり、「ユーザーとロールを読み込めませんでした」「サーバーとつないでいます」が出て、テストが落ちていました（plan.md LO-4）。
  - 2026-12-06 に、初期設定の E2E で比べました。v24.15.0 では28回中6回落ち、v24.14.1 では10回中0回でした。似た報告：[nodejs/node#62991](https://github.com/nodejs/node/issues/62991)（v24.15.0 の Windows でのネイティブの異常。v24.14.1 では起きない）。
  - `scripts/check.ps1` は、v24.15.0 なら始める前に止めます。決めた版と違う版なら、知らせてから流します。
- 版を上げるときは、初期設定の E2E（`npx playwright test e2e/setup.spec.ts --project=setup`）を10回ほど流し、落ちないことを確かめてから、`.nvmrc` と `engines` を直します。

## 画面のバンドル

- 地図（最初に開く画面）のほかの画面は、**開いたときに読みます**（`frontend/src/app/lazyPages.ts` の `React.lazy`）。はじめに読む量を減らし、Vite の「500KB を超えた」警告を出さないためです。初めて開く画面は、読み終えるまで「画面を読み込んでいます。」を出します。
- 2026-12-06 時点：はじめに読む JS は 472KB（gzip で 135KB）、画面ごとの JS は 9〜28KB です（分ける前は、1つで 606KB、gzip で 165KB）。
- **ライブラリ（React、SignalR など）は、画面のコードとは別のかたまり（`vendor`）にします**（`frontend/vite.config.ts` の `codeSplitting`。2026-12-15）。はじめに読むのは、画面のコード（約 239KB、gzip で 65KB）とライブラリ（約 274KB、gzip で 82KB）の2つで、どちらも 500KB より小さく、警告は出ません。合わせた量は変わりませんが、画面だけを直したときに、ライブラリの分を読み直さずに済みます。画面のコードが増えて、また 500KB に近づいたら、地図のカードを開いたときに読む形を考えます。
- 画面を足したら、`lazyPages.ts` に足します。App のテスト（`App.test.tsx`）は、`lazyPages` を、すぐ読み込む画面に差し替えて確かめるので、そちらの差し替えにも足します。

## 初回起動の設定

初期設定が済んでいない環境では、API を起動する前に導入担当者が ASP.NET Core の設定 `Identity:SetupPassword`（環境変数名は `Identity__SetupPassword`）に設置先専用のパスワードを設定します。設定値はリポジトリに保存しません。

画面の `/setup` を開きます（開発時は `http://localhost:5173/setup`）。初期設定 API のパスは `/identity/setup/` で始まります。本番の画面と API は HTTPS で提供します。

作成した管理者は `/login` からログインします。通常ログインの API は `/identity/user/` です。初回変更で必要な文字数は `Identity:MinimumPasswordLength`（初期値8）、管理者の無操作期限は `Identity:Administrator:IdleTimeout`（初期値8時間）で設定できます。

通常ログイン後、メニューの「ユーザーとロールの管理」（`/#/users`）を開くと、画面が `GET /identity/user/users` と `GET /identity/user/roles` から一覧を読みます。

管理者が「ユーザーを加える」を選んだときの流れです。

```mermaid
sequenceDiagram
    actor Admin as 管理者
    participant UI as 管理画面
    participant API as 認証 API
    participant DB as Identity DB
    Admin->>UI: ユーザー ID を入力して追加
    UI->>API: GET /identity/user/session
    API-->>UI: CSRF トークン
    UI->>API: POST /identity/user/users（ID、Cookie、CSRF トークン）
    API->>DB: 管理者の権限、ID、デフォルトのロールを確認
    alt 登録成功
        API->>DB: ユーザー、ロール、仮パスワードのハッシュを保存
        API-->>UI: 仮パスワード
        UI-->>Admin: 仮パスワードを一度だけ表示
        Admin->>UI: 閉じる
        UI->>API: 一覧を再取得
    else 登録を拒否
        API-->>UI: エラー
        UI-->>Admin: 追加できなかったことを表示
    end
```

ロール欄で選択したときの流れです。同時変更はサーバーが保存する順に反映します。

```mermaid
sequenceDiagram
    actor Admin as 管理者
    participant UI as 管理画面
    participant API as 認証 API
    participant DB as Identity DB
    Admin->>UI: 対象ユーザーのロールを選ぶ
    UI->>API: POST /identity/user/users/role（ユーザー ID、ロール ID、CSRF トークン）
    API->>DB: トランザクションを開始し、固定管理者ロールの行をロック
    API->>DB: 操作者の現在の権限、対象ユーザー、ロール、他の管理者を照合
    alt 変更できる
        API->>DB: ロールを更新してコミット
        API-->>UI: 204
    else 最後の管理者の降格
        API-->>UI: 409
    else 管理権限がない
        API-->>UI: 403
    end
    UI->>API: 一覧と現在の権限を再取得
```

通常ログインの無操作期限は、認証 Cookie を受けたリクエストごとに現在のロールで判定します。画面は SignalR のロングポーリングを使います。更新データが届かないときもサーバーは最長15秒でポーリングを返し、クライアントが次の要求を送るため、接続維持も期限の延長に含まれます。

管理者が「ロックを外す」を押したときの流れです。

```mermaid
sequenceDiagram
    actor Admin as 管理者
    participant UI as 管理画面
    participant API as 認証 API
    participant DB as Identity DB
    Admin->>UI: ロックを外す
    UI->>API: POST /identity/user/users/unlock（ユーザー ID、表示したロックの識別番号、CSRF トークン）
    API->>DB: 管理権限を確認し、識別番号が一致する有効なロックだけ解除
    alt 解除成功、解除済み、または期限切れ
        API-->>UI: 204
    else 別のロックが有効
        API-->>UI: 409
        UI-->>Admin: 新しいロックがかかったことを表示
    end
    UI->>API: 一覧を再取得
```

他のユーザーの仮パスワードを再発行するときの流れです。

```mermaid
sequenceDiagram
    actor Admin as 管理者
    participant UI as 管理画面
    participant API as 認証 API
    participant DB as Identity DB
    participant Client as 対象ユーザーの端末
    Admin->>UI: 対象ユーザーを選び、確認画面で再発行を確定
    UI->>API: POST /identity/user/users/temporary-password（対象 ID、CSRF トークン）
    API->>DB: 現在の管理権限と対象ユーザーを確認
    alt 管理者が他のユーザーを指定
        API->>DB: 新しいハッシュと変更必須状態を保存。失敗回数とロックは保持
        API-->>UI: 仮パスワード
        UI-->>Admin: 一度だけ表示
        Client->>API: 旧 Cookie で認証が必要な操作
        API-->>Client: 401（再ログイン）
    else 自分自身への再発行または権限不足
        API-->>UI: 403
    end
```

本人がメニューからパスワードを変えるときは、通常ログインの変更画面（`/login?change-password`）を開きます。

```mermaid
sequenceDiagram
    actor User as 本人
    participant UI as 変更した端末
    participant API as 認証 API
    participant DB as Identity DB
    participant Other as 別の端末
    User->>UI: 現在のパスワードと新しいパスワードを入力
    UI->>API: POST /identity/user/password（認証 Cookie、CSRF トークン）
    API->>DB: セッションとロックを確認し、現在のパスワードを照合
    alt ロック中または照合失敗
        API-->>UI: ロック中なら429。照合失敗はログインと共通の回数に記録
    else 新しい値が同じか短い
        API-->>UI: 400（入力し直す理由）
    else 変更成功
        API->>DB: 新しいパスワードのハッシュを保存
        API-->>UI: 新しい認証 Cookie
        Other->>API: 古い Cookie で認証を必要とする操作
        API-->>Other: 401（再ログイン）
    end
```

ロールの追加と編集は、同じ API で保存します。

```mermaid
sequenceDiagram
    actor A as 管理者
    participant UI as ロール画面
    participant API as 認証 API
    participant DB as 認証 DB
    A->>UI: 名前と無操作期限を入力して保存
    UI->>API: POST /identity/user/roles/save（編集時は ID、CSRF トークン付き）
    API->>DB: 管理者ロール行をロックし、操作者と対象を確認
    alt 名前と期限が有効
        API->>DB: ロールを追加または更新してコミット
        API-->>UI: 保存成功
        UI->>API: ロール一覧を再取得
    else 保存できない
        API-->>UI: エラー
        UI-->>A: 入力を保持して理由を表示
    end
```

管理画面は `GET /identity/user/account` の `userId` と `permissions` で、操作中のユーザーと管理権限を確認します。サーバーは要求ごとにユーザーと現在のロールを照合し、そのロールのパーミッションを返します。

業務画面では操作の HTTP 応答、SignalR の接続交渉とロングポーリングの応答で認証失効を検出します。

業務画面のメニューで「ログアウト」を押したときの流れです。

```mermaid
sequenceDiagram
    participant UI as 業務画面
    participant API as 認証 API
    UI->>API: GET /identity/user/session
    alt ログイン中
        API-->>UI: CSRF トークン
        UI->>API: POST /identity/user/logout（トークン付き）
        API-->>UI: 認証 Cookie を削除
    else セッション失効済み
        API-->>UI: 401
    end
    UI->>UI: 業務画面と SignalR 接続を終了し、/login へ移動
    Note over UI,API: 履歴から業務画面に戻っても、再度認証を確認する
```

```mermaid
sequenceDiagram
    participant UI as 業務画面
    participant API as 認証 API
    Note over UI: 初回表示・画面切り替え・再接続・操作の403
    UI->>API: GET /identity/user/account
    alt 取得成功
        API-->>UI: ユーザー ID、ロール名、パーミッション
        UI->>UI: 操作ごとのボタンに反映
    else 取得失敗
        UI->>UI: 閲覧を継続し、操作を無効化
        UI->>API: 「再取得」で同じ要求を送信
    end
```

画面用ハブ `/hubs/screen` は通常のユーザー Cookie と初回パスワード変更済みの状態を要求します。接続交渉と各ポーリング要求で同じ認可ポリシーを使います。サーバーが提供する転送方式はロングポーリングです。未認証または初期設定専用の Cookie だけの場合は 401、仮パスワードの変更待ちは 403 です。

```mermaid
sequenceDiagram
    participant UI as 業務画面
    participant API as サーバー
    UI->>API: ログイン後に画面用ハブの接続を交渉
    API-->>UI: 通常ログインを確認し接続を許可
    UI->>API: ロングポーリング
    API-->>UI: Cookie を検証し、画面の状態を返す
    UI->>API: 業務 HTTP または SignalR の通信
    API-->>UI: 401 未認証
    UI->>UI: 操作を止め、再接続タイマーと SignalR 接続を終了
    UI->>UI: /login に移動
```

### 画面からの操作の共通の流れ

画面からの操作は、どれも同じ流れで受け付けます。サーバーは、送信のたびに現在の権限を確かめるので、画面を開いたあとに変わった権限も反映します。

```mermaid
sequenceDiagram
    participant UI as 業務画面
    participant API as 画面用 API
    participant Target as 渡す先（下の表）
    UI->>API: GET /identity/user/session
    API-->>UI: CSRF トークン
    UI->>API: 操作を送信（認証 Cookie・CSRF トークン）
    API->>API: 通常ログイン・その操作に必要な現在の権限・トークンを確認
    alt 許可
        API->>Target: 操作を実行
        Target-->>API: 操作結果
        API-->>UI: 操作結果
    else 権限不足
        API-->>UI: 403
        UI->>UI: 権限がないことを、操作した場所に表示
    end
```

| 操作 | 窓口 | 確かめる権限 | 渡す先 | 補足 |
|---|---|---|---|---|
| 運転のスタート・停止 | `POST /system/start`、`/system/stop` | operation | 配車 | 成功は 204。未認証は 401、仮パスワードの変更待ちと権限不足は 403、トークン不正は 400。運転状態の取得（`GET /system/status`）は通常ログインだけを確かめる |
| 搬送の取りやめ | `POST /transports/{id}/cancel` | transportCancel | 配車 | 搬送の段階に応じた結果を返す。未知の搬送番号は 404 |
| 待たせている上位の頼みの取りやめ（ワークのコネクテッド） | `POST /transports/held/cancel`（中身は `{ "commandId" }`） | transportCancel | 上位との連携 | `canceled`・`notHeld`（もう配車へ頼んだか、終わった）・`unknownCommand` を返す。コマンド ID がないか読めなければ 400（`invalid`）。取りやめたことは、上位へ報告する。`/transports` は Vite の設定ですでに渡している（2026-12-15） |
| ストッカー設定の保存 | `POST /devices/{deviceId}/stocker-setting`（品種別個数） | stockerSetting | 消耗品の管理 | 権限不足のときは、設定を変えない |
| 置き場所の「確かめてください」を解く | `POST /devices/{deviceId}/plate-places/{place}/resolve-check` | stockUpdate | 消耗品の管理 | `resolved` か `notNeedingCheck` を返す。知らない装置は 404、装置にない置き場所は 400。`/devices` は Vite の設定ですでに渡している |
| 消耗品の出庫・要確認の修正・指名・指名取消 | － | 消耗品操作権限 | 消耗品の管理・搬送計画 | － |
| 在庫の手入力（登録・修正・削除） | － | 在庫手入力権限 | 消耗品の管理・搬送計画 | － |
| キャリアの高さの設定・解除 | 対象パネルと高さ（解除時は null）を送る | 操作別の権限 | マップ | 公開中の版の受け渡しパネルに設定する。保存した高さ、解除結果、または変更できない理由を返す |
| AGV 本体と種類の登録・変更・削除、登録をそろえる | － | 要求された登録操作の権限 | AGV と種類の登録管理 | 交通整理と配車で AGV の登録が食い違い、「登録をそろえる」を選んだ場合も同じ流れ |
| 消耗品の構成の変更（加工の種類・品種・入庫の予定・装置・ステーション） | － | 構成画面の閲覧権限と、要求された作業の権限 | 消耗品の管理 | － |
| 緊急停止 | AGV のカード | emergencyStop | 交通整理 | 確認ダイアログを挟まずに送信を始める。受付結果は、状態による拒否とパネル予約による拒否を区別する。権限不足はカードに理由を出す |
| アラームクリア・位置リセット | AGV のカード | recovery | 交通整理 | 確認ダイアログで確定してから送信する。ほかは緊急停止と同じ |
| コントロールステータスの切り替え | AGV のカード | 現在と切り替え先がともにオート・割り当て停止なら controlBasic、それ以外は controlAdvanced | 配車・交通整理 | 画面を開いてから AGV の状態が変わる場合があるので、サーバーは交通整理が持つ現在の状態と、指定された切り替え先を組にして判定する。権限不足はカードに理由を出す |
| マニュアル操作（移動・単発動作・キャリア昇降） | マニュアル操作欄 | manual | 交通整理 | 操作結果、または状態による拒否を返す。権限不足はマニュアル操作欄に理由を出す |

マップ編集画面で下書きを開くとき（`GET /map/draft`）は、閲覧のみのロールでも通常ログインが済んでいれば取得できます。未ログインは 401、仮パスワードの変更待ちは 403 で、通常ログイン済みなら下書きの状態・公開版番号・キャリアの高さを返します。

マップの下書きは、保存・検証・公開のたびに現在の編集権限を確認します。検証後に権限が外れた場合も、公開時に拒否します。

```mermaid
sequenceDiagram
    participant Map as マップ公開処理
    participant Dispatch as 配車
    participant UI as 運転操作画面
    Map->>Dispatch: 停止を確認して公開を開始
    UI->>Dispatch: スタート要求
    Dispatch-->>UI: 409 mapPublishing（公開後の再操作を案内）
    Map->>Dispatch: 公開処理が終了
    Note over Dispatch: 停止を維持
    UI->>Dispatch: 利用者が再度スタート
    Dispatch-->>UI: 204
```

```mermaid
sequenceDiagram
    participant UI as マップ編集画面
    participant API as 画面用 API
    participant Store as 下書きの保存先
    UI->>API: セッション情報を取得
    API-->>UI: CSRF トークン
    UI->>API: トークンと操作内容を送信（保存・公開には版番号、公開担当者は下書き本体を省略）
    API->>API: ログイン状態・操作別の権限・トークンを確認（下書き本体の公開には編集権限も必要）
    alt 権限不足
        API-->>UI: 403（要求した操作の権限がないことを表示）
    else 認証・権限・トークンが有効
        alt 検証
            API-->>UI: 検証で見つかった問題の一覧
        else 保存
            API->>Store: 版番号が一致すれば保存
            Store-->>API: 保存結果と現在の版番号
            API-->>UI: 保存済み、または競合
        else 公開
            API->>Store: 現在の版番号と保存済みの共有下書きを取得
            API->>API: 版番号を照合し、本体省略時は共有下書きの存在を確認
            API->>API: 運転状態と AGV の停止を確認し、対象のマップを再検証
            API-->>UI: 公開した版番号、または公開できない理由
        end
    end
```

パーミッション表の保存では、各チェックの変更先の値をサーバーに渡します。

```mermaid
sequenceDiagram
    participant UI as 管理者の画面
    participant API as 認証 API
    participant DB as 認証 DB
    UI->>API: POST /identity/user/roles/permissions（変更したチェックと CSRF トークン）
    API->>DB: 管理者ロール行をロックし、操作者・変更内容・対象ロールを確認
    alt すべての対象が存在する
        API->>DB: 指定されたチェックだけを更新し、一括でコミット
        API-->>UI: 保存成功
    else 変更対象のロールが削除済み
        API-->>UI: 404（全件取り消し）
        UI->>UI: 保存できなかった理由を表示
    end
    UI->>API: 最新の一覧を取得
```

ロール一覧から新規ユーザーのデフォルトを変更する流れです。

```mermaid
sequenceDiagram
    participant A as 管理者Aの画面
    participant B as 管理者Bの画面
    participant API as 認証 API
    participant DB as Identity DB
    Note over A,B: 両者が「閲覧のみ」がデフォルトの一覧を開く
    A->>API: POST /identity/user/roles/default（運用、CSRFトークン）
    API->>DB: 管理権限を確認し、デフォルトを「運用」に変更してコミット
    API-->>A: 204。画面が一覧を再取得
    B->>API: 同じ一覧から「保守」を指定
    API->>DB: 管理権限を確認し、デフォルトを「保守」に変更してコミット
    API-->>B: 204。画面が一覧を再取得
    B->>API: ユーザーを追加
    API->>DB: 現在のデフォルト「保守」で登録
```

ロールを削除するときは、確認画面を開いてから変わる可能性がある条件をサーバーでも調べます。

```mermaid
sequenceDiagram
    actor Admin as 管理者
    participant UI as 管理画面
    participant API as 認証 API
    participant DB as Identity DB
    Admin->>UI: ロール名を確認して削除を確定
    UI->>API: POST /identity/user/roles/delete（ロール ID、CSRF トークン）
    API->>DB: 管理権限を確認し、ユーザー追加・ロール変更と削除を直列に処理
    alt 未使用で、固定でもデフォルトでもない
        API->>DB: ロールと対応するパーミッションを削除してコミット
        API-->>UI: 204
    else 削除条件を満たさない
        API-->>UI: 409
    else 対象がすでに存在しない
        API-->>UI: 204（削除済み）
    end
    UI->>API: 一覧を再取得
```

## 初期データ

- 設定（`InitialData:Path`）で **ファイルを指定したときだけ** 入れます。開発用の設定（appsettings.Development.json）にだけ書き、本番の設定には書きません。
- マップ、交通整理、配車、受け渡す相手（Equipment）、消耗品の管理、ワークの管理の **6つの DB がすべて空のときだけ**（ワークの管理は、サイズ・フレームの種類・装置のワークの設定・ローダー・レシピのどれもないとき）、まとめて入れます。1つでも中身があれば、何も入れません（複数の DB にまたがる構成が、中途半端に入らないようにするため）。
- 入れる前に全体を確かめ、**ファイルがない、または中身が正しくないとき** は、何も入れずに、ログに出して **起動しません**。
- 中身は、動作を確かめやすい小さな構成にします（実際の配置がわかったら合わせます）。
- 装置（`consumables.devices`）は、`serialNumber`（シリアルナンバー）、`transferPanel`、`slotsPerStocker`、`platePlaces` と、`kind`（装置の種類）を書きます。`kind` を書かなければ、シリアルナンバーの先頭の2文字になります（形が違って読めなければ、書かないと起動しません）。装置は、先に装置の登録（Equipment）へ入れ、そのあと消耗品の設定を入れます。ステーションも同じです。
- ワークの設定（`works`）は、`sizes`（ワークのサイズの名前）、`frameTypes`（フレームの種類の名前）、`devices`（装置のワークの設定。装置は `consumables.devices` にあるもの）、`loaders`（ローダーのシリアルナンバー、受け渡しパネル、入庫する形、出庫する形、置ける数）、`recipes`（工程ごとに、装置とデバイスデータの名前の組）、`carriers`（ワークの形 `Bare`・`Framed` ごとの、運ぶキャリアの種類）を書きます。書かなかったものは、入れません。レシピの工程の装置にワークの設定がないか、形がつながらなければ、起動しません。
- 開発用の設定では、ワークの仮の相手が **2分ごと** に、ローダー LD0001 へ「入庫した」を知らせます（`Simulator:WorkEntryInterval`。置ける数の 2 個まで）。画面の「ワーク」で入庫したワークにレシピ R-STD を指定すると、AA0001 → BB0001 → LD0001 の順に運びます（AGV のシミュレーターをつなぎ、位置リセットしておきます）。ワークの搬送を上位と連携させたとき（`HostLink:WorkMode` が `Standard` か `Connected`）は、この入庫は出ません（入庫は上位が受けるため。仮の上位から搬送を頼みます）。

```
              ST0001           ST0002（ステーション）
               |              |
SB ─ P1 ─ P2 ─ P3 ─ P4 ─ SB2         SB, SB2：待機パネル（SB2 は充電ピンあり）
     |                   |
     P8 ─ P7 ─ P6 ─ P5
     |    |    |
  LD0001 BB0001 AA0001（ローダーと装置の受け渡し）
```

| 構成 | 中身 |
|---|---|
| マップ | 通常パネル8枚の環。パネルの間はすべて1000mm、両方向。行き止まりは、ステーションの受け渡し2枚、装置の受け渡し2枚、ローダーの受け渡し1枚（LD）、待機パネル2枚（1枚は充電ピンあり） |
| AGV | 種類は1つ（前進 500mm/秒、後退 250mm/秒、回転 90度/秒、充電の設定値は既定値）。AG0001 と AG0002、キャリアの種類は `tool-carrier` |
| 消耗品の管理 | グラインダーホイール：加工の種類 `drill`（キャリアに4本）、品種 `DR-5` と `DR-8`。ダイシングブレード：加工の種類 `cut`、プレートの種類 `dicing-blade-plate`（1枚に4個）、品種 `DB-1`。装置 AA0001、BB0001（ストッカー1つ、スロット10個。BB0001 はプレートの置き場所も2枚）。ストッカーの設定は AA0001 が `DR-5` 3本・`DR-8` 2本、BB0001 が `DR-5` 2本と、置き場所1に `DB-1` 2個。ステーション ST0001（グラインダーホイール）、ST0002（ダイシングブレード）。プレートを運ぶキャリアの種類は `tool-carrier`。入庫の予定と空のプレートはなし（在庫と空のプレートは、シミュレーターの補充で入る） |
| ワークの管理 | サイズ 12インチ・8インチ、フレームの種類 標準フレーム。装置のワークの設定は AA0001（そのまま → フレーム、持てる数 1）、BB0001（フレーム → フレーム、1）。ローダー LD0001（受け渡しパネル LD。そのままで入庫、フレームで出庫、置ける数 2）。レシピ R-STD（AA0001 のデバイスデータ AA-STD → BB0001 の BB-STD）。ワークを運ぶキャリアの種類は、どちらの形も 	ool-carrier（消耗品と同じ AGV で運ぶ） |

## シミュレーター（装置・ステーション・上位システム）

本物の通信ができるまで、装置・ステーション・上位システムのポートは、**自動で完了を返すシミュレーター**（`FlowHub.Simulator`）で仮に実装します。待ち時間は `TimeProvider` で測ります（テストでは早送りできます）。待ち時間の既定値は仮の値で、現場の目安がわかったら合わせます。

| 頼み | シミュレーターがすること | 待ち時間（設定値） |
|---|---|---|
| 装置への受け渡しの許可 | 待ち時間のあとに、受け渡しの完了を通知する。出し入れした消耗品の ID は、頼んだとおり。降ろしたときは、続けてすぐ、指示された入れ先のスロットに「ストッカーに入れた」を通知する | 既定 **10秒** |
| ステーションへの受け渡しの許可 | 同じ | 既定 **10秒**（装置とは別の設定値） |
| ステーションへの出庫の頼み | 待ち時間のあとに、ステーションから「出た」を通知する | 既定 **10秒**（受け渡しとは別の設定値） |
| 上位システムへの補充の頼み | 待ち時間のあとに、頼まれた数だけ **新品** の消耗品を新しい ID（`SIM-品種-連番`）で作り、入庫の予定に登録して、ステーションで読み取った通知を送る。入庫するステーションは設定で指定する（指定がなければ、その品種の種類を扱うステーションのうち ID の順で一番目） | 既定 **60秒** |
| 上位システムへの段取り替えのエラー | ログに残すだけ | － |
| ステーションへのプレートの頼み | 応答の待ち時間のあとに、作れるか（そのステーションに在庫と空のプレートがあるか）を応える。作れるなら、作る待ち時間のあとに、指名したものと、そのステーションの在庫の入庫した順に載せて「できた」を通知し、空のプレートを1枚減らした枚数を知らせる | 応答 既定 **5秒**、作る 既定 **30秒** |
| ステーションでのプレートの受け渡しの許可 | ステーションの待ち時間のあとに、プレートの中身で完了を通知する。降ろすとき（届けずに返したプレート）は、空のプレートを1枚増やした枚数も知らせる | 既定 **10秒** |
| 装置でのプレートの受け渡しの許可 | 装置の待ち時間のあとに、頼んだとおりの完了を通知する。降ろしたら、使い終わる時間のあとに、その置き場所のプレートごとの回収を指示する。積んだ（回収した）プレートをステーションで降ろしたら、空のプレートを1枚増やした枚数を知らせる | 受け渡し 既定 **10秒**、使い終わる 既定 **5分** |
| ステーションへの出す消耗品の頼み | すぐに、指名したものと、そのステーションの在庫の入庫した順（先入れ先出し）で選んだ ID を返す（除いてほしい ID は選ばない）。足りなければ、あるぶんだけ返す | なし（すぐ返す） |
| 上位システムへの空のプレートが足りない知らせ | 補充の待ち時間のあとに、人が空のプレートを1枚足したものとして、増やした枚数を知らせる | 既定 **60秒**（補充と同じ設定値） |

- 空のプレートの枚数の知らせの番号は、ステーションごとに、起動して最初の知らせを振り直しの印（-1）にし、そのあと 1 から付けます。

- いつも頼んだとおりに完了します。時間のばらつきや、エラー（照合のエラー、空きスロットがないなど）は起こしません。必要になったら足せる作りにします。
- **仮の上位**（搬送の頼みと報告の相手。`HostSimulator`）：上位と連携するモード（`HostLink:WorkMode` が `Standard`）で、設定の `Simulator:UseHost` を `true` にすると、上位への報告を、上位の URL へ送らずに、プロセスの中で受けて覚えます（新しいほうから 1,000 件）。このときは、上位の URL（`HostLink:HostUrl`）とキー（`HostLink:ApiKey`）がなくても起動できます。上位の代わりに頼みを出す入り口（搬送の頼み、取りやめ、外へ出た知らせ）を持ち、組み立てのテストが使います。HTTP で頼みを試したいときは、キーを設定して、本物と同じ窓口（[host-protocol.md](host-protocol.md) の `/host/…`）へ送ります。
- AGV は、本物か、下の **AGV のシミュレーター** がつないでくる前提です。

## AGV のシミュレーター（tools/FlowHub.AgvSimulator）

本物の AGV のかわりに、**別のプロセス** で、本物と同じく HTTP でシステムにつなぎます（[agv-protocol.md](agv-protocol.md)）。`src/` のプロジェクトは参照しません（通信の仕様だけを知る。アーキテクチャテストで守らせる）。

```powershell
dotnet run --project tools/FlowHub.AgvSimulator -- --server http://localhost:5020 --agvs AG0001,AG0002 --charge-panels SB2
dotnet run --project tools/FlowHub.AgvSimulator -- --config agv-sim.json   # 細かい設定はファイルで（項目は下の表の名前）
```

- 起動したら、システムが把握していた位置を聞き（わかれば、そこから始める）、今の充電残量を知らせ、コマンドを `lastReceived=-1` から取りに行きます（再起動と同じ）。位置がわからなければ、本物と同じく、**画面で位置リセットするのを待ちます**。
- 受け取ったコマンドと、送った通知を、ログ（コンソール）に出します。止めるときは Ctrl+C です。

| 設定（JSON の名前） | 中身 | 既定値 |
|---|---|---|
| `server`（`--server`） | つなぐシステムの URL | `http://localhost:5020` |
| `agvs`（`--agvs`） | 動かす AGV のシリアルナンバー | `AG0001` |
| `chargePanels`（`--charge-panels`） | 充電ピンのあるパネルの ID（シミュレーターはマップを知らないので渡す） | なし |
| `speedMmPerSecond` | 走る速さ。前進・後退にかかる時間は、距離をこれで割る | 500 |
| `rotateSecondsPer90Degrees` | 90度の回転にかかる秒数（近いほうに回った角度に比例） | 2 |
| `carrierSeconds` | キャリアを上げる、下げるのにかかる秒数 | 3 |
| `measuredHeightMm` | 高さのないキャリアを下げるコマンドで、測ったことにする高さ | 100 |
| `initialBatteryPercent` | 起動したときの充電残量 | 100 |
| `drainMmPerPercent` | 充電残量が 1% 減るまでに走る距離（mm） | 10000（10m） |
| `chargeSecondsPerPercent` | 充電ピンのあるパネルに停車している間、1% 増えるまでの秒数 | 10 |

- 動作コマンドは、受け取ったらすぐ受信を知らせ、動作ごとに、かかる時間のあとで完了を知らせます。次の動作は、前の動作を終えた時刻から始めます。
- 緊急停止は、すぐに残りの動作を捨て、アラームにしてエラー（`serverRequestedStop`）を知らせます。アラームの間は、動作とキャリアのコマンドを動かさず、ログに残します。アラームクリアで戻ります。
- 充電残量が 0% になったら、充電切れのエラー（`batteryDepleted`）を知らせて止まります（アラームになる）。
- 位置リセットを終えたら、今の充電残量も知らせます（登録されたばかりの AGV の残量を、システムが知るため）。
- 充電残量の通知には、充電しているか（`charging`）を添えます。充電ピンのあるパネルに停車していて満充電でなければ、充電しています。残量が変わったときのほか、充電しているかが変わったとき（停車した、動き始めた、満充電になった）にも知らせます。
- つながらない・時間切れなら、1秒待ってやり直します。通知は出した順に送り、送れなかった通知は同じものを送り直します（順番を崩さない）。読めない・登録されていないと断られた通知は、ログに残して送り直しません。
- 時間のばらつきや、緊急停止・充電切れ以外のエラー（バンパー、十字の検出漏れなど）は、まだ起こしません。

## 構成を比べるシミュレーション（tools/FlowHub.LayoutSimulator）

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
| `--work-mode <モード>` | ワークの搬送のモード（2026-12-16）。`integrated`（既定。今までどおり）、`standard`、`connected`、`compare`（スタンダードとコネクテッドを続けて流して、比べる表 `mode-comparison.md`・`mode-comparison.csv` を出す）。`standard`・`connected`・`compare` では、道具の中の「上位の役」が搬送を頼みます。上位の役の決まり、数える項目、見本の現場で比べた結果は、[tools/FlowHub.LayoutSimulator/README.md](../tools/FlowHub.LayoutSimulator/README.md)「ワークの搬送のモードを比べる（スタンダードとコネクテッド）」 |
| `--host-delay <秒,秒,…>`、`--host <naive\|smart\|both>` | 上位の役の、反応の遅れ（既定 `0,5,30`）と、運ぶ先の装置が空いているかを見てから頼むか（既定 `both`）。書いた組み合わせを、すべて流す（`--work-mode` が `standard`・`connected`・`compare` のとき） |

終わりの値は、0（すべて流せた）、1（引数やシナリオが正しくない、止めた）、2（失敗した案がある。報告は書く）です。どれか1つのシナリオに書き間違いがあれば、1つも流しません。

| シナリオの項目 | 中身 | 既定値 |
|---|---|---|
| `name` | 報告に出す名前 | ファイルの名前 |
| `initialData` | もとの構成（マップ、AGV、装置、ステーション）。[初期データ](#初期データ) と同じ形のファイル。シナリオのファイルの場所から見た道でよい | （必ず書く） |
| `agvs` | 置く AGV（`serialNumber`、`panel`、`heading`）。もとの構成に登録してある AGV を、パネルに位置リセットしてオートにする。行き止まりのパネルなら、向きは入ってくる向き | なし（置かない） |
| `warmUpMinutes` | ならしの時間（分）。この間の動きは数えない | 30 |
| `measureMinutes` | 数える時間（分） | 480 |
| `demand` | スロットのある装置が、消耗品1個を使い終わるまでの時間。`useMinutes`（平均）、`spreadMinutes`（平均 ± この幅で一様）、`overrides`（装置 `device` と品種 `variety` ごとの決まり。上から見て最初に当てはまったもの） | 書かなければ、装置は消耗品を使わない |
| `works` | ワークの動き（下の表）。もとの構成に、ワークの設定（装置のワークの設定、ローダー、レシピ、サイズ、キャリアの種類）が要る | 書かなければ、ワークは入庫しない |
| `seed` | 乱数の種。同じ種なら、同じ結果になる（消耗品の使う時間と、ワークの動きは、別の乱数。ワークを足しても、消耗品の使う時間の並びは変わらない） | 1 |
| `agv` | AGV の動き（走る速さなど。項目は「AGV のシミュレーター」の表） | AGV のシミュレーターの既定値 |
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

- **ワークの動き**：ローダーごとに、入庫の間隔がたったら、置ける数に空きがあれば、通し番号の ID（`W-000001`）で「入庫した」を知らせ、すぐレシピ・サイズ・優先度を指定します（本物では、人が画面で指定するところ）。空きがなければ、空くまで待って、空いたらすぐ入庫します。指定できなければ（レシピやサイズがない、ローダーの形と合わない）、その案は失敗にします。装置とローダーの知らせ（受け入れできる、加工が終わった、取り出された）は、ワークの仮の相手（上の「シミュレーター」と同じもの）が、シナリオの時間で出します。いつも頼んだとおりに終わり、加工のリクエストを断るなどの異常は起こしません。
- **3台以上を比べたいとき** は、AGV と待機パネルを足した、もとの構成のファイルを別に作ります（リポジトリの初期データは、AGV 2台・待機パネル2枚）。マップを変えた案も、別のもとの構成とシナリオにします。
- **装置の動き**：スロットのある装置は、ストッカーの設定にある品種ごとに、新品を1個ずつ加工部に取り込み、使う時間がたったら元のスロットに戻して廃棄リクエストを出し、すぐ次の新品を取り込みます。プレートに載ったまま置く装置（ダイシングブレード・プリカットボード）は、装置のシミュレーター（上の「シミュレーター」）の動きのままです。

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

## 新しい機能をどこに置くか

新しい機能を、別のプロジェクト（コンテキスト）に分けるか、既存のプロジェクトに足すかは、次の指標で決めます。

**分ける理由**（どれか1つでも当てはまれば、別のプロジェクトにする）

| 問い | 例 |
|---|---|
| **取り外したり、差し替えたりする単位か**。将来、別のものに置き換える、なくす、両立させる見込みがあるか | ルーティングと全台の経路の計画（既存システムのルート計算に差し替える）。消耗品の管理（ワーク管理と入れ替える、両立させる） |
| **入れると、依存の向きが崩れるか**。知るべきでない相手を知る、矢印が逆を向く、輪になる | 画面のメッセージ（どのコンテキストに入れても、ほかのコンテキストのイベントを知ることになる）。配車は運ぶものを知らない |
| **自分の状態と DB のスキーマを持ち、変わる理由が違うか**。変える人、変える頻度、版の考え方が違う | マップ（版のスナップショット。編集するのは管理者）と交通整理（走っている間に刻々と変わる） |
| **同じ言葉が、違う意味になるか**。入れると、1つの型に2つの意味が混ざる | 「予約」は、交通整理ではパネル、消耗品の管理では届ける消耗品 |

**足す理由**（こちらが強ければ、既存のプロジェクトに足す）

| 問い | 例 |
|---|---|
| **既存の集約の状態を、同じロックや同じトランザクションで読み書きするか**。分けると、結果整合やイベントの往復が要るようになる | 段取り替え（ストッカーの設定と在庫を一緒に見る）は、消耗品の管理に足した |
| **既存のコンテキストの言葉だけで説明できるか** | 指名（AGV での交換）は、消耗品の管理の言葉で説明できる |
| **分けても、公開インターフェースが広がるだけか**。差し替える見込みがない | マニュアル操作は、交通整理に足した |

**あいだの選び方**：分ける理由がまだ確かでないとき（仕様が固まっていないときなど）は、**同じプロジェクトの中で、インターフェース（ポート）とフォルダで切り離して** おき、理由が確かになったら外に出します（例：ステーション）。

**組み立てでつなぐだけのもの**：状態を持たず、あるコンテキストのイベントを別の形に変えて渡すだけなら、プロジェクトにせず、組み立て（`FlowHub.Api`）の購読者にします（例：イベントを文にして、画面のメッセージに渡す）。状態を持つようになったら、分ける理由に当てはまるかを考え直します（画面のメッセージは「DB に残す」が加わって、`FlowHub.Notifications` に分けた）。

**判断の順番**
1. 組み立てでつなぐだけで済むかを見る。
2. 分ける理由に当てはまるかを見る。当てはまらなければ、既存のプロジェクトに足す。
3. 迷ったら、まず同じプロジェクトの中で切り離しておく。分けるのはあとからでもできるが、まとめ直すのは高くつくため。
4. 分けると決めたら、依存の向きの決まり（`tests/FlowHub.ArchitectureTests/ContextRules.cs`）と、AGENTS.md のコンテキストの表、docs/architecture.md のコンテキストの表・図、ディレクトリを、一緒に直す。

## ディレクトリ

```
src/
  FlowHub.BuildingBlocks/
  FlowHub.Map/           （コンテキストは、どれも下に2つのプロジェクトを持つ）
    FlowHub.Map/           本体（Domain、Application、Infrastructure、直下の入り口）
    FlowHub.Map.Contracts/ ほかのコンテキストに見せる型
  FlowHub.Routing/
  FlowHub.PathPlanning/
  FlowHub.Notifications/
  FlowHub.Identity/
  FlowHub.Traffic/
  FlowHub.Dispatching/
  FlowHub.ToolPlanning/
  FlowHub.Equipment/     （受け渡す相手：装置、ステーション、ローダーの登録）
  FlowHub.Consumables/
  FlowHub.Works/         （ワークの管理：ワークの設定、レシピ、ワークの記録）
  FlowHub.WorkPlanning/  （ワークの搬送計画：運ぶ先と運ぶワークの選び方）
  FlowHub.HostLink/      （上位との連携：上位からの搬送の頼みの受け付けと報告。今あるのは、ワークのスタンダードと、コネクテッドのサーバー側）
  FlowHub.Simulator/
  FlowHub.Gateway/       （外部との窓口：AGV、上位システム。装置とステーションは、まだシミュレーターが代わりをする）
  FlowHub.Api/
clients/                 （配る DLL。netstandard2.0。既存の決まりのまま）
  FlowHub.Client/          （まだ取り込んでいない。置き場とビルドの設定だけを用意している）
tests/
  FlowHub.Api.Tests/
  FlowHub.BuildingBlocks.Tests/
  FlowHub.Map.Tests/
  FlowHub.Routing.Tests/
  FlowHub.PathPlanning.Tests/
  FlowHub.Notifications.Tests/
  FlowHub.Identity.Tests/
  FlowHub.Traffic.Tests/
  FlowHub.Dispatching.Tests/
  FlowHub.ToolPlanning.Tests/
  FlowHub.Equipment.Tests/
  FlowHub.Consumables.Tests/
  FlowHub.Works.Tests/
  FlowHub.WorkPlanning.Tests/
  FlowHub.HostLink.Tests/
  FlowHub.Simulator.Tests/
  FlowHub.Gateway.Tests/
  FlowHub.IntegrationTests/
  FlowHub.PerformanceTests/  （応答時間を測る。ふだんの dotnet test には含めない）
  FlowHub.ArchitectureTests/
tools/                   （開発の道具。本番には入れない）
  FlowHub.AgvSimulator/      AGV のシミュレーター（別のプロセス。src/ を参照しない）
  FlowHub.LayoutSimulator/   構成を比べるシミュレーション
frontend/            （画面。React + TypeScript + Vite + Tailwind CSS + Vitest + Storybook）
docs/                （仕様と手引き。一覧は AGENTS.md の「ドキュメント」）
  diagrams/            全体の図
    projects/            プロジェクトごとの図（システム構成、ユースケース、ドメインモデル、オブジェクト）
```

### コンテキストの中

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

- 本体は、自分の Contracts と、依存してよい相手の **Contracts だけ** を参照します。相手の本体（Domain、Application、Infrastructure）は、コンパイルの時点で使えません。
- Contracts は、本体を参照しません（依存してよい相手の Contracts と BuildingBlocks だけ）。値の型を作るときの検証に要る部品は、Contracts に `internal` で置きます（例：マップの `MapValidator`、ルーティングの `Angles`）。
- Contracts の `internal`（外から作らせないコンストラクターなど）は、`InternalsVisibleTo` で、本体とテストにだけ見せます。
- 相手の入り口や窓口は、Contracts のインターフェースで受け取り、本物は組み立て（`FlowHub.Api`）が作って渡します。本体まで参照する例外（`ContextRules.cs` の `MayReferenceImplementation`）は、今はありません。
  - 交通整理は、経路の計算を `IRoutePlanner`、`IPathPlanner` で受け取る（本物は `RoutePlanner`、`PrioritizedPlanner`）。
  - 消耗品の搬送計画は、消耗品の管理を `IConsumablesPlanning` で受け取る（本物は `ConsumablesService`）。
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
