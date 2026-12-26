import { say } from '../../shared/i18n/language';
import { CardHeader } from '../../shared/components/CardHeader';
import type { ConsumableHit } from '../routing/ListPanel';

export interface ConsumableCardProps {
  /** 選んだ消耗品の ID。 */
  readonly id: string;
  /** 今の記録から引き直した消耗品（記録になければ null。消した、出庫した）。 */
  readonly consumable: ConsumableHit | null;
  readonly onClose: () => void;
  readonly onBack?: (() => void) | undefined;
  /** 「消耗品の検索と手入力」の画面で、この消耗品を開く。 */
  readonly onOpen: (id: string) => void;
}

/** 消耗品のカード。所在と状態だけを出し、手入力と履歴は詳しい画面で行う。記録になければ、そう出す。 */
export function ConsumableCard({ id, consumable: c, onClose, onBack, onOpen }: ConsumableCardProps) {
  return (
    <section aria-labelledby={`consumable-${id}`} className="flex flex-col bg-paper text-graphite">
      <div className="sticky top-0 z-1">
        <CardHeader titleId={`consumable-${id}`} title={id} subtitle={say({ ja: '消耗品', en: 'Consumable' })} onClose={onClose} onBack={onBack} />
      </div>
      {c === null ? (
        <p role="status" className="m-0 px-5 py-4 text-[15px]">
          {say({ ja: `${id} は、記録にありません。`, en: `${id} is not in the records.` })}
        </p>
      ) : (
        <>
          <dl className="m-0 grid grid-cols-[max-content_1fr] gap-x-4 gap-y-2 px-5 py-4 text-sm">
            <dt className="text-ink-muted">{say({ ja: '所在', en: 'Location' })}</dt>
            <dd className="m-0 font-bold">{c.where}</dd>
            <dt className="text-ink-muted">{say({ ja: '品種', en: 'Variety' })}</dt>
            <dd className="m-0">{c.variety}</dd>
            <dt className="text-ink-muted">{say({ ja: '新品・中古品', en: 'New or used' })}</dt>
            <dd className="m-0">{c.condition}</dd>
            <dt className="text-ink-muted">{say({ ja: '状態', en: 'Status' })}</dt>
            <dd className="m-0">{c.status}</dd>
          </dl>
          <p className="m-0 px-5 pb-4 text-[13px] text-ink-muted">{say({ ja: 'ある場所を、マップの上で水色の点線で示しています。', en: 'Its place is shown on the map with a light blue dotted line.' })}</p>
        </>
      )}
      <div className="border-t border-line px-5 pt-4 pb-6">
        <button
          type="button"
          onClick={() => onOpen(id)}
          className="flex min-h-11 w-full items-center justify-center rounded-lg bg-graphite px-3.5 text-sm font-bold text-white focus-visible:outline-3 focus-visible:outline-offset-2 focus-visible:outline-focus"
        >
          {say({ ja: 'これまでの動きと手入力を開く', en: 'Open history and manual entry' })}
        </button>
      </div>
    </section>
  );
}
