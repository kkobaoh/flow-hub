namespace FlowHub.Works.Contracts;

/// <summary>入庫したワークの指定（レシピ・サイズ・優先度）を受ける口（画面と、上位システムの側から）。</summary>
public interface IWorkDesignationDesk
{
    /// <summary>入庫したワークに、レシピ・サイズ・優先度を指定する（レシピは写して持つ）。</summary>
    Task<DesignationResult> DesignateAsync(WorkId work, RecipeId recipe, WorkSizeId size, WorkPriority priority, CancellationToken cancellationToken);

    /// <summary>
    /// 入庫したワークに、上位システムの側から、レシピ・サイズ・優先度を指定する（確かめは <see cref="DesignateAsync"/> と同じ。
    /// 入庫の指定をするもとが「画面」の現場では、断る：<see cref="DesignationResult.DesignatedOnScreen"/>）。
    /// 上位システムの代わりに指定するとき（上位システムとつながっていないあいだの画面）も、この口を使う。だれの代わりかを決めるのは、呼ぶ側。
    /// </summary>
    Task<DesignationResult> DesignateAsUpstreamAsync(WorkId work, RecipeId recipe, WorkSizeId size, WorkPriority priority, CancellationToken cancellationToken);

    /// <summary>
    /// まだ運び始めていないワーク（入庫したローダーの上で、最初の工程へ運ぶのを待っていて、運ぶ先の知らせをまだ予約していない）の指定を取り消し、
    /// 指定を待っているに戻す。
    /// </summary>
    Task<DesignationWithdrawal> WithdrawDesignationAsync(WorkId work, CancellationToken cancellationToken);

    /// <summary>指定が済んだワークの優先度を変える（これから頼む搬送から効く）。</summary>
    Task<WorkChangeResult> ChangePriorityAsync(WorkId work, WorkPriority priority, CancellationToken cancellationToken);
}
