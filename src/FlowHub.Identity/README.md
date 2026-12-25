# 利用者とロール（FlowHub.Identity）

ログイン、利用者、ロールとパーミッション、サーバーに残すログイン（セッション）、操作がないままログインしておける時間、最初の管理者（初期設定）を受け持ちます。画面とサーバーの通信で、ログインとパーミッションを確かめるもとになります。2026-12-09 時点のコードから描いています。

- プロジェクト：本体 `FlowHub.Identity`、公開の型 `FlowHub.Identity.Contracts`
- DB：スキーマ `identity`（`users`、`roles`、`role_permissions`、`sessions`、`setup_completion`、`setup_login`、`operations`）
- 参照：ほかのコンテキストも、BuildingBlocks も参照しません。イベントは公開も購読もしません。パスワードのハッシュには、.NET 公式の `Microsoft.AspNetCore.Identity`（`PasswordHasher`）を使います。
- 画面の仕様（ロールとパーミッションの表、パスワードとログインの決まり）は [docs/screens.md](../../docs/screens.md)、全体の構成は [AGENTS.md](../../AGENTS.md) の「プロジェクトの構成」にあります。ここには書き写しません。

## 主な型と入り口

### 公開しているもの（Contracts と、DB を開く入り口）

| 型 | 場所 | 役割 |
|---|---|---|
| `IUserLogins` | `FlowHub.Identity.Contracts/IdentityContracts.cs` | ログイン、パスワードの変更、セッション、利用者の管理、ロールの管理の窓口。 |
| `IRoleDirectory` | 同上 | ロールの一覧の窓口（`ListAsync`）。 |
| `IOperationLog` | `FlowHub.Identity.Contracts/OperationLog.cs` | 画面の操作の記録（監査ログ）を残す・絞って読む・古いものを消す窓口。何を残すかは組み立て（`OperationRecorder`）が決める。実装は Infrastructure の `DbOperationLog`（判断がないので Application は通らない）。 |
| `IFirstAdministrator` | 同上 | 初期設定の窓口（初期設定のログインの数え方、済んだか、最初の管理者を作る）。 |
| `UserSession` | 同上 | ログインの Cookie に入れる中身（利用者の ID、資格の印、仮パスワードか）。 |
| `LoginSessionId` | 同上 | サーバーに残したセッションの番号（32桁の16進数。作るときに確かめます）。 |
| `CurrentAccount`、`DisplayLanguage` | 同上 | 今のアカウント（利用者の ID、ロールの名前、パーミッションの名前の一覧、本人が選んだ画面の言語）。言語は、まだ選んでいない `NotChosen`、`Japanese`、`English`。 |
| `UserDetails`、`UserLock`、`LastLogin` | 同上 | 利用者の一覧の1行。ロック（`NotLocked` か `LockedUntil`）と、最後のログイン（`NeverLoggedIn` か `LoggedInAt`）は、型で表します。 |
| `RoleDetails` | 同上 | ロールの一覧の1行（管理者のロールは `Fixed` が true）。 |
| `RoleSaveTarget`、`PermissionSelection`、`PermissionChange` | 同上 | ロールを保存する先（新しいか、今あるか）、新しいロールに付けるパーミッション、パーミッションの付け外し。 |
| 結果の型 | 同上、`SetupLoginResult.cs` | 業務上の断りを返す型。`UserLoginResult`、`PasswordChangeResult`、`AddUserResult`、`PasswordResetResult`、`FirstAdministratorResult`（中身を持つので入れ子の型）と、`RoleChangeResult`、`UnlockResult`、`SaveRoleResult`、`SavePermissionsResult`、`DeleteRoleResult`、`DefaultRoleResult`、`SetupLoginResult`（enum）。 |
| `PermissionName` | `FlowHub.Identity.Contracts/PermissionName.cs` | パーミッションの名前の定数（`PermissionName.ViewMap` など）と、すべての名前（`All`）。組み立ては、文字で直に書かず、これを使う。パーミッションの一覧（`Domain` の `Permission`）とそろっていることは、テスト（`PermissionNameTests`）で確かめる。 |
| `IdentityDatabase` | `FlowHub.Identity/Infrastructure/DbIdentityRepository.cs` | DB を開く入り口。`OpenAsync`（DB を使える状態にし、初期のロールを入れ、`IFirstAdministrator` を返す）、`OpenUserLogins`、`OpenRoles`、スキーマ名 `Schema`。 |

