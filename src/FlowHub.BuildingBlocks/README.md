# BuildingBlocks（FlowHub.BuildingBlocks）

コンテキストの間のやり取りに使う、技術的な部品だけを置きます（イベント、購読、公開、イベントのメタデータ、プロセスの中で届ける仕組み、届けるときの失敗）。DDD の「設計の構成要素」とは別の意味で、ドメインの概念（ID の型など）は入れません。2026-12-09 時点のコードから描いています。

- プロジェクト：`FlowHub.BuildingBlocks`（1つだけ。本体と Contracts に分けていません）
- 名前空間：コンテキストが使うインターフェースは `FlowHub.BuildingBlocks.Contracts`、届ける仕組みは `FlowHub.BuildingBlocks`
- DB：持ちません。
- 参照：どのコンテキストも参照しません。NuGet のパッケージも使いません（.NET の標準ライブラリだけ）。
- 全体の決まり（イベントは最小限、購読は `Subscriptions.cs` に書く、など）は、[docs/architecture.md](../../docs/architecture.md) の「コンテキストの間のやり取り」にあります。ここには書き写しません。

## 主な型と入り口

| 型 | 場所 | 役割 |
|---|---|---|
| `IIntegrationEvent` | `Contracts/Events.cs` | コンテキストの間でやり取りするイベント。`Metadata` を持ちます。イベントそのもの（過去形の名前の `record`）は、公開する側のコンテキストの Contracts に置きます。 |
| `EventMetadata` | `Contracts/Events.cs` | イベントの ID（`EventId`。起きた時刻の順に並ぶ GUID v7。時刻は渡した `TimeProvider` から取る。2026-12-21）、一連の流れの ID（`CorrelationId`）、直接のきっかけの ID（`CausationId`）、起きた時刻（`OccurredAt`）。 |
| `CorrelationIds` | `Contracts/CorrelationIds.cs` | 一連の流れの ID の書き方（`Of("transport", id)` → `transport:12`）。「流れの名前:鍵:鍵…」の形をここにだけ置き、流れの名前は使う側のコンテキストが決めます（2026-12-21）。 |
| `IEventPublisher` | `Contracts/Events.cs` | イベントを公開する口（`PublishAsync`）。Application の層だけが使います。 |
| `IEventSubscriber<TEvent>` | `Contracts/Events.cs` | イベントの購読者（`HandleAsync`）。同じイベントが2回届いても、結果が変わらないように作ります。 |
| `IEventSubscriptions` | `Contracts/IEventSubscriptions.cs` | 購読を登録する口（`Subscribe`）。コンテキストの `Subscriptions.cs` は、この口だけを受け取ります（2026-12-21）。 |
| `InProcessEvents` | `InProcessEvents.cs` | **入り口**（直下で public なのは、これだけ）。購読の一覧と、公開する口（`IEventPublisher`）・届ける口（`IEventDelivery`）をまとめて持ちます。組み立てとテストが作ります。`Subscriptions`、`Freeze`、`IsFrozen`、`SubscribedEventTypes`、トレースの発生元の名前 `ActivitySourceName`（2026-12-21）。 |
| `EventSubscriptions`（internal） | `InProcessEventBus.cs` | 購読の一覧。`Subscribe` で登録し、`SubscribedEventTypes` で購読しているイベントの種類を読めます。組み立てたあとに足す購読（構成を比べるシミュレーションの数え上げなど）は、ほかのスレッドが届けている途中に足されることがあるので、一覧は足すたびに作り直した写しで持ちます。届ける側は、そのイベントを届けはじめたときの写しを使い、足した購読には次のイベントから届きます（2026-12-18。それまでは、届けている途中に足すと「一覧が変わった」の例外で届けるのが失敗した）。 |
| `IEventDelivery` | `Contracts/IEventDelivery.cs` | イベントを届ける側の口（`FlushAsync`・`IsIdle`）。組み立てが後始末で使う（2026-12-21）。 |
| `InProcessEventBus`（internal） | `InProcessEventBus.cs` | `IEventPublisher` と `IEventDelivery` の実装（入り口 `InProcessEvents` が中で使う）。公開したイベントをためて、`FlushAsync` で届けます。 |
| `EventDeliveryException`、`EventHandlingFailure` | `Contracts/EventDeliveryException.cs` | 届けるときの失敗（まとめたものと、1つずつ）。 |

