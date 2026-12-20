using FlowHub.Api.Composition;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;

namespace FlowHub.Api.Tests;

/// <summary>
/// 画面で直す設定の、タブごとの版のテスト（docs/domain/system.md「設定を2人が同時に保存したとき」）。
/// </summary>
public sealed class SettingsRevisionsTests : IDisposable
{
    private readonly SettingsRevisions _revisions = new();

    public void Dispose() => _revisions.Dispose();

    private sealed record Outcome(string Result) : IOperationOutcome;

    private static Func<ValueTask<object?>> Answer(string result, List<string>? calls = null) => () =>
    {
        calls?.Add(result);
        return ValueTask.FromResult<object?>(Results.Json(new Outcome(result)));
    };

    private static string? ResultOf(object? response) => response switch
    {
        IValueHttpResult { Value: IOperationOutcome outcome } => outcome.Result,
        _ => null,
    };

    [Fact]
    public async Task 読んだときの版で保存したら保存しそのタブの版だけを進める()
    {
        var before = _revisions.Current("loader");
        var other = _revisions.Current("recipe");

        var response = await _revisions.GuardAsync("loader", before, Answer("saved"));

        Assert.Equal("saved", ResultOf(response));
        Assert.NotEqual(before, _revisions.Current("loader"));
        Assert.Equal(other, _revisions.Current("recipe")); // ほかのタブの版は、そのまま
    }

    [Fact]
    public async Task 読んだあとにほかの人が保存していたら何もせずにほかの人が変えましたで断る()
    {
        var read = _revisions.Current("loader");
        await _revisions.GuardAsync("loader", read, Answer("saved")); // ほかの人が先に保存した
        var calls = new List<string>();

        var response = await _revisions.GuardAsync("loader", read, Answer("saved", calls));

        Assert.Equal(SettingsRevisions.Stale, ResultOf(response));
        Assert.Empty(calls);
    }

    [Theory]
    [InlineData("deleted")]
    [InlineData("saved")]
    public async Task 変えたときだけ版を進める(string changed)
    {
        var before = _revisions.Current("agvType");

        await _revisions.GuardAsync("agvType", before, Answer("inUse")); // 断った（何も変えていない）
        Assert.Equal(before, _revisions.Current("agvType"));

        await _revisions.GuardAsync("agvType", before, Answer(changed));
        Assert.NotEqual(before, _revisions.Current("agvType"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public async Task 版を添えていなければ形の誤りで断る(string? presented)
    {
        var calls = new List<string>();

        var response = await _revisions.GuardAsync("loader", presented, Answer("saved", calls));

        var bad = Assert.IsType<BadRequest<SettingsRevisions.Response>>(response);
        Assert.Equal("invalid", bad.Value!.Result);
        Assert.Empty(calls);
    }

    [Fact]
    public async Task 画面へ送る様子は保存の途中には読まず保存して版を進め終えてから読む()
    {
        // 保存の途中に読むと「新しいデータ・古い版」を画面へ送ってしまい、保存した人がすぐ直すと、自分の保存で断られる（2026-12-20 に E2E で見つけた）
        var read = _revisions.Current("device");
        var saving = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var guarded = _revisions.GuardAsync("device", read, async () =>
        {
            saving.SetResult();
            await release.Task;
            return Results.Json(new Outcome("saved"));
        }).AsTask();
        await saving.Task;

        var snapshot = Task.Run(() => _revisions.ReadConsistent(() => _revisions.Current("device")), TestContext.Current.CancellationToken);
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.False(snapshot.IsCompleted); // 保存の途中は、読まずに待つ

        release.SetResult();
        await guarded;
        Assert.NotEqual(read, await snapshot); // 読んだのは、版を進めたあと
    }

    [Fact]
    public async Task 起動し直したら前の起動で読んだ版の保存は断る()
    {
        var read = _revisions.Current("loader");
        using var restarted = new SettingsRevisions();

        Assert.NotEqual(read, restarted.Current("loader"));
        Assert.Equal(SettingsRevisions.Stale, ResultOf(await restarted.GuardAsync("loader", read, Answer("saved"))));
    }

    [Theory]
    [InlineData("/configuration/process-types", "process")]
    [InlineData("/configuration/process-types/P1/delete", "process")]
    [InlineData("/configuration/kinds/dicingBlade/edit", "kind")]
    [InlineData("/configuration/plate-types", "plate")]
    [InlineData("/configuration/plate-carrier", "plate")]
    [InlineData("/configuration/varieties/V1/expected-arrivals", "variety")]
    [InlineData("/configuration/expected-arrivals/C-1/delete", "variety")]
    [InlineData("/configuration/devices/AA0001/edit", "device")]
    [InlineData("/configuration/stations", "station")]
    [InlineData("/configuration/station-selection", "station")]
    [InlineData("/configuration/device-work-settings/AA0001/delete", "deviceWork")]
    [InlineData("/configuration/work-carriers/framed", "deviceWork")]
    [InlineData("/configuration/loaders/LD0001/edit", "loader")]
    [InlineData("/configuration/recipes", "recipe")]
    [InlineData("/configuration/work-designation-source", "recipe")]
    [InlineData("/configuration/work-sizes/12/delete", "workSize")]
    [InlineData("/configuration/frame-types", "frameType")]
    [InlineData("/agv-types/small/edit", "agvType")]
    [InlineData("/agv-registrations/AG0001/align", "agv")]
    [InlineData("/devices/AA0001/stocker-setting", "stocker")]
    public void 保存の口ごとに画面のタブが決まる(string path, string tab)
    {
        Assert.Equal(tab, SettingsRevisions.TabOf(path));
    }

    [Fact]
    public void 知らない口はタブを決められない()
    {
        Assert.Throws<InvalidOperationException>(() => SettingsRevisions.TabOf("/configuration/unknown"));
    }
}
