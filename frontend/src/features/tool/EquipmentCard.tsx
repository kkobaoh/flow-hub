import { say } from '../../shared/i18n/language';
import { attentionNote, type AttentionKind, type EquipmentId, type EquipmentOnMap } from './equipment';
import { CardHeader } from '../../shared/components/CardHeader';
import type { Permissions } from '../auth/permissions';
import type { Preposition, WatchedDevice } from '../work/api/workWatch';
import { DeviceWatchSummary } from '../work/DeviceWatch';

interface EquipmentBase extends Omit<EquipmentOnMap, 'kind'> {
  /** 気をつけることの中身（種類ごとに、サーバーが知らせる文）。 */
  readonly details: Readonly<Partial<Record<AttentionKind, string>>>;
}

export interface StockerRow {
  readonly variety: string;
  /** 設定の個数。 */
  readonly target: number;
  /** ある新品（届ける途中を含む）。 */
  readonly have: number;
}

export interface StockRow {
  readonly variety: string;
  /** 届けられる新品。 */
  readonly available: number;
  /** 補充を頼んで、まだ入っていない数。 */
  readonly replenishWaiting: number;
}

/** カードに出す装置かステーションの詳細。 */
export type EquipmentDetail =
  | (EquipmentBase & {
      readonly kind: 'device';
      readonly stocker: readonly StockerRow[];
      readonly slots: { readonly total: number; readonly free: number; readonly delivering: number };
      /** 装置の様子と、先回りで寄せている AGV（ワークのコネクテッドの見える化）。様子のない装置には、ない。 */
      readonly work?: { readonly device: WatchedDevice; readonly preposition: Preposition | null };
    })
  | (EquipmentBase & { readonly kind: 'station'; readonly stock: readonly StockRow[] });

export interface EquipmentCardProps {
  readonly equipment: EquipmentDetail;
  readonly permissions: Permissions;
  readonly onClose: () => void;
  /** その装置やステーションを、詳しい画面で開く。 */
  readonly onOpen: (screen: 'devices' | 'station', id: EquipmentId) => void;
  /** 一覧から開いたときだけ渡す（一覧に戻るボタンを出す）。 */
  readonly onBack?: (() => void) | undefined;
}

const action =
  'flex min-h-11 items-center justify-center rounded-lg px-3.5 text-sm font-bold focus-visible:outline-3 focus-visible:outline-offset-2 focus-visible:outline-focus disabled:cursor-not-allowed disabled:bg-ground disabled:text-disabled-text';
const th = 'border-b border-line px-1 py-1.5 text-left font-bold text-ink-muted';

