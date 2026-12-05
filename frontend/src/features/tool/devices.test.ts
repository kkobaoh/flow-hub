import { describe, expect, it } from 'vitest';
import { equipmentId } from './equipment';
import { panelId } from '../routing/model';
import { chooseDevice, draftOf, settingProblem, slotCapacity, toSaved, type DeviceInside, type Stocker } from './devices';

const slots = (name: string, count: number): Stocker => ({
  name,
  layout: 'slots',
  slots: Array.from({ length: count }, (_, i) => ({ number: i + 1, content: { kind: 'empty' } })),
});

function device(id: string, stockers: readonly Stocker[] = [slots('ストッカー1', 3)]): DeviceInside {
  return { id: equipmentId(id), panel: panelId('D1'), processing: [], stockers, handover: [], setting: [] };
}

describe('chooseDevice（出す装置）', () => {
  const devices = [device('DEV-10'), device('DEV-2'), device('DEV-1')];

  it('指定した装置があれば、それを出す', () => {
    expect(chooseDevice(devices, 'DEV-2')?.id).toBe('DEV-2');
  });

  it('指定がないときや、ない装置のときは、番号がいちばん小さい装置', () => {
    expect(chooseDevice(devices, null)?.id).toBe('DEV-1');
    expect(chooseDevice(devices, 'DEV-99')?.id).toBe('DEV-1');
  });

  it('装置がなければ null', () => {
    expect(chooseDevice([], null)).toBeNull();
  });
});

describe('slotCapacity（スロットの数）', () => {
  it('すべてのストッカーのスロットを足す', () => {
    expect(slotCapacity(device('DEV-1', [slots('ストッカー1', 3), slots('ストッカー2', 3)]))).toBe(6);
  });

  it('プレートの置き場所は数えない', () => {
    expect(slotCapacity(device('DEV-1', [slots('ストッカー1', 3), { name: 'ストッカー（プレートの置き場所 2枚）', layout: 'plate', places: [] }]))).toBe(3);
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
