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
          廃棄した記録があるかを、読めませんでした。サーバーとのつながりを確かめて、探し直してください。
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
            {result.variety ?? '品種不明'}・{result.condition === 'new' ? '新品' : '中古品'}
          </span>
          <span className="rounded-full bg-track px-2.5 py-0.5 text-[13px] font-bold">廃棄した</span>
        </div>
        <p className="m-0 text-[15px]">
          {fullDateTimeOf(result.at)} に、ステーション {result.station} が廃棄品として排出しました。今の在庫にはありません。
        </p>
      </section>
      <ConsumableHistory id={result.id} revision="discarded" onLoad={onLoadHistory} storage={storage} />
    </>
  );
}
