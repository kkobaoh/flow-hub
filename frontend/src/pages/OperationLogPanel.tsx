import { useEffect, useState } from 'react';
import { type OperationEntry, type OperationFilter, type OperationPage, noFilter, resultLabel } from '../features/user-management/operationLog';
import { field, note, plainButton, section, td, th } from '../shared/components/forms';
import { clockOf } from '../shared/utils/dateTime';

const two = (value: number) => String(value).padStart(2, '0');

/** 日時を「2026/12/22 09:05」の形にする（1年ぶん残るので、年も出す）。 */
function fullTimeOf(time: Date): string {
  return `${time.getFullYear()}/${two(time.getMonth() + 1)}/${two(time.getDate())} ${clockOf(time)}`;
}

type State = { readonly entries: readonly OperationEntry[]; readonly hasMore: boolean; readonly loading: boolean; readonly error: string };

/** 操作の記録（docs/screens.md の「9 ユーザーとロールの管理」の「操作の記録」）。 */
export function OperationLogPanel({ load }: { readonly load: (filter: OperationFilter, signal: AbortSignal, before?: number) => Promise<OperationPage> }) {
  const [draft, setDraft] = useState<OperationFilter>(noFilter);
  // 読む頼み。before があれば続き。同じ絞り込みでも、押すたびに読み直す（新しい入れ物にするため）
  const [request, setRequest] = useState<{ readonly filter: OperationFilter; readonly before?: number }>({ filter: noFilter });
  const [state, setState] = useState<State>({ entries: [], hasMore: false, loading: true, error: '' });
  useEffect(() => {
    const controller = new AbortController();
    load(request.filter, controller.signal, request.before).then((page) => {
      if (controller.signal.aborted) return;
      setState((before) => ({ entries: request.before === undefined ? page.entries : [...before.entries, ...page.entries], hasMore: page.hasMore, loading: false, error: '' }));
    }).catch((error: unknown) => {
      if (controller.signal.aborted) return;
      setState((before) => ({ ...before, loading: false, error: error instanceof Error ? error.message : '操作の記録を読み込めませんでした。' }));
    });
    return () => controller.abort();
  }, [load, request]);
  const read = (next: typeof request) => {
    setState((before) => ({ ...before, loading: true, error: '' }));
    setRequest(next);
  };
  const input = (label: string, key: keyof OperationFilter, type: 'text' | 'date') => (
    <label className="flex flex-col gap-1 text-[13px] font-bold">
      {label}
      <input type={type} value={draft[key]} onChange={(e) => setDraft({ ...draft, [key]: e.target.value })} className={field} />
    </label>
  );
  const last = state.entries.at(-1);
  return (
    <section aria-label="操作の記録" className={section}>
      <p className="m-0 max-w-[70ch] text-sm text-ink-muted">画面から行った操作を、新しい順に出します。断られた操作と、ログインの失敗も残ります。パスワードは残しません。</p>
      <form
        className="flex flex-wrap items-end gap-3"
        onSubmit={(e) => {
          e.preventDefault();
          read({ filter: draft });
        }}
      >
        {input('ユーザー ID', 'user', 'text')}
        {input('操作か相手に含む文字', 'text', 'text')}
        {input('この日から', 'fromDay', 'date')}
        {input('この日まで', 'untilDay', 'date')}
        <button type="submit" disabled={state.loading} className={plainButton}>
          絞り込む
        </button>
      </form>
      {state.error !== '' && <p role="alert" className="m-0 text-sm font-bold text-attention">{state.error}</p>}
      <div className="relative overflow-x-auto">
        <table className="w-full min-w-[860px] border-collapse text-sm">
          <thead>
            <tr>
              {['日時', 'ユーザー ID', '操作', '相手', '結果', '中身'].map((h) => (
                <th key={h} scope="col" className={th}>
                  {h}
                </th>
              ))}
            </tr>
          </thead>
          <tbody>
            {state.entries.map((entry) => (
              <tr key={entry.id} className="border-b border-disabled-border">
                <td className={`${td} whitespace-nowrap`}>{fullTimeOf(entry.at)}</td>
                <td className={td}>{entry.user}</td>
                <td className={td}>{entry.operation}</td>
                <td className={`${td} break-all`}>{entry.target === '' ? '－' : entry.target}</td>
                <td className={`${td} ${entry.succeeded ? '' : 'font-bold text-attention'}`}>{resultLabel(entry)}</td>
                <td className={td}>
                  {entry.detail === '' ? '－' : (
                    <details>
                      <summary className="cursor-pointer">見る</summary>
                      <pre className="m-0 max-w-[48ch] text-[13px] break-all whitespace-pre-wrap">{entry.detail}</pre>
                    </details>
                  )}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      {state.loading ? <p role="status" className={note}>読み込んでいます。</p>
        : state.entries.length === 0 && state.error === '' ? <p className={note}>当てはまる記録はありません。</p>
        : null}
      {state.hasMore && last && (
        <button type="button" disabled={state.loading} onClick={() => read({ filter: request.filter, before: last.id })} className={`${plainButton} self-start`}>
          続きを見る
        </button>
      )}
    </section>
  );
}
