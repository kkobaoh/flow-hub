import { say } from '../../shared/i18n/language';
import { listSeparator } from '../../shared/i18n/language';
import { useNow } from '../../shared/utils/clock';
import {
  conditionText,
  deviceConditions,
  forecastOf,
  loaderConditions,
  loaderConditionText,
  neverHeardNotes,
  pickupWaitTexts,
  prepositionNote,
  type DeviceCondition,
  type LoaderCondition,
  type Preposition,
  type WatchedDevice,
  type WatchedLoader,
} from './api/workWatch';

/**
 * ワークのコネクテッドの見える化のうち、装置とローダーの様子の部品（docs/screens.md「10 ワーク」「1 全体の様子」）。
 * 装置の様子は、ワークの画面と、地図の装置のカードで、同じ中身を出す。ローダーの様子は、ワークの画面に出す（ローダーは、マップに描いていない）。
 */

/** 様子の札の色。色だけに頼らず、文字でも見分けられるようにする。 */
const CONDITION_STYLE: Readonly<Record<DeviceCondition['kind'], string>> = {
  neverHeard: 'border border-dashed border-control-border bg-paper text-ink-muted',
  acceptNeverHeard: 'border border-dashed border-control-border bg-paper text-ink-muted',
  finishNeverHeard: 'border border-dashed border-control-border bg-paper text-ink-muted',
  accepting: 'border border-running bg-white text-running',
  notAccepting: 'border border-control-border bg-track text-graphite',
  processing: 'border border-graphite bg-graphite text-white',
  finished: 'border border-graphite bg-light-waiting text-graphite',
};

/** ローダーの様子の札の色（装置の札と、同じ流儀）。 */
const LOADER_CONDITION_STYLE: Readonly<Record<LoaderCondition['kind'], string>> = {
  neverHeard: CONDITION_STYLE.neverHeard,
  accepting: CONDITION_STYLE.accepting,
  notAccepting: CONDITION_STYLE.notAccepting,
  entered: CONDITION_STYLE.finished,
};

/** 加工が終わる見込み（「あと 3 分（10:30 の見込み）」）。画面の時計で減らし、過ぎたら、過ぎていることを目立たせる。 */
export function FinishForecast({ at }: { readonly at: Date }) {
  const forecast = forecastOf(at, useNow());
  return (
    <span data-forecast={forecast.overdue ? 'overdue' : 'ahead'} className={forecast.overdue ? 'font-bold text-attention' : 'font-bold'}>
      {forecast.text}
      <span className="font-normal text-ink-muted">{say({ ja: `（${forecast.clock} の見込み）`, en: ` (expected ${forecast.clock})` })}</span>
    </span>
  );
}

const term = 'text-ink-muted';
const value = 'm-0 min-w-0 break-words';

/** 装置の様子1台ぶん：様子の札、ワーク、加工が終わる見込み、先回りの AGV、待ち時間の実績。 */
export function DeviceWatchSummary({ device, preposition }: { readonly device: WatchedDevice; readonly preposition: Preposition | null }) {
  const conditions = deviceConditions(device);
  const waits = pickupWaitTexts(device.pickupWaits);
  return (
    <div className="flex flex-col gap-2.5">
      <ul aria-label={say({ ja: '装置の様子', en: 'Device status' })} className="m-0 flex list-none flex-wrap gap-1.5 p-0">
        {conditions.map((c) => (
          <li key={c.kind} data-condition={c.kind} className={`rounded-full px-2.5 py-0.5 text-[13px] font-bold ${CONDITION_STYLE[c.kind]}`}>
            {conditionText(c)}
          </li>
        ))}
      </ul>
      {neverHeardNotes(device).map((note) => (
        <p key={note} data-never-heard-note="" className="m-0 text-[13px] text-ink-muted">
          {note}
        </p>
      ))}
      <dl className="m-0 grid grid-cols-[max-content_1fr] gap-x-3 gap-y-1.5 text-sm">
        {device.processing.length > 0 && (
          <>
            <dt className={term}>{say({ ja: '加工中', en: 'Processing' })}</dt>
            <dd className={`${value} font-number font-semibold`}>{device.processing.join(listSeparator())}</dd>
          </>
        )}
        {device.expectedFinishAt !== null && (
          <>
            <dt className={term}>{say({ ja: '終わる見込み', en: 'Expected finish' })}</dt>
            <dd className={value}>
              <FinishForecast at={device.expectedFinishAt} />
            </dd>
          </>
        )}
        {device.finished.length > 0 && (
          <>
            <dt className={term}>{say({ ja: '取り待ち', en: 'Waiting for pickup' })}</dt>
            <dd className={`${value} font-number font-semibold`}>{device.finished.join(listSeparator())}</dd>
          </>
        )}
        {preposition !== null && (
          <>
            <dt className={term}>{say({ ja: '先回り', en: 'Pre-positioning' })}</dt>
            <dd className={value}>
              <span data-preposition="" className="font-bold">
                {say({ ja: `${preposition.agv} を近くへ寄せています`, en: `${preposition.agv} is moving close by` })}
              </span>
              <span className="block text-[13px] text-ink-muted">{prepositionNote(preposition)}</span>
            </dd>
          </>
        )}
        <dt className={term}>{say({ ja: '待ち時間', en: 'Waiting time' })}</dt>
        <dd className={value}>
          <span data-pickup-waits="" className="flex flex-wrap gap-x-3">
            <span>{waits.today}</span>
            <span>{waits.latest}</span>
          </span>
        </dd>
      </dl>
    </div>
  );
}

