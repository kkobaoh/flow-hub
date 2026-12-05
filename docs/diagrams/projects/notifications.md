# 画面のメッセージ（FlowHub.Notifications）

画面で知らせるメッセージを残し、新しいほうから決まった件数（既定 200件）を出します。何を知らせるか（イベントを文にすること）は、組み立て（FlowHub.Api）の購読者が決めます。2026-12-06 時点のコードから描いています。

- プロジェクト：本体 `FlowHub.Notifications`、公開の型 `FlowHub.Notifications.Contracts`
- DB：スキーマ `notifications`（`notices`）

## システム構成

```mermaid
flowchart LR
    Events["各コンテキストのイベント"]

    subgraph api["FlowHub.Api"]
        Subscribers["購読者（Subscriptions.cs）<br/>イベントを文にして、ログと画面で知らせる"]
        Others["GatewayAlerts、AfterWorkFailures、<br/>HistoryPurger、起動のときの知らせ"]
        Feed["ScreenFeed<br/>（画面へメッセージの様子を送る）"]
    end

    subgraph notifications["FlowHub.Notifications"]
        Contracts["FlowHub.Notifications.Contracts<br/>INoticeBoard、Notice、NoticeAudience"]
        Board["Application<br/>NoticeBoard"]
        Repo["Infrastructure<br/>DbNoticeRepository / InMemoryNoticeRepository"]
    end

    DB[("スキーマ notifications<br/>notices")]
    Browser["画面（メッセージの列）"]

    Events --> Subscribers
    Subscribers -->|"PostAsync"| Contracts
    Others --> Contracts
    Feed -->|"Recent"| Contracts
    Feed -->|"SignalR"| Browser
    Board -.実装.-> Contracts
    Board --> Repo --> DB
```

- 参照するのは組み立て（FlowHub.Api）だけです。コンテキストは、画面のメッセージを知らずにイベントを公開します。
- 誰に見せるか（`NoticeAudience`）は、管理者だけか、パーミッションを持つ人か、で決めます。画面は、見せてよい人のメッセージだけを出します。

## ユースケース

```mermaid
flowchart LR
    ApiA["組み立ての購読者など"]
    Screen["画面"]

    subgraph notifications["FlowHub.Notifications"]
        U1(["メッセージを残す<br/>（題、くわしいこと、見せる人）"])
        U2(["新しいほうから決まった件数を読む"])
        U3(["決まった件数を超えた古いものを消す"])
    end

    ApiA --> U1
    U1 -.include.-> U3
    Screen --> U2
```

- 「まだ見ていない／見た」は、ユーザーごとに画面の側で持ちます（このプロジェクトは持ちません）。

## ドメインモデル

```mermaid
classDiagram
    class INoticeBoard {
        <<interface>>
        PostAsync(題, くわしいこと, 見せる人)
        Recent 新しいほうから
    }
    class NoticeBoard {
        int 残す件数（Notifications:Capacity）
    }
    class Notice {
        long 番号（増えていく）
        DateTimeOffset 日時
        string 題
        string くわしいこと
        NoticeAudience 見せる人
    }
    class NoticeAudience {
        <<AdministratorsAudience か PermissionAudience>>
    }
    class PermissionAudience {
        string パーミッション
    }
    class INoticeRepository {
        <<interface>>
    }

    NoticeBoard ..|> INoticeBoard
    NoticeBoard "1" o-- "*" Notice : 新しいほうから N件
    Notice --> NoticeAudience
    NoticeAudience <|-- PermissionAudience
    NoticeBoard --> INoticeRepository
```

## オブジェクト

搬送が中断し、AGV の位置リセットのあとに、メッセージが2件残っている瞬間です（値は例）。

```mermaid
classDiagram
    direction LR

    class board["掲示板 : NoticeBoard"] {
        残す件数 = 200
    }
    class n41["41 : Notice"] {
        日時 = 2026-12-06 10:12
        題 = 搬送 #12 を中断しました
        見せる人 = viewTransports
    }
    class n42["42 : Notice"] {
        日時 = 2026-12-06 10:15
        題 = 古い記録を消せませんでした
        見せる人 = 管理者
    }

    board o-- n41
    board o-- n42
```
