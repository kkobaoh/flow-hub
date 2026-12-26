import { conditionLabel } from '../station';
import { say, together } from '../../../shared/i18n/language';
import { useState } from 'react';
import { field, note, wideDarkButton as darkButton, widePlainButton as plainButton, wideSection as section } from '../../../shared/components/forms';
import { Notice } from '../../../shared/components/Notice';
import { sortById } from '../../../shared/utils/listing';
import { offlineText } from '../../../shared/utils/sendBlocked';
import { useCommand } from '../../../shared/utils/useCommand';
import type { Permissions } from '../../auth/permissions';
import { cancelNominationBlockedReason, editBlockedReason, locationLabel, manualOffline, nominateBlockedReason, type ConsumableRecord } from '../consumables';
import type { DeviceInside } from '../devices';

/** 開いている消耗品の所在と予約。指名し、記録を直す・消す画面を開く。 */
export function ConsumableDetail({
  record: r,
  devices,
  permissions,
  offline,
  manualSending,
  onNominate,
  onCancelNomination,
  onEditRecord,
  onDeleteRecord,
}: {
  readonly record: ConsumableRecord;
  readonly devices: readonly DeviceInside[];
  readonly permissions: Permissions;
  readonly offline: boolean;
  readonly onNominate: (id: string, device: string) => Promise<string | null>;
  readonly onCancelNomination: (id: string) => Promise<string | null>;
  /** 在庫の手入力を送って、結果を待っている。 */
  readonly manualSending: boolean;
  readonly onEditRecord: () => void;
  readonly onDeleteRecord: () => void;
}) {
  const [device, setDevice] = useState('');
  // 送って結果を待っているあいだは、指名と取り消しを押せなくする。断られたら、理由を出す（次に送ったら消す）
  const { sending, notice, send } = useCommand();
  const offlineNote = offline ? offlineText(say({ ja: '指名も取り消しもできません', en: 'designations cannot be made or canceled' })) : null;
  const nominateBlocked = nominateBlockedReason(r, permissions) ?? offlineNote;
  const cancelBlocked = cancelNominationBlockedReason(r, permissions) ?? offlineNote;
  const offlineReason = offline ? manualOffline() : null;
  const editBlocked = editBlockedReason(r, permissions, 'stockUpdate') ?? offlineReason;
  const deleteBlocked = editBlockedReason(r, permissions, 'stockDelete') ?? offlineReason;
  const reservation =
    r.reservation === null ? say({ ja: 'なし', en: 'None' }) : r.reservation.transport === null ? r.reservation.purpose : say({ ja: `搬送 #${r.reservation.transport}（${r.reservation.purpose}）`, en: `Transport #${r.reservation.transport} (${r.reservation.purpose})` });
  const facts: readonly (readonly [string, string])[] = [
    [say({ ja: '所在', en: 'Location' }), locationLabel(r.location)],
    [say({ ja: '加工の種類', en: 'Processing type' }), r.processKind ?? say({ ja: '不明', en: 'Unknown' })],
    [say({ ja: '予約', en: 'Reservation' }), reservation],
    [say({ ja: '指名', en: 'Designation' }), r.nomination === null ? say({ ja: 'なし', en: 'None' }) : say({ ja: `${r.nomination.device} へ届けるものに指名`, en: `Designated for delivery to ${r.nomination.device}` })],
  ];

  return (
    <section aria-labelledby="item-title" className={section}>
      <div className="flex flex-wrap items-baseline gap-x-4 gap-y-1">
        <h2 id="item-title" className="m-0 font-number text-[28px] leading-tight font-bold">
          {r.id}
        </h2>
        <span className="text-[15px] font-bold">
          {together(r.variety ?? say({ ja: '品種不明', en: 'Variety unknown' }), r.condition !== null ? conditionLabel[r.condition] : say({ ja: '新品か中古品か不明', en: 'New or used unknown' }))}
        </span>
        {r.needsCheck && <span className="rounded-full bg-attention px-2.5 py-0.5 text-[13px] font-bold text-white">{say({ ja: '要確認', en: 'Needs checking' })}</span>}
        {r.shipping && <span className="rounded-full bg-track px-2.5 py-0.5 text-[13px] font-bold">{say({ ja: '出庫を頼んだ', en: 'Shipment requested' })}</span>}
      </div>
      <div className="flex flex-wrap gap-6">
        <dl className="m-0 grid flex-[1_1_320px] grid-cols-[auto_minmax(0,1fr)] content-start gap-x-5 gap-y-2.5 text-[15px]">
          {facts.map(([k, v]) => (
            <div key={k} className="contents">
              <dt className="font-bold text-ink-muted">{k}</dt>
              <dd className="m-0">{v}</dd>
            </div>
          ))}
        </dl>
        <div className="flex flex-[1_1_320px] flex-col gap-3">
          <h3 className="m-0 text-sm font-bold text-ink-muted">{say({ ja: '装置へ届けるものに指名する（AGV での交換）', en: 'Designate for delivery to a device (swap on an AGV)' })}</h3>
          {r.nomination === null ? (
            <>
              <div className="flex flex-wrap items-center gap-2">
                <select aria-label={say({ ja: '届ける装置', en: 'Destination device' })} value={device} disabled={nominateBlocked !== null} onChange={(e) => setDevice(e.target.value)} className={`${field} disabled:bg-ground`}>
                  <option value="">{say({ ja: '装置を選ぶ', en: 'Choose a device' })}</option>
                  {sortById(devices).map((d) => (
                      <option key={d.id} value={d.id}>
                        {d.id}
                      </option>
                    ))}
                </select>
                <button type="button" disabled={nominateBlocked !== null || device === '' || sending} onClick={() => void send(() => onNominate(r.id, device))} className={darkButton}>
                  {say({ ja: '指名する', en: 'Designate' })}
                </button>
              </div>
              <p className={note}>{nominateBlocked ?? say({ ja: '照合が合わなかった消耗品を回収したあとや、その品種が足りなくなったときに、ほかのものより先に届けます。', en: 'It is delivered before others when a mismatched consumable has been collected or when its variety runs short.' })}</p>
            </>
          ) : (
            <>
              <div>
                <button type="button" disabled={cancelBlocked !== null || sending} onClick={() => void send(() => onCancelNomination(r.id))} className={plainButton}>
                  {say({ ja: '指名を取り消す', en: 'Cancel designation' })}
                </button>
              </div>
              {cancelBlocked !== null && <p className={note}>{cancelBlocked}</p>}
            </>
          )}
          <Notice text={notice} />
          <h3 className="m-0 mt-1 text-sm font-bold text-ink-muted">{say({ ja: '記録', en: 'Record' })}</h3>
          <div className="flex flex-wrap gap-2">
            <button type="button" disabled={editBlocked !== null || manualSending} onClick={onEditRecord} className={plainButton}>
              {say({ ja: '記録を直す', en: 'Correct record' })}
            </button>
            <button type="button" disabled={deleteBlocked !== null || manualSending} onClick={onDeleteRecord} className={plainButton}>
              {say({ ja: '記録を消す', en: 'Delete record' })}
            </button>
          </div>
          {editBlocked !== null && <p className={note}>{editBlocked}</p>}
          {deleteBlocked !== null && deleteBlocked !== editBlocked && <p className={note}>{deleteBlocked}</p>}
        </div>
      </div>
    </section>
  );
}
