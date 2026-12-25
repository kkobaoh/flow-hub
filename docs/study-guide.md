# 写経の順番

このプロジェクトを写経して理解を深めるときの、おすすめの順番です。

- **依存の少ない内側から外側へ** 進めます。
- サーバー側の各コンテキストでは、**Contracts（ほかのコンテキストに見せる型）→ Domain → Application → Infrastructure → 直下の入り口** の順に、実装がある層を写します。フォルダの役割は [architecture.md の「コンテキストの中（配車の例）」](architecture.md#コンテキストの中配車の例) にあります。
- どの段階でも、**対応するテストを先に写し**、Red を見てから本体を写すと、TDD の流れも一緒に追えます。
- 写すときは、別のブランチか別のディレクトリで行います。

## 第0段：前提を頭に入れる（写経はしない）

- [ ] [domain.md](domain.md)（目次。中身は `domain/` の6ファイル）の用語と [screens.md](screens.md) の画面一覧を読む
- [ ] [architecture.md](architecture.md) の「コンテキスト」と「依存の向き」の表を読む
- [ ] [Directory.Build.props](../Directory.Build.props)、[Directory.Packages.props](../Directory.Packages.props)、[global.json](../global.json) に目を通す

## 第1段：土台

- [ ] [BuildingBlocks/Contracts/Events.cs](../src/FlowHub.BuildingBlocks/Contracts/Events.cs) → [Contracts/IEventSubscriptions.cs](../src/FlowHub.BuildingBlocks/Contracts/IEventSubscriptions.cs)・[Contracts/IEventDelivery.cs](../src/FlowHub.BuildingBlocks/Contracts/IEventDelivery.cs) → 入り口の [InProcessEvents.cs](../src/FlowHub.BuildingBlocks/InProcessEvents.cs) → 中の [InProcessEventBus.cs](../src/FlowHub.BuildingBlocks/InProcessEventBus.cs)
  - イベントを介してコンテキスト同士をつなぐ仕組みを学びます。
  - 公開の範囲を確かめます。`Contracts` の型だけが public で、それ以外は internal です。例外は、組み立てとテストが作る直下の入り口 `InProcessEvents` だけです（ほかのコンテキストの `InMemory…`・`…Database` と同じ決まり）。メタデータは `EventMetadata.CreateRoot`（流れの始まり）と `CreateFrom`（きっかけのあるイベント）で作ります。
  - 届けている途中に呼ばれた `FlushAsync` はすぐ戻ること、届け終えたかは `IsIdle` で見ることを確かめます（[BuildingBlocks の README](../src/FlowHub.BuildingBlocks/README.md#届け方のくわしい決まり)。テストの `SettleAsync` がこれを使います）。
- [ ] [tests/FlowHub.ArchitectureTests](../tests/FlowHub.ArchitectureTests/)
  - 依存のルールを、コードでどう守らせているかがわかります。

## 第2段：マップと経路計算

- [ ] **Map**
  - Contracts の [PanelId.cs](../src/FlowHub.Map/FlowHub.Map.Contracts/PanelId.cs)、[Heading.cs](../src/FlowHub.Map/FlowHub.Map.Contracts/Heading.cs)、[Panel.cs](../src/FlowHub.Map/FlowHub.Map.Contracts/Panel.cs)、[MapSnapshot.cs](../src/FlowHub.Map/FlowHub.Map.Contracts/MapSnapshot.cs)
  - → [Contracts の MapValidator.cs](../src/FlowHub.Map/FlowHub.Map.Contracts/MapValidator.cs)
  - → [Contracts/MapDrawing.cs](../src/FlowHub.Map/FlowHub.Map.Contracts/MapDrawing.cs) → [Contracts の MapDrawingValidator.cs](../src/FlowHub.Map/FlowHub.Map.Contracts/MapDrawingValidator.cs)。マップの描画データの検証は [MapDrawingTests.cs](../tests/FlowHub.Map.Tests/MapDrawingTests.cs) と一緒に追います。
  - → [Contracts/IMapReader.cs](../src/FlowHub.Map/FlowHub.Map.Contracts/IMapReader.cs)（今のマップを読む窓口）→ [Contracts/ICarrierHeights.cs](../src/FlowHub.Map/FlowHub.Map.Contracts/ICarrierHeights.cs)（キャリアの高さの窓口）→ [Contracts/IMapEditor.cs](../src/FlowHub.Map/FlowHub.Map.Contracts/IMapEditor.cs)（編集する側の窓口）→ [Application/MapService.cs](../src/FlowHub.Map/FlowHub.Map/Application/MapService.cs) → [Application/IMapRepository.cs](../src/FlowHub.Map/FlowHub.Map/Application/IMapRepository.cs)
    - 決まりごとは MapService が受け持ち、残す先（ポート）は言われたとおりに読み書きするだけ、という分け方を見ます。ほかのコンテキストも同じ形です。
  - → [Infrastructure](../src/FlowHub.Map/FlowHub.Map/Infrastructure/)（[DbMapRepository.cs](../src/FlowHub.Map/FlowHub.Map/Infrastructure/DbMapRepository.cs)、[InMemoryMapRepository.cs](../src/FlowHub.Map/FlowHub.Map/Infrastructure/InMemoryMapRepository.cs)）→ 直下の [InMemoryMap.cs](../src/FlowHub.Map/FlowHub.Map/InMemoryMap.cs)
  - 値の型と検証の書き方を学ぶのに、いちばん小さくて素直な題材です。
- [ ] **Routing**
  - Contracts の [RouteRequest.cs](../src/FlowHub.Routing/FlowHub.Routing.Contracts/RouteRequest.cs) → [RouteGraph.cs](../src/FlowHub.Routing/FlowHub.Routing.Contracts/RouteGraph.cs) → [RouteResult.cs](../src/FlowHub.Routing/FlowHub.Routing.Contracts/RouteResult.cs) → [IRoutePlanner.cs](../src/FlowHub.Routing/FlowHub.Routing.Contracts/IRoutePlanner.cs) → [Contracts の Angles.cs](../src/FlowHub.Routing/FlowHub.Routing.Contracts/Angles.cs) → 直下の [RoutePlanner.cs](../src/FlowHub.Routing/FlowHub.Routing/RoutePlanner.cs)
- [ ] **PathPlanning**
  - Contracts の [PlanningInput.cs](../src/FlowHub.PathPlanning/FlowHub.PathPlanning.Contracts/PlanningInput.cs)、[PlanningOutput.cs](../src/FlowHub.PathPlanning/FlowHub.PathPlanning.Contracts/PlanningOutput.cs) → Domain の [MotionGraph.cs](../src/FlowHub.PathPlanning/FlowHub.PathPlanning/Domain/MotionGraph.cs) → [Occupancy.cs](../src/FlowHub.PathPlanning/FlowHub.PathPlanning/Domain/Occupancy.cs) → [SafeIntervalSearch.cs](../src/FlowHub.PathPlanning/FlowHub.PathPlanning/Domain/SafeIntervalSearch.cs) → 直下の [PrioritizedPlanner.cs](../src/FlowHub.PathPlanning/FlowHub.PathPlanning/PrioritizedPlanner.cs)
  - アルゴリズムが重いので、難しければ後に回してもかまいません。

## 第3段：交通整理 Traffic（最大の山場）

- [ ] Contracts
  - [AgvSerialNumber.cs](../src/FlowHub.Traffic/FlowHub.Traffic.Contracts/AgvSerialNumber.cs)、[ControlStatus.cs](../src/FlowHub.Traffic/FlowHub.Traffic.Contracts/ControlStatus.cs)、[TrafficEvents.cs](../src/FlowHub.Traffic/FlowHub.Traffic.Contracts/TrafficEvents.cs)、[ITrafficService.cs](../src/FlowHub.Traffic/FlowHub.Traffic.Contracts/ITrafficService.cs)、[ITrafficStore.cs](../src/FlowHub.Traffic/FlowHub.Traffic.Contracts/ITrafficStore.cs)
  - [AgvMotion.cs](../src/FlowHub.Traffic/FlowHub.Traffic.Contracts/AgvMotion.cs) と、[AgvView.cs](../src/FlowHub.Traffic/FlowHub.Traffic.Contracts/AgvView.cs) の `KnownAgvPosition` は、ルーティングの型を外へ出さないための自前の型です。公開の型にほかのコンテキストの内部の型を出さない、という決まりの例として見ます。
- [ ] Domain の小さな部品
  - [PanelReservations.cs](../src/FlowHub.Traffic/FlowHub.Traffic/Domain/PanelReservations.cs)、[TravelCommand.cs](../src/FlowHub.Traffic/FlowHub.Traffic/Domain/TravelCommand.cs)、[TravelSection.cs](../src/FlowHub.Traffic/FlowHub.Traffic/Domain/TravelSection.cs)、[PassingOrderGate.cs](../src/FlowHub.Traffic/FlowHub.Traffic/Domain/PassingOrderGate.cs)、[AgvCommand.cs](../src/FlowHub.Traffic/FlowHub.Traffic/Domain/AgvCommand.cs)、[ChargingJudge.cs](../src/FlowHub.Traffic/FlowHub.Traffic/Domain/ChargingJudge.cs)（充電しているかの判断）
- [ ] [Domain/AgvTravel.cs](../src/FlowHub.Traffic/FlowHub.Traffic/Domain/AgvTravel.cs)（AGV の集約）
- [ ] [Application/TrafficService.cs](../src/FlowHub.Traffic/FlowHub.Traffic/Application/TrafficService.cs)
  - ロックの取り方、後始末を1か所にまとめる作り、ロックの外での通信を見ます。
  - `MoveAgvForTransportAsync`（搬送があることを覚えるのと動かすのを、1回の計画で済ませる）と、[TrafficMap.cs](../src/FlowHub.Traffic/FlowHub.Traffic/Application/TrafficMap.cs) の覚え（`RouteGraphFor`、見積もり）は、速くするための工夫です。[PerformanceTests の README](../tests/FlowHub.PerformanceTests/README.md) の測った結果と一緒に読みます。
- [ ] [Application/TrafficStore.cs](../src/FlowHub.Traffic/FlowHub.Traffic/Application/TrafficStore.cs)（AGV の種類と AGV の登録の決まりごと）→ [Infrastructure](../src/FlowHub.Traffic/FlowHub.Traffic/Infrastructure/)
- [ ] [Application/AgvLink.cs](../src/FlowHub.Traffic/FlowHub.Traffic/Application/AgvLink.cs)（AGV とやり取りする窓口に見せる入り口）
  - AGV の窓口は、外部との窓口 [FlowHub.Gateway の AgvEndpoints.cs](../src/FlowHub.Gateway/Agv/AgvEndpoints.cs) にあります。[agv-protocol.md](agv-protocol.md) と見比べながら写します。

## 第4段：配車 Dispatching

- [ ] Contracts
  - [TransportId.cs](../src/FlowHub.Dispatching/FlowHub.Dispatching.Contracts/TransportId.cs)、[TransportOrder.cs](../src/FlowHub.Dispatching/FlowHub.Dispatching.Contracts/TransportOrder.cs)、[DispatchingEvents.cs](../src/FlowHub.Dispatching/FlowHub.Dispatching.Contracts/DispatchingEvents.cs)、[IDispatchingService.cs](../src/FlowHub.Dispatching/FlowHub.Dispatching.Contracts/IDispatchingService.cs)
- [ ] Domain
  - [TransportRequest.cs](../src/FlowHub.Dispatching/FlowHub.Dispatching/Domain/TransportRequest.cs) → [Transport.cs](../src/FlowHub.Dispatching/FlowHub.Dispatching/Domain/Transport.cs)（状態遷移）と [TransportAction.cs](../src/FlowHub.Dispatching/FlowHub.Dispatching/Domain/TransportAction.cs)（搬送を進めるために頼むこと）→ [TransportQueue.cs](../src/FlowHub.Dispatching/FlowHub.Dispatching/Domain/TransportQueue.cs) → [AgvAssigner.cs](../src/FlowHub.Dispatching/FlowHub.Dispatching/Domain/AgvAssigner.cs) → [UrgentReassignment.cs](../src/FlowHub.Dispatching/FlowHub.Dispatching/Domain/UrgentReassignment.cs)（急ぎの搬送への付け替え）→ [AgvCharging.cs](../src/FlowHub.Dispatching/FlowHub.Dispatching/Domain/AgvCharging.cs) → [AgvDispatch.cs](../src/FlowHub.Dispatching/FlowHub.Dispatching/Domain/AgvDispatch.cs)（AGV ごとの配車の情報、割り当ての候補、停止にしたときに止める先の決め方）
- [ ] Application
  - [DispatchingService.cs](../src/FlowHub.Dispatching/FlowHub.Dispatching/Application/DispatchingService.cs) → [Subscriptions.cs](../src/FlowHub.Dispatching/FlowHub.Dispatching/Application/Subscriptions.cs) → [DispatchingRegistry.cs](../src/FlowHub.Dispatching/FlowHub.Dispatching/Application/DispatchingRegistry.cs)（充電の設定値の決まりごと）
  - 「ドメインはやることを返し、Application が実行する」という分け方が、いちばんよく見える部分です。
- [ ] [Infrastructure](../src/FlowHub.Dispatching/FlowHub.Dispatching/Infrastructure/)

## 第5段：受け渡す相手、消耗品の管理と搬送計画、ワークの管理と搬送計画

- [ ] **Equipment**
  - Contracts の [DeviceSerialNumber.cs](../src/FlowHub.Equipment/FlowHub.Equipment.Contracts/DeviceSerialNumber.cs)、[StationSerialNumber.cs](../src/FlowHub.Equipment/FlowHub.Equipment.Contracts/StationSerialNumber.cs)、[LoaderSerialNumber.cs](../src/FlowHub.Equipment/FlowHub.Equipment.Contracts/LoaderSerialNumber.cs) → [DeviceRegistration.cs](../src/FlowHub.Equipment/FlowHub.Equipment.Contracts/DeviceRegistration.cs)（装置の種類、使っている相手、窓口）、[StationRegistration.cs](../src/FlowHub.Equipment/FlowHub.Equipment.Contracts/StationRegistration.cs)、[LoaderRegistration.cs](../src/FlowHub.Equipment/FlowHub.Equipment.Contracts/LoaderRegistration.cs) → [Transfers.cs](../src/FlowHub.Equipment/FlowHub.Equipment.Contracts/Transfers.cs)（受け渡しの相手と中身、窓口 `ITransferDesk` とポート `ITransferGateway`）
  - → [Application/EquipmentRegistry.cs](../src/FlowHub.Equipment/FlowHub.Equipment/Application/EquipmentRegistry.cs)（受け渡しパネルが装置・ステーション・ローダーの間で重ならないことを、1つのロックで守る）→ [Application/TransferDesk.cs](../src/FlowHub.Equipment/FlowHub.Equipment/Application/TransferDesk.cs)（受け渡しの許可を覚えて相手へ送り、完了を許可を出した要求元へイベントで届ける）→ [Infrastructure](../src/FlowHub.Equipment/FlowHub.Equipment/Infrastructure/) → [InMemoryEquipment.cs](../src/FlowHub.Equipment/FlowHub.Equipment/InMemoryEquipment.cs)
  - 消耗品の管理とワークの管理が、ここを呼びます。先に読んでおくと、次の Consumables の装置・ステーションの編集が追いやすくなります。
- [ ] **Consumables**
  - Contracts の [ConsumableIds.cs](../src/FlowHub.Consumables/FlowHub.Consumables.Contracts/ConsumableIds.cs)、[Locations.cs](../src/FlowHub.Consumables/FlowHub.Consumables.Contracts/Locations.cs)、[Gateways.cs](../src/FlowHub.Consumables/FlowHub.Consumables.Contracts/Gateways.cs)
  - → [Domain/StockerEvaluator.cs](../src/FlowHub.Consumables/FlowHub.Consumables/Domain/StockerEvaluator.cs)
  - → Domain の集約と判断。状態と決まりはここにあり、`ConsumablesService` は、ロック、保存、通信、イベント、これまでの動きを受け持ちます。
    - [ConsumablesCatalog.cs](../src/FlowHub.Consumables/FlowHub.Consumables/Domain/ConsumablesCatalog.cs)（構成：装置、ステーション、消耗品の種類、品種、ストッカーの設定と、その決まり）
    - [ConsumableLedger.cs](../src/FlowHub.Consumables/FlowHub.Consumables/Domain/ConsumableLedger.cs)（消耗品の台帳：記録、予約、指名、入庫した順）
    - [ReplenishmentBook.cs](../src/FlowHub.Consumables/FlowHub.Consumables/Domain/ReplenishmentBook.cs)（補充の頼みと、入庫の予定）
    - [DeviceEvaluator.cs](../src/FlowHub.Consumables/FlowHub.Consumables/Domain/DeviceEvaluator.cs)（装置の不足と回収）、[SlotPlanner.cs](../src/FlowHub.Consumables/FlowHub.Consumables/Domain/SlotPlanner.cs)（スロットの決め方）
    - [PlateRequestBook.cs](../src/FlowHub.Consumables/FlowHub.Consumables/Domain/PlateRequestBook.cs)（頼んだプレートの段階）、[PlateStock.cs](../src/FlowHub.Consumables/FlowHub.Consumables/Domain/PlateStock.cs)（ステーションと置き場所のプレートの様子、作れるかの判断、要る置き場所）
  - → [ConsumablesService.cs](../src/FlowHub.Consumables/FlowHub.Consumables/Application/ConsumablesService.cs) と、partial に分けたファイル（DeviceNotifications、Station、Designation、Status）
  - [Contracts/Statuses.cs](../src/FlowHub.Consumables/FlowHub.Consumables.Contracts/Statuses.cs) は、画面に出す装置とステーションの様子（気をつけること、スロットごとの中身、ステーションにある消耗品）の型です。
  - → [Infrastructure](../src/FlowHub.Consumables/FlowHub.Consumables/Infrastructure/)
- [ ] **ToolPlanning**
  - [Domain/TripPlanner.cs](../src/FlowHub.ToolPlanning/FlowHub.ToolPlanning/Domain/TripPlanner.cs) → [StationChooser.cs](../src/FlowHub.ToolPlanning/FlowHub.ToolPlanning/Domain/StationChooser.cs) → [PlanningRules.cs](../src/FlowHub.ToolPlanning/FlowHub.ToolPlanning/Domain/PlanningRules.cs)（必要時刻の覚え、優先度、積んだままのものの行き先）→ [TripBook.cs](../src/FlowHub.ToolPlanning/FlowHub.ToolPlanning/Domain/TripBook.cs)（出した要求の台帳）→ [ToolPlanningService.cs](../src/FlowHub.ToolPlanning/FlowHub.ToolPlanning/Application/ToolPlanningService.cs) → [Subscriptions.cs](../src/FlowHub.ToolPlanning/FlowHub.ToolPlanning/Application/Subscriptions.cs)
  - [Contracts/TransportDescriptions.cs](../src/FlowHub.ToolPlanning/FlowHub.ToolPlanning.Contracts/TransportDescriptions.cs) は、配車が知らない「頼んだ搬送の中身」を画面のために出す型です。
- [ ] **Works**
  - Contracts の [WorkSettings.cs](../src/FlowHub.Works/FlowHub.Works.Contracts/WorkSettings.cs)（サイズ、フレームの種類、装置とローダーのワークの設定、窓口）→ [Recipes.cs](../src/FlowHub.Works/FlowHub.Works.Contracts/Recipes.cs) → [WorkRecords.cs](../src/FlowHub.Works/FlowHub.Works.Contracts/WorkRecords.cs)（ワークの記録と窓口）→ [WorkTransfers.cs](../src/FlowHub.Works/FlowHub.Works.Contracts/WorkTransfers.cs)（受け渡しの中身、加工のリクエストのポート）→ [WorksEvents.cs](../src/FlowHub.Works/FlowHub.Works.Contracts/WorksEvents.cs)
  - → Domain の [RecipeRules.cs](../src/FlowHub.Works/FlowHub.Works/Domain/RecipeRules.cs)（レシピの合わないところ）、[WorkDesignations.cs](../src/FlowHub.Works/FlowHub.Works/Domain/WorkDesignations.cs)（指定の形が合うか、仮の ID）、[WorkCorrections.cs](../src/FlowHub.Works/FlowHub.Works/Domain/WorkCorrections.cs)（所在の手直しが合うか）
  - → [Application/WorkSettingsService.cs](../src/FlowHub.Works/FlowHub.Works/Application/WorkSettingsService.cs) と、partial に分けたファイル（[Loaders](../src/FlowHub.Works/FlowHub.Works/Application/WorkSettingsService.Loaders.cs)：先に Equipment へ書き、戻せなければ知らせる。[Recipes](../src/FlowHub.Works/FlowHub.Works/Application/WorkSettingsService.Recipes.cs)）→ [WorkLedger.cs](../src/FlowHub.Works/FlowHub.Works/Application/WorkLedger.cs)（入庫、指定、優先度、仮の ID、取り除いた、知らせと予約、所在の移り変わり）→ [WorkTransferService.cs](../src/FlowHub.Works/FlowHub.Works/Application/WorkTransferService.cs)（受け渡しの許可、完了で所在を変える、加工のリクエスト）
  - → [Infrastructure](../src/FlowHub.Works/FlowHub.Works/Infrastructure/) → [InMemoryWorks.cs](../src/FlowHub.Works/FlowHub.Works/InMemoryWorks.cs)
- [ ] **WorkPlanning**
  - [Domain/WorkTripPlanner.cs](../src/FlowHub.WorkPlanning/FlowHub.WorkPlanning/Domain/WorkTripPlanner.cs)（運ぶ先の装置と運ぶワークを選ぶ純粋な関数）→ [Application/WorkPlanningService.cs](../src/FlowHub.WorkPlanning/FlowHub.WorkPlanning/Application/WorkPlanningService.cs)（知らせを予約してから配車に頼む）→ [Subscriptions.cs](../src/FlowHub.WorkPlanning/FlowHub.WorkPlanning/Application/Subscriptions.cs)
  - ToolPlanning と同じ形（計画は純粋な関数、頼むのは Application）なので、見比べながら写します。

## 第6段：上位との連携 HostLink（スタンダード、コネクテッド、インテグレーテッドのセル、消耗品のスタンダード）

仕様は [domain/host-link.md](domain/host-link.md)、通信の形は [host-protocol.md](host-protocol.md) です。モードごとの原則（[principles.md](principles.md)「モードごとの原則」）を先に読むと、どこまでをこのシステムが受け持つかがわかります。

- [ ] **共通の部品**
  - Contracts の [HostLinkMode.cs](../src/FlowHub.HostLink/FlowHub.HostLink.Contracts/HostLinkMode.cs)（種類ごとのモード）→ [HostReports.cs](../src/FlowHub.HostLink/FlowHub.HostLink.Contracts/HostReports.cs)（報告と、報告を送るポート）
  - → Domain の [HostRequestRules.cs](../src/FlowHub.HostLink/FlowHub.HostLink/Domain/HostRequestRules.cs)（頼みの共通の決まり）、[HostProgressRules.cs](../src/FlowHub.HostLink/FlowHub.HostLink/Domain/HostProgressRules.cs)（進み具合）、[HostReportQueue.cs](../src/FlowHub.HostLink/FlowHub.HostLink/Domain/HostReportQueue.cs)、[HostReachRules.cs](../src/FlowHub.HostLink/FlowHub.HostLink/Domain/HostReachRules.cs)（届いたか、切れたか）
  - → Application の [HostLinkLock.cs](../src/FlowHub.HostLink/FlowHub.HostLink/Application/HostLinkLock.cs)、[HostReportBook.cs](../src/FlowHub.HostLink/FlowHub.HostLink/Application/HostReportBook.cs) → [HostReportChannel.cs](../src/FlowHub.HostLink/FlowHub.HostLink/Application/HostReportChannel.cs)（報告の帳面を1つ分け合い、連番をつなげる）
  - → モードを変えたときの片付け：Contracts の [WorkModeChange.cs](../src/FlowHub.HostLink/FlowHub.HostLink.Contracts/WorkModeChange.cs)（前の起動のモードの印と、比べた結果）→ Application の [WorkModeSettlement.cs](../src/FlowHub.HostLink/FlowHub.HostLink/Application/WorkModeSettlement.cs)（違えば、前のモードの知らせの覚えとまだ当てていない指定を捨てる）。[テスト](../tests/FlowHub.HostLink.Tests/WorkModeChangeDatabaseTests.cs) と一緒に、再起動で状態をどう扱うかを見ます
- [ ] **ワークのスタンダード**：Contracts の [HostWorkTransports.cs](../src/FlowHub.HostLink/FlowHub.HostLink.Contracts/HostWorkTransports.cs) → Domain の [HostTransportRules.cs](../src/FlowHub.HostLink/FlowHub.HostLink/Domain/HostTransportRules.cs) → [Application/HostWorkLinkService.cs](../src/FlowHub.HostLink/FlowHub.HostLink/Application/HostWorkLinkService.cs) → [Subscriptions.cs](../src/FlowHub.HostLink/FlowHub.HostLink/Application/Subscriptions.cs)
  - 上位との通信の形は、外部との窓口 [HostEndpoints.cs](../src/FlowHub.Gateway/HostSystem/HostEndpoints.cs)・[HostMessages.cs](../src/FlowHub.Gateway/HostSystem/HostMessages.cs) にあります。このコンテキストは、JSON を知りません。
- [ ] **ワークのコネクテッド**（知らせを受けて待たせる、先回り）：Contracts の [HostEquipmentWatch.cs](../src/FlowHub.HostLink/FlowHub.HostLink.Contracts/HostEquipmentWatch.cs)、[HostPreposition.cs](../src/FlowHub.HostLink/FlowHub.HostLink.Contracts/HostPreposition.cs) → Domain の [HostEquipmentBook.cs](../src/FlowHub.HostLink/FlowHub.HostLink/Domain/HostEquipmentBook.cs)、[HostHoldRules.cs](../src/FlowHub.HostLink/FlowHub.HostLink/Domain/HostHoldRules.cs)（待たせ方）、[HostProcessBook.cs](../src/FlowHub.HostLink/FlowHub.HostLink/Domain/HostProcessBook.cs)、[HostPrepositionRules.cs](../src/FlowHub.HostLink/FlowHub.HostLink/Domain/HostPrepositionRules.cs) → [Application/HostPrepositioning.cs](../src/FlowHub.HostLink/FlowHub.HostLink/Application/HostPrepositioning.cs)
- [ ] **インテグレーテッドのセルとしての窓口**（上位とつなぐとき、1台の装置として通信する）：Contracts の [HostCell.cs](../src/FlowHub.HostLink/FlowHub.HostLink.Contracts/HostCell.cs) → Domain の [HostCellRules.cs](../src/FlowHub.HostLink/FlowHub.HostLink/Domain/HostCellRules.cs) → [Application/HostCellLinkService.cs](../src/FlowHub.HostLink/FlowHub.HostLink/Application/HostCellLinkService.cs)。通信の形は [HostCellEndpoints.cs](../src/FlowHub.Gateway/HostSystem/HostCellEndpoints.cs)。図は [README-cell.md](../src/FlowHub.HostLink/README-cell.md)
- [ ] **消耗品のスタンダード**（入れ物を1つずつの ID で運ぶ）：消耗品の管理の [Contracts/Containers.cs](../src/FlowHub.Consumables/FlowHub.Consumables.Contracts/Containers.cs) → [Domain/ContainerBook.cs](../src/FlowHub.Consumables/FlowHub.Consumables/Domain/ContainerBook.cs) → [Application/ContainerLedger.cs](../src/FlowHub.Consumables/FlowHub.Consumables/Application/ContainerLedger.cs)（入れ物の記録と受け渡し）→ HostLink の [Contracts/HostContainerTransports.cs](../src/FlowHub.HostLink/FlowHub.HostLink.Contracts/HostContainerTransports.cs) → [Domain/HostContainerTransportRules.cs](../src/FlowHub.HostLink/FlowHub.HostLink/Domain/HostContainerTransportRules.cs) → [Application/HostConsumableLinkService.cs](../src/FlowHub.HostLink/FlowHub.HostLink/Application/HostConsumableLinkService.cs)。通信の形は [HostConsumableEndpoints.cs](../src/FlowHub.Gateway/HostSystem/HostConsumableEndpoints.cs)。図は [README-consumables.md](../src/FlowHub.HostLink/README-consumables.md)
- [ ] → [Infrastructure](../src/FlowHub.HostLink/FlowHub.HostLink/Infrastructure/)
  - どのモードを組み込むかは、組み立ての [WorkHostLinkPart](../src/FlowHub.Api/README.md#上位との連携の3つの形workhostlinkpart) が決めます（第7段）。

## 第7段：通知・シミュレーター・API の組み立て
- [ ] **Notifications**
  - Contracts の [Notice.cs](../src/FlowHub.Notifications/FlowHub.Notifications.Contracts/Notice.cs) → [NoticeAudience.cs](../src/FlowHub.Notifications/FlowHub.Notifications.Contracts/NoticeAudience.cs) → [INoticeBoard.cs](../src/FlowHub.Notifications/FlowHub.Notifications.Contracts/INoticeBoard.cs) → [Application/NoticeBoard.cs](../src/FlowHub.Notifications/FlowHub.Notifications/Application/NoticeBoard.cs) → [Infrastructure/DbNoticeRepository.cs](../src/FlowHub.Notifications/FlowHub.Notifications/Infrastructure/DbNoticeRepository.cs)
  - [通知のテスト](../tests/FlowHub.Notifications.Tests/) と一緒に、通知への採番、保持件数、DB からの復元を追います。
- [ ] [Simulator](../src/FlowHub.Simulator/)
- [ ] [Api/Database](../src/FlowHub.Api/Database/) → [Composition/FlowHubSystem.cs](../src/FlowHub.Api/Composition/FlowHubSystem.cs) → [Subscriptions.cs](../src/FlowHub.Api/Subscriptions.cs) → [InitialData](../src/FlowHub.Api/InitialData/) → [Program.cs](../src/FlowHub.Api/Program.cs)
  - ワークの装置とローダーの仮の相手は、組み立ての中の [WorkEquipmentSimulator.cs](../src/FlowHub.Api/Composition/WorkEquipmentSimulator.cs) にあります。
- [ ] [ScreenFeed.cs](../src/FlowHub.Api/Composition/Screens/ScreenFeed.cs) → [ScreenHub.cs](../src/FlowHub.Api/Composition/Screens/ScreenHub.cs)
  - [ScreenFeedTests.cs](../tests/FlowHub.Api.Tests/ScreenFeedTests.cs) と一緒に、運転状態・AGV・メッセージ・マップ・装置とステーション・搬送の一覧の変更が番号付きで配信される流れを追います。
  - 送る形は [Screens](../src/FlowHub.Api/Composition/Screens/) にあります（[EquipmentStatusView.cs](../src/FlowHub.Api/Composition/Screens/EquipmentStatusView.cs)、[TransportsView.cs](../src/FlowHub.Api/Composition/Screens/TransportsView.cs)、[ConsumablesView.cs](../src/FlowHub.Api/Composition/Screens/ConsumablesView.cs) など）。搬送の一覧は、配車の一覧と搬送計画の中身を、組み立てで結び付けています。
- [ ] 画面から呼ぶ HTTP の窓口：[AgvOperationEndpoints.cs](../src/FlowHub.Api/Composition/AgvOperationEndpoints.cs)、[ConsumableEndpoints.cs](../src/FlowHub.Api/Composition/ConsumableEndpoints.cs)、[TransportEndpoints.cs](../src/FlowHub.Api/Composition/TransportEndpoints.cs)
- [ ] [SettingsRevisions.cs](../src/FlowHub.Api/Composition/SettingsRevisions.cs)（設定のタブごとの版。2人が同時に保存したとき、古い版の保存を断る）
  - [SettingsRevisionsTests.cs](../tests/FlowHub.Api.Tests/SettingsRevisionsTests.cs) と一緒に、版を進めるのは保存して変えたときだけ、画面へ送る様子はデータと版をそろえて読む（`ReadConsistent`）、を追います。
- [ ] 統合テスト：[tests/FlowHub.IntegrationTests](../tests/FlowHub.IntegrationTests/)。PostgreSQL で各コンテキストの DB を確かめ、[MigrationsUpToDateTests.cs](../tests/FlowHub.IntegrationTests/MigrationsUpToDateTests.cs) で、モデルとマイグレーションのずれを見つけます。

## 第8段：画面（frontend）

[フロントエンドの README](../frontend/README.md#ソースの構成) でフォルダーの責務と起動方法を確認します。部品のテストと Story は対象ファイルの隣にあります。

- [ ] **テストの土台と共通部品**
  - [vitest.config.ts](../frontend/vitest.config.ts) → [testing/render.tsx](../frontend/src/testing/render.tsx) を見て、テストで画面を描いて操作する方法を確認します。
  - [shared/components](../frontend/src/shared/components/) と [styles/global.css](../frontend/src/styles/global.css) で、画面間で使う部品と Tailwind CSS のテーマを確認します。
- [ ] **業務の型・計算と画面部品**
  - [routing/model.ts](../frontend/src/features/routing/model.ts) → [drawing.ts](../frontend/src/features/routing/drawing.ts) → [MapCanvas.tsx](../frontend/src/features/routing/MapCanvas.tsx) の順に、マップのデータが描画に変わるところを追います。
  - [fleet/controlStatus.ts](../frontend/src/features/fleet/controlStatus.ts) → [AgvCard.tsx](../frontend/src/features/fleet/AgvCard.tsx) を写し、[AgvCard のテスト](../frontend/src/features/fleet/AgvCard.test.tsx) と [Story](../frontend/src/features/fleet/AgvCard.stories.tsx) で、状態ごとの表示と操作を確認します。
- [ ] **API とリアルタイム通信**
  - [agvSnapshots.ts](../frontend/src/features/fleet/api/agvSnapshots.ts) で受信データの変換、[agvCommands.ts](../frontend/src/features/fleet/api/agvCommands.ts) で HTTP による操作の送信を追います。操作の送信の共通部分は [postCommand.ts](../frontend/src/shared/api/postCommand.ts) の `postSessionOperation`、届いた JSON の値の確かめは [wire.ts](../frontend/src/shared/api/wire.ts) です。画面で送って理由を出すところは [useCommand.ts](../frontend/src/shared/utils/useCommand.ts) を見ます。
  - 同じ形で、装置とステーション（[equipmentStatus.ts](../frontend/src/features/tool/api/equipmentStatus.ts)、[consumableCommands.ts](../frontend/src/features/tool/api/consumableCommands.ts)、画面の形にする [inside.ts](../frontend/src/features/tool/inside.ts)）、消耗品の記録（[consumablesSnapshot.ts](../frontend/src/features/tool/api/consumablesSnapshot.ts)）と、搬送の一覧（[transportsSnapshot.ts](../frontend/src/features/dispatch/api/transportsSnapshot.ts)、[transportCommands.ts](../frontend/src/features/dispatch/api/transportCommands.ts)）があります。
  - [versioned.ts](../frontend/src/shared/realtime/versioned.ts) → [signalRLink.ts](../frontend/src/app/realtime/signalRLink.ts) → [useServer.ts](../frontend/src/app/realtime/useServer.ts) を、第7段の `ScreenFeed.cs` と見比べます。[fakeLink.ts](../frontend/src/testing/fakeLink.ts) を使うテストや Storybook から始められます。
  - [revisions.ts](../frontend/src/shared/realtime/revisions.ts) で、設定の保存に今のタブの版を添える形を見ます（ダイアログは開いたときの版、その場の操作は今の版）。第7段の `SettingsRevisions.cs` と対になります。
- [ ] **URL ごとの画面とアプリの組み立て**
  - [pages](../frontend/src/pages/) の [MapPage.tsx](../frontend/src/pages/MapPage.tsx) と [FleetPage.tsx](../frontend/src/pages/FleetPage.tsx) を題材に、業務の部品を画面として組み合わせる方法を学びます。
  - 画面から判断を分ける形は、ワークの入力の判断 [work.ts](../frontend/src/features/work/work.ts) と、それを使う [WorksPage.tsx](../frontend/src/pages/WorksPage.tsx) で見ます。設定のタブの部品は [tool/settings](../frontend/src/features/tool/settings/)（消耗品）と [work/settings](../frontend/src/features/work/settings/)（ワーク）です。
  - [router.ts](../frontend/src/app/router.ts) → [MainLayout.tsx](../frontend/src/app/layouts/MainLayout.tsx) → [App.tsx](../frontend/src/app/App.tsx) → [ScreenContent.tsx](../frontend/src/app/ScreenContent.tsx) → [main.tsx](../frontend/src/main.tsx) の順に、URL と画面、通信、起動処理のつながりを確認します。
  - 最後に [screens.spec.ts](../frontend/e2e/screens.spec.ts) で画面遷移と URL の復元、[connection.spec.ts](../frontend/e2e/connection.spec.ts) でサーバーから画面への反映を確認します。
  - [adversarial.spec.ts](../frontend/e2e/adversarial.spec.ts)（敵対する E2E）で、連打、2つのタブからの同時の保存、応答がないとき、不正な入力、現場からの変な知らせに、画面とサーバーがどう耐えるかを見ます。失敗したら、`frontend/.e2e-logs/api.log`（サーバーのログ）も見ます。


## 進め方のヒント

- **短く一周したいとき** は、BuildingBlocks → Map → Routing → Dispatching の Domain だけで、設計の考え方の大部分をつかめます。
- 1つのコンテキストを写し終えるたびに、[design-checklist.md](design-checklist.md)（設計の観点）を読み直し、「この書き方はどの観点のためか」を確かめます。
