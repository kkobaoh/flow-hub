import { BlockedNote, Notice } from '../shared/components/Notice';
import { DataTable } from '../shared/components/DataTable';
import { useState } from 'react';
import { dateTimeOf } from '../shared/utils/dateTime';
import type { EquipmentId } from '../features/tool/equipment';
import { ConfirmDialog } from '../shared/components/ConfirmDialog';
import { chooseById } from '../shared/utils/listing';
import { EquipmentSelect } from '../features/tool/EquipmentSelect';
import type { Permissions } from '../features/auth/permissions';
import {
  cancelShipmentBlockedReason,
  isShipmentRequested,
  fixBlockedReason,
  fixProblem,
  replenishmentResetBlockedReason,
  shipBlockedReason,
  shipNote,
  sortStationItems,
  stateLabel,
  type Fix,
  type StationInventory,
  type StationPlateRow,
  type StationItem,
} from '../features/tool/station';
import { useCommand } from '../shared/utils/useCommand';
import { useOpenTarget } from '../shared/utils/useOpenTarget';
import { Choice, darkButton, emptyBox, FormDialog, FormFooter, note, plainButton, section } from '../shared/components/forms';
import { ConditionChoice } from '../features/tool/ConditionChoice';
import { offlineText, sendBlockedReason } from '../shared/utils/sendBlocked';

export interface StationPageProps {
  readonly stations: readonly StationInventory[];
  /** URL で指定したステーション（マップから来たときなど）。ないときは null。 */
  readonly selected: string | null;
  readonly varieties: readonly string[];
  readonly permissions: Permissions;
  /** サーバーとつながっていない（操作を送れない）。 */
  readonly offline: boolean;
  readonly onSelect: (id: EquipmentId) => void;
  /** 出庫を頼む（確かめる画面で選んだあと）。受け付けたら null、断られたら理由の文を返す。 */
  readonly onShip: (station: EquipmentId, item: string) => Promise<string | null>;
  /** 出庫の頼みを取り消す（確かめる画面で選んだあと）。受け付けたら null、断られたら理由の文を返す。 */
  readonly onCancelShipment: (station: EquipmentId, item: string) => Promise<string | null>;
  /** 要確認の消耗品を直す。受け付けたら null、断られたら理由の文を返す。 */
  readonly onFix: (station: EquipmentId, item: string, fix: Fix) => Promise<string | null>;
  /** その品種の、補充を頼んでまだ入っていない数を 0 に戻す（確かめる画面で選んだあと）。受け付けたら null、断られたら理由の文を返す。 */
  readonly onResetReplenishment: (variety: string) => Promise<string | null>;
}

/** 断られた理由を出す場所（品種ごとの数の上か、ステーションにある消耗品の一覧の上）。 */
type NoticeArea = 'summary' | 'items';

const OFFLINE = offlineText('出庫も、要確認を直すこともできません');

