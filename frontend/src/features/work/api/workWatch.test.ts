import { describe, expect, it } from 'vitest';
import {
  conditionTag,
  conditionText,
  deviceConditions,
  durationText,
  EMPTY_WORK_WATCH,
  forecastOf,
  loaderConditions,
  loaderConditionText,
  parseWorkWatch,
  pickupWaitTexts,
  placeText,
  prepositionNote,
  waitingReasonText,
  watchedLocation,
  workWatchOf,
  type WatchedDevice,
} from './workWatch';

/** サーバーが送るのと同じ形（JSON）。 */
const wire = {
  version: 3,
  devices: [
    {
      serialNumber: 'AA0001',
      acceptSignals: 'heard',
      finishSignals: 'heard',
      accepting: false,
      processing: ['W-0201'],
      finished: [],
      expectedFinishAt: '2026-12-15T10:30:00+09:00',
      pickupWaits: { todayCount: 2, todayAverageSeconds: 125.4, latestSeconds: 100, latestAt: '2026-12-15T09:40:00+09:00' },
    },
    { serialNumber: 'BB0001', acceptSignals: 'neverHeard', finishSignals: 'neverHeard', accepting: false, processing: [], finished: [], expectedFinishAt: null, pickupWaits: { todayCount: 0, todayAverageSeconds: null, latestSeconds: null, latestAt: null } },
  ],
  loaders: [{ serialNumber: 'LD0001', signals: 'heard', accepting: true, entered: ['W-0301'] }],
  waiting: [
    { commandId: 'CMD-7', workId: 'W-0301', source: { kind: 'loader', serialNumber: 'LD0001' }, destination: { kind: 'device', serialNumber: 'AA0001' }, reason: 'destinationNotAccepting' },
  ],
  prepositions: [
    { deviceSerialNumber: 'AA0001', agv: 'AG0002', workId: 'W-0201', expectedFinishAt: '2026-12-15T10:30:00+09:00', finishedAt: null },
    { deviceSerialNumber: 'CC0001', agv: 'AG0003', workId: 'W-0202', expectedFinishAt: null, finishedAt: '2026-12-15T10:20:00+09:00' },
  ],
};

const device = (over: Partial<WatchedDevice>): WatchedDevice => ({
  serialNumber: 'AA0001',
  acceptSignals: 'heard',
  finishSignals: 'heard',
  accepting: false,
  processing: [],
  finished: [],
  expectedFinishAt: null,
  pickupWaits: { todayCount: 0, todayAverageSeconds: null, latest: null },
  ...over,
});

