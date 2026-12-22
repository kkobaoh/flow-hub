/**
 * 設定のタブごとの版（docs/domain/system.md「設定を2人が同時に保存したとき」）。
 * サーバーが決める中身のない文字で、比べるだけに使う。設定を保存するときは、読んだときの版を添える
 * （そのあいだにほかの人が同じタブを保存していたら、サーバーは「ほかの人が変えました」（stale）で断る）。
 */
export type Revisions<K extends string> = { readonly [P in K]: string };

/** 様子に添えて届いた、タブごとの版を読む。tabs の版がすべてなければ例外にする（知らないタブは捨てる）。 */
export function parseRevisions<K extends string>(value: unknown, tabs: readonly K[], what: string): Revisions<K> {
  if (typeof value !== 'object' || value === null) {
    throw new TypeError(`${what}の版がありません。`);
  }
  const source = value as Record<string, unknown>;
  const result: Partial<Record<K, string>> = {};
  for (const tab of tabs) {
    const revision = source[tab];
    if (typeof revision !== 'string' || revision.trim() === '') {
      throw new TypeError(`${what}の、${tab} の版がありません。`);
    }
    result[tab] = revision;
  }
  return result as Revisions<K>;
}