/** ステーションの在庫（docs/screens.md の「4 ステーションの在庫」）。品種ごとの数、補充の待ちを 0 に戻す、出庫とその取り消し、要確認の消耗品を直す。 */
export function StationPage({ stations, selected, varieties, permissions, offline, onSelect, onShip, onCancelShipment, onFix, onResetReplenishment }: StationPageProps) {
  const [checkOnly, setCheckOnly] = useState(false);
  // 送って結果を待っているあいだは、ほかの操作も押せなくする。断られたら、理由を操作した一覧の上に出す（次に送ったら消す）
  const { sending, notice, setNotice, send: run } = useCommand<{ readonly area: NoticeArea; readonly text: string }>();
  const send = (area: NoticeArea, operation: () => Promise<string | null>) =>
    run(async () => {
      const text = await operation();
      return text === null ? null : { area, text };
    });
  const noticeOf = (area: NoticeArea) =>
    notice !== null && notice.area === area ? (
      <Notice text={notice.text} />
    ) : null;
  const station = chooseById(stations, selected);
  const itemOf = (id: string) => station?.items.find((i) => i.id === id);
  // 確かめる画面・直す画面の相手（出庫する、出庫の頼みを取り消す、直す消耗品と、待ちを 0 に戻す品種）
  const [shipping, setShipping] = useOpenTarget(itemOf, (id) =>
    setNotice({ area: 'items', text: `${id} は、もうこのステーションにありません（ほかの画面で出庫したか、運ばれたかもしれません）。出庫しませんでした。` }),
  );
  const [canceling, setCanceling] = useOpenTarget(
    (id: string) => {
      const item = itemOf(id);
      return item !== undefined && isShipmentRequested(item) ? item : undefined;
    },
    (id) => setNotice({ area: 'items', text: `${id} は、もう出庫を頼んでいません（出たか、ほかの画面で取り消したかもしれません）。取り消しませんでした。` }),
  );
  const [fixing, setFixing] = useOpenTarget(itemOf, (id) =>
    setNotice({ area: 'items', text: `${id} は、もうこのステーションにありません（ほかの画面で出庫したか、運ばれたかもしれません）。直しませんでした。` }),
  );
  const waiting = station?.summary.filter((s) => s.replenishWaiting > 0) ?? [];
  const [resetting, setResetting] = useOpenTarget(
    (variety: string) => waiting.find((s) => s.variety === variety),
    (variety) => setNotice({ area: 'summary', text: `${variety} の補充の待ちは、もうありません（補充が入ったか、ほかの画面で 0 に戻したかもしれません）。0 に戻しませんでした。` }),
  );
  if (station === null) {
    return <p className={emptyBox}>登録してあるステーションはありません。ステーションは、消耗品の構成の画面で加えます。</p>;
  }
  const items = sortStationItems(station.items);
  const checkCount = items.filter((i) => i.state.kind === 'needsCheck').length;
  const shown = checkOnly ? items.filter((i) => i.state.kind === 'needsCheck') : items;
  const fixBlocked = fixBlockedReason(permissions) ?? (offline ? OFFLINE : null);
  const resetBlocked = replenishmentResetBlockedReason(permissions, offline);
  const cancelBlocked = cancelShipmentBlockedReason(permissions, offline);

  return (
    <>
      {stations.length > 1 ? (
        <EquipmentSelect label="ステーション" value={station.id} items={stations} onSelect={onSelect} />
      ) : (
        <p className="m-0 text-[15px] text-ink-muted">
          {station.id}（受け渡しパネル {station.panel}）
        </p>
      )}

      <section aria-labelledby="summary-title" className={section}>
        <h2 id="summary-title" className="m-0 text-lg font-bold">
          品種ごとの数
        </h2>
        {noticeOf('summary')}
        <DataTable columns={['品種', '届けられる新品', '届ける予約あり', '補充を頼んで、まだ入っていない']} minWidth="min-w-[560px]">
          {station.summary.map((s) => (
            <tr key={s.variety} className="border-b border-disabled-border font-number text-[17px] font-semibold">
              <td className="px-3 py-2.5 font-sans text-sm font-bold">{s.variety}</td>
              <td className="px-3 py-2.5">{s.available}</td>
              <td className="px-3 py-2.5">{s.reserved}</td>
              <td className="px-3 py-2.5">{s.replenishWaiting}</td>
            </tr>
          ))}
        </DataTable>
        {waiting.length > 0 && (
          <div className="flex flex-col gap-2">
            <p className="m-0 text-sm text-ink-muted">頼んだ補充が届かないとわかったら、その品種の待ちを 0 に戻せます。戻すと、次の判断で、足りない数をまた頼みます。</p>
            <div className="flex flex-wrap gap-2">
              {waiting.map((s) => (
                <button key={s.variety} type="button" disabled={resetBlocked !== null || sending} onClick={() => setResetting(s.variety)} className={plainButton}>
                  {s.variety} の補充の待ち（{s.replenishWaiting}個）を 0 に戻す
                </button>
              ))}
            </div>
            {resetBlocked !== null && <p className="m-0 text-[13px] text-ink-muted">{resetBlocked}</p>}
          </div>
        )}
      </section>

      {(station.emptyPlates.length > 0 || station.plateRequests.length > 0) && <PlateSections station={station} />}

      <section aria-labelledby="items-title" className={section}>
        <div className="flex flex-wrap items-center justify-between gap-3">
          <h2 id="items-title" className="m-0 text-lg font-bold">
            ステーションにある消耗品
          </h2>
          <div role="group" aria-label="表示する消耗品" className="flex overflow-hidden rounded-lg border border-control-border bg-white">
            {(
              [
                [false, 'すべて'],
                [true, `要確認だけ（${checkCount}）`],
              ] as const
            ).map(([value, label]) => (
              <button
                key={label}
                type="button"
                aria-pressed={checkOnly === value}
                onClick={() => setCheckOnly(value)}
                className={`min-h-11 px-4 text-sm font-bold focus-visible:outline-3 focus-visible:-outline-offset-3 focus-visible:outline-focus ${checkOnly === value ? 'bg-graphite text-white' : 'bg-white text-graphite'}`}
              >
                {label}
              </button>
            ))}
          </div>
        </div>
        <BlockedNote text={fixBlocked} />
        {noticeOf('items')}
        {shown.length === 0 ? (
          <p className="m-0 py-2 text-[15px] text-ink-muted">{checkOnly ? '要確認の消耗品はありません。' : 'ステーションに消耗品はありません。'}</p>
        ) : (
          <DataTable columns={['ID', '品種', '新品・中古品', '入庫した日時', '状態']} buttons="操作" minWidth="min-w-[820px]">
            {shown.map((i) => {
              const check = i.state.kind === 'needsCheck';
              const blocked = isShipmentRequested(i) ? cancelBlocked : (fixBlocked ?? shipBlockedReason(i, permissions));
              return (
                <tr key={i.id} className={`border-b border-disabled-border align-top ${check ? 'bg-white' : ''}`}>
                  <td className="px-3 py-2.5 font-number text-[17px] font-semibold">{i.id}</td>
                  <td className="px-3 py-2.5 font-bold">{i.variety ?? '不明'}</td>
                  <td className="px-3 py-2.5">{i.condition ?? '不明'}</td>
                  <td className="px-3 py-2.5 font-number text-base font-medium">{dateTimeOf(i.receivedAt)}</td>
                  <td className={`px-3 py-2.5 font-bold ${check ? 'text-attention' : i.state.kind === 'available' ? 'text-running' : 'text-graphite'}`}>{stateLabel(i.state)}</td>
                  <td className="px-3 py-1.5">
                    <div className="flex justify-end gap-2">
                      {check && (
                        <button type="button" disabled={fixBlocked !== null || sending} onClick={() => setFixing(i.id)} className={darkButton}>
                          確かめて直す
                        </button>
                      )}
                      {isShipmentRequested(i) ? (
                        <button type="button" disabled={cancelBlocked !== null || sending} onClick={() => setCanceling(i.id)} className={plainButton}>
                          出庫の頼みを取り消す
                        </button>
                      ) : (
                        <button type="button" disabled={blocked !== null || sending} onClick={() => setShipping(i.id)} className={plainButton}>
                          出庫する
                        </button>
                      )}
                    </div>
                    {blocked !== null && fixBlocked === null && <p className="m-0 mt-1 ml-auto max-w-60 text-right text-[13px] text-ink-muted">{blocked}</p>}
                  </td>
                </tr>
              );
            })}
          </DataTable>
        )}
      </section>

      {shipping !== null && (
        <ConfirmDialog
          title={`${shipping.target.id} を出庫しますか？`}
          body={shipNote(shipping.target)}
          confirmLabel="出庫する"
          tone="neutral"
          blocked={sendBlockedReason(fixBlocked ?? shipBlockedReason(shipping.target, permissions), null, sending)}
          onConfirm={() => {
            setShipping(null);
            void send('items', () => onShip(station.id, shipping.key));
          }}
          onCancel={() => setShipping(null)}
        />
      )}
      {canceling !== null && (
        <ConfirmDialog
          title={`${canceling.target.id} の出庫の頼みを取り消しますか？`}
          body="頼んだ出庫が行われないとわかったときに使います。ステーションへは取り消しを知らせないので、先に、ステーションが出さないことを確かめてください。取り消すと、また届けたり、もう一度出庫を頼んだりできます。"
          confirmLabel="頼みを取り消す"
          tone="neutral"
          blocked={sendBlockedReason(cancelBlocked, null, sending)}
          onConfirm={() => {
            setCanceling(null);
            void send('items', () => onCancelShipment(station.id, canceling.key));
          }}
          onCancel={() => setCanceling(null)}
        />
      )}
      {fixing !== null && (
        <FixDialog
          item={fixing.target}
          varieties={varieties}
          blocked={sendBlockedReason(fixBlocked, null, sending)}
          onSave={(fix) => {
            setFixing(null);
            void send('items', () => onFix(station.id, fixing.key, fix));
          }}
          onCancel={() => setFixing(null)}
        />
      )}
      {resetting !== null && (
        <ConfirmDialog
          title={`${resetting.target.variety} の補充の待ちを 0 に戻しますか？`}
          body={`補充を頼んで、まだ入っていない数（${resetting.target.replenishWaiting}個）を 0 に戻します。頼んだ補充が届かないとわかったときに使います。戻すと、次の判断で、足りない数をまた頼みます。`}
          confirmLabel="0 に戻す"
          tone="neutral"
          blocked={sendBlockedReason(resetBlocked, null, sending)}
          onConfirm={() => {
            setResetting(null);
            void send('summary', () => onResetReplenishment(resetting.key));
          }}
          onCancel={() => setResetting(null)}
        />
      )}
    </>
  );
}

