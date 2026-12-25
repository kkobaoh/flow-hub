import { say } from '../../../shared/i18n/language';
import { DataTable } from '../../../shared/components/DataTable';
import { section } from '../../../shared/components/forms';
import { dateTimeOf } from '../../../shared/utils/dateTime';
import type { StationInventory, StationPlateRow } from '../station';

const plateTone: Record<StationPlateRow['tone'], string> = {
  ok: 'text-running',
  quiet: 'text-ink-muted',
  attention: 'text-attention',
};

/** プレートを扱うステーションの、空のプレートの枚数と、頼んでいるプレート。 */
export function PlateSections({ station }: { readonly station: StationInventory }) {
  return (
    <div className="flex flex-wrap gap-4">
      <section aria-labelledby="empty-plate-title" className={`${section} flex-[1_1_260px]`}>
        <h2 id="empty-plate-title" className="m-0 text-lg font-bold">
          {say({ ja: '空のプレート', en: 'Empty plates' })}
        </h2>
        <p className="m-0 text-sm text-ink-muted">{say({ ja: 'ステーションが知らせてきた枚数です（人が足したり抜いたりしたときも）。', en: 'Counts reported by the station (including plates people added or removed).' })}</p>
        <DataTable columns={[say({ ja: 'プレートの種類', en: 'Plate type' }), say({ ja: '枚数', en: 'Count' })]} minWidth="min-w-0">
          {station.emptyPlates.map((e) => (
            <tr key={e.plateType} className="border-b border-disabled-border">
              <td className="px-3 py-2.5 font-bold">{e.plateType}</td>
              <td className="px-3 py-2.5 font-number text-[17px] font-semibold">{e.count}</td>
            </tr>
          ))}
        </DataTable>
        {station.emptyPlates.length === 0 && <p className="m-0 text-sm text-ink-muted">{say({ ja: 'まだ枚数の知らせが届いていません。', en: 'No counts have been reported yet.' })}</p>}
      </section>

      <section aria-labelledby="plate-request-title" className={`${section} flex-[2_1_480px]`}>
        <h2 id="plate-request-title" className="m-0 text-lg font-bold">
          {say({ ja: '頼んでいるプレート', en: 'Plates requested' })}
        </h2>
        <p className="m-0 text-sm text-ink-muted">
          {say({ ja: '装置の置き場所が空くと、システムがステーションにプレートを頼みます。作れると応答するか、できた知らせが来たら、AGV を向かわせます。', en: 'When a place on a device becomes free, the system requests a plate from the station. An AGV is sent when the station answers that it can make the plate or reports that it is ready.' })}
        </p>
        <DataTable columns={[say({ ja: '頼んだ日時', en: 'Requested' }), say({ ja: '届け先', en: 'Destination' }), say({ ja: '載せる品種と個数', en: 'Varieties and counts' }), say({ ja: '様子', en: 'Status' })]} minWidth="min-w-[560px]">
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
        {station.plateRequests.length === 0 && <p className="m-0 py-3 text-sm text-ink-muted">{say({ ja: '頼んでいるプレートはありません。', en: 'No plates are requested.' })}</p>}
      </section>
    </div>
  );
}