- `EventMetadata` は、2つの作り方だけを使います。流れの始まり（根）は `EventMetadata.CreateRoot(correlationId, timeProvider)`、きっかけのあるイベントは `EventMetadata.CreateFrom(cause, timeProvider)` です（2026-12-21 に `Start`・`CausedBy` から名前を変えた）。時刻は、渡した `TimeProvider` から取ります。流れの ID は、空にできません。
- 公開の範囲：`Contracts` の型は public、それ以外は internal です。例外は直下の入り口 `InProcessEvents` だけです（docs/architecture.md「ディレクトリとビルド」の、直下は入り口だけ、の決まり。2026-12-21）。
- `IEventSubscriptions.Subscribe` には、ハンドラーを作る関数を渡します。ハンドラーは、届けるたびに作ります。
- **購読の登録は起動のときだけです。** 組み立てを終えたら `InProcessEvents.Freeze` で固め、そのあとの `Subscribe` は例外にします（届けている途中に一覧が変わらないように。R13。2026-12-21）。
- 届ける側の口は `IEventDelivery`（`FlushAsync`・`IsIdle`）で、公開する側の口（`IEventPublisher`）と分けています。組み立ては、届ける側の口だけを使います（失われないアウトボックス方式に替えるときは、この口の実装を差し替える。R13。2026-12-21）。

## システム構成

```mermaid
flowchart LR
    subgraph users["参照してよい側"]
        Contexts["Map、Traffic、Dispatching、Equipment、<br/>Consumables、ToolPlanning、Works、WorkPlanning<br/>（Routing、PathPlanning、Notifications、Identity は参照しない）"]
        Api["FlowHub.Api<br/>（InProcessEvents を作り、購読を登録し、<br/>後始末で届け、失敗を知らせる）"]
    end

    subgraph bb["FlowHub.BuildingBlocks"]
        Contracts["Contracts<br/>IIntegrationEvent、EventMetadata、<br/>IEventSubscriber、IEventPublisher"]
        Bus["入り口 InProcessEvents（中は internal の<br/>InProcessEventBus、EventSubscriptions）、<br/>Contracts の IEventSubscriptions、IEventDelivery、<br/>EventDeliveryException、EventHandlingFailure"]
    end

    Trace["System.Diagnostics.Activity<br/>（トレース。発生元は FlowHub.Events）"]

    Contexts -->|"IEventPublisher で公開、<br/>IEventSubscriber で購読"| Contracts
    Contexts -->|"Subscriptions.cs で<br/>IEventSubscriptions に登録"| Bus
    Api --> Bus
    Bus -.実装.-> Contracts
    Bus --> Trace
```

- 最初は「DB のコミット後に、プロセスの中で届ける」実装です。必要になったら、失われないアウトボックス方式に差し替えます。このため、購読する側は、同じイベントが2回届いても結果が変わらないように作ります。
- プロセスが落ちると、まだ届けていないイベントは失われます。
- 組み立て（`FlowHub.Api` の `FlowHubSystem`）が、入り口の `InProcessEvents` を1つ作ります。届けるのは、後始末（`FlowHubSystem.AfterWorkAsync`）の `FlushAsync` だけです。
- 失敗したハンドラーがあっても（ハンドラーを作れなかったときも）、ほかのハンドラーには届けてから、`EventDeliveryException` でまとめて失敗を返します。失敗の1つずつ（`EventHandlingFailure`）は、イベントの種類の名前、ハンドラーの名前、一連の流れの ID、もとの例外を持ちます。自動ではやり直しません。組み立て（`FlowHub.Api` の `AfterWorkFailures`）が、1つずつログと画面で知らせます。
- どのコンテキストが参照してよいかの決まりのもとは、`tests/FlowHub.ArchitectureTests/ContextRules.cs` です。今、イベントを公開したり購読したりしているのは、Traffic、Dispatching、Equipment、Consumables、ToolPlanning、Works、WorkPlanning と、組み立て（FlowHub.Api）です。
- 購読を登録する順は、`FlowHubSystem` に書いてあります（Dispatching、Consumables、ToolPlanning、WorkPlanning、Works、Equipment、最後に FlowHub.Api の購読者）。