describe('ワークのコネクテッドの見える化（workWatch）の様子を読む', () => {
  it('サーバーの形を、画面の型にする（日時は Date、先回りのもとは見込みか加工が終わった知らせ）', () => {
    const snapshot = parseWorkWatch(wire);

    expect(snapshot.version).toBe(3);
    expect(snapshot.devices[0]).toEqual({
      serialNumber: 'AA0001',
      acceptSignals: 'heard',
      finishSignals: 'heard',
      accepting: false,
      processing: ['W-0201'],
      finished: [],
      expectedFinishAt: new Date('2026-12-15T01:30:00Z'),
      pickupWaits: { todayCount: 2, todayAverageSeconds: 125.4, latest: { seconds: 100, at: new Date('2026-12-15T00:40:00Z') } },
    });
    expect(snapshot.devices[1]?.pickupWaits).toEqual({ todayCount: 0, todayAverageSeconds: null, latest: null });
    expect(snapshot.loaders).toEqual([{ serialNumber: 'LD0001', signals: 'heard', accepting: true, entered: ['W-0301'] }]);
    expect(snapshot.waiting).toEqual([
      { commandId: 'CMD-7', workId: 'W-0301', source: { kind: 'loader', serialNumber: 'LD0001' }, destination: { kind: 'device', serialNumber: 'AA0001' }, reason: 'destinationNotAccepting' },
    ]);
    expect(snapshot.prepositions).toEqual([
      { deviceSerialNumber: 'AA0001', agv: 'AG0002', workId: 'W-0201', basis: { kind: 'forecast', expectedFinishAt: new Date('2026-12-15T01:30:00Z') } },
      { deviceSerialNumber: 'CC0001', agv: 'AG0003', workId: 'W-0202', basis: { kind: 'finished', finishedAt: new Date('2026-12-15T01:20:00Z') } },
    ]);
  });

  it('コネクテッドでなければ、どれも空で届く', () => {
    expect(parseWorkWatch({ version: 1, devices: [], loaders: [], waiting: [], prepositions: [] })).toEqual({ version: 1, ...EMPTY_WORK_WATCH });
  });

  it.each([
    ['番号がない', { ...wire, version: 0 }],
    ['装置の一覧がない', { ...wire, devices: undefined }],
    ['知らない知らせの様子', { ...wire, devices: [{ ...wire.devices[0], acceptSignals: 'maybe' }] }],
    ['「加工が終わった」の知らせの様子がない', { ...wire, devices: [{ ...wire.devices[0], finishSignals: undefined }] }],
    ['「受け入れできる」を受けていないのに、受け入れできる', { ...wire, devices: [{ ...wire.devices[0], acceptSignals: 'neverHeard', accepting: true }] }],
    ['「加工が終わった」を受けていないのに、加工が終わったワークがある', { ...wire, devices: [{ ...wire.devices[0], finishSignals: 'neverHeard', finished: ['W-9'] }] }],
    ['読めない見込みの時刻', { ...wire, devices: [{ ...wire.devices[0], expectedFinishAt: 'あとで' }] }],
    ['待ち時間の実績がない', { ...wire, devices: [{ ...wire.devices[0], pickupWaits: undefined }] }],
    ['直近の値だけあって、時刻がない', { ...wire, devices: [{ ...wire.devices[0], pickupWaits: { todayCount: 1, todayAverageSeconds: 10, latestSeconds: 10, latestAt: null } }] }],
    ['知らない待っているわけ', { ...wire, waiting: [{ ...wire.waiting[0], reason: 'operationStopped' }] }],
    ['ローダーでも装置でもない搬送元', { ...wire, waiting: [{ ...wire.waiting[0], source: { kind: 'station', serialNumber: 'ST0001' } }] }],
    ['先回りのもとが、どちらもない', { ...wire, prepositions: [{ ...wire.prepositions[0], expectedFinishAt: null }] }],
    ['先回りのもとが、どちらもある', { ...wire, prepositions: [{ ...wire.prepositions[0], finishedAt: '2026-12-15T10:20:00+09:00' }] }],
    ['先回りの AGV がない', { ...wire, prepositions: [{ ...wire.prepositions[0], agv: '' }] }],
  ])('形が正しくなければ例外にする（%s）', (_, value) => {
    expect(() => parseWorkWatch(value)).toThrow(TypeError);
  });

  it('まだ届いていなければ、何もないものとして出す（今の見た目を変えない）。切れているあいだは、最後に受け取ったものを出す', () => {
    const snapshot = parseWorkWatch(wire);

    expect(workWatchOf({ kind: 'waiting' })).toBe(EMPTY_WORK_WATCH);
    expect(workWatchOf({ kind: 'live', snapshot }).devices).toBe(snapshot.devices);
    expect(workWatchOf({ kind: 'stale', snapshot }).waiting).toBe(snapshot.waiting);
  });
});