/** 装置かステーションのカード。気をつけることと数を出し、詳しい画面への入り口を置く。 */
export function EquipmentCard({ equipment: e, permissions, onClose, onOpen, onBack }: EquipmentCardProps) {
  const device = e.kind === 'device';
  const screen = device ? 'devices' : 'station';
  const primary = device
    ? { label: say({ ja: 'ストッカーの設定を変える（段取り替え）', en: 'Changing stocker settings (setup change)' }), allowed: permissions.has('stockerSetting') }
    : { label: say({ ja: '要確認の消耗品を直す', en: 'Correcting consumables that need checking' }), allowed: permissions.has('consumableCorrect') };

  return (
    <section aria-labelledby={`equipment-${e.id}`} className="flex flex-col bg-paper text-graphite">
      <div className="sticky top-0 z-1">
        <CardHeader
          titleId={`equipment-${e.id}`}
          title={e.id}
          subtitle={say({ ja: `${device ? say({ ja: '装置', en: 'Device' }) : say({ ja: 'ステーション', en: 'Station' })}（受け渡しパネル ${e.panel}）`, en: `${device ? say({ ja: '装置', en: 'Device' }) : say({ ja: 'ステーション', en: 'Station' })} (transfer panel ${e.panel})` })}
          onClose={onClose}
          onBack={onBack}
        />
      </div>

      {e.attentions.length > 0 ? (
        <div className="flex flex-col gap-2 border-b border-line px-5 py-4">
          <h3 className="m-0 text-sm font-bold">{say({ ja: '気をつけること', en: 'Needs attention' })}</h3>
          {e.attentions.map((a) => (
            <div key={a.kind} data-note="" className="flex flex-col gap-0.5 rounded-lg border border-attention bg-white px-3 py-2.5">
              <div className="flex items-center gap-1.5 text-sm font-bold">
                <span aria-hidden="true" className="size-2 shrink-0 rounded-full bg-attention" />
                {attentionNote(a)}
              </div>
              <div className="text-[13px] text-ink-muted">{e.details[a.kind] ?? ''}</div>
            </div>
          ))}
        </div>
      ) : (
        <div className="flex items-center gap-2 border-b border-line px-5 py-4 text-sm font-bold text-running">
          <svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2.5" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
            <path d="m5 12 5 5 9-10" />
          </svg>
          {say({ ja: '気をつけることはありません', en: 'Nothing needs attention' })}
        </div>
      )}

      {e.kind === 'device' && e.work && (
        <div data-work-watch="" className="flex flex-col gap-2 border-b border-line px-5 py-4">
          <h3 className="m-0 text-sm font-bold">{say({ ja: '装置の様子（ワーク）', en: 'Device status (workpieces)' })}</h3>
          <DeviceWatchSummary device={e.work.device} preposition={e.work.preposition} />
        </div>
      )}

      <div className="flex flex-col gap-2 px-5 py-4">
        <h3 className="m-0 text-sm font-bold">{device ? say({ ja: 'ストッカーの設定', en: 'Stocker settings' }) : say({ ja: '品種ごとの数', en: 'Quantities by variety' })}</h3>
        <table className="w-full border-collapse text-[13px]">
          <thead>
            <tr>
              <th scope="col" className={th}>{say({ ja: '品種', en: 'Variety' })}</th>
              <th scope="col" className={th}>{device ? say({ ja: '設定', en: 'Setting' }) : say({ ja: '届けられる新品', en: 'New, deliverable' })}</th>
              <th scope="col" className={th}>{device ? say({ ja: 'ある新品', en: 'New items present' }) : say({ ja: '補充待ち', en: 'Awaiting replenishment' })}</th>
            </tr>
          </thead>
          <tbody>
            {(e.kind === 'device'
              ? e.stocker.map((r) => [r.variety, r.target, r.have] as const)
              : e.stock.map((r) => [r.variety, r.available, r.replenishWaiting] as const)
            ).map(([variety, a, b]) => (
              <tr key={variety} className="border-b border-track">
                <th scope="row" className="px-1 py-2 text-left font-bold">{variety}</th>
                <td className="px-1 py-2 font-number text-[15px] font-semibold">{a}</td>
                <td className="px-1 py-2 font-number text-[15px] font-semibold">{b}</td>
              </tr>
            ))}
          </tbody>
        </table>
        <p className="m-0 text-[13px] text-ink-muted">
          {e.kind === 'device'
            ? say({ ja: `スロット ${e.slots.total}（空き ${e.slots.free}、届ける途中 ${e.slots.delivering}）。ある新品には、届ける途中のものを含みます。`, en: `Slots ${e.slots.total} (free ${e.slots.free}, being delivered ${e.slots.delivering}). New items present include those being delivered.` })
            : say({ ja: '届ける予約が付いている新品は、数に入れていません。', en: 'New items reserved for delivery are not counted.' })}
        </p>
      </div>

      <div className="flex flex-col gap-2 border-t border-line px-5 pt-4 pb-6">
        <button type="button" disabled={!primary.allowed} onClick={() => onOpen(screen, e.id)} className={`${action} bg-graphite text-white`}>
          {primary.label}
        </button>
        <button type="button" onClick={() => onOpen(screen, e.id)} className={`${action} border border-control-border bg-white text-graphite`}>
          {device ? say({ ja: '装置とストッカーを開く', en: 'Open devices and stockers' }) : say({ ja: 'ステーションの在庫を開く', en: 'Open station stock' })}
        </button>
      </div>
    </section>
  );
}
