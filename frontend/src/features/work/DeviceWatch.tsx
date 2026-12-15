import { useNow } from '../../shared/utils/clock';
import {
  conditionText,
  deviceConditions,
  forecastOf,
  neverHeardNotes,
  pickupWaitTexts,
  prepositionNote,
  type DeviceCondition,
  type Preposition,
  type WatchedDevice,
} from './api/workWatch';

/**
 * ワークのコネクテッドの見える化のうち、装置の様子の部品（docs/screens.md「10 ワーク」「1 全体の様子」）。
 * ワークの画面と、地図の装置のカードで、同じ中身を出す。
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

/** 加工が終わる見込み（「あと 3 分（10:30 の見込み）」）。画面の時計で減らし、過ぎたら、過ぎていることを目立たせる。 */
export function FinishForecast({ at }: { readonly at: Date }) {
  const forecast = forecastOf(at, useNow());
  return (
    <span data-forecast={forecast.overdue ? 'overdue' : 'ahead'} className={forecast.overdue ? 'font-bold text-attention' : 'font-bold'}>
      {forecast.text}
      <span className="font-normal text-ink-muted">（{forecast.clock} の見込み）</span>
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
      <ul aria-label="装置の様子" className="m-0 flex list-none flex-wrap gap-1.5 p-0">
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
            <dt className={term}>加工中</dt>
            <dd className={`${value} font-number font-semibold`}>{device.processing.join('、')}</dd>
          </>
        )}
        {device.expectedFinishAt !== null && (
          <>
            <dt className={term}>終わる見込み</dt>
            <dd className={value}>
              <FinishForecast at={device.expectedFinishAt} />
            </dd>
          </>
        )}
        {device.finished.length > 0 && (
          <>
            <dt className={term}>取り待ち</dt>
            <dd className={`${value} font-number font-semibold`}>{device.finished.join('、')}</dd>
          </>
        )}
        {preposition !== null && (
          <>
            <dt className={term}>先回り</dt>
            <dd className={value}>
              <span data-preposition="" className="font-bold">
                {preposition.agv} を近くへ寄せています
              </span>
              <span className="block text-[13px] text-ink-muted">{prepositionNote(preposition)}</span>
            </dd>
          </>
        )}
        <dt className={term}>待ち時間</dt>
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

/**
 * ワークの画面の「装置の様子」。装置ごとにカードを並べる（スマートフォンの幅では、縦に1列）。
 * 装置がなければ（コネクテッドでない、権限がない）、何も出さない。
 */
export function DeviceWatchSection({ devices, prepositions }: { readonly devices: readonly WatchedDevice[]; readonly prepositions: readonly Preposition[] }) {
  if (devices.length === 0) {
    return null;
  }
  return (
    <section aria-labelledby="device-watch-title" className="flex flex-col gap-3 rounded-[10px] border border-line bg-paper p-5">
      <h2 id="device-watch-title" className="m-0 text-base font-bold">
        装置の様子
      </h2>
      <p className="m-0 text-[13px] text-ink-muted">
        装置の知らせから覚えた様子です。加工が終わる見込みは、これまでの加工の時間から見積もったものです。待ち時間は、加工が終わってから AGV が積み終えるまでの時間です。
      </p>
      <ul className="m-0 grid list-none grid-cols-[repeat(auto-fill,minmax(min(100%,300px),1fr))] gap-3 p-0">
        {devices.map((d) => (
          <li key={d.serialNumber} data-device-watch={d.serialNumber} className="flex flex-col gap-2.5 rounded-lg border border-line bg-white p-3.5">
            <h3 className="m-0 font-number text-lg font-bold">{d.serialNumber}</h3>
            <DeviceWatchSummary device={d} preposition={prepositions.find((p) => p.deviceSerialNumber === d.serialNumber) ?? null} />
          </li>
        ))}
      </ul>
    </section>
  );
}