describe('装置の様子', () => {
  it('知らせをまだ受けていない装置は、それだけを出す', () => {
    expect(deviceConditions(device({ acceptSignals: 'neverHeard', finishSignals: 'neverHeard' }))).toEqual([{ kind: 'neverHeard' }]);
  });

  it('受け入れできる、加工中、加工が終わって取りに来るのを待っている、は同時に成り立つので、それぞれ出す', () => {
    expect(deviceConditions(device({ accepting: true }))).toEqual([{ kind: 'accepting' }]);
    expect(deviceConditions(device({ processing: ['W-1'] }))).toEqual([{ kind: 'processing', works: ['W-1'] }]);
    expect(deviceConditions(device({ finished: ['W-2'] }))).toEqual([{ kind: 'finished', works: ['W-2'] }]);
    expect(deviceConditions(device({ accepting: true, processing: ['W-1'], finished: ['W-2', 'W-3'] }))).toEqual([
      { kind: 'accepting' },
      { kind: 'processing', works: ['W-1'] },
      { kind: 'finished', works: ['W-2', 'W-3'] },
    ]);
  });

  it('知らせを受けたことがあって、どれでもなければ「受け入れできない」', () => {
    expect(deviceConditions(device({}))).toEqual([{ kind: 'notAccepting' }]);
  });

  it('知らせをまだ受けていないことは、知らせの種類ごとに出す（受けたことのある種類の様子は、そのまま出す）', () => {
    // 「受け入れできる」だけを送る装置：加工の知らせがないことを添える
    expect(deviceConditions(device({ finishSignals: 'neverHeard', accepting: true }))).toEqual([{ kind: 'accepting' }, { kind: 'finishNeverHeard' }]);
    expect(deviceConditions(device({ finishSignals: 'neverHeard' }))).toEqual([{ kind: 'notAccepting' }, { kind: 'finishNeverHeard' }]);
    expect(deviceConditions(device({ finishSignals: 'neverHeard', processing: ['W-1'] }))).toEqual([{ kind: 'processing', works: ['W-1'] }, { kind: 'finishNeverHeard' }]);

    // 「加工が終わった」だけを送る装置：受け入れの知らせがないことを添える（「受け入れできない」とは言わない）
    expect(deviceConditions(device({ acceptSignals: 'neverHeard' }))).toEqual([{ kind: 'acceptNeverHeard' }]);
    expect(deviceConditions(device({ acceptSignals: 'neverHeard', finished: ['W-2'] }))).toEqual([{ kind: 'finished', works: ['W-2'] }, { kind: 'acceptNeverHeard' }]);
  });

  it('様子の文と、地図に出す短い札', () => {
    expect(conditionText({ kind: 'neverHeard' })).toBe('知らせをまだ受けていない');
    expect(conditionText({ kind: 'accepting' })).toBe('受け入れできる');
    expect(conditionText({ kind: 'notAccepting' })).toBe('受け入れできない');
    expect(conditionText({ kind: 'processing', works: ['W-1'] })).toBe('加工中');
    expect(conditionText({ kind: 'finished', works: ['W-2'] })).toBe('加工が終わって、取りに来るのを待っている');

    expect(conditionText({ kind: 'acceptNeverHeard' })).toBe('受け入れの知らせをまだ受けていない');
    expect(conditionText({ kind: 'finishNeverHeard' })).toBe('加工の知らせをまだ受けていない');

    expect(conditionTag({ kind: 'neverHeard' })).toBe('知らせなし');
    expect(conditionTag({ kind: 'acceptNeverHeard' })).toBe('受け入れの知らせなし');
    expect(conditionTag({ kind: 'finishNeverHeard' })).toBe('加工の知らせなし');
    expect(conditionTag({ kind: 'accepting' })).toBe('受け入れできる');
    expect(conditionTag({ kind: 'notAccepting' })).toBe('受け入れできない');
    expect(conditionTag({ kind: 'processing', works: ['W-1'] })).toBe('加工中');
    expect(conditionTag({ kind: 'finished', works: ['W-2', 'W-3'] })).toBe('取り待ち 2');
  });
});