- ポート（外部とのやり取りの口）とイベントは、ありません。
- 時刻は、窓口のメソッドの引数（`now`）で受け取ります。このプロジェクトは `TimeProvider` を持たず、組み立てが `TimeProvider` から読んで渡します。
- 失敗の回数の上限、ロックの時間、パスワードの最短の長さも、引数で受け取ります（値は、組み立ての設定）。

### 中の型（internal）

| 層 | 型 | 役割 |
|---|---|---|
| Application | `UserLoginService` | `IUserLogins` の実装。中身は持たず、下の4つの役割のクラスに振り分けるだけです。 |
| Application | `UserAuthentication` | ログインとセッション（ログイン、今のアカウント、ログインしておける時間、資格の印が今も有効か、セッションを残す・使ったと記す・消す）。 |
| Application | `PasswordChanges` | 本人がパスワードを変える（ログインしたあと、仮パスワードから）。 |
| Application | `UserAdministration` | 利用者の管理（加える、ロールを変える、仮パスワードを出す、一覧、ロックを解く）。 |
| Application | `RoleAdministration` | ロールの管理（加える・変える、パーミッションの付け外し、消す、デフォルトにする）。 |
| Application | `Credentials`、`Administration` | 役割のクラスに共通の小道具。`Credentials` はパスワードの照合とハッシュ、資格の印、失敗の数え方の移し方、仮パスワード。`Administration` は「今も管理者か」の確かめとロールの種類。 |
| Application | `FirstAdministratorService`、`RoleDirectoryService`（どちらも `FirstAdministratorService.cs`） | `IFirstAdministrator` と `IRoleDirectory` の実装。 |
| Application | `IIdentityRepository`、`IIdentityWork` | 保存先の口。1つずつの読み書きと、管理の作業（1つのトランザクション）。 |
| Application | `StoredUser`、`StoredRole`、`StoredAccount`、`StoredSession`、`StoredSessionExpiry`、`StoredSetupLogin` | 保存先とやり取りする形（`IIdentityRepository.cs`）。 |
| Domain | `InitialRoles`（`InitialRoles.cs`） | 最初の4つのロール（閲覧のみ、運用、保守、管理者）。 |
| Domain | `AssignablePermissions` | 付け外しできるパーミッション（`userAdmin` のほか）。一覧は Contracts の `PermissionName` の1つだけです。 |
| Domain | `RoleKind`、`RoleRules` | ロールの種類（変えられる、管理者）と、決まり（利用者を管理できるか、デフォルトにできるか、ロールを変えてよいか、ログインしておける時間の読み方）。 |
| Domain | `LoginAttempts`、`LoginAttemptResult` | 続けて失敗した回数と、ロックが解ける時刻。`Check` が、結果（合った、違う、締め出し中）と次の状態を返します（副作用のない計算）。初期設定のログインと、利用者のログインの両方で使います。 |
| Domain | `UserId` | 利用者の ID（前後の空白を除く。空と `setup` は作れない）。業務の断りは `TryCreate` で判断します（例外を捕まえない。最初の管理者の使えない ID は `FirstAdministratorResult.InvalidId`）。 |
| Domain | `UserSessions` | 資格の印の作り方（パスワードのハッシュの SHA-256）。 |
| Domain | `LoginSessions` | セッションの番号の作り方、最後に使った時刻を書き直す間隔（1分）、片付けてよいかの判断。 |
| Infrastructure | `DbIdentityRepository`、`DbIdentityWork` | 保存先の実装（EF Core）。決まりごとは持ちません。 |
| Infrastructure | `IdentityDbContext` と行の型（`UserRow`、`RoleRow`、`RolePermissionRow`、`SessionRow`、`SetupLoginRow`、`SetupCompletion`、`OperationRow`） | DbContext とテーブルの行。 |

