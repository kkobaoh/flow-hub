using FlowHub.Dispatching.Contracts;

namespace FlowHub.Dispatching.Application;

/// <summary>運転開始要求の結果。すでにスタートしている場合も受け付けた扱いにする。</summary>
public enum OperationStartResult
{
    Accepted,
    MapPublishing,
}
