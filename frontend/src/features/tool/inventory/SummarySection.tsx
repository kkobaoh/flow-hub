import { ConfirmDialog } from '../../../shared/components/ConfirmDialog';
import { DataTable } from '../../../shared/components/DataTable';
import { plainButton, section } from '../../../shared/components/forms';
import { Notice } from '../../../shared/components/Notice';
import { sendBlockedReason } from '../../../shared/utils/sendBlocked';
import type { AreaCommand } from '../../../shared/utils/useCommand';
import { useOpenTarget } from '../../../shared/utils/useOpenTarget';
import type { Permissions } from '../../auth/permissions';
import { replenishmentResetBlockedReason, type StationInventory } from '../station';

export interface SummarySectionProps {
  readonly station: StationInventory;
  readonly permissions: Permissions;
  readonly offline: boolean;
  readonly command: AreaCommand;
  /** その品種の、補充を頼んでまだ入っていない数を 0 に戻す（確かめる画面で選んだあと）。受け付けたら null、断られたら理由の文を返す。 */
  readonly onResetReplenishment: (variety: string) => Promise<string | null>;
}

/** 品種ごとの数と、補充の待ちを 0 に戻す。 */
export function SummarySection({ station, permissions, offline, command, onResetReplenishment }: SummarySectionProps) {
  const waiting = station.summary.filter((s) => s.replenishWaiting > 0);
  const [resetting, setResetting] = useOpenTarget(
    (variety: string) => waiting.find((s) => s.variety === variety),
    (variety) => command.setNotice(`${variety} の補充の待ちは、もうありません（補充が入ったか、ほかの画面で 0 に戻したかもしれません）。0 に戻しませんでした。`),
  );
  const resetBlocked = replenishmentResetBlockedReason(permissions, offline);
  return (
    <>
      <section aria-labelledby="summary-title" className={section}>
        <h2 id="summary-title" className="m-0 text-lg font-bold">
          品種ごとの数
        </h2>
        <Notice text={command.notice} />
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
                <button key={s.variety} type="button" disabled={resetBlocked !== null || command.sending} onClick={() => setResetting(s.variety)} className={plainButton}>
                  {s.variety} の補充の待ち（{s.replenishWaiting}個）を 0 に戻す
                </button>
              ))}
            </div>
            {resetBlocked !== null && <p className="m-0 text-[13px] text-ink-muted">{resetBlocked}</p>}
          </div>
        )}
      </section>

      {resetting !== null && (
        <ConfirmDialog
          title={`${resetting.target.variety} の補充の待ちを 0 に戻しますか？`}
          body={`補充を頼んで、まだ入っていない数（${resetting.target.replenishWaiting}個）を 0 に戻します。頼んだ補充が届かないとわかったときに使います。戻すと、次の判断で、足りない数をまた頼みます。`}
          confirmLabel="0 に戻す"
          tone="neutral"
          blocked={sendBlockedReason(resetBlocked, null, command.sending)}
          onConfirm={() => {
            setResetting(null);
            command.send(() => onResetReplenishment(resetting.key));
          }}
          onCancel={() => setResetting(null)}
        />
      )}
    </>
  );
}
