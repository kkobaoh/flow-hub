using System.Reflection;
using System.Runtime.ExceptionServices;

namespace FlowHub.ToolPlanning.Tests;

/// <summary><see cref="Interceptor{T}"/> を作る。</summary>
public static class Interceptor
{
    /// <summary>本物を包む。<c>Proxy</c> を相手に渡し、<c>Control</c> で差し替える。</summary>
    public static (T Proxy, Interceptor<T> Control) Wrap<T>(T inner)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(inner);
        var proxy = DispatchProxy.Create<T, Interceptor<T>>();
        var control = (Interceptor<T>)(object)proxy;
        control.Attach(inner);
        return (proxy, control);
    }
}

/// <summary>
/// 本物を包み、決めた口だけを差し替えるテストの道具（R3）。口の多いインターフェースでも、手で全部を写さずに、
/// 「この呼び出しだけ失敗させる・断らせる」場面を作れる。差し替えていない口は、本物をそのまま呼ぶ。
/// </summary>
/// <typeparam name="T">包むインターフェース。</typeparam>
public class Interceptor<T> : DispatchProxy
    where T : class
{
    private readonly Dictionary<string, Func<object?[], object?>> _overrides = new(StringComparer.Ordinal);
    private T? _inner;

    /// <summary>包む本物を受け取る（<see cref="Interceptor.Wrap{T}"/> だけが呼ぶ）。</summary>
    internal void Attach(T inner) => _inner = inner;

    /// <summary>その名前の口を差し替える（同じ名前の口がいくつかあれば、どれも）。戻り値のない口は、null を返す。</summary>
    public void Override(string method, Func<object?[], object?> body)
    {
        ArgumentNullException.ThrowIfNull(body);
        _overrides[method] = body;
    }

    /// <summary>差し替えをやめ、すべて本物を呼ぶ。</summary>
    public void Clear() => _overrides.Clear();

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(targetMethod);
        if (_overrides.TryGetValue(targetMethod.Name, out var body))
        {
            return body(args ?? []);
        }

        try
        {
            return targetMethod.Invoke(_inner, args);
        }
        catch (TargetInvocationException exception) when (exception.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
            throw; // 届かない
        }
    }
}
