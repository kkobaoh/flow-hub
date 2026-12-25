import { useState } from 'react';
import { ConfirmDialog } from '../../../shared/components/ConfirmDialog';
import { DataTable } from '../../../shared/components/DataTable';
import { Choice, darkButton, FormDialog, FormFooter, note, plainButton, section } from '../../../shared/components/forms';
import { BlockedNote, Notice } from '../../../shared/components/Notice';
import { dateTimeOf } from '../../../shared/utils/dateTime';
import { offlineText, sendBlockedReason } from '../../../shared/utils/sendBlocked';
import type { AreaCommand } from '../../../shared/utils/useCommand';
import { useOpenTarget } from '../../../shared/utils/useOpenTarget';
import type { Permissions } from '../../auth/permissions';
import { ConditionChoice } from '../ConditionChoice';
import type { EquipmentId } from '../equipment';
import {
  cancelShipmentBlockedReason,
  fixBlockedReason,
  fixProblem,
  isShipmentRequested,
  shipBlockedReason,
  shipNote,
  sortStationItems,
  stateLabel,
  type Fix,
  type StationInventory,
  type StationItem,
} from '../station';

export interface ItemsSectionProps {
  readonly station: StationInventory;
  readonly varieties: readonly string[];
  readonly permissions: Permissions;
  readonly offline: boolean;
  readonly command: AreaCommand;
  /** 出庫を頼む（確かめる画面で選んだあと）。受け付けたら null、断られたら理由の文を返す。 */
  readonly onShip: (station: EquipmentId, item: string) => Promise<string | null>;
  /** 出庫の頼みを取り消す（確かめる画面で選んだあと）。受け付けたら null、断られたら理由の文を返す。 */
  readonly onCancelShipment: (station: EquipmentId, item: string) => Promise<string | null>;
  /** 要確認の消耗品を直す。受け付けたら null、断られたら理由の文を返す。 */
  readonly onFix: (station: EquipmentId, item: string, fix: Fix) => Promise<string | null>;
}

const OFFLINE = offlineText('出庫も、要確認を直すこともできません');

/** ステーションにある消耗品と、出庫、出庫の頼みの取り消し、要確認の消耗品を直す。 */
export function ItemsSection({ station, varieties, permissions, offline, command, onShip, onCancelShipment, onFix }: ItemsSectionProps) {
  const [checkOnly, setCheckOnly] = useState(false);
  const itemOf = (id: string) => station.items.find((i) => i.id === id);
  // 確かめる画面・直す画面の相手（出庫する、出庫の頼みを取り消す、直す消耗品と、待ちを 0 に戻す品種）
  const [shipping, setShipping] = useOpenTarget(itemOf, (id) =>
    command.setNotice(`${id} は、もうこのステーションにありません（ほかの画面で出庫したか、運ばれたかもしれません）。出庫しませんでした。`),
  );
  const [canceling, setCanceling] = useOpenTarget(
    (id: string) => {
      const item = itemOf(id);
      return item !== undefined && isShipmentRequested(item) ? item : undefined;
    },
    (id) => command.setNotice(`${id} は、もう出庫を頼んでいません（出たか、ほかの画面で取り消したかもしれません）。取り消しませんでした。`),
  );
  const [fixing, setFixing] = useOpenTarget(itemOf, (id) =>
    command.setNotice(`${id} は、もうこのステーションにありません（ほかの画面で出庫したか、運ばれたかもしれません）。直しませんでした。`),
  );
  const items = sortStationItems(station.items);
  const checkCount = items.filter((i) => i.state.kind === 'needsCheck').length;
  const shown = checkOnly ? items.filter((i) => i.state.kind === 'needsCheck') : items;
  const fixBlocked = fixBlockedReason(permissions) ?? (offline ? OFFLINE : null);
  const cancelBlocked = cancelShipmentBlockedReason(permissions, offline);

  return (
    <>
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
        <Notice text={command.notice} />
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
                        <button type="button" disabled={fixBlocked !== null || command.sending} onClick={() => setFixing(i.id)} className={darkButton}>
                          確かめて直す
                        </button>
                      )}
                      {isShipmentRequested(i) ? (
                        <button type="button" disabled={cancelBlocked !== null || command.sending} onClick={() => setCanceling(i.id)} className={plainButton}>
                          出庫の頼みを取り消す
                        </button>
                      ) : (
                        <button type="button" disabled={blocked !== null || command.sending} onClick={() => setShipping(i.id)} className={plainButton}>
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
          blocked={sendBlockedReason(fixBlocked ?? shipBlockedReason(shipping.target, permissions), null, command.sending)}
          onConfirm={() => {
            setShipping(null);
            command.send(() => onShip(station.id, shipping.key));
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
          blocked={sendBlockedReason(cancelBlocked, null, command.sending)}
          onConfirm={() => {
            setCanceling(null);
            command.send(() => onCancelShipment(station.id, canceling.key));
          }}
          onCancel={() => setCanceling(null)}
        />
      )}
      {fixing !== null && (
        <FixDialog
          item={fixing.target}
          varieties={varieties}
          blocked={sendBlockedReason(fixBlocked, null, command.sending)}
          onSave={(fix) => {
            setFixing(null);
            command.send(() => onFix(station.id, fixing.key, fix));
          }}
          onCancel={() => setFixing(null)}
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
