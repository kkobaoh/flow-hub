# 開発の手引き

AGENTS.md から、ふだんは読まなくてよい、調べるときに見る部分を移したものです。決めごと（何をしてよいか）は AGENTS.md にあり、ここには表、図、手順を置きます。

## 使っているライブラリ

使ってよい条件（商用で使える OSS、コピーレフトでない、ユーザーに確認してから足す）は、AGENTS.md の「サードパーティーのライブラリ」にあります。

| パッケージ | 用途 | ライセンス |
|---|---|---|
| xunit.v3 | テスト | Apache-2.0 |
| Microsoft.Extensions.TimeProvider.Testing | テストの時計（`FakeTimeProvider`。時刻とタイマーを手で進める。.NET 公式。テストのプロジェクトだけが使う。2026-12-10 に追加） | MIT |
| Microsoft.Extensions.Hosting.WindowsServices（依存の System.ServiceProcess.ServiceController も） | FlowHub を Windows サービスとして動かす（.NET 公式。2026-12-22 にユーザーが確認） | MIT |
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
./scripts/check.ps1 -Integration   # DB の部分（テーブル）を変えたとき（先に最初の1本のマイグレーションを作り直す）。PostgreSQL の bin が PATH になければ -PgBin で指定する
./scripts/check.ps1 -Install       # まっさらな環境で、先に道具と部品を入れる
./scripts/check.ps1 -Install -Integration   # 社内の CI（いつもこの形で呼ぶ）
```

| 順 | 確かめ | 中身 |
|---|---|---|
| 1 | サーバーのビルド | `dotnet build`（警告はエラー） |
| 2 | サーバーのテスト | `dotnet test --no-build`（アーキテクチャテストを含む。PostgreSQL は使わない） |
| 3 | バックアップの部品のテスト | `scripts/backup/Test-FlowHubBackupModule.ps1`（PostgreSQL は使わない） |
| 4 | 画面の型チェック | `npm run typecheck` |
| 5 | 画面のテスト | `npm test`（Vitest） |
| 6 | 画面のビルド | `npm run build` |
| 7 | 画面の E2E（モック） | `npm run e2e:mock`（サーバーなし） |
| 8 | 文書の図 | `npm run docs:diagrams`（git で管理している `.md` の Mermaid の図を、Chromium で描いて確かめる） |
| 9 | 統合テスト | `-Integration` のときだけ。`scripts/integration-tests.ps1` が、使い捨ての PostgreSQL を作って流し、終わったら消す（環境変数 `Postgres__ConnectionString` があれば、その DB で流す） |

- 1つでも失敗したら、そこで止めて 0 以外の終了コードを返します。最後に、確かめごとの結果と時間の表を出します。
- **PostgreSQL の統合テストは、社内の CI で必ず流します**（`-Integration`。2026-12-22 にユーザーが決定）。CI の機械には、PostgreSQL のプログラム（本番と同じ版）を入れ、`bin` の場所を環境変数 `FLOWHUB_PG_BIN` に書いておきます。サービスを動かすことも、Docker も、パスワードも要りません。CI ができるまでは、DB の部分を変えた人が、push する前に手元で流します。
- 本物のサーバーを使う E2E（`npm run e2e`）と応答時間のテストは、時間がかかるので含めません。画面やサーバーの流れを大きく変えたときに、別に流します。
- Windows PowerShell 5.1 でも PowerShell 7 でも動きます。5.1 は BOM のない UTF-8 を読めないので、`.ps1` は BOM 付きの UTF-8 にします（`.editorconfig`）。
- Vitest は、ドライブ文字が小文字の場所から流すとテストを見つけられないので、スクリプトの中で大文字にそろえています。
- Linux（クラウドの開発環境）でも PowerShell 7 で流せます（2026-12-19 に確かめた）。Playwright の版と合う Chromium を `npx playwright install` で入れられない環境では、環境変数 **`PLAYWRIGHT_CHROMIUM_PATH`** に、入っている Chromium の場所を置きます（E2E と文書の図の両方が使う）。ヘッドレスの Chromium（headless shell）を指します。ふつうの Chromium だと、`favicon.ico` を取りに行って 404 が画面のエラーとして出て、E2E が落ちます。
- 統合テストの接続文字列は、環境変数 `Postgres__ConnectionString` でも渡せます（ユーザーシークレットより優先。tests/FlowHub.IntegrationTests/README.md）。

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

初期設定が済んでいない環境では、API を起動する前に、導入担当者が設定 `Identity:SetupPassword`（環境変数名は `Identity__SetupPassword`）に設置先専用のパスワードを設定します（リポジトリには入れません）。そのあと画面の `/setup`（開発では `http://localhost:5173/setup`）で最初の管理者を作ります。くわしい手順と、ログイン・利用者とロールの管理の流れ（シーケンス図）は、[src/FlowHub.Identity/README.md「初回起動の設定と、ログイン・管理の流れ」](../src/FlowHub.Identity/README.md#初回起動の設定とログイン管理の流れ) にあります。

## 画面からの操作の共通の流れ

画面からの操作は、どれも同じ流れで受け付けます。サーバーは、送信のたびに現在の権限を確かめるので、画面を開いたあとに変わった権限も反映します。

