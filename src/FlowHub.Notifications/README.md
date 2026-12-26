# 画面のメッセージ（FlowHub.Notifications）

画面で知らせるメッセージを残し、新しいほうから決まった件数（既定 200件）を出します。**待ちの知らせ** は、起きたことの知らせに押し出されないように、別の枠に同じ件数まで残します。何を知らせるか（イベントを文にすること）は、組み立て（FlowHub.Api）の購読者が決めます。2026-12-09 時点のコードから描いています。

- プロジェクト：本体 `FlowHub.Notifications`、公開の型 `FlowHub.Notifications.Contracts`
- DB：スキーマ `notifications`（`notices`、`seen_marks`）
- 参照：ほかのコンテキストも、BuildingBlocks も参照しません。イベントは公開も購読もしません。
- 画面の仕様は [docs/screens.md](../../docs/screens.md) の「メッセージの列」、全体の構成は [AGENTS.md](../../AGENTS.md) の「プロジェクトの構成」にあります。ここには書き写しません。

## 主な型と入り口

| 型 | 場所 | 公開 | 役割 |
|---|---|---|---|
| `INoticeBoard` | `FlowHub.Notifications.Contracts/INoticeBoard.cs` | public | メッセージの置き場の窓口。`PostAsync`（起きたことを残す）、`PostWaitingAsync`（待ちを残す）、 `Recent`（新しい順に読む）。 |
| `Notice`、`NoticeKind` | `FlowHub.Notifications.Contracts/Notice.cs` | public | 1つのメッセージ。種類（`Kind`。起きたこと `Occurrence` か、待ち `Waiting`）、番号（`Sequence`）、時刻（`At`）、見出し（`Title`）、くわしい中身（`Detail`）、見せる相手（`Audience`）。 |
| `LocalizedText` | `FlowHub.Notifications.Contracts/LocalizedText.cs` | public | 日本語（`Japanese`）と英語（`English`）の組の文。見出しと中身は、知らせるときに両方の文を作って残します（画面が、選んでいる言語の文を出す。docs/screens.md「言語」）。 |
| `NoticeAudience`、`AdministratorsAudience`、`PermissionAudience` | `FlowHub.Notifications.Contracts/NoticeAudience.cs` | public | だれに見せるか。管理者だけか、そのパーミッションを持つ人か。 |
| `INoticeSeenMarks`、`SeenAdvanceResult`、`NoticeReader` | `FlowHub.Notifications.Contracts/INoticeSeenMarks.cs` | public | 見る人（利用者の ID）ごとに、どこまで見たか（メッセージの番号）の窓口。`SeenUpToAsync`（読む。まだなければ 0）と `AdvanceAsync`（進める。前より小さければ戻さない。まだ知らせていない番号は `NotYetPosted`）。 |
| `NotificationsDatabase` | `FlowHub.Notifications/Infrastructure/DbNoticeRepository.cs` | public | DB に残す置き場を開く入り口（`OpenAsync`）、どこまで見たかを開く入り口（`OpenSeenMarks`）と、スキーマ名（`Schema`）。 |
| `InMemoryNotices` | `FlowHub.Notifications/InMemoryNotices.cs` | public | DB に残さない置き場を作る入り口（`Create`）と、残す件数の既定値（`DefaultCapacity` = 200）。テストと、DB を使わない組み立てのためです。 |
| `NoticeBoard` | `FlowHub.Notifications/Application/NoticeBoard.cs` | internal | `INoticeBoard` の実装。番号の付け方と、残す件数の決まりを受け持ちます。 |
| `INoticeRepository` | `FlowHub.Notifications/Application/NoticeBoard.cs` | internal | 残す先のポート（`LoadRecentAsync`、`AddAsync`）。 |
| `NoticeSeenMarks`、`ISeenMarkRepository` | `FlowHub.Notifications/Application/NoticeSeenMarks.cs` | internal | `INoticeSeenMarks` の実装（まだ知らせていない番号までは進めない）と、残す先のポート。 |
| `DbSeenMarkRepository` | `FlowHub.Notifications/Infrastructure/DbNoticeRepository.cs` | internal | どこまで見たかを DB に残す（前より大きいときだけ書く1つの更新にして、同時に届いても大きいほうを残す）。 |
| `DbNoticeRepository`、`InMemoryNoticeRepository` | `FlowHub.Notifications/Infrastructure/DbNoticeRepository.cs` | internal | ポートの実装（DB と、何も残さないもの）。 |
| `NotificationsDbContext`、`NoticeRow`、`SeenMarkRow` | `FlowHub.Notifications/Infrastructure/NotificationsDbContext.cs` | internal | EF Core の DbContext と、テーブルの行。 |