function FixDialog({
  item,
  varieties,
  blocked,
  onSave,
  onCancel,
}: {
  readonly item: StationItem;
  readonly varieties: readonly string[];
  /** 今は送れないわけ（送れるなら null）。 */
  readonly blocked: string | null;
  readonly onSave: (fix: Fix) => void;
  readonly onCancel: () => void;
}) {
  const [fix, setFix] = useState<Fix>({ variety: '', condition: null });
  return (
    <FormDialog title={`要確認の消耗品を直す：${item.id}`} onCancel={onCancel}>
      <p className={note}>{item.state.kind === 'needsCheck' ? item.state.reason : ''}現物を確かめて、品種と、新品か中古品かを選んでください。</p>
      <Choice label="品種" value={fix.variety} options={varieties} onChange={(variety) => setFix((f) => ({ ...f, variety }))} />
      <ConditionChoice value={fix.condition} onChange={(condition) => setFix((f) => ({ ...f, condition }))} />
      <FormFooter blocked={blocked} problem={fixProblem(fix)} saveLabel="直して、要確認を外す" onCancel={onCancel} onSave={() => onSave(fix)} />
    </FormDialog>
  );
}

const plateTone: Record<StationPlateRow['tone'], string> = {
  ok: 'text-running',
  quiet: 'text-ink-muted',
  attention: 'text-attention',
};

