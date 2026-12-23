using FlowHub.AgvSimulator;

AgvSimulatorOptions options;
try
{
    options = CommandLine.Parse(args, File.ReadAllText);
}
catch (ArgumentException e)
{
    Console.Error.WriteLine(e.Message);
    Console.Error.WriteLine(CommandLine.Usage);
    return 1;
}

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true; // すぐに落とさず、止める合図にする
    stop.Cancel();
};

// 時刻は、AGV の動きもログも、同じ時計から読む
var clock = TimeProvider.System;
void Log(string message) => Console.WriteLine($"{clock.GetLocalNow():HH:mm:ss} {message}");

using var http = new HttpClient { BaseAddress = options.Server, Timeout = Timeout.InfiniteTimeSpan }; // 時間切れは、やり取りごとに HttpAgvServer が決める
Log($"{options.Server} に、{string.Join("、", options.Agvs)} をつなぎます（Ctrl+C で止める）。");
var runners = options.Agvs.Select(id =>
    new AgvRunner(id, new HttpAgvServer(http, id, HttpAgvServer.Timeouts.Default), options, clock, Log).RunAsync(stop.Token));
try
{
    await Task.WhenAll(runners); // 止める合図のほかで終わるのは、どの AGV も失敗して止まったとき（わけは、AGV ごとにログに出ている）
    Log("どの AGV も止まったので、終わります。");
    return 1;
}
catch (OperationCanceledException) when (stop.IsCancellationRequested)
{
    Log("止めました。");
    return 0;
}