- 値の検証：`Notice` は、番号が 1 以上で、見出しがどちらの言語でも空でないことを、作るときに確かめます。`PermissionAudience` は、パーミッションが空でないことを確かめます。残す件数は 1 以上です。
- 時刻は、渡した `TimeProvider` から取ります。
- 本体の `Domain` のフォルダーはありません（決まりごとは、番号と件数だけなので、`NoticeBoard` が持ちます）。

## システム構成

```mermaid
flowchart LR
    Events["各コンテキストのイベント"]

    subgraph api["FlowHub.Api"]
        Subscribers["購読者（Subscriptions.cs）<br/>イベントを文にして、ログと画面で知らせる"]
        Others["GatewayAlerts、AfterWorkFailures、<br/>HistoryPurger、FleetCatalog、起動のときの知らせ"]
        Feed["ScreenFeed、MessagesSnapshot<br/>（画面へメッセージの様子を送る）"]
        Access["ScreenAccess<br/>（見せてよい人のメッセージだけにする）"]
    end

    subgraph notifications["FlowHub.Notifications"]
        Contracts["FlowHub.Notifications.Contracts<br/>INoticeBoard、Notice、NoticeAudience、<br/>INoticeSeenMarks"]
        Entry["入り口<br/>NotificationsDatabase.OpenAsync、OpenSeenMarks、<br/>InMemoryNotices.Create"]
        Board["Application<br/>NoticeBoard、INoticeRepository、<br/>NoticeSeenMarks、ISeenMarkRepository"]
        Repo["Infrastructure<br/>DbNoticeRepository / InMemoryNoticeRepository、<br/>DbSeenMarkRepository"]
    end

    DB[("スキーマ notifications<br/>notices、seen_marks")]
    Browser["画面（メッセージの列）"]

    Events --> Subscribers
    Subscribers -->|"PostAsync、PostWaitingAsync"| Contracts
    Others -->|"PostAsync"| Contracts
    Feed -->|"Recent"| Contracts
    Feed --> Access
    Access -->|"SignalR"| Browser
    Entry --> Board
    Board -.実装.-> Contracts
    Board --> Repo --> DB
```

- 参照するのは組み立て（FlowHub.Api）だけです。コンテキストは、画面のメッセージを知らずにイベントを公開します。
- 組み立て（`FlowHubSystem`）が、起動のときに `NotificationsDatabase.OpenAsync` で置き場を1つ開きます。残す件数は、設定の `Notifications:Capacity` です（起きたことと待ちの、それぞれ）。
- どの知らせを待ちにするかは、組み立ての購読者が決めます（決まりは docs/domain/system.md「搬送を頼めずに待っているときの知らせ」）。画面へ送る形には、種類を入れていません（混ぜて並べるだけなので）。
- 誰に見せるか（`NoticeAudience`）は、管理者だけか、パーミッションを持つ人か、で決めます。見せてよい人だけに絞るのは、組み立ての `ScreenAccess` です（管理者だけのメッセージは、`userAdmin` のパーミッションを持つ人に見せます）。このプロジェクトは、利用者もロールも知りません。パーミッションは、名前の文字で受け取るだけです（名前のもとは [FlowHub.Identity](../FlowHub.Identity/README.md)）。使える名前の一覧を、組み立てが開くときに渡し、一覧にない名前で知らせようとしたら例外にします（だれにも見えない知らせを残さないため）。
- メッセージを残しても、このプロジェクトからは何も知らせません。画面へ送るのは、組み立ての後始末（`ScreenFeed`）が `Recent` を読んで、変わっていたときです。

