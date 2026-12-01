namespace FlowHub.Routing.Contracts;

/// <summary>
/// 経路探索。入力を受け取って経路を返すだけで、状態を持たない。
/// </summary>
public interface IRoutePlanner
{
    RouteResult Plan(RouteRequest request);
}
