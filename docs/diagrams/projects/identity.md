# 利用者とロール（FlowHub.Identity）

ログイン、利用者、ロールとパーミッション、操作がないままログインしておける時間、最初の管理者（初期設定）を受け持ちます。画面とサーバーの通信で、ログインとパーミッションを確かめるもとになります。2026-12-06 時点のコードから描いています。

- プロジェクト：本体 `FlowHub.Identity`、公開の型 `FlowHub.Identity.Contracts`
- DB：スキーマ `identity`（`users`、`roles`、`role_permissions`、`setup_completion`、`setup_login`）

## システム構成

```mermaid
flowchart LR
    Browser["画面（ブラウザー）"]

    subgraph api["FlowHub.Api"]
        Login["UserLoginEndpoints<br/>（ログイン、Cookie、CSRF、利用者とロールの窓口）"]
        Setup["SetupEndpoints<br/>（初期設定のログインと、最初の管理者）"]
        Access["ScreenAccess<br/>（画面ごとのパーミッション）"]
    end

    subgraph identity["FlowHub.Identity"]
        Contracts["FlowHub.Identity.Contracts<br/>IUserLogins、IRoleDirectory、IFirstAdministrator、<br/>UserSession、CurrentAccount、結果の型"]
        Service["Application<br/>UserLoginService、FirstAdministratorService、<br/>RoleDirectoryService"]
        Domain["Domain<br/>InitialRoles、Permission、RoleRules、<br/>SetupLoginState、UserSessions、UserId"]
        Repo["Infrastructure<br/>DbIdentityRepository、IdentityDatabase"]
    end

    DB[("スキーマ identity")]

    Browser -->|"HTTP（Cookie）"| Login
    Browser --> Setup
    Login --> Contracts
    Setup --> Contracts
    Access --> Contracts
    Service -.実装.-> Contracts
    Service --> Domain
    Service --> Repo --> DB
```

- 参照するのは組み立て（FlowHub.Api）だけです。ほかのコンテキストは、利用者もロールも知りません（操作した利用者の名前は、文字として受け取るだけ）。
- パスワードは、ハッシュにしてだけ残します。

## ユースケース

```mermaid
flowchart LR
    User["利用者"]
    Admin["管理者"]
    First["初期設定をする人"]
    Screen["画面の通信（毎回）"]

    subgraph identity["FlowHub.Identity"]
        U1(["ログインする<br/>（失敗が続けば、決まった時間ロック）"])
        U2(["自分のパスワードを変える・<br/>仮パスワードから変える"])
        U3(["今のアカウントとパーミッションを読む"])
        U4(["ログインが今も有効かを確かめる<br/>（パスワードを変えた、ロールが変わった）"])
        U5(["利用者を加える・ロールを変える・<br/>仮パスワードを出す・ロックを解く"])
        U6(["ロールを加える・名前と期限を変える・<br/>パーミッションを選ぶ・消す・デフォルトにする"])
        U7(["初期設定のパスワードでログインし、<br/>最初の管理者を作る（一度だけ）"])
    end

    User --> U1
    User --> U2
    Screen --> U3
    Screen --> U4
    Admin --> U5
    Admin --> U6
    First --> U7
```

## ドメインモデル

```mermaid
classDiagram
    class User {
        <<利用者>>
        UserId Id
        string パスワードのハッシュ
        bool 仮パスワードから変える必要がある
        最後にログインした日時
        int 続けて失敗した回数
        ロックが解ける日時
        資格の印（パスワードを変えたら変わる）
    }
    class Role {
        <<ロール>>
        string Id
        string 名前
        bool デフォルト
        TimeSpan 操作がないままログインしておける時間
    }
    class Permission {
        <<enumeration：画面の閲覧と操作>>
        ViewMap・ViewTransports・…・ViewUsers
        SystemStart・SystemStop・EmergencyStop
        TransportCancel・StockerSetting・…
        MapEdit・MapPublish・AgvAdd・…
    }
    class RoleKind {
        <<enumeration>>
        Editable
        Administrator 変えられない
    }
    class InitialRoles {
        <<最初のロール>>
        閲覧のみ・運用・保守・管理者
    }
    class SetupLoginState {
        <<初期設定のログイン>>
        int 続けて失敗した回数
        ロックが解ける日時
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

    User "*" --> "1" Role
    Role "1" *-- "*" Permission
    Role --> RoleKind
    InitialRoles ..> Role : 最初に作る
    UserSession ..> User : 確かめる
```

## オブジェクト

運用のロールの operator01 がログインしていて、管理者が初期設定を終えたあとの瞬間です（値は例）。

```mermaid
classDiagram
    direction LR

    class op["operator01 : User"] {
        仮パスワードから変える必要 = false
        最後にログイン = 2026-12-06 08:55
        続けて失敗した回数 = 0
    }
    class admin["first-admin : User"] {
        仮パスワードから変える必要 = false
    }
    class roleOp["運用 : Role"] {
        デフォルト = true
        ログインしておける時間 = 8時間
    }
    class roleAdmin["管理者 : Role"] {
        種類 = Administrator
    }
    class perms["運用のパーミッション : Permission[]"] {
        ViewMap、ViewTransports、…
        SystemStart、SystemStop、EmergencyStop、
        TransportCancel、StockerSetting、…
    }
    class session["operator01 のログイン : UserSession"] {
        資格の印 = 3f9a…
        仮パスワード = false
    }
    class done["初期設定 : SetupCompletion"]

    op --> roleOp
    admin --> roleAdmin
    roleOp *-- perms
    session ..> op
```