## システム構成

```mermaid
flowchart LR
    Browser["画面（ブラウザー）"]

    subgraph api["FlowHub.Api"]
        Login["UserLoginEndpoints<br/>（ログイン、Cookie、CSRF、利用者とロールの窓口、<br/>守り方は ScreenAuthorization）"]
        Setup["SetupEndpoints<br/>（初期設定のログインと、最初の管理者）"]
        Hub["ScreenHub、ScreenAccess<br/>（画面へ送る様子を、パーミッションで絞る）"]
        System["FlowHubSystem<br/>（起動のときに IdentityDatabase.OpenAsync）"]
    end

    subgraph identity["FlowHub.Identity"]
        Contracts["FlowHub.Identity.Contracts<br/>IUserLogins、IRoleDirectory、IFirstAdministrator、IOperationLog、<br/>UserSession、LoginSessionId、CurrentAccount、結果の型"]
        Service["Application<br/>UserLoginService（振り分け）→ UserAuthentication、<br/>PasswordChanges、UserAdministration、RoleAdministration<br/>FirstAdministratorService、RoleDirectoryService、<br/>IIdentityRepository、IIdentityWork"]
        Domain["Domain<br/>InitialRoles、AssignablePermissions、RoleRules、<br/>LoginAttempts、UserSessions、LoginSessions、UserId"]
        Repo["Infrastructure<br/>IdentityDatabase（入り口）、<br/>DbIdentityRepository、DbIdentityWork"]
    end

    DB[("スキーマ identity")]

    Browser -->|"HTTP（Cookie）"| Login
    Browser --> Setup
    Browser -->|"SignalR"| Hub
    Login --> Contracts
    Setup --> Contracts
    Hub --> Contracts
    System --> Repo
    Service -.実装.-> Contracts
    Service --> Domain
    Service --> Repo --> DB
```

- 参照するのは組み立て（FlowHub.Api）だけです。ほかのコンテキストは、利用者もロールも知りません（操作した利用者の名前は、文字として受け取るだけ）。
- パスワードは、ハッシュにしてだけ残します。仮パスワードは、作ったときに1回だけ返します。
- パーミッションは、Contracts では名前の文字（`viewTransports` など）で出します。一覧は `PermissionName` の1つだけで、値は定数の名前の先頭を小文字にしたものです。どの通信にどのパーミッションが要るかは、組み立て（`RequirePage`、`RequireScreenCommand`、`ScreenAccess`）が名前で書きます。
- Cookie を確かめるたびに、組み立てが `IsCurrentAsync`（資格の印）、`IsSessionActiveAsync`（セッションが残っているか）、`GetIdleTimeoutAsync`（ログインしておける時間）を呼びます。時間を過ぎたかどうかを比べるのは、組み立てです。

## ユースケース

