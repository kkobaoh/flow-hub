namespace FlowHub.Api.Database;

/// <summary>
/// 1つのコンテキストの DB の作りが、このプログラムと合っているか（製品化の P5）。DB は読まない（読んだ名前から判断する）。
/// </summary>
/// <param name="Schema">コンテキストのスキーマ名。</param>
/// <param name="Pending">まだ当てていないマイグレーション（古い順）。</param>
/// <param name="Unknown">DB には当ててあるのに、このプログラムが知らないマイグレーション（DB のほうが新しい）。</param>
internal sealed record SchemaState(string Schema, IReadOnlyList<string> Pending, IReadOnlyList<string> Unknown)
{
    /// <param name="known">このプログラムが持つマイグレーション。</param>
    /// <param name="applied">DB に当ててあるマイグレーション。</param>
    public static SchemaState Of(string schema, IReadOnlyCollection<string> known, IReadOnlyCollection<string> applied) =>
        new(schema, [.. known.Except(applied, StringComparer.Ordinal)], [.. applied.Except(known, StringComparer.Ordinal)]);

    /// <summary>DB がこのプログラムより新しいわけ。新しくなければ null。このときは、当てることもしてはいけない。</summary>
    public static string? Newer(IReadOnlyCollection<SchemaState> states)
    {
        ArgumentNullException.ThrowIfNull(states);
        return states.Any(state => state.Unknown.Count > 0)
            ? $"DB が、このプログラムより新しい版で作り替えられています：{Describe(states, state => state.Unknown)}。新しい版の FlowHub を使うか、更新する前のバックアップから DB を戻してください（docs/update.md）。"
            : null;
    }

    /// <summary>この DB で起動できないわけ。起動できれば null。</summary>
    public static string? Problem(IReadOnlyCollection<SchemaState> states)
    {
        ArgumentNullException.ThrowIfNull(states);
        return Newer(states)
            ?? (states.Any(state => state.Pending.Count > 0)
                ? $"DB の作り替えが済んでいません：{Describe(states, state => state.Pending)}。バックアップを取ってから、FlowHub.Api {DatabaseMigrations.Argument} で当ててください（docs/update.md）。"
                : null);
    }

    private static string Describe(IEnumerable<SchemaState> states, Func<SchemaState, IReadOnlyList<string>> names) =>
        string.Join("、", states.Where(state => names(state).Count > 0).Select(state => $"{state.Schema}（{string.Join("、", names(state))}）"));
}
