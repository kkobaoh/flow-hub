import { say } from '../../../shared/i18n/language';
import { useEffect, useRef, useState } from 'react';
import { widePlainButton as plainButton, wideSection as section } from '../../../shared/components/forms';
import { fullDateTimeOf } from '../../../shared/utils/dateTime';
import { HISTORY_CATEGORIES, historyText, readHistoryCategories, writeHistoryCategories, type HistoryCategory, type HistoryEntry, type HistoryPage } from '../api/consumableHistory';

type HistoryState =
  | { readonly status: 'loading' }
  | { readonly status: 'failed' }
  | { readonly status: 'ready'; readonly entries: readonly HistoryEntry[]; readonly hasMore: boolean; readonly loadingMore: boolean; readonly moreFailed: boolean };

/**
 * これまでの動き（新しい順）。新しいほうから決まった件数ずつ読み、「もっと見る」で古いほうを足す。
 * 種類ごとに出す・出さないを選べ、選んだ種類はこのブラウザーで覚える。記録が変わったら、読み直す。
 */
export function ConsumableHistory({
  id,
  revision,
  onLoad,
  storage,
}: {
  readonly id: string;
  /** 開いている消耗品の記録（変わったら、これまでの動きも読み直す）。 */
  readonly revision: string;
  readonly onLoad: (id: string, skip: number) => Promise<HistoryPage | 'failed'>;
  readonly storage: Storage | null;
}) {
  const [state, setState] = useState<HistoryState>({ status: 'loading' });
  const [shown, setShown] = useState<readonly HistoryCategory[]>(() => readHistoryCategories(storage));
  // 読んでいるあいだに読み直したら、古い答えは捨てる
  const request = useRef(0);

  useEffect(() => {
    const mine = ++request.current;
    setState({ status: 'loading' });
    void onLoad(id, 0).then((page) => {
      if (request.current === mine) {
        setState(page === 'failed' ? { status: 'failed' } : { status: 'ready', entries: page.entries, hasMore: page.hasMore, loadingMore: false, moreFailed: false });
      }
    });
  }, [id, revision, onLoad]);

  const loadMore = async (current: Extract<HistoryState, { status: 'ready' }>) => {
    const mine = request.current;
    setState({ ...current, loadingMore: true, moreFailed: false });
    const page = await onLoad(id, current.entries.length);
    if (request.current !== mine) {
      return;
    }
    setState(
      page === 'failed'
        ? { ...current, loadingMore: false, moreFailed: true }
        : { status: 'ready', entries: [...current.entries, ...page.entries], hasMore: page.hasMore, loadingMore: false, moreFailed: false },
    );
  };

  const toggle = (category: HistoryCategory) => {
    const next = HISTORY_CATEGORIES.map((c) => c.category).filter((c) => (c === category ? !shown.includes(c) : shown.includes(c)));
    setShown(next);
    writeHistoryCategories(storage, next);
  };

  return (
    <section aria-labelledby="history-title" className={section}>
      <h2 id="history-title" className="m-0 text-lg font-bold">
        {say({ ja: 'これまでの動き', en: 'History' })}
      </h2>
      <fieldset className="m-0 flex flex-wrap gap-x-4 gap-y-2 border-0 p-0">
        <legend className="mb-2 text-[13px] text-ink-muted">{say({ ja: '出す種類', en: 'Types to show' })}</legend>
        {HISTORY_CATEGORIES.map(({ category, label }) => (
          <label key={category} className="flex min-h-11 items-center gap-2 text-[15px]">
            <input type="checkbox" className="size-5" checked={shown.includes(category)} onChange={() => toggle(category)} />
            {label}
          </label>
        ))}
      </fieldset>
      {state.status === 'loading' && <p className="m-0 text-[15px] text-ink-muted">{say({ ja: 'これまでの動きを読んでいます。', en: 'Loading the history.' })}</p>}
      {state.status === 'failed' && <p role="alert" className="m-0 text-[15px]">{say({ ja: 'これまでの動きを読めませんでした。サーバーとのつながりを確かめて、開き直してください。', en: 'The history could not be loaded. Check the connection to the server and open it again.' })}</p>}
      {state.status === 'ready' && <HistoryList state={state} shown={shown} onMore={() => void loadMore(state)} />}
    </section>
  );
}

function HistoryList({
  state,
  shown,
  onMore,
}: {
  readonly state: Extract<HistoryState, { status: 'ready' }>;
  readonly shown: readonly HistoryCategory[];
  readonly onMore: () => void;
}) {
  const visible = state.entries.filter((e) => shown.includes(e.category));
  const labels = new Map(HISTORY_CATEGORIES.map((c) => [c.category, c.label]));
  return (
    <>
      {state.entries.length === 0 ? (
        <p className="m-0 text-[15px] text-ink-muted">{say({ ja: 'まだ記録がありません。', en: 'There are no records yet.' })}</p>
      ) : visible.length === 0 ? (
        <p className="m-0 text-[15px] text-ink-muted">{say({ ja: '選んだ種類の記録は、読んだ中にはありません。', en: 'No records of the chosen types have been loaded.' })}</p>
      ) : (
        <ol className="m-0 flex list-none flex-col p-0" aria-label={say({ ja: 'これまでの動き（新しい順）', en: 'History (newest first)' })}>
          {visible.map((entry, index) => {
            const { text, operator } = historyText(entry.change);
            return (
              <li key={index} className="grid grid-cols-[auto_1fr] gap-x-4 border-b border-line py-2.5 last:border-b-0 max-sm:grid-cols-1">
                <span className="font-number text-[15px] text-ink-muted">{fullDateTimeOf(entry.at)}</span>
                <span className="text-[15px]">
                  <span className="mr-2 text-[13px] text-ink-muted">{labels.get(entry.category)}</span>
                  {text}
                  {operator !== null && <span className="ml-2 text-[13px] text-ink-muted">{say({ ja: `（${operator}）`, en: `(${operator})` })}</span>}
                </span>
              </li>
            );
          })}
        </ol>
      )}
      {state.moreFailed && <p role="alert" className="m-0 text-[15px]">{say({ ja: '続きを読めませんでした。もう一度「もっと見る」を押してください。', en: 'More records could not be loaded. Press "Show more" again.' })}</p>}
      {state.hasMore && (
        <div>
          <button type="button" disabled={state.loadingMore} onClick={onMore} className={plainButton}>
            {state.loadingMore ? say({ ja: '読んでいます', en: 'Loading' }) : say({ ja: 'もっと見る', en: 'Show more' })}
          </button>
        </div>
      )}
    </>
  );
}