```mermaid
flowchart LR
    User["利用者"]
    Admin["管理者"]
    First["初期設定をする人"]
    Screen["画面の通信（毎回）"]
    Composer["組み立て（起動のとき）"]

    subgraph identity["FlowHub.Identity"]
        U1(["ログインする<br/>（失敗が続けば、決まった時間ロック）"])
        U2(["自分のパスワードを変える・<br/>仮パスワードから変える"])
        U3(["今のアカウントとパーミッションを読む"])
        U4(["ログインが今も有効かを確かめる<br/>（パスワードを変えた、仮パスワードを出された）"])
        U5(["利用者を加える・ロールを変える・<br/>仮パスワードを出す・ロックを解く"])
        U6(["ロールを加える・名前と時間を変える・<br/>パーミッションを付け外しする・消す・デフォルトにする"])
        U7(["初期設定のパスワードの失敗を数え、<br/>最初の管理者を作る（一度だけ）"])
        U8(["セッションを残す・使ったと記す・<br/>ログアウトで消す"])
        U9(["ログインしたままの時間を過ぎた<br/>セッションを片付ける"])
        U10(["利用者とロールの一覧を読む"])
        U11(["DB を使える状態にし、<br/>初期のロールを入れる（まだなければ）"])
    end

    User --> U1
    User --> U2
    User --> U8
    Screen --> U3
    Screen --> U4
    Screen --> U8
    Admin --> U5
    Admin --> U6
    Admin --> U10
    First --> U7
    Composer --> U11
    U8 -.include.-> U9
```

- 管理の操作（U5、U6）は、そのたびに「今も管理者のロールで、セッションが今も使えるか」を確かめます。仮パスワードのままの人は、管理の操作ができません。
- 仮パスワードを出せるのは、ほかの人にだけです（自分には出せません）。出しても、失敗の回数とロックはそのままです。
- セッションの片付け（U9）は、だれかがログインして新しいセッションを残すときに、まとめて行います。
- 受け持つクラス：U1・U3・U4・U8・U9 は `UserAuthentication`、U2 は `PasswordChanges`、U5 と利用者の一覧は `UserAdministration`、U6 は `RoleAdministration`、U7 とロールの一覧は `FirstAdministratorService`・`RoleDirectoryService`、U11 は `IdentityDatabase` です。窓口は1つ（`IUserLogins`）のままで、`UserLoginService` が振り分けます。

## ドメインモデル

```mermaid
classDiagram
    class User {
        <<利用者（StoredUser）>>
        string Id
        string RoleId
        string パスワードのハッシュ
        bool 仮パスワードから変える必要がある
        最後にログインした時刻（まだなら、ない）
        int 続けて失敗した回数
        ロックが解ける時刻
        long ロックの世代（ロックのたびに進む）
        画面の言語（まだ選んでいない、日本語、英語）
        long 版（書き換えるたびに進む）
    }
    class Role {
        <<ロール（StoredRole）>>
        string Id
        string 名前（重ならない）
        bool デフォルト
        操作がないままログインしておける時間
    }
    class Permission {
        <<enumeration：画面の閲覧と操作>>
        ViewMap・ViewTransports・…・ViewUsers・ViewWorks
        SystemStart・SystemStop・EmergencyStop
        TransportCancel・StockerSetting・WorkDesignate・…
        MapEdit・MapPublish・AgvAdd・RecipeAdd・…
        UserAdmin 管理者のロールだけ
    }
    class RoleKind {
        <<enumeration>>
        Editable
        Administrator 変えられない
    }
    class RoleRules {
        <<決まり>>
        CanManageUsers(種類)
        CanBeDefault(種類)
        CanReassign(今, 先, ほかに管理者がいるか)
        TryGetIdleTimeout(分)
    }
    class InitialRoles {
        <<最初のロール>>
        閲覧のみ・運用・保守・管理者
    }
    class LoginAttempts {
        <<失敗の数え方>>
        int 続けて失敗した回数
        ロックが解ける時刻
        Check(合っているか, 今, 上限, ロックの時間)
    }
    class SetupCompletion {
        <<初期設定を終えた印>>
    }
    class UserSession {
        <<Cookie に入れるログイン>>
        string 利用者の ID
        string 資格の印
        bool 仮パスワード
    }
    class LoginSession {
        <<サーバーに残すログイン（StoredSession）>>
        LoginSessionId 番号
        string 利用者の ID
        最後に使った時刻（1分ごとに書く）
    }

    User "*" --> "1" Role
    Role "1" *-- "*" Permission
    Role --> RoleKind
    RoleRules ..> RoleKind
    InitialRoles ..> Role : 最初に作る
    UserSession ..> User : 資格の印で確かめる
    LoginSession "*" --> "1" User
    User ..> LoginAttempts : ログインの失敗を数える
```