## ユースケース

```mermaid
flowchart LR
    Publisher["公開する側（Application の層）"]
    Composer["組み立て（FlowHub.Api）"]

    subgraph bb["FlowHub.BuildingBlocks"]
        U1(["イベントを公開する（ためておく）"])
        U2(["購読を明示的に登録する<br/>（コンテキストごとの Subscriptions.cs）"])
        U3(["ためたイベントを、公開した順に、<br/>登録した順の購読者へ届ける"])
        U4(["失敗した購読者があっても、<br/>ほかへ届けてから、まとめて失敗を返す<br/>（EventDeliveryException。やり直さない）"])
        U5(["一連の流れの ID ときっかけの ID を<br/>メタデータに入れる"])
        U6(["届けるたびに、トレースを残す"])
        U7(["購読しているイベントの種類を一覧する"])
    end

    Publisher --> U1
    Publisher --> U5
    Composer --> U2
    Composer --> U3
    Composer --> U7
    U3 -.include.-> U4
    U3 -.include.-> U6
```

## ドメインモデル

```mermaid
classDiagram
    class IIntegrationEvent {
        <<interface>>
        EventMetadata Metadata
    }
    class EventMetadata {
        Guid EventId
        string CorrelationId 一連の流れの ID
        Guid? CausationId 直接のきっかけ
        DateTimeOffset OccurredAt
        CreateRoot(correlationId, timeProvider)$
        CreateFrom(cause, timeProvider)$
    }
    class IEventPublisher {
        <<interface>>
        PublishAsync(TEvent)
    }
    class IEventSubscriber~TEvent~ {
        <<interface>>
        HandleAsync(TEvent)
    }
    class IEventSubscriptions {
        <<interface>>
        Subscribe(createHandler)
    }
    class InProcessEvents {
        <<入り口>>
        Subscriptions
        Freeze()
        SubscribedEventTypes
        PublishAsync(TEvent)
        FlushAsync()
        ActivitySourceName$
    }
    class EventSubscriptions {
        <<internal>>
        Subscribe(createHandler)
        Freeze()
    }
    class IEventDelivery {
        <<interface>>
        FlushAsync()
        IsIdle
    }
    class InProcessEventBus {
        <<internal。ためて、あとで届ける>>
        PublishAsync(TEvent)
        FlushAsync()
    }
    class EventDeliveryException {
        <<AggregateException>>
        EventHandlingFailure[] Failures
    }
    class EventHandlingFailure {
        string EventName イベントの種類
        string HandlerName ハンドラー
        string CorrelationId 一連の流れの ID
        Exception Exception
    }

    IIntegrationEvent --> EventMetadata
    InProcessEvents ..|> IEventPublisher
    InProcessEvents ..|> IEventDelivery
    InProcessEvents --> InProcessEventBus
    InProcessEvents --> EventSubscriptions
    EventSubscriptions ..|> IEventSubscriptions
    InProcessEventBus --> EventSubscriptions
    InProcessEventBus ..> EventDeliveryException : 失敗をまとめて投げる
    EventDeliveryException "1" *-- "*" EventHandlingFailure
    EventSubscriptions "1" o-- "*" IEventSubscriber~TEvent~ : イベントの種類ごと
```

- `FlushAsync` は届ける口（`IEventDelivery`。入り口 `InProcessEvents` が実装）のメソッドです（`IEventPublisher` にはありません）。コンテキストは公開するだけで、届けるタイミングは組み立てが決めます。
- `EventDeliveryException.InnerExceptions` は、ハンドラーが投げた例外そのものです（`Failures` と同じ順）。