describe('ローダーの様子', () => {
  const loader = { serialNumber: 'LD0001', signals: 'heard', accepting: false, entered: [] } as const;

  it('知らせをまだ受けていないローダーは、それだけを出す', () => {
    expect(loaderConditions({ ...loader, signals: 'neverHeard' })).toEqual([{ kind: 'neverHeard' }]);
  });

  it('出庫を受け入れできるかは、いつも出す。入庫して運ばれるのを待っているワークがあれば、それも出す', () => {
    expect(loaderConditions({ ...loader, accepting: true })).toEqual([{ kind: 'accepting' }]);
    expect(loaderConditions(loader)).toEqual([{ kind: 'notAccepting' }]);
    expect(loaderConditions({ ...loader, accepting: true, entered: ['W-1', 'W-2'] })).toEqual([{ kind: 'accepting' }, { kind: 'entered', works: ['W-1', 'W-2'] }]);
    expect(loaderConditions({ ...loader, entered: ['W-1'] })).toEqual([{ kind: 'notAccepting' }, { kind: 'entered', works: ['W-1'] }]);
  });

  it('様子の文', () => {
    expect(loaderConditionText({ kind: 'neverHeard' })).toBe('知らせをまだ受けていない');
    expect(loaderConditionText({ kind: 'accepting' })).toBe('出庫を受け入れできる');
    expect(loaderConditionText({ kind: 'notAccepting' })).toBe('出庫を受け入れできない');
    expect(loaderConditionText({ kind: 'entered', works: ['W-1'] })).toBe('入庫して、運ばれるのを待っている');
  });
});

describe('ワークの一覧の所在を、装置の知らせに合わせる', () => {
  const watch = { ...EMPTY_WORK_WATCH, devices: [device({ serialNumber: 'BB0001', processing: ['W-6'], finished: ['W-3'] })] };

  it('装置の上で加工中と持っているワークでも、装置が「加工が終わった」と知らせていれば、加工が終わったとして出す', () => {
    expect(watchedLocation({ kind: 'device', device: 'BB0001', phase: 'processing' }, 'W-3', watch)).toEqual({ kind: 'device', device: 'BB0001', phase: 'finished' });
  });

  it('場所だけが届くワーク（上位と連携しているとき）も、装置が「加工が終わった」と知らせていれば、加工が終わったとして出す。知らせていなければ、場所だけのまま', () => {
    const atBb = { kind: 'device', device: 'BB0001', phase: 'notTracked' } as const;

    expect(watchedLocation(atBb, 'W-3', watch)).toEqual({ kind: 'device', device: 'BB0001', phase: 'finished' });
    expect(watchedLocation(atBb, 'W-6', watch)).toBe(atBb); // 加工中と知らせていても、「加工が終わった」でなければ場所だけ
    expect(watchedLocation(atBb, 'W-3', EMPTY_WORK_WATCH)).toBe(atBb); // 知らせを受けていない装置
    expect(watchedLocation({ kind: 'device', device: 'AA0001', phase: 'notTracked' }, 'W-3', watch)).toEqual({ kind: 'device', device: 'AA0001', phase: 'notTracked' }); // ほかの装置
  });

  it('知らせのないワーク、ほかの装置、要確認、装置の上でない所在は、そのまま', () => {
    const processingAtBb = { kind: 'device', device: 'BB0001', phase: 'processing' } as const;
    expect(watchedLocation(processingAtBb, 'W-6', watch)).toBe(processingAtBb);
    const atOther = { kind: 'device', device: 'AA0001', phase: 'processing' } as const;
    expect(watchedLocation(atOther, 'W-3', watch)).toBe(atOther);
    const needsCheck = { kind: 'device', device: 'BB0001', phase: 'needsCheck' } as const;
    expect(watchedLocation(needsCheck, 'W-3', watch)).toBe(needsCheck);
    const onLoader = { kind: 'loader', loader: 'LD0001' } as const;
    expect(watchedLocation(onLoader, 'W-3', watch)).toBe(onLoader);
    expect(watchedLocation(processingAtBb, 'W-3', EMPTY_WORK_WATCH)).toBe(processingAtBb);
  });
});