- 資格の印は、パスワードのハッシュから作ります。パスワードを変えるか、仮パスワードを出すと印が変わり、それより前の `UserSession` は使えなくなります。
- 管理者のロールは、ID が `admin` のロールです（`RoleKind.Administrator`）。名前は変えられず、消せず、デフォルトにできず、パーミッションの付け外しもできません。ログインしておける時間は変えられます。
- 最後の管理者は、管理者のロールから外せません。
- デフォルトのロールは1つで、新しい利用者に付けます。デフォルトのロールと、利用者がいるロールは消せません。
- 失敗の数え方：ロックのあいだは、合っていても断ります。合っていれば、回数を 0 に戻します。外れた回数が上限に届いたら、回数を 0 に戻してロックをかけます。
- ロックを解くときは、画面で見たロックの世代を渡します。そのあとに新しいロックがかかっていたら、解きません（`LockChanged`）。

## オブジェクト

運用のロールの operator01 が PC からログインしていて、初期設定は終わっている瞬間です（値は例）。

```mermaid
classDiagram
    direction LR

    class op["operator01 : User"] {
        仮パスワードから変える必要 = false
        最後にログイン = 2026-12-09 08:55
        続けて失敗した回数 = 0
        ロックの世代 = 1
        版 = 7
    }
    class admin["first-admin : User"] {
        仮パスワードから変える必要 = false
    }
    class roleOp["operator（運用） : Role"] {
        デフォルト = false
        ログインしておける時間 = 8時間
    }
    class roleAdmin["admin（管理者） : Role"] {
        種類 = Administrator
    }
    class perms["運用のパーミッション : PermissionName[]"] {
        viewMap、viewTransports、…
        systemStart、systemStop、emergencyStop、
        transportCancel、stockerSetting、workDesignate、…
    }
    class session["operator01 のログイン : UserSession"] {
        資格の印 = 3F9A…
        仮パスワード = false
    }
    class login["PC のセッション : LoginSession"] {
        番号 = 5b0c…（32桁）
        最後に使った時刻 = 09:41
    }
    class done["初期設定 : SetupCompletion"]

    op --> roleOp
    admin --> roleAdmin
    roleOp *-- perms
    session ..> op
    login --> op
```

## DB のテーブル

スキーマは `identity` です（SQLite では、DB のファイルを分けます）。

| テーブル | 主な列 | 中身 |
|---|---|---|
| `users` | `Id`（主キー）、`RoleId`、`PasswordHash`、`MustChangePassword`、`LastLoginTicks`、`Failures`、`LockedUntilTicks`、`LockGeneration`、`Language`（画面の言語。0 はまだ選んでいない、1 は日本語、2 は英語）、`Version` | 利用者。`Version` は、同時の書き換えを見つけるための版です。 |
| `roles` | `Id`（主キー）、`Name`（重ならない）、`IsDefault`、`IdleTimeoutTicks`、`IdleTimeoutInitialized` | ロール。`IdleTimeoutInitialized` は、管理者のロールに最初の時間を入れたかの印です（入れるのは1回だけ）。 |
| `role_permissions` | `RoleId` と `Permission`（2つで主キー） | ロールが持つパーミッションの名前（1行に1つ）。ロールを消すと、いっしょに消えます。 |
| `sessions` | `Id`（主キー。32文字）、`UserId`（索引あり）、`LastSeenTicks` | サーバーに残したログイン。 |
| `operations` | `Id`（主キー。自動で振る）、`AtUtcTicks`（索引あり）、`UserId`（`Id` と合わせた索引あり）、`Operation`、`Target`、`Detail`、`Succeeded`、`Result` | 画面の操作の記録。365日残す（docs/domain/system.md「操作の記録」）。 |
| `setup_login` | `Id`（いつも 1）、`Failures`、`LockedUntilTicks`、`Version` | 初期設定のログインの失敗の数え方（1行だけ）。 |
| `setup_completion` | `Id`（いつも 1） | 初期設定を終えた印。行があれば済んでいます。 |

