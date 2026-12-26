using System.Reflection;
using FlowHub.Api.Redundancy;
using FlowHub.Consumables.Infrastructure;
using FlowHub.Dispatching.Infrastructure;
using FlowHub.Equipment.Infrastructure;
using FlowHub.HostLink.Infrastructure;
using FlowHub.Identity.Infrastructure;
using FlowHub.Map.Infrastructure;
using FlowHub.Notifications.Infrastructure;
using FlowHub.Traffic.Infrastructure;
using FlowHub.Works.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace FlowHub.IntegrationTests;

/// <summary>
/// コンテキストごとに、今のモデルと PostgreSQL のマイグレーションがずれていないかを確かめる（ずれていたら、最初の1本を作り直す。
/// docs/architecture.md「ルール」）。DbContext は、マイグレーションを作るときと同じ設計時のファクトリーで作る（DB にはつながない）。
/// </summary>
public class MigrationsUpToDateTests
{
    /// <summary>DB を持つコンテキスト（DB を開く入り口の型で、コンテキストのアセンブリを指す）。</summary>
    public static TheoryData<string> Contexts => new(ContextAssemblies.Keys);

    private static readonly Dictionary<string, Assembly> ContextAssemblies = new()
    {
        ["Map"] = typeof(MapDatabase).Assembly,
        ["Identity"] = typeof(IdentityDatabase).Assembly,
        ["Notifications"] = typeof(NotificationsDatabase).Assembly,
        ["Traffic"] = typeof(TrafficDatabase).Assembly,
        ["Dispatching"] = typeof(DispatchingDatabase).Assembly,
        ["Equipment"] = typeof(EquipmentDatabase).Assembly,
        ["Consumables"] = typeof(ConsumablesDatabase).Assembly,
        ["Works"] = typeof(WorksDatabase).Assembly,
        ["HostLink"] = typeof(HostLinkDatabase).Assembly,
        ["Api"] = typeof(PrimaryServerDbContext).Assembly,
    };

    [Theory]
    [MemberData(nameof(Contexts))]
    public void モデルとマイグレーションがずれていない(string contextName)
    {
        using var context = CreateDesignTimeContext(ContextAssemblies[contextName]);

        Assert.NotEmpty(context.Database.GetMigrations());
        Assert.False(
            context.Database.HasPendingModelChanges(),
            $"{contextName} のモデルが、マイグレーションとずれています。本番に入れる前なら最初の1本を作り直し（docs/architecture.md「ルール」）、入れたあとなら新しい1本を足してください（docs/update.md）。");
    }

    /// <summary>アセンブリの中の、ただ1つの設計時のファクトリー（internal）で DbContext を作る。</summary>
    private static DbContext CreateDesignTimeContext(Assembly assembly)
    {
        var factory = Assert.Single(assembly.GetTypes(), type => !type.IsAbstract && type.GetInterfaces().Any(IsDesignTimeFactory));
        var create = factory.GetInterfaces().Single(IsDesignTimeFactory).GetMethod(nameof(IDesignTimeDbContextFactory<DbContext>.CreateDbContext))!;
        var instance = Activator.CreateInstance(factory, nonPublic: true);
        return (DbContext)create.Invoke(instance, [Array.Empty<string>()])!;
    }

    private static bool IsDesignTimeFactory(Type type) =>
        type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IDesignTimeDbContextFactory<>);
}