## オブジェクト

配車が搬送 #12 を取りやめて「取りやめた」（`TransportCanceled`）を公開し、まだ届けていない瞬間です（値は例）。

```mermaid
classDiagram
    direction LR

    class bus["バス : InProcessEvents"] {
        ためているイベント = 1件
    }
    class ev["取りやめた : TransportCanceled"] {
        Transport = 12
        Requester = consumables
    }
    class meta["メタデータ : EventMetadata"] {
        EventId = 7c1e…
        CorrelationId = transport:12
        CausationId = null
        OccurredAt = 10:12:03
    }
    class subs["購読 : EventSubscriptions"] {
        TransportCanceled = Equipment、Consumables、ToolPlanning、Works、WorkPlanning の購読者
    }

    bus o-- ev
    ev --> meta
    bus --> subs
```

- 各コンテキストは、要求元（`Requester`）を見て、自分が頼んだ搬送のイベントだけを処理します。

## 届け方のくわしい決まり

- **順番**：公開した順に、イベントを1つずつ取り出します。1つのイベントは、登録した順の購読者へ、1つずつ届けます（前の購読者が終わってから、次へ）。
- **ためる場所**：スレッドから同時に公開してもよい待ち行列（`ConcurrentQueue`）です。ロックは使いません。
- **同時に呼ばれた `FlushAsync`**：届けるのは、一度に1つの `FlushAsync` だけです（`Interlocked.CompareExchange` で「届けている」の印を取ります）。届けている途中に呼ばれた `FlushAsync` は、何もせずに戻ります。そのあいだに公開されたイベントは、届けている側が続けて届けます。
  - このため、あとから呼んだ `FlushAsync` が戻ったときに、そのイベントがもう届いているとは限りません。失敗も、届けている側の `FlushAsync` に返ります。
  - 届け終えたかを確かめたいとき（テスト）は、`IsIdle`（届けている `FlushAsync` がなく、たまっているイベントもない）を読みます。テストの `SettleAsync` は、後始末のあとに `IsIdle` になるまで待ちます。届けている側を待つ作り（あとの `FlushAsync` が、届け終えるまで待つ）は、購読者がシミュレーターの完了を待つときに互いに待って止まるので、使いません（2026-12-20 に調べた。たまに落ちるテストの原因）。
- **届けている途中に公開されたイベント**（ハンドラーが公開したものも）は、同じ `FlushAsync` の中で続けて届けます。
- **失敗**：ハンドラーの例外と、取り消し（`TaskCanceledException`）を、どちらも失敗として集めます。ハンドラーが同期的に投げた例外と、ハンドラーを作る関数が投げた例外も同じです（作れなかったときのハンドラーの名前は `IEventSubscriber<イベントの種類>`。2026-12-10 に決定）。失敗したイベントは、待ち行列に戻しません（やり直しません）。
- **購読者のいないイベント**は、何もせずに捨てます。
- **購読の登録**は、起動のときに済ませます。`EventSubscriptions` は、届けている途中の登録を守る作りではありません。

## トレース

- 届けるたびに、`InProcessEventBus.ActivitySource`（名前は `FlowHub.Events`）で `Activity` を1つ始めます。名前は「イベントの種類 -> ハンドラーの名前」です。
- タグは `flowhub.event_id`、`flowhub.correlation_id`、`flowhub.causation_id` です。失敗したら、状態を Error にします。

## テスト

- 場所：`tests/FlowHub.BuildingBlocks.Tests`（`InProcessEventBusTests.cs` に、バス、購読の一覧、メタデータのテストがあります）
- 流し方：`dotnet test --project tests/FlowHub.BuildingBlocks.Tests`
- DB も実時間の待ちも使いません。同時に呼ばれたときのテストは、`TaskCompletionSource` で順番を決めています。
- 「購読してよいのは、依存してよい相手のイベントだけ」「公開できるのは Application の層だけ」「誰も購読していないイベントがない」は、`tests/FlowHub.ArchitectureTests` が確かめます。
