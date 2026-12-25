import { say } from '../shared/i18n/language';
import { Notice } from '../shared/components/Notice';
import { DataTable } from '../shared/components/DataTable';
import { errorText } from '../shared/utils/errorText';
import { useEffect, useState } from 'react';
import { type OperationEntry, type OperationFilter, type OperationPage, noFilter, resultLabel } from '../features/user-management/api/operationLog';
import { field, note, plainButton, section, td } from '../shared/components/forms';
import { fullDateTimeOf } from '../shared/utils/dateTime';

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
      setState((before) => ({ ...before, loading: false, error: errorText(error, say({ ja: '操作の記録を読み込めませんでした。', en: 'The operation log could not be loaded.' })) }));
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
    <section aria-label={say({ ja: '操作の記録', en: 'Operation log' })} className={section}>
      <p className="m-0 max-w-[70ch] text-sm text-ink-muted">{say({ ja: '画面から行った操作を、新しい順に出します。断られた操作と、ログインの失敗も残ります。パスワードは残しません。', en: 'Operations made from the screens, newest first. Refused operations and failed logins are also kept. Passwords are never recorded.' })}</p>
      <form
        className="flex flex-wrap items-end gap-3"
        onSubmit={(e) => {
          e.preventDefault();
          read({ filter: draft });
        }}
      >
        {input(say({ ja: 'ユーザー ID', en: 'User ID' }), 'user', 'text')}
        {input(say({ ja: '操作か相手に含む文字', en: 'Text in the operation or target' }), 'text', 'text')}
        {input(say({ ja: 'この日から', en: 'From date' }), 'fromDay', 'date')}
        {input(say({ ja: 'この日まで', en: 'To date' }), 'untilDay', 'date')}
        <button type="submit" disabled={state.loading} className={plainButton}>
          {say({ ja: '絞り込む', en: 'Filter' })}
        </button>
      </form>
      <Notice text={state.error} />
      <DataTable columns={[say({ ja: '日時', en: 'Time' }), say({ ja: 'ユーザー ID', en: 'User ID' }), say({ ja: '操作', en: 'Operation' }), say({ ja: '相手', en: 'Target' }), say({ ja: '結果', en: 'Result' }), say({ ja: '中身', en: 'Contents' })]} minWidth="min-w-[860px]">
        {state.entries.map((entry) => (
          <tr key={entry.id} className="border-b border-disabled-border">
            <td className={`${td} whitespace-nowrap`}>{fullDateTimeOf(entry.at)}</td>
            <td className={td}>{entry.user}</td>
            <td className={td}>{entry.operation}</td>
            <td className={`${td} break-all`}>{entry.target === '' ? '－' : entry.target}</td>
            <td className={`${td} ${entry.succeeded ? '' : 'font-bold text-attention'}`}>{resultLabel(entry)}</td>
            <td className={td}>
              {entry.detail === '' ? '－' : (
                <details>
                  <summary className="cursor-pointer">{say({ ja: '見る', en: 'Show' })}</summary>
                  <pre className="m-0 max-w-[48ch] text-[13px] break-all whitespace-pre-wrap">{entry.detail}</pre>
                </details>
              )}
            </td>
          </tr>
        ))}
      </DataTable>
      {state.loading ? <p role="status" className={note}>{say({ ja: '読み込んでいます。', en: 'Loading.' })}</p>
        : state.entries.length === 0 && state.error === '' ? <p className={note}>{say({ ja: '当てはまる記録はありません。', en: 'No matching records.' })}</p>
        : null}
      {state.hasMore && last && (
        <button type="button" disabled={state.loading} onClick={() => read({ filter: request.filter, before: last.id })} className={`${plainButton} self-start`}>
          {say({ ja: '続きを見る', en: 'Show more' })}
        </button>
      )}
    </section>
  );
}
