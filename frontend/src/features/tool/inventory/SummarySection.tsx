import { say } from '../../../shared/i18n/language';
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
    (variety) => command.setNotice(say({ ja: `${variety} の補充の待ちは、もうありません（補充が入ったか、ほかの画面で 0 に戻したかもしれません）。0 に戻しませんでした。`, en: `No replenishment of ${variety} is pending any more (it may have arrived, or been reset to 0 on another screen). It was not reset.` })),
  );
  const resetBlocked = replenishmentResetBlockedReason(permissions, offline);
  return (
    <>
      <section aria-labelledby="summary-title" className={section}>
        <h2 id="summary-title" className="m-0 text-lg font-bold">
          {say({ ja: '品種ごとの数', en: 'Quantities by variety' })}
        </h2>
        <Notice text={command.notice} />
        <DataTable columns={[say({ ja: '品種', en: 'Variety' }), say({ ja: '届けられる新品', en: 'New, deliverable' }), say({ ja: '届ける予約あり', en: 'Reserved for delivery' }), say({ ja: '補充を頼んで、まだ入っていない', en: 'Replenishment requested, not arrived' })]} minWidth="min-w-[560px]">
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
            <p className="m-0 text-sm text-ink-muted">{say({ ja: '頼んだ補充が届かないとわかったら、その品種の待ちを 0 に戻せます。戻すと、次の判断で、足りない数をまた頼みます。', en: 'If you know a requested replenishment will not arrive, you can reset the waiting count for that variety to 0. What is short will then be requested again at the next check.' })}</p>
            <div className="flex flex-wrap gap-2">
              {waiting.map((s) => (
                <button key={s.variety} type="button" disabled={resetBlocked !== null || command.sending} onClick={() => setResetting(s.variety)} className={plainButton}>
                  {say({ ja: `${s.variety} の補充の待ち（${s.replenishWaiting}個）を 0 に戻す`, en: `Reset the waiting replenishment of ${s.variety} (${s.replenishWaiting}) to 0` })}
                </button>
              ))}
            </div>
            {resetBlocked !== null && <p className="m-0 text-[13px] text-ink-muted">{resetBlocked}</p>}
          </div>
        )}
      </section>

      {resetting !== null && (
        <ConfirmDialog
          title={say({ ja: `${resetting.target.variety} の補充の待ちを 0 に戻しますか？`, en: `Reset the waiting replenishment of ${resetting.target.variety} to 0?` })}
          body={say({ ja: `補充を頼んで、まだ入っていない数（${resetting.target.replenishWaiting}個）を 0 に戻します。頼んだ補充が届かないとわかったときに使います。戻すと、次の判断で、足りない数をまた頼みます。`, en: `The count requested but not yet arrived (${resetting.target.replenishWaiting}) is reset to 0. Use this when you know the replenishment will not arrive. What is short will then be requested again at the next check.` })}
          confirmLabel={say({ ja: '0 に戻す', en: 'Reset to 0' })}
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
