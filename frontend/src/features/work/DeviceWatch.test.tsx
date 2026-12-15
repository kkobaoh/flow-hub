import { act } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { render } from '../../testing/render';
import { ClockContext } from '../../shared/utils/clock';
import type { Preposition, WatchedDevice, WatchedLoader } from './api/workWatch';
import { DeviceWatchSection, DeviceWatchSummary, FinishForecast, LoaderWatchSummary } from './DeviceWatch';

const at = (hour: number, minute: number, second = 0) => new Date(2026, 11, 15, hour, minute, second);

const processing: WatchedDevice = {
  serialNumber: 'AA0001',
  acceptSignals: 'heard',
  finishSignals: 'heard',
  accepting: false,
  processing: ['W-0201'],
  finished: [],
  expectedFinishAt: at(10, 30),
  pickupWaits: { todayCount: 4, todayAverageSeconds: 95, latest: { seconds: 70, at: at(10, 5) } },
};
const finished: WatchedDevice = { ...processing, serialNumber: 'BB0001', accepting: true, processing: [], finished: ['W-0203', 'W-0207'], expectedFinishAt: null, pickupWaits: { todayCount: 0, todayAverageSeconds: null, latest: null } };
const neverHeard: WatchedDevice = { ...finished, serialNumber: 'CC0001', acceptSignals: 'neverHeard', finishSignals: 'neverHeard', accepting: false, finished: [] };
const loaderWaiting: WatchedLoader = { serialNumber: 'LD0001', signals: 'heard', accepting: true, entered: ['W-0204', 'W-0205'] };
const loaderNeverHeard: WatchedLoader = { serialNumber: 'LD0002', signals: 'neverHeard', accepting: false, entered: [] };
const byForecast: Preposition = { deviceSerialNumber: 'AA0001', agv: 'AG0002', workId: 'W-0201', basis: { kind: 'forecast', expectedFinishAt: at(10, 30) } };

/** 時計を 10:27 に決めて描く。 */
function renderAt(node: React.ReactNode, now: () => Date = () => at(10, 27)) {
  return render(<ClockContext.Provider value={now}>{node}</ClockContext.Provider>);
}

const conditions = (root: Element) => [...root.querySelectorAll('[data-condition]')].map((c) => c.textContent);
const cardOf = (c: HTMLElement, device: string) => c.querySelector(`[data-device-watch="${device}"]`)!;

describe('FinishForecast（加工が終わる見込み）', () => {
  beforeEach(() => {
    vi.useFakeTimers();
  });

  afterEach(() => {
    vi.useRealTimers();
  });

  it('「あと何分」と見込みの時刻を出し、画面の時計で減らす', () => {
    let now = at(10, 27);
    const { container } = renderAt(<FinishForecast at={at(10, 30)} />, () => now);
    expect(container.textContent).toBe('あと 3 分（10:30 の見込み）');
    expect(container.querySelector('[data-forecast]')?.getAttribute('data-forecast')).toBe('ahead');

    now = at(10, 28, 30);
    act(() => {
      vi.advanceTimersByTime(1000);
    });

    expect(container.textContent).toBe('あと 2 分（10:30 の見込み）');
  });

  it('見込みを過ぎたら、過ぎていることを目立たせて出す', () => {
    let now = at(10, 29, 59);
    const { container } = renderAt(<FinishForecast at={at(10, 30)} />, () => now);
    expect(container.textContent).toBe('あと 1 分（10:30 の見込み）');

    now = at(10, 32, 10);
    act(() => {
      vi.advanceTimersByTime(1000);
    });

    expect(container.textContent).toBe('見込みを 2 分過ぎています（10:30 の見込み）');
    expect(container.querySelector('[data-forecast]')?.getAttribute('data-forecast')).toBe('overdue');
  });
});

describe('DeviceWatchSummary（装置の様子1台ぶん）', () => {
  it('加工中の装置は、ワーク、終わる見込み、先回りの AGV、待ち時間の実績を出す', () => {
    const { container } = renderAt(<DeviceWatchSummary device={processing} preposition={byForecast} />);

    expect(conditions(container)).toEqual(['加工中']);
    const text = container.textContent ?? '';
    expect(text).toContain('W-0201');
    expect(text).toContain('あと 3 分（10:30 の見込み）');
    expect(container.querySelector('[data-preposition]')?.textContent).toBe('AG0002 を近くへ寄せています');
    expect(container.querySelector('[data-pickup-waits]')?.textContent).toBe('今日 4 回（平均 1 分 35 秒）直近 1 分 10 秒（12/15 10:05）');
  });

  it('加工が終わって取りに来るのを待っているワークを出す。見込みと先回りがなければ、その行を出さない', () => {
    const { container } = renderAt(<DeviceWatchSummary device={finished} preposition={null} />);

    expect(conditions(container)).toEqual(['受け入れできる', '加工が終わって、取りに来るのを待っている']);
    expect(container.textContent).toContain('W-0203、W-0207');
    expect(container.querySelector('[data-forecast]')).toBeNull();
    expect(container.querySelector('[data-preposition]')).toBeNull();
    expect(container.querySelector('[data-pickup-waits]')?.textContent).toBe('今日 0 回直近 まだない');
  });

  it('加工が終わった知らせで寄せた AGV は、積む頼みを待っていることを添える', () => {
    const { container } = renderAt(
      <DeviceWatchSummary device={finished} preposition={{ deviceSerialNumber: 'BB0001', agv: 'AG0003', workId: 'W-0203', basis: { kind: 'finished', finishedAt: at(10, 20) } }} />,
    );

    expect(container.querySelector('[data-preposition]')?.textContent).toBe('AG0003 を近くへ寄せています');
  });

  it('知らせをまだ受けていない装置は、そのことと、スタンダードと同じに運ぶことを出す', () => {
    const { container } = renderAt(<DeviceWatchSummary device={neverHeard} preposition={null} />);

    expect(conditions(container)).toEqual(['知らせをまだ受けていない']);
    expect(container.textContent).toContain('この装置へは、待たせずに運びます');
  });
});

