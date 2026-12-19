using FlowHub.Equipment.Contracts;
using FlowHub.HostLink.Application;
using FlowHub.HostLink.Contracts;
using FlowHub.HostLink.Domain;
using FlowHub.HostLink.Infrastructure;
using FlowHub.Works.Contracts;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace FlowHub.HostLink.Tests;

/// <summary>
/// ワークの搬送のモードを変えて再起動したとき、前のモードの知らせの覚えを捨てるテスト（docs/domain/host-link.md「モードを変えたとき」）。
/// メモリ上の SQLite を使う（同じ接続を開いている間だけ中身が残る）。
/// </summary>
public sealed class WorkModeChangeDatabaseTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 19, 9, 0, 0, TimeSpan.Zero);
    private static readonly WorkModeMark Connected = WorkModeMark.Of(HostLinkMode.Connected, integratedLinked: false);
    private static readonly WorkModeMark Standard = WorkModeMark.Of(HostLinkMode.Standard, integratedLinked: false);
    private static readonly WorkModeMark Integrated = WorkModeMark.Of(HostLinkMode.Integrated, integratedLinked: false);
    private static readonly WorkModeMark IntegratedLinked = WorkModeMark.Of(HostLinkMode.Integrated, integratedLinked: true);

    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly DbContextOptions<HostLinkDbContext> _options;

    public WorkModeChangeDatabaseTests()
    {
        _connection.Open();
        _options = new DbContextOptionsBuilder<HostLinkDbContext>().UseSqlite(_connection).Options;
    }

    public void Dispose() => _connection.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>ワークの管理が捨てた数（「受け入れできる」の知らせ）の代わり。呼ばれた回数も数える。</summary>
    private sealed class OtherSignals(int count)
    {
        public int Calls { get; private set; }

        public Task<int> ForgetAsync(CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(count);
        }
    }

    private Task<WorkModeChange> SettleAsync(WorkModeMark current, OtherSignals? other = null) =>
        HostLinkDatabase.SettleWorkModeAsync(
            builder => builder.UseSqlite(_connection),
            (context, cancellationToken) => context.Database.EnsureCreatedAsync(cancellationToken),
            current,
            (other ?? new OtherSignals(0)).ForgetAsync,
            Token);

    private DbHostEquipmentRepository Equipment() => new(() => new HostLinkDbContext(_options));

    private DbHostDesignationRepository Designations() => new(() => new HostLinkDbContext(_options));

    private static HostDesignation Designation(string command, HostDesignationStatus status) =>
        new(
            new HostDesignationRequest(new HostCommandId(command), new WorkId("W-" + command), new RecipeId("R1"), new WorkSizeId("12インチ"), WorkPriority.None),
            status == HostDesignationStatus.AwaitingEntry ? HostDesignationState.AwaitingEntry : HostDesignationState.Designated,
            status,
            Now);

    /// <summary>装置1台（加工が終わったワーク2個）とローダー1台の知らせの覚えと、入庫を待っている指定1つ・当てた指定1つを残す。</summary>
    private async Task RememberAsync()
    {
        await Equipment().SaveAsync(new HostHeardEquipment(WorkAcceptor.Device(new DeviceSerialNumber("FR0001")), HostHeardSignals.Both, HostAcceptance.OpenSince(Now), [new WorkId("W-1"), new WorkId("W-2")]), Token);
        await Equipment().SaveAsync(new HostHeardEquipment(WorkAcceptor.Loader(new LoaderSerialNumber("LD0001")), HostHeardSignals.AcceptanceOnly, HostAcceptance.OpenSince(Now), []), Token);
        await Designations().SaveAsync(Designation("C-1", HostDesignationStatus.AwaitingEntry), Token);
        await Designations().SaveAsync(Designation("C-2", HostDesignationStatus.Applied), Token);
    }

    [Fact]
    public async Task 同じモードのまま再起動したら何も捨てない()
    {
        await SettleAsync(Connected);
        await RememberAsync();
        var other = new OtherSignals(3);

        Assert.Equal(new WorkModeChange.Same(), await SettleAsync(Connected, other));

        Assert.Equal(0, other.Calls);
        Assert.Equal(2, (await Equipment().LoadAsync(Token)).Count);
        Assert.Equal(2, (await Designations().LoadAsync(Token)).Count);
    }

    [Fact]
    public async Task モードを変えたら知らせの覚えとまだ当てていない指定を捨て捨てた数と前のモードを返す()
    {
        await SettleAsync(Connected);
        await RememberAsync();
        var other = new OtherSignals(3);

        var change = await SettleAsync(Standard, other);

        // 知らせの覚え：装置とローダー（2）、加工が終わったワーク（2）、ワークの管理の「受け入れできる」（3）
        Assert.Equal(new WorkModeChange.Changed(Connected, ForgottenSignals: 7, ForgottenDesignations: 1), change);
        Assert.Equal(1, other.Calls);
        Assert.Empty(await Equipment().LoadAsync(Token));
        var designation = Assert.Single(await Designations().LoadAsync(Token)); // 当てた指定は、受けた頼みの記録として残す
        Assert.Equal(HostDesignationStatus.Applied, designation.Status);

        Assert.Equal(new WorkModeChange.Same(), await SettleAsync(Standard)); // 印を書き換えたので、次は同じモード
    }

    [Fact]
    public async Task あいだに別のモードをはさんで戻したときも捨てる()
    {
        await SettleAsync(Connected);
        await SettleAsync(Standard);
        await RememberAsync();

        var change = await SettleAsync(Connected);

        Assert.Equal(new WorkModeChange.Changed(Standard, ForgottenSignals: 4, ForgottenDesignations: 1), change);
        Assert.Empty(await Equipment().LoadAsync(Token));
    }

    [Fact]
    public async Task インテグレーテッドで上位とつなぐかを変えたときも捨てる()
    {
        await SettleAsync(IntegratedLinked);
        await RememberAsync();

        var change = await SettleAsync(Integrated);

        Assert.Equal(new WorkModeChange.Changed(IntegratedLinked, ForgottenSignals: 4, ForgottenDesignations: 1), change);
    }

    [Fact]
    public async Task 前のモードの印がなければ残っている覚えを捨てて印を残す()
    {
        await using (var context = new HostLinkDbContext(_options))
        {
            await context.Database.EnsureCreatedAsync(Token);
        }

        await RememberAsync();
        var other = new OtherSignals(1);

        Assert.Equal(new WorkModeChange.Unrecorded(ForgottenSignals: 5, ForgottenDesignations: 1), await SettleAsync(Integrated, other));
        Assert.Equal(new WorkModeChange.Same(), await SettleAsync(Integrated));
    }

    [Fact]
    public async Task 初めて起動したときは捨てるものがなく印だけを残す()
    {
        Assert.Equal(new WorkModeChange.Unrecorded(ForgottenSignals: 0, ForgottenDesignations: 0), await SettleAsync(Standard));
        Assert.Equal(new WorkModeChange.Same(), await SettleAsync(Standard));
    }

    [Fact]
    public void モードの印はモードとインテグレーテッドで上位とつなぐかを持ちスタンダードとコネクテッドではつなぐかを見ない()
    {
        Assert.Equal(HostLinkMode.Integrated, IntegratedLinked.Work);
        Assert.True(IntegratedLinked.IntegratedLinked);
        Assert.NotEqual(Integrated, IntegratedLinked);
        Assert.Equal(Standard, WorkModeMark.Of(HostLinkMode.Standard, integratedLinked: true));
        Assert.False(WorkModeMark.Of(HostLinkMode.Connected, integratedLinked: true).IntegratedLinked);
    }
}
