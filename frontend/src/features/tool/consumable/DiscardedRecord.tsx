import { conditionLabel } from '../station';
import { say, together } from '../../../shared/i18n/language';
import { useEffect, useState, type ReactNode } from 'react';
import { wideSection as section } from '../../../shared/components/forms';
import { fullDateTimeOf } from '../../../shared/utils/dateTime';
import type { HistoryPage } from '../api/consumableHistory';
import type { DiscardedConsumable } from '../api/discardedConsumable';
import { ConsumableHistory } from './ConsumableHistory';

/**
 * 今の記録にない ID の、「廃棄した」記録（ID が全部合ったときだけ）と、これまでの動き。
 * 廃棄した記録がなければ（読んでいるあいだも）、otherwise を出す。
 */
export function DiscardedRecord({
  id,
  onLoad,
  onLoadHistory,
  storage,
  otherwise,
}: {
  readonly id: string;
  readonly onLoad: (id: string) => Promise<DiscardedConsumable | 'notFound' | 'failed'>;
  readonly onLoadHistory: (id: string, skip: number) => Promise<HistoryPage | 'failed'>;
  readonly storage: Storage | null;
  readonly otherwise: ReactNode;
}) {
  const [result, setResult] = useState<DiscardedConsumable | 'notFound' | 'failed'>('notFound');
  useEffect(() => {
    let current = true;
    void onLoad(id).then((loaded) => {
      if (current) {
        setResult(loaded);
      }
    });
    return () => {
      current = false;
    };
  }, [id, onLoad]);

  if (result === 'notFound') {
    return otherwise;
  }
  if (result === 'failed') {
    return (
      <>
        {otherwise}
        <p role="alert" className="m-0 text-[15px]">
          {say({ ja: '廃棄した記録があるかを、読めませんでした。サーバーとのつながりを確かめて、探し直してください。', en: 'The discard records could not be read. Check the connection to the server and search again.' })}
        </p>
      </>
    );
  }
  return (
    <>
      <section aria-labelledby="discarded-title" className={section}>
        <div className="flex flex-wrap items-baseline gap-x-4 gap-y-1">
          <h2 id="discarded-title" className="m-0 font-number text-[28px] leading-tight font-bold">
            {result.id}
          </h2>
          <span className="text-[15px] font-bold">
            {together(result.variety ?? say({ ja: '品種不明', en: 'Variety unknown' }), conditionLabel[result.condition])}
          </span>
          <span className="rounded-full bg-track px-2.5 py-0.5 text-[13px] font-bold">{say({ ja: '廃棄した', en: 'Discarded' })}</span>
        </div>
        <p className="m-0 text-[15px]">
          {say({ ja: `${fullDateTimeOf(result.at)} に、ステーション ${result.station} が廃棄品として排出しました。今の在庫にはありません。`, en: `Removed as waste by station ${result.station} at ${fullDateTimeOf(result.at)}. It is not in the current stock.` })}
        </p>
      </section>
      <ConsumableHistory id={result.id} revision="discarded" onLoad={onLoadHistory} storage={storage} />
    </>
  );
}
