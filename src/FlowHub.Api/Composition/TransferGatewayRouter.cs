using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.Api.Composition;

/// <summary>
/// 受け渡しの許可を、中身で相手の仮の実装へ振り分ける（ワークの受け渡しはワークの装置とローダーの仮の相手へ、ほかは消耗品のシミュレーターへ）。
/// 本物の通信ができたら、本物の実装に差し替える。
/// </summary>
internal sealed class TransferGatewayRouter(ITransferGateway consumables, ITransferGateway works) : ITransferGateway
{
    public Task GrantTransferAsync(TransferPartner partner, TransportId transport, TransferSide side, TransferContents contents, CancellationToken cancellationToken) =>
        contents is WorkTransferContents
            ? works.GrantTransferAsync(partner, transport, side, contents, cancellationToken)
            : consumables.GrantTransferAsync(partner, transport, side, contents, cancellationToken);
}
