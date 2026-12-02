using System.Reflection;
using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Traffic;
using FlowHub.Traffic.Contracts;
using FlowHub.Traffic.Application;

namespace FlowHub.ArchitectureTests;

/// <summary>
/// 層の間の依存の向きと、イベントのルール（CLAUDE.md「ルール」「コンテキストの間のやり取り」）を守らせるテスト。
/// </summary>
public class LayerAndEventRulesTests
{
    private enum Layer
    {
        None,
        Domain,
        Application,
        Infrastructure,
    }

    public static TheoryData<string> Contexts => new(ContextRules.ContextAssemblies.Select(a => a.GetName().Name!));

    private static Type[] TypesOf(string context) => Assembly.Load(context).GetTypes();

    private static IEnumerable<Type> AllContextTypes => ContextRules.ContextAssemblies.SelectMany(a => a.GetTypes());

    /// <summary>名前空間から層を決める（FlowHub.コンテキスト.層...）。</summary>
    private static Layer LayerOf(Type type)
    {
        var segments = (type.Namespace ?? string.Empty).Split('.');
        return segments is ["FlowHub", _, var layer, ..] && Enum.TryParse<Layer>(layer, out var parsed) ? parsed : Layer.None;
    }

    private static bool IsFlowHub(Type type) => type.Assembly.GetName().Name?.StartsWith("FlowHub.", StringComparison.Ordinal) == true;

    /// <summary>使ってはいけない層の型を使っている箇所（「使う側 → 使われる側」）。</summary>
    private static string[] Violations(string context, Layer user, params Layer[] forbidden) =>
        TypesOf(context)
            .Where(type => LayerOf(type) == user)
            .SelectMany(type => TypeReferences.UsedTypes(type)
                .Where(used => IsFlowHub(used) && forbidden.Contains(LayerOf(used)))
                .Select(used => $"{type.FullName} → {used.FullName}"))
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToArray();

