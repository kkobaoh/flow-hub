using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.HostLink.Application;
using FlowHub.HostLink.Contracts;
using FlowHub.HostLink.Domain;
using FlowHub.Traffic.Contracts;
using FlowHub.Works.Contracts;
using Microsoft.EntityFrameworkCore;

namespace FlowHub.HostLink.Infrastructure;

/// <summary>DB の列の形と、値の型の変換（どの表でも同じもの）。</summary>
internal static class HostLinkColumns
{
    private const string Device = "device";
    private const string Loader = "loader";

    /// <summary>DB に残した enum の名前を読む。</summary>
    /// <exception cref="InvalidOperationException">決めていない名前のとき。</exception>
    public static TEnum ParseEnum<TEnum>(string? name)
        where TEnum : struct, Enum =>
        Enum.TryParse<TEnum>(name, out var value) && Enum.IsDefined(value) ? value : throw new InvalidOperationException($"DB に、知らない値があります（{typeof(TEnum).Name}：{name}）。");

    /// <summary>優先度の列（順位。順位なしなら null）。</summary>
    public static int? RankOf(WorkPriority priority) => priority switch
    {
        RankedPriority { Order: var rank } => rank,
        UnrankedPriority => null,
        _ => throw new ArgumentOutOfRangeException(nameof(priority), priority, "知らない優先度です。"),
    };

    /// <summary>必要時刻の列（UTC。省いてあれば null）。</summary>
    public static DateTimeOffset? UtcOf(HostNeededBy neededBy) => neededBy switch
    {
        NeededByGiven { Time: var at } => at.ToUniversalTime(),
        NeededByNotGiven => null,
        _ => throw new ArgumentOutOfRangeException(nameof(neededBy), neededBy, "知らない必要時刻です。"),
    };

    /// <summary>装置かローダーを、DB に残す形（種類とシリアルナンバー）にする。</summary>
    public static (string Kind, string Serial) PlaceText(WorkAcceptor place) => place switch
    {
        DeviceAcceptor { SerialNumber: var device } => (Device, device.Value),
        LoaderAcceptor { SerialNumber: var loader } => (Loader, loader.Value),
        _ => throw new ArgumentOutOfRangeException(nameof(place), place, "知らない、受け入れる相手です。"),
    };

    /// <summary>DB に残した種類とシリアルナンバーを、装置かローダーに戻す。</summary>
    public static WorkAcceptor Place(string kind, string serial) => kind switch
    {
        Device => WorkAcceptor.Device(new DeviceSerialNumber(serial)),
        Loader => WorkAcceptor.Loader(new LoaderSerialNumber(serial)),
        _ => throw new InvalidOperationException($"DB に、知らない種類の相手があります（{kind}）。"),
    };
}
