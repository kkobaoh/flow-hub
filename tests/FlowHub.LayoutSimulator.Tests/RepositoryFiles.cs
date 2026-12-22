namespace FlowHub.LayoutSimulator.Tests;

/// <summary>リポジトリに入っているファイルの場所（テストの出力先から、リポジトリの直下をさかのぼって探す）。</summary>
internal static class RepositoryFiles
{
    /// <summary>リポジトリの直下。</summary>
    public static string Root
    {
        get
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "FlowHub.slnx")))
            {
                directory = directory.Parent;
            }

            return directory!.FullName;
        }
    }

    /// <summary>初期データ（AG0001、AG0002。待機パネル SB と、充電ピンのある SB2）。</summary>
    public static string InitialData => Path.Combine(Root, "src", "FlowHub.Api", "InitialData", "initial-data.json");

    /// <summary>見本のシナリオ。</summary>
    public static string SampleScenario => Path.Combine(Root, "tools", "FlowHub.LayoutSimulator", "Scenarios", "sample.json");
}