- 時刻は、UTC の tick（`long`）で残します。
- マイグレーションは `FlowHub.Identity/Infrastructure/Migrations` にあります（PostgreSQL 用だけ。SQLite は、今のモデルからテーブルを作ります）。
- 初期のロールは、`IdentityDatabase.OpenAsync` が、ロールが1つもないときにだけ入れます。もうロールがあれば、保存してある設定（名前、パーミッション）は上書きしません。ただし、管理者のロールには、足りないパーミッションを足します（システムに足したパーミッションを、固定の管理者のロールに付けるため。ほかのロールには足しません）。

## 同時の書き換えと、トランザクション

このプロジェクトは、メモリの中に状態を持ちません（プロセスの中のロックもありません）。状態は DB だけにあり、同時の書き換えは DB で守ります。再起動しても、ログイン、ロック、セッションはそのまま続きます。

- **管理の作業（`IIdentityWork`）**：利用者とロールの管理の操作は、`BeginAdministrationAsync` で始める1つのトランザクションの中で行います。
  - 始めるときに、管理者のロールの行を書き換えて（同じ値で）ロックし、管理の作業どうしを直列にします。
  - その中で「管理者か」を確かめてから書き、`CommitAsync` で確定します。確定しないまま閉じたら、書いたものは捨てます。
- **利用者の版（`Version`）**：利用者を書き換えるときは、読んだときの版のままのときだけ書きます（`TryUpdateUserAsync`）。ほかで書き換わっていたら、読み直して、判断からやり直します。ログインの失敗を同時に数えても、取りこぼしません。
- **初期設定のログイン**も、同じように版で守ります（`TrySaveSetupLoginAsync`）。
- **最初の管理者**：利用者と「終えた印」を、同じ保存でいっしょに残します（`TryCompleteSetupAsync`）。印の主キーがいつも 1 なので、同時に2人が作ろうとしても、残るのは1人だけです。
- **セッション**：1つずつ読み書きします（トランザクションでまとめません）。もうないセッションを消す、使ったと記すのは、何もせずに済ませます。
- イベントは公開しないので、後始末はありません。

## 初回起動の設定と、ログイン・管理の流れ

画面とサーバーのやり取りの流れです（2026-12-16 に docs/development.md から移しました）。ロールとパーミッションの決まりは docs/domain/system.md「ユーザーとロールの管理」、画面の中身は docs/screens.md にあります。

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

## テスト

- 場所：`tests/FlowHub.Identity.Tests`
  - DB なし：`UserLoginServiceTests.cs`（メモリーの保存先で、管理の決まりとやり直しを確かめる）、`RoleRulesTests.cs`、`InitialRoleTests.cs`、`UserIdTests.cs`
  - メモリ上の SQLite：`UserLoginTests.cs`（ログイン、ロック、パスワード）、`LoginSessionTests.cs`（セッション）、`RoleDirectoryTests.cs`（ロール）、`FirstAdministratorTests.cs`、`SetupLoginTests.cs`（初期設定）
- 流し方：`dotnet test --project tests/FlowHub.Identity.Tests`
- 時刻は引数で渡すので、時計の偽物は要りません。実時間の待ちは使いません。
- パーミッションを付け外しして、組み立てを通して確かめるテストは `tests/FlowHub.Api.Tests`（`FlowHubSystemTests.cs`）、PostgreSQL での確かめは `tests/FlowHub.IntegrationTests` です（流し方は [docs/architecture.md](../../docs/architecture.md) の「ルール」）。
