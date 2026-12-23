using FlowHub.Equipment;
using FlowHub.Equipment.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.Works;
using FlowHub.Works.Contracts;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.HostLink.Tests;

/// <summary>
/// 「指定を待っている」ワークの記録を作る（ワークの管理の公開の型だけでは作れないので、本物のワークの記録に入庫させて取り出す）。
/// </summary>
internal static class HostCellTestWorks
{
    /// <summary>ローダーに入庫したばかりの（指定を待っている）、そのままの形のワークの記録。</summary>
    public static async Task<WorkRecord> AwaitingAsync(WorkId work, LoaderSerialNumber loader, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var equipment = InMemoryEquipment.Create();
        var settings = InMemoryWorks.Create(equipment);
        var panel = new PanelId("L1");
        Assert.Equal(
            WorkSettingChangeResult.Saved,
            await settings.AddLoaderAsync(new LoaderRegistration(loader, panel, new LoaderKind("LD")), new LoaderWorkSetting(WorkForm.Bare, WorkForm.Framed, 1), new HashSet<PanelId> { panel }, cancellationToken));
        var ledger = InMemoryWorks.CreateLedger(settings, new RecordingPublisher(), new FakeTimeProvider(now));
        try
        {
            Assert.IsType<WorkEntered>(await ledger.ReportEnteredAsync(loader, ReadWorkId.Of(work), cancellationToken));
            return Assert.Single(ledger.Works());
        }
        finally
        {
            (ledger as IDisposable)?.Dispose();
        }
    }
}
