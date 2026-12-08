# BuildingBlocks（FlowHub.BuildingBlocks）

コンテキストの間のやり取りに使う、技術的な部品だけを置きます（イベント、購読、公開、イベントのメタデータ、プロセスの中で届ける仕組み、届けるときの失敗）。DDD の「設計の構成要素」とは別の意味で、ドメインの概念（ID の型など）は入れません。2026-12-08 時点のコードから描いています。

- プロジェクト：`FlowHub.BuildingBlocks`（公開の型は名前空間 `FlowHub.BuildingBlocks.Contracts`）
- DB：持ちません。どのコンテキストも参照しません。

## システム構成

```mermaid
flowchart LR
    subgraph users["参照する側"]
        Contexts["Map、Traffic、Dispatching、Consumables、ToolPlanning、Works<br/>（Routing と PathPlanning は参照しない）"]
        Api["FlowHub.Api<br/>（InProcessEventBus を作り、購読を登録し、<br/>後始末で届け、失敗を知らせる）"]
    end

    subgraph bb["FlowHub.BuildingBlocks"]
        Contracts["Contracts<br/>IIntegrationEvent、EventMetadata、<br/>IEventSubscriber、IEventPublisher"]
        Bus["InProcessEventBus、EventSubscriptions、<br/>EventDeliveryException、EventHandlingFailure"]
    end

    Trace["System.Diagnostics.Activity<br/>（トレース）"]

    Contexts -->|"IEventPublisher で公開、<br/>IEventSubscriber で購読"| Contracts
    Api --> Bus
    Bus -.実装.-> Contracts
    Bus --> Trace
```

- 最初は「DB のコミット後に、プロセスの中で届ける」実装です。必要になったら、失われないアウトボックス方式に差し替えます。このため、購読する側は、同じイベントが2回届いても結果が変わらないように作ります。
- 失敗したハンドラーがあっても、ほかのハンドラーには届けてから、`EventDeliveryException` でまとめて失敗を返します。失敗の1つずつ（`EventHandlingFailure`）は、イベントの種類の名前、ハンドラーの名前、一連の流れの ID、もとの例外を持ちます。自動ではやり直しません。組み立て（`FlowHub.Api` の `AfterWorkFailures`）が、1つずつログと画面で知らせます。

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
    end

    Publisher --> U1
    Publisher --> U5
    Composer --> U2
    Composer --> U3
    U3 -.include.-> U4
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
        Start(correlationId)$
        CausedBy(cause)$
    }
    class IEventPublisher {
        <<interface>>
        PublishAsync(TEvent)
    }
    class IEventSubscriber~TEvent~ {
        <<interface>>
        HandleAsync(TEvent)
    }
    class EventSubscriptions {
        Subscribe(createHandler)
        SubscribedEventTypes
    }
    class InProcessEventBus {
        <<ためて、あとで届ける>>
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
    InProcessEventBus ..|> IEventPublisher
    InProcessEventBus --> EventSubscriptions
    InProcessEventBus ..> EventDeliveryException : 失敗をまとめて投げる
    EventDeliveryException "1" *-- "*" EventHandlingFailure
    EventSubscriptions "1" o-- "*" IEventSubscriber~TEvent~ : イベントの種類ごと
```

## オブジェクト

搬送 #12 を頼んで、配車が「着いた」を受けて「受け渡しの許可を頼む」を公開し、まだ届けていない瞬間です（値は例）。

```mermaid
classDiagram
    direction LR

    class bus["バス : InProcessEventBus"] {
        ためているイベント = 1件
    }
    class ev["許可を頼む : TransferPermissionRequested"] {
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
        TransferPermissionRequested = 消耗品の管理
    }

    bus o-- ev
    ev --> meta
    bus --> subs
```
