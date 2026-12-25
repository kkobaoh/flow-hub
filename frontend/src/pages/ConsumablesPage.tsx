import { say, noted } from '../shared/i18n/language';
import { useState } from 'react';
import type { Permissions } from '../features/auth/permissions';
import type { HistoryPage } from '../features/tool/api/consumableHistory';
import type { DiscardedConsumable } from '../features/tool/api/discardedConsumable';
import { ConsumableDetail } from '../features/tool/consumable/ConsumableDetail';
import { ConsumableHistory } from '../features/tool/consumable/ConsumableHistory';
import { DiscardedRecord } from '../features/tool/consumable/DiscardedRecord';
import { RecordDialog, type RecordInput } from '../features/tool/consumable/RecordDialog';
import { editBlockedReason, findConsumables, locationLabel, locationOptions, manualOffline, type ConsumableRecord } from '../features/tool/consumables';
import type { DeviceInside } from '../features/tool/devices';
import { ConfirmDialog } from '../shared/components/ConfirmDialog';
import { emptyBox, field, note, wideDarkButton as darkButton, widePlainButton as plainButton } from '../shared/components/forms';
import { Notice } from '../shared/components/Notice';
import { needsPermission, sendBlockedReason } from '../shared/utils/sendBlocked';
import { useCommand } from '../shared/utils/useCommand';
import { useOpenTarget } from '../shared/utils/useOpenTarget';

export interface ConsumablesPageProps {
  readonly records: readonly ConsumableRecord[];
  /** URL で指定した消耗品の ID（開いているもの）。ないときは null。 */
  readonly selected: string | null;
  readonly stations: readonly string[];
  readonly devices: readonly DeviceInside[];
  readonly varieties: readonly string[];
  readonly permissions: Permissions;
  /** サーバーとつながっていない（指名と取り消しを送れない）。 */
  readonly offline: boolean;
  readonly onOpen: (id: string) => void;
  /** 指名する。受け付けたら null、断られたら理由の文を返す。 */
  readonly onNominate: (id: string, device: string) => Promise<string | null>;
  /** 指名を取り消す。受け付けたら null、断られたら理由の文を返す。 */
  readonly onCancelNomination: (id: string) => Promise<string | null>;
  /** 在庫の手入力。受け付けたら null、断られたら理由の文を返す。 */
  readonly onRegister: (record: RecordInput) => Promise<string | null>;
  readonly onEdit: (record: RecordInput) => Promise<string | null>;
  readonly onDelete: (id: string) => Promise<string | null>;
  /** これまでの動きを、新しいほうから skip 件読み飛ばして読む。読めなければ failed。 */
  readonly onLoadHistory: (id: string, skip: number) => Promise<HistoryPage | 'failed'>;
  /** その ID の「廃棄した」記録を読む。読めなければ failed。 */
  readonly onLoadDiscarded: (id: string) => Promise<DiscardedConsumable | 'notFound' | 'failed'>;
  /** 出すこれまでの動きの種類を覚えておく、ブラウザーの置き場（使えなければ null）。 */
  readonly historyStorage: Storage | null;
}