## ユースケース

```mermaid
flowchart LR
    ApiA["組み立ての購読者など"]
    Composer["組み立て（起動のとき）"]
    Screen["画面へ送る側（ScreenFeed）"]

    subgraph notifications["FlowHub.Notifications"]
        U1(["メッセージを残す<br/>（起きたことか待ちか、見出し、<br/>くわしい中身、見せる相手）"])
        U2(["残っているものを新しい順に読む"])
        U3(["同じ種類で、決まった件数を<br/>超えた古いものを消す"])
        U4(["置き場を開く<br/>（残っているものを読み、番号は続きから）"])
        U5(["次の番号と、今の時刻を付ける"])
    end

    ApiA --> U1
    U1 -.include.-> U5
    U1 -.include.-> U3
    Composer --> U4
    Screen --> U2
```

- 「まだ見ていない／見た」は、見る人（利用者の ID）ごとに、どこまで見たか（番号 `Sequence`）をこのプロジェクトが DB に残します（どの端末でも同じ。再起動しても残る。2026-12-10 に決定）。まだ残していない人は 0 で、残っているものはすべて「まだ見ていない」です。前より小さい番号が届いても戻さず、まだ知らせていない番号までは進めません。利用者もロールも知らず、利用者の ID を文字で受け取るだけです。

## ドメインモデル

```mermaid
classDiagram
    class INoticeBoard {
        <<interface>>
        PostAsync(見出し, くわしい中身, 見せる相手) 起きたこと
        PostWaitingAsync(見出し, くわしい中身, 見せる相手) 待ち
        Recent 新しい順
    }
    class NoticeBoard {
        int 残す件数（種類ごと。Notifications:Capacity）
        long 最後に付けた番号
        LoadAsync() 開いたとき
    }
    class Notice {
        long Sequence 番号（1 から増えていく）
        DateTimeOffset At 知らせた時刻
        LocalizedText Title 見出し
        LocalizedText Detail くわしい中身
        NoticeAudience Audience 見せる相手
        NoticeKind Kind 種類
    }
    class NoticeKind {
        <<enumeration>>
        Occurrence 起きたこと
        Waiting 待ち
    }
    class NoticeAudience {
        <<abstract>>
        Administrators$
        WithPermission(permission)$
    }
    class AdministratorsAudience {
        <<管理者だけ>>
    }
    class PermissionAudience {
        string Permission パーミッションの名前
    }
    class INoticeRepository {
        <<interface>>
        LoadRecentAsync(種類, 件数)
        AddAsync(メッセージ, 同じ種類で、ここまでの番号を消す)
    }
    class DbNoticeRepository
    class InMemoryNoticeRepository

    NoticeBoard ..|> INoticeBoard
    NoticeBoard "1" o-- "*" Notice : 種類ごとに新しいほうから N件
    Notice --> NoticeAudience
    Notice --> NoticeKind
    NoticeAudience <|-- AdministratorsAudience
    NoticeAudience <|-- PermissionAudience
    NoticeBoard --> INoticeRepository
    DbNoticeRepository ..|> INoticeRepository
    InMemoryNoticeRepository ..|> INoticeRepository
```

- 見せる相手を決めないで `Notice` を作ると、管理者だけになります。

## オブジェクト

搬送が中断し、そのあと古い記録を消せなかったので、メッセージが2件残っている瞬間です（値は例）。