    private static Type? SubscribedEvent(Type type) =>
        type.GetInterfaces()
            .FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEventSubscriber<>))
            ?.GetGenericArguments()[0];

    // ---- 道具の確かめ ----

    [Fact]
    public void メソッドの中身でだけ使っている型も拾う()
    {
        // TrafficService は、AGV の走行（Domain の AgvTravel）を、メソッドの中身で作って使っている
        var travel = Type.GetType("FlowHub.Traffic.Domain.AgvTravel, FlowHub.Traffic", throwOnError: true)!;

        Assert.Contains(travel, TypeReferences.UsedTypes(typeof(TrafficService)));
    }

    [Fact]
    public void 公開しているイベントを拾う()
    {
        Assert.Contains(typeof(AgvArrived), PublishedEvents());
    }

    // ---- 層の間の依存 ----

    [Theory]
    [MemberData(nameof(Contexts))]
    public void Domainの層はApplicationとInfrastructureの層を使わない(string context)
    {
        Assert.Empty(Violations(context, Layer.Domain, Layer.Application, Layer.Infrastructure));
    }

    [Theory]
    [MemberData(nameof(Contexts))]
    public void Applicationの層はInfrastructureの層を使わない(string context)
    {
        Assert.Empty(Violations(context, Layer.Application, Layer.Infrastructure));
    }

    /// <summary>
    /// Infrastructure の層が外に見せるのは、DB を開く入り口（静的クラス「…Database」）だけにする。
    /// 組み立てが Infrastructure の具体的な型に依存しないようにするため（EF Core が作るマイグレーションは除く）。
    /// </summary>
    [Theory]
    [MemberData(nameof(Contexts))]
    public void Infrastructureの層が公開するのはDBを開く入り口だけ(string context)
    {
        var exposed = TypesOf(context)
            .Where(type => type.IsVisible && LayerOf(type) == Layer.Infrastructure)
            .Where(type => type.Namespace?.EndsWith(".Migrations", StringComparison.Ordinal) != true)
            .Where(type => !(type.IsAbstract && type.IsSealed && type.Name.EndsWith("Database", StringComparison.Ordinal)))
            .Select(type => type.FullName)
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Empty(exposed);
    }

    /// <summary>コンテキストを使う側（組み立てと、外の相手とのつなぎ）のアセンブリ。</summary>
    public static TheoryData<string> Users =>
        new(ContextRules.Projects.Where(p => p.Role is ProjectRole.Host or ProjectRole.Adapter).Select(p => p.Name));

    /// <summary>そのアセンブリが使っている、コンテキストの Infrastructure の層の型。</summary>
    private static Type[] InfrastructureUsedBy(string user) =>
        [.. Assembly.Load(user).GetTypes()
            .SelectMany(TypeReferences.UsedTypes)
            .Where(used => IsFlowHub(used) && used.Assembly.GetName().Name != user && LayerOf(used) == Layer.Infrastructure)
            .Distinct()];

    [Fact]
    public void 組み立てが使っているDBを開く入り口を拾う()
    {
        Assert.Contains(InfrastructureUsedBy("FlowHub.Api"), type => type.Name == "MapDatabase");
    }

    /// <summary>
    /// 組み立てと外の相手とのつなぎは、コンテキストの Infrastructure の型のうち、DB を開く入り口（静的クラス「…Database」）だけを使う
    /// （公開されているマイグレーションの型なども使わない）。
    /// </summary>
    [Theory]
    [MemberData(nameof(Users))]
    public void 使う側はInfrastructureの層のうちDBを開く入り口だけを使う(string user)
    {
        var used = InfrastructureUsedBy(user)
            .Where(type => !(type.IsAbstract && type.IsSealed && type.Name.EndsWith("Database", StringComparison.Ordinal)))
            .Select(type => type.FullName)
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Empty(used);
    }

    /// <summary>
    /// ほかのコンテキストに見せる型（インターフェース、record、enum、struct）は Contracts に置き、
    /// 直下（FlowHub.コンテキスト）には、入り口（DB を使わない窓口を作るクラス、計算を始めるクラスなど）だけを置く。
    /// </summary>
    [Theory]
    [MemberData(nameof(Contexts))]
    public void ほかのコンテキストに見せる型はContractsに置く(string context)
    {
        var misplaced = TypesOf(context)
            .Where(type => type.IsVisible && type.Namespace == context)
            .Where(type => type.IsInterface || type.IsEnum || type.IsValueType || type.GetMethod("<Clone>$") is not null)
            .Select(type => type.FullName)
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Empty(misplaced);
    }

    /// <summary>
    /// ほかのコンテキストに見せる値の型は、struct にしない（struct は default で作ると、検証を通らずにできてしまうため）。
    /// enum は除く。
    /// </summary>
    [Theory]
    [MemberData(nameof(Contexts))]
    public void ほかのコンテキストに見せる値の型はstructにしない(string context)
    {
        var structs = TypesOf(context)
            .Where(type => type.IsVisible && type.IsValueType && !type.IsEnum)
            .Select(type => type.FullName)
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Empty(structs);
    }

    /// <summary>ほかのコンテキストに見せる型の、null になりうる項目（プロパティ、フィールド、メソッドの引数と戻り値）。</summary>
    private static string[] NullableMembers(string context)
    {
        var nullability = new NullabilityInfoContext();
        bool Nullable(NullabilityInfo info) => info.ReadState == NullabilityState.Nullable || info.WriteState == NullabilityState.Nullable;
        var found = new List<string>();
        foreach (var type in TypesOf(context).Where(type => type.IsVisible && LayerOf(type) == Layer.None && type.Namespace?.EndsWith(".Contracts", StringComparison.Ordinal) == true))
        {
            const BindingFlags members = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
            foreach (var property in type.GetProperties(members).Where(p => p.Name != "EqualityContract"))
            {
                if (Nullable(nullability.Create(property))) found.Add($"{type.FullName}.{property.Name}");
            }

            foreach (var field in type.GetFields(members))
            {
                if (Nullable(nullability.Create(field))) found.Add($"{type.FullName}.{field.Name}");
            }

            foreach (var method in type.GetMethods(members).Where(m => !m.IsSpecialName && m.Name is not ("Equals" or "<Clone>$" or "PrintMembers" or "CompareTo")).Cast<MethodBase>().Concat(type.GetConstructors()))
            {
                if (method is MethodInfo info && Nullable(nullability.Create(info.ReturnParameter))) found.Add($"{type.FullName}.{method.Name}() の戻り値");
                foreach (var parameter in method.GetParameters().Where(p => !p.IsOut && Nullable(nullability.Create(p))))
                {
                    found.Add($"{type.FullName}.{method.Name}({parameter.Name})");
                }
            }
        }

        return [.. found.Distinct().Order(StringComparer.Ordinal)];
    }

    /// <summary>
    /// まだ null で意味を表している項目（backlog #30 で直している途中）。直したら、ここから消す。新しく足さない。
    /// </summary>
    private static readonly HashSet<string> StillNullable =
    [
        "FlowHub.Consumables.Contracts.AtTransferUnit..ctor(PlannedSlot)",
        "FlowHub.Consumables.Contracts.AtTransferUnit.PlannedSlot",
        "FlowHub.Consumables.Contracts.CarriedConsumable..ctor(ReservedFor)",
        "FlowHub.Consumables.Contracts.CarriedConsumable..ctor(Variety)",
        "FlowHub.Consumables.Contracts.CarriedConsumable.ReservedFor",
        "FlowHub.Consumables.Contracts.CarriedConsumable.Variety",
        "FlowHub.Consumables.Contracts.ConsumableRecord..ctor(DesignatedFor)",
        "FlowHub.Consumables.Contracts.ConsumableRecord..ctor(ProcessType)",
        "FlowHub.Consumables.Contracts.ConsumableRecord..ctor(Variety)",
        "FlowHub.Consumables.Contracts.ConsumableRecord.DesignatedFor",
        "FlowHub.Consumables.Contracts.ConsumableRecord.ProcessType",
        "FlowHub.Consumables.Contracts.ConsumableRecord.Variety",
        "FlowHub.Consumables.Contracts.DeviceRecovery..ctor(Variety)",
        "FlowHub.Consumables.Contracts.DeviceRecovery.Variety",
        "FlowHub.Consumables.Contracts.HeldConsumable..ctor(Variety)",
        "FlowHub.Consumables.Contracts.HeldConsumable.Variety",
        "FlowHub.Consumables.Contracts.InProcessing..ctor(HomeSlot)",
        "FlowHub.Consumables.Contracts.InProcessing.HomeSlot",
        "FlowHub.Consumables.Contracts.StationItem..ctor(Variety)",
        "FlowHub.Consumables.Contracts.StationItem.Variety",
        "FlowHub.Consumables.Contracts.UnknownLocation..ctor(Device)",
        "FlowHub.Consumables.Contracts.UnknownLocation..ctor(Slot)",
        "FlowHub.Consumables.Contracts.UnknownLocation.Device",
        "FlowHub.Consumables.Contracts.UnknownLocation.Slot",
        "FlowHub.Dispatching.Contracts.IDispatchingRegistry.AddAgvTypeAsync(goChargeBelowPercent)",
        "FlowHub.Dispatching.Contracts.IDispatchingRegistry.AddAgvTypeAsync(resumeAtPercent)",
        "FlowHub.Identity.Contracts.IUserLogins.SaveRoleAsync(minutes)",
        "FlowHub.Identity.Contracts.IUserLogins.SaveRoleAsync(name)",
        "FlowHub.Identity.Contracts.IUserLogins.SaveRoleAsync(permissions)",
        "FlowHub.Identity.Contracts.IUserLogins.SaveRoleAsync(roleId)",
        "FlowHub.Identity.Contracts.UserDetails..ctor(LastLogin)",
        "FlowHub.Identity.Contracts.UserDetails..ctor(LockedUntil)",
        "FlowHub.Identity.Contracts.UserDetails..ctor(LockToken)",
        "FlowHub.Identity.Contracts.UserDetails.LastLogin",
        "FlowHub.Identity.Contracts.UserDetails.LockedUntil",
        "FlowHub.Identity.Contracts.UserDetails.LockToken",
        "FlowHub.Map.Contracts.DraftPanel..ctor(CarrierLoweringHeading)",
        "FlowHub.Map.Contracts.DraftPanel..ctor(Outline)",
        "FlowHub.Map.Contracts.DraftPanel.CarrierLoweringHeading",
        "FlowHub.Map.Contracts.DraftPanel.Outline",
        "FlowHub.Map.Contracts.IMapEditor.SetManualCarrierHeight(heightMm)",
        "FlowHub.Map.Contracts.IMapStore.CarrierHeightOf() の戻り値",
        "FlowHub.Map.Contracts.IMapStore.CarrierHeightSettingOf() の戻り値",
        "FlowHub.Map.Contracts.IMapStore.Current",
        "FlowHub.Map.Contracts.MapDraftState..ctor(Saved)",
        "FlowHub.Map.Contracts.MapDraftState.Saved",
        "FlowHub.Map.Contracts.MapSnapshot.Create(drawing)",
        "FlowHub.Map.Contracts.MapSnapshot.Create(options)",
        "FlowHub.Map.Contracts.MapSnapshot.Drawing",
        "FlowHub.Map.Contracts.MapSnapshotResult..ctor(Snapshot)",
        "FlowHub.Map.Contracts.MapSnapshotResult.Snapshot",
        "FlowHub.Map.Contracts.Panel.CarrierLoweringHeading",
        "FlowHub.Map.Contracts.PanelPlacement..ctor(Outline)",
        "FlowHub.Map.Contracts.PanelPlacement.Outline",
        "FlowHub.Notifications.Contracts.INoticeBoard.PostAsync(requiredPermission)",
        "FlowHub.Notifications.Contracts.Notice.RequiredPermission",
        "FlowHub.PathPlanning.Contracts.AgentGoal..ctor(Heading)",
        "FlowHub.PathPlanning.Contracts.AgentGoal.Heading",
        "FlowHub.PathPlanning.Contracts.PlanningAgent..ctor(Goal)",
        "FlowHub.PathPlanning.Contracts.PlanningAgent.Due",
        "FlowHub.PathPlanning.Contracts.PlanningAgent.Goal",
        "FlowHub.Routing.Contracts.RouteRequest..ctor(GoalHeading)",
        "FlowHub.Routing.Contracts.RouteRequest.GoalHeading",
        "FlowHub.ToolPlanning.Contracts.CargoCount..ctor(Variety)",
        "FlowHub.ToolPlanning.Contracts.CargoCount.Variety",
        "FlowHub.Traffic.Contracts.AgvLowerCarrierCommand..ctor(HeightMm)",
        "FlowHub.Traffic.Contracts.AgvLowerCarrierCommand.HeightMm",
        "FlowHub.Traffic.Contracts.AgvView..ctor(Position)",
        "FlowHub.Traffic.Contracts.AgvView.BatteryPercent",
        "FlowHub.Traffic.Contracts.AgvView.Position",
        "FlowHub.Traffic.Contracts.AgvView.StopsAt",
        "FlowHub.Traffic.Contracts.ITrafficService.ChangeControlStatusAsync(checkPermission)",
        "FlowHub.Traffic.Contracts.ITrafficService.ChangeControlStatusAsync(position)",
        "FlowHub.Traffic.Contracts.ITrafficService.EstimateMoveCost() の戻り値",
        "FlowHub.Traffic.Contracts.ITrafficService.MoveAgvAsync(neededBy)",
        "FlowHub.Traffic.Contracts.TrafficAgvRegistration..ctor(TypeId)",
        "FlowHub.Traffic.Contracts.TrafficAgvRegistration.TypeId",
    ];

    /// <summary>業務の意味（「なし」「わからない」など）を null で表さない（ほかのコンテキストに見せる型では、null になりうる項目を置かない）。</summary>
    [Theory]
    [MemberData(nameof(Contexts))]
    public void ほかのコンテキストに見せる型はnullで意味を表さない(string context)
    {
        var nullable = NullableMembers(context);
        var added = nullable.Where(member => !StillNullable.Contains(member)).ToArray();
        var fixedButListed = StillNullable.Where(member => member.StartsWith(context + ".", StringComparison.Ordinal) && !nullable.Contains(member)).ToArray();

        Assert.True(added.Length == 0, "新しく null で意味を表している：" + Environment.NewLine + string.Join(Environment.NewLine, added));
        Assert.True(fixedButListed.Length == 0, "直したので、StillNullable から消す：" + Environment.NewLine + string.Join(Environment.NewLine, fixedButListed));
    }

    // ---- イベント ----

    [Fact]
    public void 購読してよいのは依存してよい相手のイベントだけ()
    {
        var violations = AllContextTypes
            .Where(type => !type.IsAbstract && SubscribedEvent(type) is not null)
            .Select(type => (Subscriber: type, Event: SubscribedEvent(type)!))
            .Where(pair => !ContextRules.AllowedReferences[pair.Subscriber.Assembly.GetName().Name!].Contains(pair.Event.Assembly.GetName().Name))
            .Select(pair => $"{pair.Subscriber.FullName} → {pair.Event.FullName}")
            .ToArray();

        Assert.Empty(violations);
    }

    [Fact]
    public void イベントを公開できるのはApplicationの層だけ()
    {
        var violations = AllContextTypes
            .SelectMany(type => TypeReferences.CalledMethods(type)
                .Where(call => call.Called.DeclaringType == typeof(IEventPublisher) && LayerOf(type) != Layer.Application)
                .Select(call => $"{type.FullName}.{call.Caller.Name}"))
            .Distinct()
            .ToArray();

        Assert.Empty(violations);
    }

    [Fact]
    public void 公開されているのに誰も購読していないイベントがない()
    {
        // 組み立て（FlowHub.Api）の購読者も数える（画面やログに知らせるイベントは、組み立てが購読する）
        var subscribed = AllContextTypes
            .Concat(Assembly.Load("FlowHub.Api").GetTypes())
            .Select(SubscribedEvent)
            .OfType<Type>()
            .ToHashSet();

        var unsubscribed = PublishedEvents()
            .Where(published => !subscribed.Contains(published))
            .Select(published => published.FullName)
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Empty(unsubscribed);
    }

    /// <summary>コンテキストのコードが作っている（公開している）イベント。</summary>
    private static HashSet<Type> PublishedEvents() =>
        AllContextTypes
            .SelectMany(type => TypeReferences.CalledMethods(type))
            .Select(call => call.Called)
            .OfType<ConstructorInfo>()
            .Select(constructor => constructor.DeclaringType!)
            .Where(type => typeof(IIntegrationEvent).IsAssignableFrom(type))
            .ToHashSet();
}
