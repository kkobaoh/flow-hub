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