```mermaid
classDiagram
    direction LR

    class board["置き場 : NoticeBoard"] {
        残す件数 = 200
        最後に付けた番号 = 42
    }
    class n41["41 : Notice"] {
        At = 2026-12-09 10:12
        Title = 搬送 #12 を中断しました
        Audience = viewTransports を持つ人
    }
    class n42["42 : Notice"] {
        At = 2026-12-09 10:15
        Title = 古い記録を消せませんでした
        Audience = 管理者だけ
    }
    class a41["viewTransports : PermissionAudience"]
    class a42["管理者だけ : AdministratorsAudience"]

    board o-- n41
    board o-- n42
    n41 --> a41
    n42 --> a42
```

## DB のテーブル

スキーマは `notifications` です（SQLite では、DB のファイルを分けます）。

| テーブル | 列 | 中身 |
|---|---|---|
| `notices` | `Sequence`（主キー。DB では採番しない） | 知らせた順の番号 |
| | `At` | 知らせた時刻（UTC に直して残す。PostgreSQL は UTC でない時差の時刻を受け付けないため。2026-12-19） |
| | `Title`・`TitleEnglish`（日本語と英語。どちらも200文字まで。長ければ切り詰めて最後を「…」にする） | 見出し |
| | `Detail`・`DetailEnglish`（日本語と英語。どちらも1000文字まで。長ければ切り詰めて最後を「…」にする） | くわしい中身 |
| | `RequiredPermission`（なくてもよい） | 見せるのに要るパーミッションの名前。ないときは、管理者だけ |
| | `Waiting` | 待ちの知らせか（そうでなければ、起きたこと）。残す件数は、この種類ごとに数える |

- マイグレーションは `FlowHub.Notifications/Infrastructure/Migrations` にあります（PostgreSQL 用だけ。SQLite は、今のモデルからテーブルを作ります）。
- 文字数の上限は、DB の列の決まりです。`Notice` を作るときには確かめていません（SQLite は上限を見ません）。

## ロックと、残すときの流れ

`NoticeBoard` は、手元の一覧と最後の番号を、1つの `Lock` で守ります。ロックを持ったまま DB を待ちません。

1. ロックの中で、次の番号と今の時刻を付けて `Notice` を作ります（番号は、ここで進めます）。
2. ロックを外して、残す先に書きます（`INoticeRepository.AddAsync`）。DB では、書いたあとに、**同じ種類で**、決まった件数を超えた古い行を消します（どこまで消すかの番号は、1 で手元の一覧から決めておく）。
3. 書けたら、ロックの中で手元の一覧に入れ、同じ種類で決まった件数より古いものを手元から捨てます。

- 手元には、残せたものだけを入れます。書くのに失敗したら、例外をそのまま返し、手元には入れません（その番号は欠番になります）。
- 同時に残しても、番号は重なりません。手元の一覧は、番号の順に並べ直します。
- `Recent` は、手元の一覧の写しを返します（外から書き換えられません）。
- 再起動のとき：`OpenAsync` が、種類ごとに新しいほうから決まった件数を DB から読み、番号は続きから付けます。DB に残さない置き場（`InMemoryNotices`）は、再起動で空になります。
- イベントは公開しないので、後始末はありません。

## テスト

- 場所：`tests/FlowHub.Notifications.Tests`
  - `NoticeBoardTests.cs`：番号と時刻、残す件数、待ちの知らせが押し出されないこと、値の検証（DB なし。`InMemoryNotices` を使います）
  - `NotificationsDatabaseTests.cs`：開き直しても残ること、古いものを DB からも消すこと（メモリ上の SQLite）
- 流し方：`dotnet test --project tests/FlowHub.Notifications.Tests`
- 時刻は、公式の `FakeTimeProvider`（`NoticeBoardTests.cs`）で決めます。実時間の待ちは使いません。
- PostgreSQL での確かめは `tests/FlowHub.IntegrationTests` です（流し方は [docs/architecture.md](../../docs/architecture.md) の「ルール」）。
