using FlowHub.Consumables.Contracts;
using FlowHub.Consumables.Domain;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Tests;

/// <summary>入れ物の記録（集約。消耗品のスタンダード）の決まり。</summary>
public sealed class ContainerBookTests
{
    private static readonly ContainerId P1 = new("P-1");
    private static readonly ContainerId P2 = new("P-2");
    private static readonly PlateTypeId Blade = new("BLADE");
    private static readonly ContainerPlace St1 = ContainerPlace.Station(new StationSerialNumber("ST0001"));
    private static readonly ContainerPlace Aa1 = ContainerPlace.Device(new DeviceSerialNumber("AA0001"));
    private static readonly TransportId T1 = new(1);
    private static readonly TransportId T2 = new(2);
    private static readonly DateTimeOffset At = new(2026, 12, 16, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void 知らないIDの入れ物をその場所にあるものとして記録し同じIDはもう一度作らない()
    {
        var book = new ContainerBook();

        var made = book.Register(P1, Blade, St1, At);

        Assert.Equal(new ContainerRecord(P1, Blade, new ContainerAt(St1), At), made);
        Assert.Null(book.Register(P1, Blade, Aa1, At.AddMinutes(1)));
        Assert.Equal(made, book.Find(P1));
    }

    [Fact]
    public void 記録はIDの順に並べる()
    {
        var book = new ContainerBook();
        book.Register(P2, Blade, St1, At);
        book.Register(P1, Blade, St1, At);

        Assert.Equal([P1, P2], book.Records.Select(r => r.Id));
    }

    [Fact]
    public void 積む許可は入れ物が相手の場所にあるときだけ降ろす許可はこの搬送のAGVの中にあるときだけ出せる()
    {
        var book = new ContainerBook();
        book.Register(P1, Blade, St1, At);

        Assert.Null(book.CheckTransfer(P1, T1, TransferSide.Load, St1));
        Assert.Equal(ContainerTransferRefusal.ContainerNotThere, book.CheckTransfer(P1, T1, TransferSide.Load, Aa1));
        Assert.Equal(ContainerTransferRefusal.ContainerNotThere, book.CheckTransfer(P1, T1, TransferSide.Unload, Aa1));
        Assert.Equal(ContainerTransferRefusal.ContainerNotFound, book.CheckTransfer(P2, T1, TransferSide.Load, St1));

        book.Move(P1, new ContainerInAgv(T1));
        Assert.Null(book.CheckTransfer(P1, T1, TransferSide.Unload, Aa1));
        Assert.Equal(ContainerTransferRefusal.ContainerNotThere, book.CheckTransfer(P1, T2, TransferSide.Unload, Aa1));

        book.Move(P1, new ContainerLost(ContainerLostReason.IdMismatch));
        Assert.Equal(ContainerTransferRefusal.ContainerNotThere, book.CheckTransfer(P1, T1, TransferSide.Load, St1));
    }

    [Fact]
    public void 約束どおりの完了なら積んだらAGVの中に降ろしたら相手の場所にし違えば約束した入れ物を所在不明にする()
    {
        Assert.Equal(
            new ContainerTransferOutcome.Moved(P1, new ContainerInAgv(T1)),
            ContainerBook.Decide(new PendingContainerTransfer(T1, TransferSide.Load, P1, St1), P1));
        Assert.Equal(
            new ContainerTransferOutcome.Moved(P1, new ContainerAt(Aa1)),
            ContainerBook.Decide(new PendingContainerTransfer(T1, TransferSide.Unload, P1, Aa1), P1));
        Assert.Equal(
            new ContainerTransferOutcome.Mismatched(P1, P2),
            ContainerBook.Decide(new PendingContainerTransfer(T1, TransferSide.Load, P1, St1), P2));
    }

    [Fact]
    public void 許可を覚えて完了したら完了の覚えに移し取りやめたら待っていた受け渡しを外す()
    {
        var book = new ContainerBook();
        var load = new PendingContainerTransfer(T1, TransferSide.Load, P1, St1);
        book.Grant(load);

        Assert.True(book.IsGranted(T1, TransferSide.Load));
        Assert.Equal(load, book.PendingOf(T1, TransferSide.Load));
        Assert.Null(book.PendingOf(T1, TransferSide.Unload));

        book.Complete(load);
        Assert.False(book.IsGranted(T1, TransferSide.Load));
        Assert.True(book.IsCompleted(T1, TransferSide.Load));
        Assert.False(book.IsCompleted(T1, TransferSide.Unload));

        var unload = new PendingContainerTransfer(T1, TransferSide.Unload, P1, Aa1);
        book.Grant(unload);
        Assert.Equal([unload], book.Abandon(T1));
        Assert.Empty(book.Abandon(T1));
    }

    [Fact]
    public void 戻すときAGVの中にあった入れ物は所在不明にする()
    {
        var book = new ContainerBook();
        var inAgv = new ContainerRecord(P1, Blade, new ContainerInAgv(T1), At);
        var atStation = new ContainerRecord(P2, Blade, new ContainerAt(St1), At);

        var lost = book.Restore([inAgv, atStation]);

        var after = inAgv with { Location = new ContainerLost(ContainerLostReason.Restarted) };
        Assert.Equal([(inAgv, after)], lost);
        Assert.Equal([after, atStation], book.Records);
    }

    [Fact]
    public void 外すと記録から消え知らない入れ物はnullを返す()
    {
        var book = new ContainerBook();
        var made = book.Register(P1, Blade, St1, At);

        Assert.Equal(made, book.Remove(P1));
        Assert.Null(book.Remove(P1));
        Assert.Null(book.Find(P1));
    }

    [Fact]
    public void 入れ物の参照はcontainerを頭に付けて書き読めないものはfalse()
    {
        Assert.Equal("container:P-1", P1.CargoRef);
        Assert.True(ContainerId.TryParseCargoRef("container:P-1", out var parsed));
        Assert.Equal(P1, parsed);
        Assert.False(ContainerId.TryParseCargoRef("work:1", out _));
        Assert.False(ContainerId.TryParseCargoRef("container: ", out _));
        Assert.True(ContainerPlace.TryFromEndpoint("station:ST0001", out var station));
        Assert.Equal(St1, station);
        Assert.True(ContainerPlace.TryFromEndpoint(Aa1.Endpoint, out var device));
        Assert.Equal(Aa1, device);
        Assert.False(ContainerPlace.TryFromEndpoint("loader:LD0001", out _));
    }
}
