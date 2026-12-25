import { useState } from 'react';
import { field, note, wideDarkButton as darkButton, widePlainButton as plainButton, wideSection as section } from '../../../shared/components/forms';
import { Notice } from '../../../shared/components/Notice';
import { sortById } from '../../../shared/utils/listing';
import { offlineText } from '../../../shared/utils/sendBlocked';
import { useCommand } from '../../../shared/utils/useCommand';
import type { Permissions } from '../../auth/permissions';
import { cancelNominationBlockedReason, editBlockedReason, locationLabel, MANUAL_OFFLINE, nominateBlockedReason, type ConsumableRecord } from '../consumables';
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
  const offlineNote = offline ? offlineText('指名も取り消しもできません') : null;
  const nominateBlocked = nominateBlockedReason(r, permissions) ?? offlineNote;
  const cancelBlocked = cancelNominationBlockedReason(r, permissions) ?? offlineNote;
  const offlineReason = offline ? MANUAL_OFFLINE : null;
  const editBlocked = editBlockedReason(r, permissions, 'stockUpdate') ?? offlineReason;
  const deleteBlocked = editBlockedReason(r, permissions, 'stockDelete') ?? offlineReason;
  const reservation =
    r.reservation === null ? 'なし' : r.reservation.transport === null ? r.reservation.purpose : `搬送 #${r.reservation.transport}（${r.reservation.purpose}）`;
  const facts: readonly (readonly [string, string])[] = [
    ['所在', locationLabel(r.location)],
    ['加工の種類', r.processKind ?? '不明'],
    ['予約', reservation],
    ['指名', r.nomination === null ? 'なし' : `${r.nomination.device} へ届けるものに指名`],
  ];

  return (
    <section aria-labelledby="item-title" className={section}>
      <div className="flex flex-wrap items-baseline gap-x-4 gap-y-1">
        <h2 id="item-title" className="m-0 font-number text-[28px] leading-tight font-bold">
          {r.id}
        </h2>
        <span className="text-[15px] font-bold">
          {r.variety ?? '品種不明'}・{r.condition ?? '新品か中古品か不明'}
        </span>
        {r.needsCheck && <span className="rounded-full bg-attention px-2.5 py-0.5 text-[13px] font-bold text-white">要確認</span>}
        {r.shipping && <span className="rounded-full bg-track px-2.5 py-0.5 text-[13px] font-bold">出庫を頼んだ</span>}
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
          <h3 className="m-0 text-sm font-bold text-ink-muted">装置へ届けるものに指名する（AGV での交換）</h3>
          {r.nomination === null ? (
            <>
              <div className="flex flex-wrap items-center gap-2">
                <select aria-label="届ける装置" value={device} disabled={nominateBlocked !== null} onChange={(e) => setDevice(e.target.value)} className={`${field} disabled:bg-ground`}>
                  <option value="">装置を選ぶ</option>
                  {sortById(devices).map((d) => (
                      <option key={d.id} value={d.id}>
                        {d.id}
                      </option>
                    ))}
                </select>
                <button type="button" disabled={nominateBlocked !== null || device === '' || sending} onClick={() => void send(() => onNominate(r.id, device))} className={darkButton}>
                  指名する
                </button>
              </div>
              <p className={note}>{nominateBlocked ?? '照合が合わなかった消耗品を回収したあとや、その品種が足りなくなったときに、ほかのものより先に届けます。'}</p>
            </>
          ) : (
            <>
              <div>
                <button type="button" disabled={cancelBlocked !== null || sending} onClick={() => void send(() => onCancelNomination(r.id))} className={plainButton}>
                  指名を取り消す
                </button>
              </div>
              {cancelBlocked !== null && <p className={note}>{cancelBlocked}</p>}
            </>
          )}
          <Notice text={notice} />
          <h3 className="m-0 mt-1 text-sm font-bold text-ink-muted">記録</h3>
          <div className="flex flex-wrap gap-2">
            <button type="button" disabled={editBlocked !== null || manualSending} onClick={onEditRecord} className={plainButton}>
              記録を直す
            </button>
            <button type="button" disabled={deleteBlocked !== null || manualSending} onClick={onDeleteRecord} className={plainButton}>
              記録を消す
            </button>
          </div>
          {editBlocked !== null && <p className={note}>{editBlocked}</p>}
          {deleteBlocked !== null && deleteBlocked !== editBlocked && <p className={note}>{deleteBlocked}</p>}
        </div>
      </div>
    </section>
  );
}