```mermaid
sequenceDiagram
    participant UI as 業務画面
    participant API as 画面用 API
    participant Target as 渡す先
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

- 操作ごとの窓口・確かめる権限・渡す先と、マップの下書きの流れは、[src/FlowHub.Api/README.md「操作ごとの確かめ」](../src/FlowHub.Api/README.md#操作ごとの確かめ画面からの操作) にあります。利用者とロールの管理の流れは、Identity の README（上）にあります。

## 初期データ

- 設定（`InitialData:Path`）で **ファイルを指定したときだけ** 入れます。開発用の設定（appsettings.Development.json）にだけ書き、本番の設定には書きません。
- マップ、交通整理、配車、受け渡す相手（Equipment）、消耗品の管理、ワークの管理の **6つの DB がすべて空のときだけ**（ワークの管理は、サイズ・フレームの種類・装置のワークの設定・ローダー・レシピのどれもないとき）、まとめて入れます。1つでも中身があれば、何も入れません（複数の DB にまたがる構成が、中途半端に入らないようにするため）。
- 入れる前に全体を確かめ、**ファイルがない、または中身が正しくないとき** は、何も入れずに、ログに出して **起動しません**。
- 中身は、動作を確かめやすい小さな構成にします（実際の配置がわかったら合わせます）。
- 装置（`consumables.devices`）は、`serialNumber`（シリアルナンバー）、`transferPanel`、`slotsPerStocker`、`platePlaces` と、`kind`（装置の種類）を書きます。`kind` を書かなければ、シリアルナンバーの先頭の2文字になります（形が違って読めなければ、書かないと起動しません）。装置は、先に装置の登録（Equipment）へ入れ、そのあと消耗品の設定を入れます。ステーションも同じです。
- ワークの設定（`works`）は、`sizes`（ワークのサイズの名前）、`frameTypes`（フレームの種類の名前）、`devices`（装置のワークの設定。装置は `consumables.devices` にあるもの）、`loaders`（ローダーのシリアルナンバー、受け渡しパネル、`kind`（ローダーの種類。書かなければ、シリアルナンバーの先頭の2文字。形が違えば、書かないと起動しない）、入庫する形、出庫する形、置ける数）、`recipes`（工程ごとに、装置とデバイスデータの名前の組）、`carriers`（ワークの形 `Bare`・`Framed` ごとの、運ぶキャリアの種類）を書きます。書かなかったものは、入れません。レシピの工程の装置にワークの設定がないか、形がつながらなければ、起動しません。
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
| ワークの管理 | サイズ 12インチ・8インチ、フレームの種類 標準フレーム。装置のワークの設定は AA0001（そのまま → フレーム、持てる数 1）、BB0001（フレーム → フレーム、1）。ローダー LD0001（受け渡しパネル LD。そのままで入庫、フレームで出庫、置ける数 2）。レシピ R-STD（AA0001 のデバイスデータ AA-STD → BB0001 の BB-STD）。ワークを運ぶキャリアの種類は、どちらの形も `tool-carrier`（消耗品と同じ AGV で運ぶ） |

## シミュレーター

本物の相手ができるまで、次の3つで代わりをします。使い方と設定は、それぞれの README がもとです。

| 道具 | 起動のしかた | くわしく |
|---|---|---|
| 装置・ステーション・上位システムの代わり（`FlowHub.Simulator`） | 組み立て（FlowHub.Api）の中で動く。待ち時間は設定 `Simulator:…`（[FlowHub.Api の設定の表](../src/FlowHub.Api/README.md#設定appsettings-の項目)） | [src/FlowHub.Simulator/README.md](../src/FlowHub.Simulator/README.md) |
| AGV のシミュレーター（`tools/FlowHub.AgvSimulator`） | `dotnet run --project tools/FlowHub.AgvSimulator -- --server http://localhost:5020 --agvs AG0001,AG0002 --charge-panels SB2` | [tools/FlowHub.AgvSimulator/README.md「使い方」](../tools/FlowHub.AgvSimulator/README.md#使い方) |
| 構成を比べるシミュレーション（`tools/FlowHub.LayoutSimulator`） | `dotnet run -c Release --project tools/FlowHub.LayoutSimulator -- tools/FlowHub.LayoutSimulator/Scenarios/sample.json --out reports` | [tools/FlowHub.LayoutSimulator/README.md「使い方」](../tools/FlowHub.LayoutSimulator/README.md#使い方) |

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
4. 分けると決めたら、依存の向きの決まり（`tests/FlowHub.ArchitectureTests/ContextRules.cs`）と、AGENTS.md のコンテキストの一覧、docs/architecture.md のコンテキストの表・図、ディレクトリを、一緒に直す。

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
  FlowHub.HostLink/      （上位との連携：ワークのスタンダードとコネクテッド、セルとしての窓口、消耗品のスタンダード）
  FlowHub.Simulator/
  FlowHub.Gateway/       （外部との窓口：AGV、上位システム。装置とステーションは、まだシミュレーターが代わりをする）
  FlowHub.Api/
clients/                 （配る DLL。netstandard2.0。既存の決まりのまま）
  FlowHub.Client/          （まだ取り込んでいない。置き場とビルドの設定だけを用意している）
tests/
  Shared/                  （いくつかのテストで使う偽物。プロジェクトではなく、ソースを取り込む）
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
  FlowHub.AgvSimulator.Tests/
  FlowHub.LayoutSimulator.Tests/
tools/                   （開発の道具。本番には入れない）
  FlowHub.AgvSimulator/      AGV のシミュレーター（別のプロセス。src/ を参照しない）
  FlowHub.LayoutSimulator/   構成を比べるシミュレーション
frontend/            （画面。React + TypeScript + Vite + Tailwind CSS + Vitest + Storybook）
docs/                （仕様と手引き。一覧は AGENTS.md の「ドキュメント」）
  domain/              ドメイン仕様（目次は docs/domain.md）
  diagrams/            全体の図（プロジェクトごとの図は、各プロジェクトの README.md）
```

- コンテキストの中のフォルダと置くもの（Contracts、Domain、Application、Infrastructure、直下）は、[docs/architecture.md「コンテキストの中（配車の例）」](architecture.md#コンテキストの中配車の例) にあります。
