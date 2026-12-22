using System.Threading.Channels;
using FlowHub.Traffic.Contracts;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.Gateway.Tests;

/// <summary>
/// 交通整理の入り口の偽物。返す結果をテストで決められ、窓口が呼んだことを覚えておく（窓口だけの分岐を、交通整理の本体なしで試すため）。
/// </summary>
internal sealed class FakeAgvLink : IAgvLink
{
    private readonly Lock _lock = new();
    private readonly List<AgvOutgoingCommand> _commands = [];
    private readonly List<AgvSerialNumber> _contacts = [];
    private readonly List<AgvSerialNumber> _positionsAsked = [];
    private readonly List<(AgvSerialNumber Agv, long LastReceived)> _taken = [];
    private readonly List<(AgvSerialNumber Agv, AgvReport Report)> _reports = [];
    private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>GET してきた AGV の扱い（既定は、動かす AGV）。</summary>
    public AgvLinkContact Contact { get; set; } = AgvLinkContact.Registered;

    /// <summary>通知を送ってきた AGV の扱い（既定は、動かす AGV）。</summary>
    public AgvLinkSender SenderKind { get; set; } = AgvLinkSender.Registered;

    /// <summary>位置の答え（既定は、わからない）。</summary>
    public AgvLinkPositionAnswer Position { get; set; } = AgvLinkPositionAnswer.Unknown;

    /// <summary>GET してきた AGV（来た順）。</summary>
    public IReadOnlyList<AgvSerialNumber> Contacts => Copy(_contacts);

    /// <summary>位置を問い合わせた AGV（来た順）。</summary>
    public IReadOnlyList<AgvSerialNumber> PositionsAsked => Copy(_positionsAsked);

    /// <summary>コマンドを取り出した AGV と、前回受け取った番号（来た順）。</summary>
    public IReadOnlyList<(AgvSerialNumber Agv, long LastReceived)> Taken => Copy(_taken);

    /// <summary>受け付けた通知（来た順）。</summary>
    public IReadOnlyList<(AgvSerialNumber Agv, AgvReport Report)> Reports => Copy(_reports);

    /// <summary>渡すコマンドを足して、待っている窓口に変化を知らせる。</summary>
    public void Offer(params AgvOutgoingCommand[] commands)
    {
        TaskCompletionSource changed;
        lock (_lock)
        {
            _commands.AddRange(commands);
            changed = _changed;
            _changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        changed.SetResult();
    }

    public Task<AgvLinkContact> ContactAsync(AgvSerialNumber id, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            _contacts.Add(id);
        }

        return Task.FromResult(Contact);
    }

    public AgvLinkSender Sender(AgvSerialNumber id) => SenderKind;

    public Task NextChangeAsync(AgvSerialNumber id)
    {
        lock (_lock)
        {
            return _changed.Task;
        }
    }

    public Task<IReadOnlyList<AgvOutgoingCommand>> TakeCommandsAsync(AgvSerialNumber id, long lastReceived, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            _taken.Add((id, lastReceived));
            return Task.FromResult<IReadOnlyList<AgvOutgoingCommand>>([.. _commands.Where(c => c.Number > lastReceived)]);
        }
    }

    public Task<AgvLinkPositionAnswer> PositionAsync(AgvSerialNumber id, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            _positionsAsked.Add(id);
        }

        return Task.FromResult(Position);
    }

    public Task ReportAsync(AgvSerialNumber id, AgvReport report, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            _reports.Add((id, report));
        }

        return Task.CompletedTask;
    }

    private T[] Copy<T>(List<T> list)
    {
        lock (_lock)
        {
            return [.. list];
        }
    }
}

/// <summary>外との窓口が知らせたことを覚えておく。</summary>
internal sealed class RecordingAlerts : IGatewayAlerts
{
    public List<(AgvSerialNumber Agv, string Body)> Unreadable { get; } = [];

    public Task UnreadableAgvNotificationAsync(AgvSerialNumber agv, string body, CancellationToken cancellationToken)
    {
        Unreadable.Add((agv, body));
        return Task.CompletedTask;
    }

    /// <summary>上位から届いた、読めない頼み（どの頼みかと、中身）。</summary>
    public List<(string Request, string Body)> UnreadableHost { get; } = [];

    /// <summary>キーが合わずに断った頼み（どの頼みか）。</summary>
    public List<string> KeyRejected { get; } = [];

    public List<string> PreviousHostKeys { get; } = [];

    public Task UnreadableHostRequestAsync(string request, string body, CancellationToken cancellationToken)
    {
        UnreadableHost.Add((request, body));
        return Task.CompletedTask;
    }

    public Task HostKeyRejectedAsync(string request, CancellationToken cancellationToken)
    {
        KeyRejected.Add(request);
        return Task.CompletedTask;
    }

    public Task HostPreviousKeyUsedAsync(string request, CancellationToken cancellationToken)
    {
        PreviousHostKeys.Add(request);
        return Task.CompletedTask;
    }
}

/// <summary>
/// 手で進める時計。窓口が待ち始めた（タイマーを作った）ことを、テストから待てる（待ち始める前に時刻を進めてしまわないため）。
/// </summary>
internal sealed class WaitingClock(DateTimeOffset start) : FakeTimeProvider(start)
{
    private readonly Channel<bool> _timers = Channel.CreateUnbounded<bool>();

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = base.CreateTimer(callback, state, dueTime, period);
        _timers.Writer.TryWrite(true);
        return timer;
    }

    /// <summary>窓口が次に待ち始めるまで待つ。</summary>
    public async Task WaitStartedAsync(CancellationToken cancellationToken) =>
        await _timers.Reader.ReadAsync(cancellationToken);
}
