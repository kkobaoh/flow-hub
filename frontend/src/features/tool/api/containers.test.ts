import { describe, expect, it } from 'vitest';
import { containerNotice, containerPlaceText, containerRequest, parseContainers } from './containers';

describe('入れ物の一覧（消耗品のスタンダード）', () => {
  it('サーバーの形を読み、所在の種類ごとに要る項目を確かめる', () => {
    const snapshot = parseContainers({
      version: 3,
      containers: [
        { id: 'P-1', kind: 'BLADE', place: { kind: 'station', serialNumber: 'ST0001', transportId: null, lostReason: null } },
        { id: 'P-2', kind: 'BLADE', place: { kind: 'agv', serialNumber: null, transportId: 7, lostReason: null } },
        { id: 'P-3', kind: 'BOARD', place: { kind: 'lost', serialNumber: null, transportId: null, lostReason: 'idMismatch' } },
      ],
    });

    expect(snapshot.version).toBe(3);
    expect(snapshot.containers.map((c) => [c.id, c.kind, containerPlaceText(c.place)])).toEqual([
      ['P-1', 'BLADE', 'ステーション ST0001'],
      ['P-2', 'BLADE', 'AGV の中（搬送 #7）'],
      ['P-3', 'BOARD', '所在不明（受け渡しで、約束と違う入れ物の ID が届きました）'],
    ]);
  });

  it('知らない所在や足りない項目は読まない', () => {
    expect(() => parseContainers({ version: 1, containers: [{ id: 'P-1', kind: 'BLADE', place: { kind: 'loader', serialNumber: 'LD0001' } }] })).toThrow(TypeError);
    expect(() => parseContainers({ version: 1, containers: [{ id: 'P-1', kind: 'BLADE', place: { kind: 'device', serialNumber: null } }] })).toThrow(TypeError);
    expect(() => parseContainers({ version: 1, containers: [{ id: '', kind: 'BLADE', place: { kind: 'device', serialNumber: 'AA0001' } }] })).toThrow(TypeError);
    expect(() => parseContainers({ version: 0, containers: [] })).toThrow(TypeError);
  });

  it('所在を直す・取り除いたを、入れ物の窓口へ送る形にする', () => {
    expect(containerRequest({ kind: 'place', container: 'P/1', place: { kind: 'device', serialNumber: 'AA0001' } })).toEqual({
      path: '/consumables/containers/P%2F1/location',
      body: { kind: 'device', serialNumber: 'AA0001' },
    });
    expect(containerRequest({ kind: 'remove', container: 'P-1' })).toEqual({ path: '/consumables/containers/P-1/remove', body: {} });
  });

  it('結果を画面の文にする（受け付けたときは出さない）', () => {
    expect(containerNotice('corrected')).toBeNull();
    expect(containerNotice('saved')).toBeNull();
    expect(containerNotice('notCorrectable')).toBe('その入れ物は、所在不明か AGV の中ではないので、所在を直せませんでした（何も変えていません）。表示を確かめてください。');
    expect(containerNotice('placeNotRegistered')).toBe('そのステーションか装置は、登録にないので、所在を直せませんでした（何も変えていません）。表示を確かめてください。');
    expect(containerNotice('notFound')).toBe('その入れ物は、もう記録にありません（何も変えていません）。表示を確かめてください。');
    expect(containerNotice('failed')).toBe('送れませんでした。サーバーから応答がありません。表示を確かめてください。');
    expect(containerNotice('forbidden')).toBe('入れ物を手直しする権限がありません（何も変えていません）。表示を確かめてください。');
  });
});