describe('加工が終わる見込み（あと何分）', () => {
  const expected = new Date(2026, 11, 15, 10, 30, 0);
  const at = (minutes: number, seconds = 0) => new Date(2026, 11, 15, 10, minutes, seconds);

  it('残りは、分に切り上げて出す', () => {
    expect(forecastOf(expected, at(27))).toEqual({ overdue: false, text: 'あと 3 分', clock: '10:30' });
    expect(forecastOf(expected, at(27, 1))).toEqual({ overdue: false, text: 'あと 3 分', clock: '10:30' });
    expect(forecastOf(expected, at(28, 0))).toEqual({ overdue: false, text: 'あと 2 分', clock: '10:30' });
    expect(forecastOf(expected, at(29, 59))).toEqual({ overdue: false, text: 'あと 1 分', clock: '10:30' });
  });

  it('見込みの時刻ちょうどからは、過ぎていることがわかるように出す（「まもなく」とはしない）', () => {
    expect(forecastOf(expected, at(30))).toEqual({ overdue: true, text: '見込みの時刻を過ぎています', clock: '10:30' });
    expect(forecastOf(expected, at(30, 59))).toEqual({ overdue: true, text: '見込みの時刻を過ぎています', clock: '10:30' });
    expect(forecastOf(expected, at(31))).toEqual({ overdue: true, text: '見込みを 1 分過ぎています', clock: '10:30' });
    expect(forecastOf(expected, at(42, 30))).toEqual({ overdue: true, text: '見込みを 12 分過ぎています', clock: '10:30' });
  });
});

describe('待ち時間の実績', () => {
  it('時間は、分と秒で出す（秒は四捨五入）', () => {
    expect(durationText(0)).toBe('0 秒');
    expect(durationText(59.4)).toBe('59 秒');
    expect(durationText(59.6)).toBe('1 分');
    expect(durationText(60)).toBe('1 分');
    expect(durationText(125.4)).toBe('2 分 5 秒');
    expect(durationText(3725)).toBe('62 分 5 秒');
  });

  it('今日の回数と平均、直近の値を出す', () => {
    expect(pickupWaitTexts({ todayCount: 2, todayAverageSeconds: 125.4, latest: { seconds: 100, at: new Date(2026, 11, 15, 9, 40) } })).toEqual({
      today: '今日 2 回（平均 2 分 5 秒）',
      latest: '直近 1 分 40 秒（12/15 09:40）',
    });
  });

  it('今日の実績がなければ、平均は出さない。まだ実績がなければ、直近は「まだない」', () => {
    expect(pickupWaitTexts({ todayCount: 0, todayAverageSeconds: null, latest: { seconds: 30, at: new Date(2026, 11, 14, 17, 5) } })).toEqual({
      today: '今日 0 回',
      latest: '直近 30 秒（12/14 17:05）',
    });
    expect(pickupWaitTexts({ todayCount: 0, todayAverageSeconds: null, latest: null })).toEqual({ today: '今日 0 回', latest: '直近 まだない' });
  });
});

describe('待たせている上位の頼みと、先回り', () => {
  it('待っているわけの文', () => {
    expect(waitingReasonText('destinationNotAccepting')).toBe('搬送先が受け入れできない');
    expect(waitingReasonText('sourceNotFinished')).toBe('搬送元の加工が終わっていない');
  });

  it('搬送元と搬送先の文', () => {
    expect(placeText({ kind: 'loader', serialNumber: 'LD0001' })).toBe('ローダー LD0001');
    expect(placeText({ kind: 'device', serialNumber: 'AA0001' })).toBe('装置 AA0001');
  });

  it('先回りのわけ：見積もりで寄せたものは見込みを待ち、加工が終わった知らせで寄せたものは積む頼みを待っている', () => {
    expect(prepositionNote({ deviceSerialNumber: 'AA0001', agv: 'AG0002', workId: 'W-0201', basis: { kind: 'forecast', expectedFinishAt: new Date() } })).toBe(
      'W-0201 の加工が終わるのを待っています。',
    );
    expect(prepositionNote({ deviceSerialNumber: 'AA0001', agv: 'AG0002', workId: 'W-0201', basis: { kind: 'finished', finishedAt: new Date() } })).toBe(
      'W-0201 の加工は終わっています。上位システムからの、積む頼みを待っています。',
    );
  });
});