/** 消耗品の検索と手入力（docs/screens.md の「5 消耗品の検索と手入力」）。1個の消耗品の所在と動きを見て、指名し、記録を直す。 */
export function ConsumablesPage(props: ConsumablesPageProps) {
  const { records, selected, permissions } = props;
  const [query, setQuery] = useState(selected ?? '');
  const [results, setResults] = useState<{ readonly query: string; readonly hits: readonly ConsumableRecord[] } | null>(null);
  const [registering, setRegistering] = useState(false);
  const opened = records.find((r) => r.id === selected) ?? null;
  const registerBlocked = permissions.has('stockCreate') ? (props.offline ? manualOffline() : null) : needsPermission(say({ ja: '在庫の登録', en: 'Stock registration' }));
  // 在庫の手入力は、送って結果を待つあいだは押せなくする。断られたら、理由を出す（次に送ったら消す）
  const { sending, notice, setNotice, send } = useCommand();
  // 直す・消す画面を開いているあいだに記録から消えたら（ほかの人が消した、出庫した）、送らずに閉じて知らせる
  const gone = (id: string, notDone: string) => setNotice(say({ ja: `${id} は、もう記録にありません（ほかの人が消したか、出庫したかもしれません）。${notDone}`, en: `${id} is no longer in the records (someone may have deleted or shipped it). ${notDone}` }));
  const recordOf = (id: string) => records.find((r) => r.id === id);
  const [editing, setEditing] = useOpenTarget(recordOf, (id) => gone(id, say({ ja: '直しませんでした。', en: 'It was not corrected.' })));
  const [deleting, setDeleting] = useOpenTarget(recordOf, (id) => gone(id, say({ ja: '消しませんでした。', en: 'It was not deleted.' })));
  const closeRecord = () => {
    setRegistering(false);
    setEditing(null);
  };
  const deleteBlocked = deleting === null ? null : (editBlockedReason(deleting.target, permissions, 'stockDelete') ?? (props.offline ? manualOffline() : null));

  const submit = () => {
    const q = query.trim();
    const hits = findConsumables(records, q);
    const exact = hits.find((r) => r.id.toUpperCase() === q.toUpperCase());
    if (exact) {
      setResults(null);
      props.onOpen(exact.id);
      return;
    }
    setResults({ query: q, hits });
  };

  return (
    <>
      <div className="flex flex-wrap items-end justify-between gap-3">
        <form
          role="search"
          onSubmit={(e) => {
            e.preventDefault();
            submit();
          }}
          className="flex flex-wrap items-end gap-2"
        >
          <label className="flex flex-col gap-1.5 text-sm font-bold">
            {say({ ja: '消耗品の ID', en: 'Consumable ID' })}
            <input type="search" value={query} placeholder={say({ ja: '消耗品の ID を入れる', en: 'Enter a consumable ID' })} onChange={(e) => setQuery(e.target.value)} className={`${field} w-64`} />
          </label>
          <button type="submit" className={darkButton}>
            {say({ ja: '探す', en: 'Search' })}
          </button>
        </form>
        <div className="flex flex-col items-end gap-1">
          <button type="button" disabled={registerBlocked !== null || sending} onClick={() => setRegistering(true)} className={plainButton}>
            {say({ ja: '手入力で登録する', en: 'Register manually' })}
          </button>
          {registerBlocked !== null && <p className={note}>{registerBlocked}</p>}
        </div>
      </div>

      {notice !== null && (
        <div data-manual-notice="">
          <Notice text={notice} />
        </div>
      )}

      {results !== null &&
        (results.hits.length > 0 && (
          <ul aria-label={say({ ja: '見つかった消耗品', en: 'Consumables found' })} className="m-0 flex list-none flex-col gap-1.5 p-0">
            {results.hits.map((r) => (
              <li key={r.id}>
                <button
                  type="button"
                  onClick={() => {
                    setResults(null);
                    setQuery(r.id);
                    props.onOpen(r.id);
                  }}
                  className="grid min-h-12 w-full grid-cols-[auto_minmax(0,1fr)] items-center gap-x-3 rounded-lg border border-line bg-white px-3 py-2 text-left hover:border-selection hover:ring-2 hover:ring-selection focus-visible:border-selection focus-visible:ring-2 focus-visible:ring-selection focus-visible:outline-none"
                >
                  <span className="font-number text-[17px] font-bold">{r.id}</span>
                  <span className="text-[13px] text-ink-muted">
                    {noted(r.variety ?? say({ ja: '品種不明', en: 'Variety unknown' }), locationLabel(r.location))}
                  </span>
                </button>
              </li>
            ))}
          </ul>
        ))}
      {results !== null && results.query !== '' && (
        <DiscardedRecord
          key={results.query}
          id={results.query}
          onLoad={props.onLoadDiscarded}
          onLoadHistory={props.onLoadHistory}
          storage={props.historyStorage}
          otherwise={
            results.hits.length === 0 && <p className="m-0 text-[15px] text-ink-muted">{say({ ja: `「${results.query}」に合う消耗品はありません。ID を確かめてください。`, en: `No consumables match "${results.query}". Check the ID.` })}</p>
          }
        />
      )}

      {opened === null ? (
        results === null &&
        (selected === null ? (
          <p className={emptyBox}>{say({ ja: '消耗品の ID を入れて探すと、所在とこれまでの動きを出します。', en: 'Search for a consumable ID to see its location and history.' })}</p>
        ) : (
          <DiscardedRecord
            key={selected}
            id={selected}
            onLoad={props.onLoadDiscarded}
            onLoadHistory={props.onLoadHistory}
            storage={props.historyStorage}
            otherwise={<p className={emptyBox}>{say({ ja: `${selected} は、記録にありません。`, en: `${selected} is not in the records.` })}</p>}
          />
        ))
      ) : (
        <>
          <ConsumableDetail
            key={opened.id}
            record={opened}
            devices={props.devices}
            permissions={permissions}
            offline={props.offline}
            onNominate={props.onNominate}
            onCancelNomination={props.onCancelNomination}
            manualSending={sending}
            onEditRecord={() => setEditing(opened.id)}
            onDeleteRecord={() => setDeleting(opened.id)}
          />
          <ConsumableHistory id={opened.id} revision={JSON.stringify(opened)} onLoad={props.onLoadHistory} storage={props.historyStorage} />
        </>
      )}

      {deleting !== null && (
        <ConfirmDialog
          title={say({ ja: `${deleting.key} の記録を消しますか？`, en: `Delete the record of ${deleting.key}?` })}
          body={say({ ja: '記録から消します。付いている予約や指名も解きます。消した記録は、元に戻せません。', en: 'It is deleted from the records, and its reservations and designations are released. This cannot be undone.' })}
          confirmLabel={say({ ja: '記録を消す', en: 'Delete record' })}
          tone="danger"
          blocked={sendBlockedReason(deleteBlocked, null, sending)}
          onConfirm={() => {
            setDeleting(null);
            void send(() => props.onDelete(deleting.key));
          }}
          onCancel={() => setDeleting(null)}
        />
      )}
      {(registering || editing !== null) && (
        <RecordDialog
          record={editing?.target ?? null}
          existingIds={records.map((r) => r.id)}
          locations={locationOptions(props.stations, props.devices, editing?.target.location ?? null)}
          varieties={props.varieties}
          onSave={(input) => {
            const save = editing !== null ? props.onEdit : props.onRegister;
            closeRecord();
            void send(() => save(input));
          }}
          onCancel={closeRecord}
          blocked={sendBlockedReason(editing === null ? registerBlocked : (editBlockedReason(editing.target, permissions, 'stockUpdate') ?? (props.offline ? manualOffline() : null)), null, sending)}
        />
      )}
    </>
  );
}
