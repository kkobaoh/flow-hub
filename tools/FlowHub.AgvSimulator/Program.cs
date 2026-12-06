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

void Log(string message) => Console.WriteLine($"{DateTimeOffset.Now:HH:mm:ss} {message}");

using var http = new HttpClient { BaseAddress = options.Server, Timeout = Timeout.InfiniteTimeSpan }; // 時間切れは、やり取りごとに HttpAgvServer が決める
Log($"{options.Server} に、{string.Join("、", options.Agvs)} をつなぎます（Ctrl+C で止める）。");
var runners = options.Agvs.Select(id =>
    new AgvRunner(id, new HttpAgvServer(http, id, HttpAgvServer.Timeouts.Default), options, TimeProvider.System, Log).RunAsync(stop.Token));
try
{
    await Task.WhenAll(runners);
}
catch (OperationCanceledException) when (stop.IsCancellationRequested)
{
    Log("止めました。");
}

return 0;