/** プレートを扱うステーションの、空のプレートの枚数と、頼んでいるプレート。 */
function PlateSections({ station }: { readonly station: StationInventory }) {
  return (
    <div className="flex flex-wrap gap-4">
      <section aria-labelledby="empty-plate-title" className={`${section} flex-[1_1_260px]`}>
        <h2 id="empty-plate-title" className="m-0 text-lg font-bold">
          空のプレート
        </h2>
        <p className="m-0 text-sm text-ink-muted">ステーションが知らせてきた枚数です（人が足したり抜いたりしたときも）。</p>
        <DataTable columns={['プレートの種類', '枚数']} minWidth="min-w-0">
          {station.emptyPlates.map((e) => (
            <tr key={e.plateType} className="border-b border-disabled-border">
              <td className="px-3 py-2.5 font-bold">{e.plateType}</td>
              <td className="px-3 py-2.5 font-number text-[17px] font-semibold">{e.count}</td>
            </tr>
          ))}
        </DataTable>
        {station.emptyPlates.length === 0 && <p className="m-0 text-sm text-ink-muted">まだ枚数の知らせが届いていません。</p>}
      </section>

      <section aria-labelledby="plate-request-title" className={`${section} flex-[2_1_480px]`}>
        <h2 id="plate-request-title" className="m-0 text-lg font-bold">
          頼んでいるプレート
        </h2>
        <p className="m-0 text-sm text-ink-muted">
          装置の置き場所が空くと、システムがステーションにプレートを頼みます。作れると応答するか、できた知らせが来たら、AGV を向かわせます。
        </p>
        <DataTable columns={['頼んだ日時', '届け先', '載せる品種と個数', '様子']} minWidth="min-w-[560px]">
          {station.plateRequests.map((r) => (
            <tr key={r.request} className="border-b border-disabled-border align-top">
              <td className="px-3 py-2.5 font-number text-base font-medium">{dateTimeOf(r.requestedAt)}</td>
              <td className="px-3 py-2.5">{r.to}</td>
              <td className="px-3 py-2.5">{r.contents}</td>
              <td className="px-3 py-2.5">
                <div className={`font-bold ${plateTone[r.tone]}`}>{r.state}</div>
                {r.note !== null && <div className="text-xs text-ink-muted">{r.note}</div>}
              </td>
            </tr>
          ))}
        </DataTable>
        {station.plateRequests.length === 0 && <p className="m-0 py-3 text-sm text-ink-muted">頼んでいるプレートはありません。</p>}
      </section>
    </div>
  );
}
