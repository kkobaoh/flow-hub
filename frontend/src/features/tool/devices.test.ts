import { describe, expect, it } from 'vitest';
import { equipmentId } from './equipment';
import { panelId } from '../routing/model';
import { chooseDevice, draftOf, placeDraftOf, placeProblem, settingProblem, slotCapacity, toSaved, toSavedPlaces, type DeviceInside, type PlaceSettingRow, type Stocker } from './devices';

const slots = (name: string, count: number): Stocker => ({
  name,
  layout: 'slots',
  slots: Array.from({ length: count }, (_, i) => ({ number: i + 1, content: { kind: 'empty' } })),
});

function device(id: string, stockers: readonly Stocker[] = [slots('ストッカー1', 3)]): DeviceInside {
  return { id: equipmentId(id), panel: panelId('D1'), processing: [], stockers, handover: [], setting: [], places: [] };
}

describe('chooseDevice（出す装置）', () => {
  const devices = [device('AB0001'), device('BB0001'), device('AA0001')];

  it('指定した装置があれば、それを出す', () => {
    expect(chooseDevice(devices, 'BB0001')?.id).toBe('BB0001');
  });

  it('指定がないときや、ない装置のときは、番号がいちばん小さい装置', () => {
    expect(chooseDevice(devices, null)?.id).toBe('AA0001');
    expect(chooseDevice(devices, 'ZZ0001')?.id).toBe('AA0001');
  });

  it('装置がなければ null', () => {
    expect(chooseDevice([], null)).toBeNull();
  });
});

describe('slotCapacity（スロットの数）', () => {
  it('すべてのストッカーのスロットを足す', () => {
    expect(slotCapacity(device('AA0001', [slots('ストッカー1', 3), slots('ストッカー2', 3)]))).toBe(6);
  });

  it('プレートの置き場所は数えない', () => {
    expect(slotCapacity(device('AA0001', [slots('ストッカー1', 3), { name: 'ストッカー（プレートの置き場所 2枚）', layout: 'plate', places: [] }]))).toBe(3);
  });
});

describe('settingProblem（保存できない理由）', () => {
  it('合計がスロットの数を超えたら保存できない', () => {
    const draft = [
      { variety: '[品種A]', target: '4', priority: '' },
      { variety: '[品種B]', target: '3', priority: '' },
    ];

    expect(settingProblem(draft, 6)).toBe('合計 7個が、スロットの数（6）を超えています。');
    expect(settingProblem(draft, 7)).toBeNull();
  });

  it('上限がない（プレート）ときは、合計を確かめない', () => {
    expect(settingProblem([{ variety: '[品種A]', target: '40', priority: '' }], null)).toBeNull();
  });

  it('個数は 0 以上の整数でなければ保存できない', () => {
    expect(settingProblem([{ variety: '[品種A]', target: '', priority: '' }], 6)).toBe('[品種A] の個数を、0 以上の整数で入れてください。');
    expect(settingProblem([{ variety: '[品種A]', target: '-1', priority: '' }], 6)).not.toBeNull();
    expect(settingProblem([{ variety: '[品種A]', target: '1.5', priority: '' }], 6)).not.toBeNull();
    expect(settingProblem([{ variety: '[品種A]', target: '0', priority: '' }], 6)).toBeNull();
  });

  it('優先度は、空か 1 以上の整数', () => {
    expect(settingProblem([{ variety: '[品種A]', target: '1', priority: '0' }], 6)).toBe('[品種A] の優先度は、空か 1 以上の整数で入れてください。');
    expect(settingProblem([{ variety: '[品種A]', target: '1', priority: '1.5' }], 6)).not.toBeNull();
    expect(settingProblem([{ variety: '[品種A]', target: '1', priority: ' 2 ' }], 6)).toBeNull();
    expect(settingProblem([{ variety: '[品種A]', target: '1', priority: '' }], 6)).toBeNull();
  });
});

describe('toSaved（保存する設定）', () => {
  it('0個の品種は、設定から外す。優先度は空なら null', () => {
    expect(
      toSaved([
        { variety: '[品種A]', target: '2', priority: '3' },
        { variety: '[品種B]', target: '0', priority: '1' },
        { variety: '[品種C]', target: '1', priority: '' },
      ]),
    ).toEqual([
      { variety: '[品種A]', target: 2, priority: 3 },
      { variety: '[品種C]', target: 1, priority: null },
    ]);
  });

  it('編集を始めるときは、いまの優先度を入れておく（なければ空）', () => {
    expect(
      draftOf([
        { variety: '[品種A]', target: 2, have: 2, priority: 1, status: 'enough' },
        { variety: '[品種B]', target: 1, have: 1, priority: null, status: 'enough' },
      ]),
    ).toEqual([
      { variety: '[品種A]', target: '2', priority: '1' },
      { variety: '[品種B]', target: '1', priority: '' },
    ]);
  });
});

describe('置き場所ごとの設定の下書き', () => {
  const places: PlaceSettingRow[] = [
    { number: 1, counts: [{ variety: 'CT-1', count: 2 }], priority: 1, state: 'プレートがある（まだ使う）', tone: 'ok' },
    { number: 2, counts: [], priority: null, state: '空き', tone: 'quiet' },
  ];

  it('いまの設定から下書きを作り、個数と優先度は入力のままの文字にする', () => {
    expect(placeDraftOf(places)).toEqual([
      { number: 1, lines: [{ variety: 'CT-1', count: '2' }], priority: '1' },
      { number: 2, lines: [], priority: '' },
    ]);
  });

  it('個数は 1 以上の整数、優先度は空か 1 以上の整数でないと保存できない', () => {
    expect(placeProblem([{ number: 1, lines: [{ variety: 'CT-1', count: '0' }], priority: '' }])).toBe('置き場所1 の CT-1 の個数を、1 以上の整数で入れてください。');
    expect(placeProblem([{ number: 2, lines: [{ variety: 'CT-1', count: '1' }], priority: '0' }])).toBe('置き場所2 の優先度は、空か 1 以上の整数で入れてください。');
    expect(placeProblem(placeDraftOf(places))).toBeNull();
  });

  it('保存するのは、品種のある置き場所だけ（品種のない置き場所は、設定を外す）', () => {
    expect(toSavedPlaces([...placeDraftOf(places), { number: 3, lines: [], priority: '2' }])).toEqual([{ place: 1, priority: 1, counts: [{ variety: 'CT-1', count: 2 }] }]);
  });
});