describe('DeviceWatchSummary（知らせの種類ごとに、まだ受けていないことを出す）', () => {
  it('「受け入れできる」だけを送る装置は、加工の知らせがないことと、その装置から待たせずに積むことを出す', () => {
    const { container } = renderAt(<DeviceWatchSummary device={{ ...finished, finishSignals: 'neverHeard', finished: [] }} preposition={null} />);

    expect(conditions(container)).toEqual(['受け入れできる', '加工の知らせをまだ受けていない']);
    expect(container.textContent).toContain('「加工が終わった」の知らせが、まだ届いていません。この装置から積む頼みは、待たせずに運びます。');
    expect(container.textContent).not.toContain('「受け入れできる」の知らせが、まだ届いていません');
  });

  it('「加工が終わった」だけを送る装置は、受け入れの知らせがないことと、その装置へ待たせずに運ぶことを出す', () => {
    const { container } = renderAt(<DeviceWatchSummary device={{ ...finished, acceptSignals: 'neverHeard', accepting: false }} preposition={null} />);

    expect(conditions(container)).toEqual(['加工が終わって、取りに来るのを待っている', '受け入れの知らせをまだ受けていない']);
    expect(container.textContent).toContain('「受け入れできる」の知らせが、まだ届いていません。この装置へ運ぶ頼みは、待たせずに運びます。');
  });
});

describe('LoaderWatchSummary（ローダーの様子1台ぶん）', () => {
  it('出庫を受け入れできるかと、入庫して運ばれるのを待っているワークを出す', () => {
    const { container } = renderAt(<LoaderWatchSummary loader={loaderWaiting} />);

    expect(conditions(container)).toEqual(['出庫を受け入れできる', '入庫して、運ばれるのを待っている']);
    expect(container.querySelector('[data-entered]')?.textContent).toBe('W-0204、W-0205');
    expect(container.querySelector('[data-never-heard-note]')).toBeNull();
  });

  it('入庫して待っているワークがなく、出庫を受け入れできると知らせていなければ、受け入れできないだけを出す', () => {
    const { container } = renderAt(<LoaderWatchSummary loader={{ ...loaderWaiting, accepting: false, entered: [] }} />);

    expect(conditions(container)).toEqual(['出庫を受け入れできない']);
    expect(container.querySelector('[data-entered]')).toBeNull();
  });

  it('知らせをまだ受けていないローダーは、そのことを出す', () => {
    const { container } = renderAt(<LoaderWatchSummary loader={loaderNeverHeard} />);

    expect(conditions(container)).toEqual(['知らせをまだ受けていない']);
    expect(container.querySelector('[data-never-heard-note]')?.textContent).toBe('ローダーからの知らせが、まだ届いていません。');
  });
});

describe('DeviceWatchSection（ワークの画面の、装置とローダーの様子）', () => {
  it('装置ごとにカードを並べ、先回りの AGV は装置で突き合わせる', () => {
    const { container } = renderAt(<DeviceWatchSection devices={[processing, finished, neverHeard]} loaders={[]} prepositions={[byForecast]} />);

    expect([...container.querySelectorAll('[data-device-watch]')].map((c) => c.getAttribute('data-device-watch'))).toEqual(['AA0001', 'BB0001', 'CC0001']);
    expect(container.querySelector('h2')?.textContent).toBe('装置とローダーの様子');
    expect(cardOf(container, 'AA0001').querySelector('[data-preposition]')).not.toBeNull();
    expect(cardOf(container, 'BB0001').querySelector('[data-preposition]')).toBeNull();
  });

  it('ローダーのカードを、装置のあとに並べる（どれがローダーかが、わかるようにする）', () => {
    const { container } = renderAt(<DeviceWatchSection devices={[processing]} loaders={[loaderWaiting, loaderNeverHeard]} prepositions={[]} />);

    const cards = [...container.querySelectorAll('[data-device-watch], [data-loader-watch]')];
    expect(cards.map((c) => c.getAttribute('data-device-watch') ?? `loader:${c.getAttribute('data-loader-watch')}`)).toEqual(['AA0001', 'loader:LD0001', 'loader:LD0002']);
    const ld1 = container.querySelector('[data-loader-watch="LD0001"]')!;
    expect(ld1.querySelector('h3')?.textContent).toBe('ローダー LD0001');
    expect(ld1.textContent).toContain('出庫を受け入れできる');
    expect(ld1.textContent).toContain('W-0204、W-0205');
    expect(container.querySelector('[data-loader-watch="LD0002"]')?.textContent).toContain('知らせをまだ受けていない');
  });

  it('装置がなくても、ローダーがあれば、欄を出す', () => {
    const { container } = renderAt(<DeviceWatchSection devices={[]} loaders={[loaderWaiting]} prepositions={[]} />);

    expect(container.querySelector('h2')?.textContent).toBe('装置とローダーの様子');
    expect(container.querySelectorAll('[data-loader-watch]')).toHaveLength(1);
  });

  it('装置もローダーもなければ（コネクテッドでない、権限がない）、何も出さない', () => {
    const { container } = renderAt(<DeviceWatchSection devices={[]} loaders={[]} prepositions={[]} />);

    expect(container.innerHTML).toBe('');
  });
});
