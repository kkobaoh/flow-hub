# 画面（frontend）

運用・保守・管理者が使う画面です（React + TypeScript、Vite、Tailwind CSS）。様子はサーバーから SignalR で受け取り、操作は HTTP の窓口へ送ります。画面の仕様は [screens.md](../../screens.md) にあります。2026-12-08 時点のコードから描いています。

- 置き場所：`frontend/`
- サーバーなしで動かすモック（`npm run dev:mock`）を持ちます。モックは本番のビルドに入りません。

## システム構成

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

## ユースケース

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

## ドメインモデル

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

## オブジェクト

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
