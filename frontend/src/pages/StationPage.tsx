import { useEffect, useId, useRef, useState } from 'react';
import { dateTimeOf } from '../shared/utils/dateTime';
import type { EquipmentId } from '../features/tool/equipment';
import { ConfirmDialog } from '../shared/components/ConfirmDialog';
import { byIdNumber } from '../shared/utils/listing';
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
  type Condition,
  type Fix,
  type StationInventory,
  type StationPlateRow,
  type StationItem,
  type StockSummary,
} from '../features/tool/station';
import { useCommand } from '../shared/utils/useCommand';
import { darkButton, plainButton, section } from '../shared/components/forms';
import { useEditing } from '../shared/utils/editing';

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

const OFFLINE = 'サーバーとつながっていないので、出庫も、要確認を直すこともできません。';

const th = 'border-b border-line px-3 py-2 text-left font-bold text-ink-muted';

/** 出す ステーション：指定したものがあればそれ、なければ番号がいちばん小さいもの。 */
function chooseStation(stations: readonly StationInventory[], wanted: string | null): StationInventory | null {
  return stations.find((s) => s.id === wanted) ?? [...stations].sort((a, b) => byIdNumber(a.id, b.id))[0] ?? null;
}

/** ステーションの在庫（docs/screens.md の「4 ステーションの在庫」）。品種ごとの数、補充の待ちを 0 に戻す、出庫とその取り消し、要確認の消耗品を直す。 */
export function StationPage({ stations, selected, varieties, permissions, offline, onSelect, onShip, onCancelShipment, onFix, onResetReplenishment }: StationPageProps) {
  const [checkOnly, setCheckOnly] = useState(false);
  const [shipping, setShipping] = useState<StationItem | null>(null);
  // 出庫の頼みを取り消す消耗品も、直す消耗品も、ID だけ持ち、描くたびと送るときに今の様子から引き直す（開いた時点の写しで送らない）
  const [canceling, setCanceling] = useState<string | null>(null);
  const [fixing, setFixing] = useState<string | null>(null);
  // 待ちを 0 に戻す品種も名前だけ持ち、描くたびと送るときに今の待ちの数を引き直す
  const [resetting, setResetting] = useState<string | null>(null);
  // 送って結果を待っているあいだは、ほかの操作も押せなくする。断られたら、理由を操作した一覧の上に出す（次に送ったら消す）
  const { sending, notice, setNotice, send: run } = useCommand<{ readonly area: NoticeArea; readonly text: string }>();
  const send = (area: NoticeArea, operation: () => Promise<string | null>) =>
    run(async () => {
      const text = await operation();
      return text === null ? null : { area, text };
    });
  const noticeOf = (area: NoticeArea) =>
    notice !== null && notice.area === area ? (
      <p role="alert" className="m-0 text-sm font-bold text-attention">
        {notice.text}
      </p>
    ) : null;
  const station = chooseStation(stations, selected);
  if (station === null) {
    return <p className="m-0 rounded-[10px] border border-line bg-paper p-5 text-[15px] text-ink-muted">登録してあるステーションはありません。ステーションは、消耗品の構成の画面で加えます。</p>;
  }
  const items = sortStationItems(station.items);
  const checkCount = items.filter((i) => i.state.kind === 'needsCheck').length;
  const shown = checkOnly ? items.filter((i) => i.state.kind === 'needsCheck') : items;
  const fixBlocked = fixBlockedReason(permissions) ?? (offline ? OFFLINE : null);
  const waiting = station.summary.filter((s) => s.replenishWaiting > 0);
  const resetBlocked = replenishmentResetBlockedReason(permissions, offline);
  // 出庫を確かめているあいだも、消耗品は今の様子から引き直す（開いた時点の写しで送らない）。なくなったら閉じて知らせる
  const shippingNow = shipping === null ? null : (station.items.find((i) => i.id === shipping.id) ?? null);
  if (shipping !== null && shippingNow === null) {
    setShipping(null);
    setNotice({ area: 'items', text: `${shipping.id} は、もうこのステーションにありません（ほかの画面で出庫したか、運ばれたかもしれません）。出庫しませんでした。` });
  }
  const cancelingNow = canceling === null ? null : (station.items.find((i) => i.id === canceling && isShipmentRequested(i)) ?? null);
  if (canceling !== null && cancelingNow === null) {
    setCanceling(null);
    setNotice({ area: 'items', text: `${canceling} は、もう出庫を頼んでいません（出たか、ほかの画面で取り消したかもしれません）。取り消しませんでした。` });
  }
  const cancelBlocked = cancelShipmentBlockedReason(permissions, offline);
  const cancelDialogBlocked = cancelBlocked ?? (sending ? '送って、結果を待っています。' : null);
  const fixingNow = fixing === null ? null : (station.items.find((i) => i.id === fixing) ?? null);
  if (fixing !== null && fixingNow === null) {
    setFixing(null);
    setNotice({ area: 'items', text: `${fixing} は、もうこのステーションにありません（ほかの画面で出庫したか、運ばれたかもしれません）。直しませんでした。` });
  }
  const shipBlocked = shippingNow === null ? null : (fixBlocked ?? shipBlockedReason(shippingNow, permissions) ?? (sending ? '送って、結果を待っています。' : null));
  const resettingNow: StockSummary | null = resetting === null ? null : (waiting.find((s) => s.variety === resetting) ?? null);
  if (resetting !== null && resettingNow === null) {
    setResetting(null);
    setNotice({ area: 'summary', text: `${resetting} の補充の待ちは、もうありません（補充が入ったか、ほかの画面で 0 に戻したかもしれません）。0 に戻しませんでした。` });
  }
  const resetDialogBlocked = resettingNow === null ? null : (resetBlocked ?? (sending ? '送って、結果を待っています。' : null));

  return (
    <>
      {stations.length > 1 ? (
        <label className="flex items-center gap-2 self-start text-sm font-bold">
          ステーション
          <select
            value={station.id}
            onChange={(e) => onSelect(e.target.value as EquipmentId)}
            className="min-h-11 min-w-[220px] rounded-lg border border-control-border bg-white px-2.5 text-[15px] font-normal focus-visible:outline-3 focus-visible:outline-focus"
          >
            {[...stations]
              .sort((a, b) => byIdNumber(a.id, b.id))
              .map((s) => (
                <option key={s.id} value={s.id}>
                  {s.id}（受け渡しパネル {s.panel}）
                </option>
              ))}
          </select>
        </label>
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
        <div className="relative overflow-x-auto">
          <table className="w-full min-w-[560px] border-collapse text-sm">
            <thead>
              <tr>
                <th scope="col" className={th}>
                  品種
                </th>
                <th scope="col" className={th}>
                  届けられる新品
                </th>
                <th scope="col" className={th}>
                  届ける予約あり
                </th>
                <th scope="col" className={th}>
                  補充を頼んで、まだ入っていない
                </th>
              </tr>
            </thead>
            <tbody>
              {station.summary.map((s) => (
                <tr key={s.variety} className="border-b border-disabled-border font-number text-[17px] font-semibold">
                  <td className="px-3 py-2.5 font-sans text-sm font-bold">{s.variety}</td>
                  <td className="px-3 py-2.5">{s.available}</td>
                  <td className="px-3 py-2.5">{s.reserved}</td>
                  <td className="px-3 py-2.5">{s.replenishWaiting}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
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
        {fixBlocked !== null && <p className="m-0 text-sm font-bold">{fixBlocked}</p>}
        {noticeOf('items')}
        {shown.length === 0 ? (
          <p className="m-0 py-2 text-[15px] text-ink-muted">{checkOnly ? '要確認の消耗品はありません。' : 'ステーションに消耗品はありません。'}</p>
        ) : (
          <div className="relative overflow-x-auto">
            <table className="w-full min-w-[820px] border-collapse text-sm">
              <thead>
                <tr>
                  <th scope="col" className={th}>
                    ID
                  </th>
                  <th scope="col" className={th}>
                    品種
                  </th>
                  <th scope="col" className={th}>
                    新品・中古品
                  </th>
                  <th scope="col" className={th}>
                    入庫した日時
                  </th>
                  <th scope="col" className={th}>
                    状態
                  </th>
                  <th scope="col" className={th}>
                    <span className="sr-only">操作</span>
                  </th>
                </tr>
              </thead>
              <tbody>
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
                            <button type="button" disabled={blocked !== null || sending} onClick={() => setShipping(i)} className={plainButton}>
                              出庫する
                            </button>
                          )}
                        </div>
                        {blocked !== null && fixBlocked === null && <p className="m-0 mt-1 ml-auto max-w-60 text-right text-[13px] text-ink-muted">{blocked}</p>}
                      </td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </div>
        )}
      </section>

      {shippingNow !== null && (
        <ConfirmDialog
          title={`${shippingNow.id} を出庫しますか？`}
          body={shipNote(shippingNow)}
          confirmLabel="出庫する"
          tone="neutral"
          blocked={shipBlocked}
          onConfirm={() => {
            if (shipBlocked !== null) return;
            const item = shippingNow.id;
            setShipping(null);
            void send('items', () => onShip(station.id, item));
          }}
          onCancel={() => setShipping(null)}
        />
      )}
      {cancelingNow !== null && (
        <ConfirmDialog
          title={`${cancelingNow.id} の出庫の頼みを取り消しますか？`}
          body="頼んだ出庫が行われないとわかったときに使います。ステーションへは取り消しを知らせないので、先に、ステーションが出さないことを確かめてください。取り消すと、また届けたり、もう一度出庫を頼んだりできます。"
          confirmLabel="頼みを取り消す"
          tone="neutral"
          blocked={cancelDialogBlocked}
          onConfirm={() => {
            if (cancelDialogBlocked !== null) return;
            const item = cancelingNow.id;
            setCanceling(null);
            void send('items', () => onCancelShipment(station.id, item));
          }}
          onCancel={() => setCanceling(null)}
        />
      )}
      {fixingNow !== null && (
        <FixDialog
          item={fixingNow}
          varieties={varieties}
          onSave={(fix) => {
            const item = fixingNow.id;
            setFixing(null);
            void send('items', () => onFix(station.id, item, fix));
          }}
          onCancel={() => setFixing(null)}
        />
      )}
      {resettingNow !== null && (
        <ConfirmDialog
          title={`${resettingNow.variety} の補充の待ちを 0 に戻しますか？`}
          body={`補充を頼んで、まだ入っていない数（${resettingNow.replenishWaiting}個）を 0 に戻します。頼んだ補充が届かないとわかったときに使います。戻すと、次の判断で、足りない数をまた頼みます。`}
          confirmLabel="0 に戻す"
          tone="neutral"
          blocked={resetDialogBlocked}
          onConfirm={() => {
            if (resetDialogBlocked !== null) return;
            const variety = resettingNow.variety;
            setResetting(null);
            void send('summary', () => onResetReplenishment(variety));
          }}
          onCancel={() => setResetting(null)}
        />
      )}
    </>
  );
}

function FixDialog({ item, varieties, onSave, onCancel }: { readonly item: StationItem; readonly varieties: readonly string[]; readonly onSave: (fix: Fix) => void; readonly onCancel: () => void }) {
  const titleId = useId();
  const varietyId = useId();
  const [fix, setFix] = useState<Fix>({ variety: '', condition: null });
  const firstRef = useRef<HTMLSelectElement>(null);
  useEditing();
  const problem = fixProblem(fix);

  useEffect(() => {
    firstRef.current?.focus();
  }, []);

  return (
    <div className="fixed inset-0 z-50 flex items-center justify-center bg-graphite/55 p-4">
      <div
        role="dialog"
        aria-modal="true"
        aria-labelledby={titleId}
        onKeyDown={(e) => {
          if (e.key === 'Escape') {
            onCancel();
          }
        }}
        className="flex w-full max-w-[480px] flex-col gap-4 rounded-xl bg-paper p-6 text-graphite"
      >
        <h2 id={titleId} className="m-0 text-xl font-bold">
          要確認の消耗品を直す：<span className="font-number">{item.id}</span>
        </h2>
        <p className="m-0 text-sm text-ink-muted">
          {item.state.kind === 'needsCheck' ? item.state.reason : ''}現物を確かめて、品種と、新品か中古品かを選んでください。
        </p>
        <div className="flex flex-wrap gap-4">
          <div className="flex flex-col gap-1.5">
            <label htmlFor={varietyId} className="text-sm font-bold">
              品種
            </label>
            <select
              ref={firstRef}
              id={varietyId}
              value={fix.variety}
              onChange={(e) => setFix((f) => ({ ...f, variety: e.target.value }))}
              className="min-h-11 min-w-[200px] rounded-lg border border-control-border bg-white px-2.5 text-[15px] focus-visible:outline-3 focus-visible:outline-focus"
            >
              <option value="">選ぶ</option>
              {varieties.map((v) => (
                <option key={v} value={v}>
                  {v}
                </option>
              ))}
            </select>
          </div>
          <fieldset className="m-0 flex flex-col gap-1.5 border-0 p-0">
            <legend className="p-0 text-sm font-bold">新品・中古品</legend>
            <div className="flex gap-4">
              {(['新品', '中古品'] as const satisfies readonly Condition[]).map((c) => (
                <label key={c} className="flex min-h-11 items-center gap-1.5 text-[15px]">
                  <input
                    type="radio"
                    name={`${titleId}-condition`}
                    value={c}
                    checked={fix.condition === c}
                    onChange={() => setFix((f) => ({ ...f, condition: c }))}
                    className="size-5 accent-graphite"
                  />
                  {c}
                </label>
              ))}
            </div>
          </fieldset>
        </div>
        {problem !== null && <p className="m-0 text-sm text-ink-muted">{problem}</p>}
        <div className="flex flex-wrap justify-end gap-2">
          <button type="button" onClick={onCancel} className={plainButton}>
            やめる
          </button>
          <button type="button" disabled={problem !== null} onClick={() => onSave(fix)} className={darkButton}>
            直して、要確認を外す
          </button>
        </div>
      </div>
    </div>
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
        <table className="w-full border-collapse text-sm">
          <thead>
            <tr>
              <th scope="col" className={th}>
                プレートの種類
              </th>
              <th scope="col" className={th}>
                枚数
              </th>
            </tr>
          </thead>
          <tbody>
            {station.emptyPlates.map((e) => (
              <tr key={e.plateType} className="border-b border-disabled-border">
                <td className="px-3 py-2.5 font-bold">{e.plateType}</td>
                <td className="px-3 py-2.5 font-number text-[17px] font-semibold">{e.count}</td>
              </tr>
            ))}
          </tbody>
        </table>
        {station.emptyPlates.length === 0 && <p className="m-0 text-sm text-ink-muted">まだ枚数の知らせが届いていません。</p>}
      </section>

      <section aria-labelledby="plate-request-title" className={`${section} flex-[2_1_480px]`}>
        <h2 id="plate-request-title" className="m-0 text-lg font-bold">
          頼んでいるプレート
        </h2>
        <p className="m-0 text-sm text-ink-muted">
          装置の置き場所が空くと、システムがステーションにプレートを頼みます。作れると応答するか、できた知らせが来たら、AGV を向かわせます。
        </p>
        <div className="overflow-x-auto">
          <table className="w-full min-w-[560px] border-collapse text-sm">
            <thead>
              <tr>
                <th scope="col" className={th}>
                  頼んだ日時
                </th>
                <th scope="col" className={th}>
                  届け先
                </th>
                <th scope="col" className={th}>
                  載せる品種と個数
                </th>
                <th scope="col" className={th}>
                  様子
                </th>
              </tr>
            </thead>
            <tbody>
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
            </tbody>
          </table>
          {station.plateRequests.length === 0 && <p className="m-0 py-3 text-sm text-ink-muted">頼んでいるプレートはありません。</p>}
        </div>
      </section>
    </div>
  );
}
