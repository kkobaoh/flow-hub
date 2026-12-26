import { conditionLabel } from '../station';
import { say } from '../../../shared/i18n/language';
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

const offlineNote = () => offlineText(say({ ja: '出庫も、要確認を直すこともできません', en: 'consumables cannot be shipped or corrected' }));

/** ステーションにある消耗品と、出庫、出庫の頼みの取り消し、要確認の消耗品を直す。 */
export function ItemsSection({ station, varieties, permissions, offline, command, onShip, onCancelShipment, onFix }: ItemsSectionProps) {
  const [checkOnly, setCheckOnly] = useState(false);
  const itemOf = (id: string) => station.items.find((i) => i.id === id);
  // 確かめる画面・直す画面の相手（出庫する、出庫の頼みを取り消す、直す消耗品と、待ちを 0 に戻す品種）
  const [shipping, setShipping] = useOpenTarget(itemOf, (id) =>
    command.setNotice(say({ ja: `${id} は、もうこのステーションにありません（ほかの画面で出庫したか、運ばれたかもしれません）。出庫しませんでした。`, en: `${id} is no longer at this station (it may have been shipped on another screen or transported). It was not shipped.` })),
  );
  const [canceling, setCanceling] = useOpenTarget(
    (id: string) => {
      const item = itemOf(id);
      return item !== undefined && isShipmentRequested(item) ? item : undefined;
    },
    (id) => command.setNotice(say({ ja: `${id} は、もう出庫を頼んでいません（出たか、ほかの画面で取り消したかもしれません）。取り消しませんでした。`, en: `No shipment is requested for ${id} any more (it may have been shipped, or canceled on another screen). Nothing was canceled.` })),
  );
  const [fixing, setFixing] = useOpenTarget(itemOf, (id) =>
    command.setNotice(say({ ja: `${id} は、もうこのステーションにありません（ほかの画面で出庫したか、運ばれたかもしれません）。直しませんでした。`, en: `${id} is no longer at this station (it may have been shipped on another screen or transported). It was not corrected.` })),
  );
  const items = sortStationItems(station.items);
  const checkCount = items.filter((i) => i.state.kind === 'needsCheck').length;
  const shown = checkOnly ? items.filter((i) => i.state.kind === 'needsCheck') : items;
  const fixBlocked = fixBlockedReason(permissions) ?? (offline ? offlineNote() : null);
  const cancelBlocked = cancelShipmentBlockedReason(permissions, offline);

  return (
    <>
      <section aria-labelledby="items-title" className={section}>
        <div className="flex flex-wrap items-center justify-between gap-3">
          <h2 id="items-title" className="m-0 text-lg font-bold">
            {say({ ja: 'ステーションにある消耗品', en: 'Consumables at the station' })}
          </h2>
          <div role="group" aria-label={say({ ja: '表示する消耗品', en: 'Consumables to show' })} className="flex overflow-hidden rounded-lg border border-control-border bg-white">
            {(
              [
                [false, say({ ja: 'すべて', en: 'All' })],
                [true, say({ ja: `要確認だけ（${checkCount}）`, en: `Needs checking only (${checkCount})` })],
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
          <p className="m-0 py-2 text-[15px] text-ink-muted">{checkOnly ? say({ ja: '要確認の消耗品はありません。', en: 'No consumables need checking.' }) : say({ ja: 'ステーションに消耗品はありません。', en: 'There are no consumables at the station.' })}</p>
        ) : (
          <DataTable columns={['ID', say({ ja: '品種', en: 'Variety' }), say({ ja: '新品・中古品', en: 'New or used' }), say({ ja: '入庫した日時', en: 'Received' }), say({ ja: '状態', en: 'Status' })]} buttons={say({ ja: '操作', en: 'Actions' })} minWidth="min-w-[820px]">
            {shown.map((i) => {
              const check = i.state.kind === 'needsCheck';
              const blocked = isShipmentRequested(i) ? cancelBlocked : (fixBlocked ?? shipBlockedReason(i, permissions));
              return (
                <tr key={i.id} className={`border-b border-disabled-border align-top ${check ? 'bg-white' : ''}`}>
                  <td className="px-3 py-2.5 font-number text-[17px] font-semibold">{i.id}</td>
                  <td className="px-3 py-2.5 font-bold">{i.variety ?? say({ ja: '不明', en: 'Unknown' })}</td>
                  <td className="px-3 py-2.5">{i.condition !== null ? conditionLabel[i.condition] : say({ ja: '不明', en: 'Unknown' })}</td>
                  <td className="px-3 py-2.5 font-number text-base font-medium">{dateTimeOf(i.receivedAt)}</td>
                  <td className={`px-3 py-2.5 font-bold ${check ? 'text-attention' : i.state.kind === 'available' ? 'text-running' : 'text-graphite'}`}>{stateLabel(i.state)}</td>
                  <td className="px-3 py-1.5">
                    <div className="flex justify-end gap-2">
                      {check && (
                        <button type="button" disabled={fixBlocked !== null || command.sending} onClick={() => setFixing(i.id)} className={darkButton}>
                          {say({ ja: '確かめて直す', en: 'Check and correct' })}
                        </button>
                      )}
                      {isShipmentRequested(i) ? (
                        <button type="button" disabled={cancelBlocked !== null || command.sending} onClick={() => setCanceling(i.id)} className={plainButton}>
                          {say({ ja: '出庫の頼みを取り消す', en: 'Cancel shipment request' })}
                        </button>
                      ) : (
                        <button type="button" disabled={blocked !== null || command.sending} onClick={() => setShipping(i.id)} className={plainButton}>
                          {say({ ja: '出庫する', en: 'Ship' })}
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
          title={say({ ja: `${shipping.target.id} を出庫しますか？`, en: `Ship ${shipping.target.id}?` })}
          body={shipNote(shipping.target)}
          confirmLabel={say({ ja: '出庫する', en: 'Ship' })}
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
          title={say({ ja: `${canceling.target.id} の出庫の頼みを取り消しますか？`, en: `Cancel the shipment request for ${canceling.target.id}?` })}
          body={say({ ja: '頼んだ出庫が行われないとわかったときに使います。ステーションへは取り消しを知らせないので、先に、ステーションが出さないことを確かめてください。取り消すと、また届けたり、もう一度出庫を頼んだりできます。', en: 'Use this when you know the requested shipment will not happen. The station is not told about the cancellation, so first make sure the station will not release it. After canceling, it can be delivered, or its shipment requested again.' })}
          confirmLabel={say({ ja: '頼みを取り消す', en: 'Cancel request' })}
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
    <FormDialog title={say({ ja: `要確認の消耗品を直す：${item.id}`, en: `Correct a consumable that needs checking: ${item.id}` })} onCancel={onCancel}>
      <p className={note}>{say({ ja: `${item.state.kind === 'needsCheck' ? item.state.reason : ''}現物を確かめて、品種と、新品か中古品かを選んでください。`, en: `${item.state.kind === 'needsCheck' ? item.state.reason : ''}Check the actual item, then choose its variety and whether it is new or used.` })}</p>
      <Choice label={say({ ja: '品種', en: 'Variety' })} value={fix.variety} options={varieties} onChange={(variety) => setFix((f) => ({ ...f, variety }))} />
      <ConditionChoice value={fix.condition} onChange={(condition) => setFix((f) => ({ ...f, condition }))} />
      <FormFooter blocked={blocked} problem={fixProblem(fix)} saveLabel={say({ ja: '直して、要確認を外す', en: 'Correct and clear the check' })} onCancel={onCancel} onSave={() => onSave(fix)} />
    </FormDialog>
  );
}