/** ローダーの様子1台ぶん：様子の札（出庫を受け入れできるか、入庫して運ばれるのを待っているか）と、入庫して待っているワーク。 */
export function LoaderWatchSummary({ loader }: { readonly loader: WatchedLoader }) {
  return (
    <div className="flex flex-col gap-2.5">
      <ul aria-label={say({ ja: 'ローダーの様子', en: 'Loader status' })} className="m-0 flex list-none flex-wrap gap-1.5 p-0">
        {loaderConditions(loader).map((c) => (
          <li key={c.kind} data-condition={c.kind} className={`rounded-full px-2.5 py-0.5 text-[13px] font-bold ${LOADER_CONDITION_STYLE[c.kind]}`}>
            {loaderConditionText(c)}
          </li>
        ))}
      </ul>
      {loader.signals === 'neverHeard' && (
        <p data-never-heard-note="" className="m-0 text-[13px] text-ink-muted">
          {say({ ja: 'ローダーからの知らせが、まだ届いていません。', en: 'No reports have arrived from the loader yet.' })}
        </p>
      )}
      {loader.entered.length > 0 && (
        <dl className="m-0 grid grid-cols-[max-content_1fr] gap-x-3 gap-y-1.5 text-sm">
          <dt className={term}>{say({ ja: '入庫待ち', en: 'Waiting to be picked up' })}</dt>
          <dd data-entered="" className={`${value} font-number font-semibold`}>
            {loader.entered.join(listSeparator())}
          </dd>
        </dl>
      )}
    </div>
  );
}

/**
 * ワークの画面の「装置とローダーの様子」。装置ごとのカードのあとに、ローダーごとのカードを並べる（スマートフォンの幅では、縦に1列）。
 * 装置もローダーもなければ（コネクテッドでない、権限がない）、何も出さない。
 */
export function DeviceWatchSection({
  devices,
  loaders,
  prepositions,
}: {
  readonly devices: readonly WatchedDevice[];
  readonly loaders: readonly WatchedLoader[];
  readonly prepositions: readonly Preposition[];
}) {
  if (devices.length === 0 && loaders.length === 0) {
    return null;
  }
  return (
    <section aria-labelledby="device-watch-title" className="flex flex-col gap-3 rounded-[10px] border border-line bg-paper p-5">
      <h2 id="device-watch-title" className="m-0 text-base font-bold">
        {say({ ja: '装置とローダーの様子', en: 'Device and loader status' })}
      </h2>
      <p className="m-0 text-[13px] text-ink-muted">
        {say({ ja: '装置とローダーの知らせから覚えた様子です。加工が終わる見込みは、これまでの加工の時間から見積もったものです。待ち時間は、加工が終わってから AGV が積み終えるまでの時間です。ローダーは、入庫して運ばれるのを待っているワークと、出庫を受け入れできるかを出します。', en: 'Status remembered from device and loader reports. The expected finish is estimated from past processing times. The waiting time is from the end of processing until an AGV finishes loading. Loaders show the workpieces waiting to be transported after receiving, and whether they can accept shipments.' })}
      </p>
      <ul className="m-0 grid list-none grid-cols-[repeat(auto-fill,minmax(min(100%,300px),1fr))] gap-3 p-0">
        {devices.map((d) => (
          <li key={d.serialNumber} data-device-watch={d.serialNumber} className="flex flex-col gap-2.5 rounded-lg border border-line bg-white p-3.5">
            <h3 className="m-0 font-number text-lg font-bold">{d.serialNumber}</h3>
            <DeviceWatchSummary device={d} preposition={prepositions.find((p) => p.deviceSerialNumber === d.serialNumber) ?? null} />
          </li>
        ))}
        {loaders.map((l) => (
          <li key={`loader:${l.serialNumber}`} data-loader-watch={l.serialNumber} className="flex flex-col gap-2.5 rounded-lg border border-line bg-white p-3.5">
            <h3 className="m-0 font-number text-lg font-bold">
              <span className="font-sans text-[13px] font-bold text-ink-muted">{say({ ja: 'ローダー', en: 'Loader' })}</span> {l.serialNumber}
            </h3>
            <LoaderWatchSummary loader={l} />
          </li>
        ))}
      </ul>
    </section>
  );
}
