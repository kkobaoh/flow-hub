import { describe, expect, it } from 'vitest';
import { deviceWorkProblem, loaderProblem, recipeProblems } from './workConfig';

describe('装置のワークの設定', () => {
  it('形は2つとも選び、持てる数は1以上の整数でないと保存できない', () => {
    expect(deviceWorkProblem({ input: '', output: 'bare', capacity: '1' })).toBe('受け取る形を選んでください。');
    expect(deviceWorkProblem({ input: 'bare', output: '', capacity: '1' })).toBe('出す形を選んでください。');
    expect(deviceWorkProblem({ input: 'bare', output: 'framed', capacity: '0' })).toBe('持てる数を、1 以上の整数で入れてください。');
    expect(deviceWorkProblem({ input: 'bare', output: 'framed', capacity: '1.5' })).toBe('持てる数を、1 以上の整数で入れてください。');
    expect(deviceWorkProblem({ input: 'bare', output: 'framed', capacity: ' 2 ' })).toBeNull();
  });
});

describe('ローダー', () => {
  const draft = { id: 'LD0002', panel: 'SP', kind: '', input: 'bare', output: 'framed', capacity: '1' } as const;

  it('そろっていれば保存でき、加えるときだけ、シリアルナンバーの重なりを断る', () => {
    expect(loaderProblem(draft, ['LD0001'], true)).toBeNull();
    expect(loaderProblem(draft, ['LD0002'], true)).toBe('LD0002 は、もう登録してあります。');
    expect(loaderProblem(draft, ['LD0002'], false)).toBeNull();
  });

  it('ローダーの種類は、シリアルナンバーの形が違うときだけ、入れないと加えられない', () => {
    expect(loaderProblem({ ...draft, id: '1号口' }, [], true)).toContain('ローダーの種類を入れてください');
    expect(loaderProblem({ ...draft, id: '1号口', kind: '搬入口' }, [], true)).toBeNull();
    expect(loaderProblem({ ...draft, id: '1号口' }, [], false)).toBeNull(); // 変えるときに空なら、今のまま
  });

  it('足りないものを、入力の順に知らせる', () => {
    expect(loaderProblem({ ...draft, id: ' ', panel: '' }, [], true)).toBe('ローダーのシリアルナンバーを入れてください。');
    expect(loaderProblem({ ...draft, panel: '', input: '' }, [], true)).toBe('受け渡しパネルを選んでください。');
    expect(loaderProblem({ ...draft, input: '', output: '' }, [], true)).toBe('入庫する形を選んでください。');
    expect(loaderProblem({ ...draft, output: '', capacity: '0' }, [], true)).toBe('出庫する形を選んでください。');
    expect(loaderProblem({ ...draft, capacity: '0' }, [], true)).toBe('置ける数を、1 以上の整数で入れてください。');
  });
});

describe('レシピ', () => {
  const dev = (id: string, kind: string) => ({ id, panel: id, slots: [], occupied: [], busy: false, ranks: [], platePlaces: 0, kind });
  const devices = [dev('FR0001', 'FR'), dev('DC0001', 'DC'), dev('GR0001', 'GR'), dev('BR0001', 'BR'), dev('NW0001', 'NW')];
  const settings = [
    { device: 'FR0001', input: 'bare', output: 'framed', capacity: 1 },
    { device: 'DC0001', input: 'framed', output: 'framed', capacity: 1 },
    { device: 'GR0001', input: 'framed', output: 'framed', capacity: 1 },
    { device: 'BR0001', input: 'bare', output: 'bare', capacity: 1 },
  ] as const;
  const use = (device: string, data = 'd') => ({ device, data });

  it('名前と工程と装置とデバイスデータの名前がそろっていなければ保存できない', () => {
    expect(recipeProblems({ id: '', steps: [[use('FR0001')]] }, [], true, settings, devices)).toEqual(['レシピの名前を入れてください。']);
    expect(recipeProblems({ id: 'R', steps: [] }, [], true, settings, devices)).toEqual(['工程を1つ以上入れてください。']);
    expect(recipeProblems({ id: 'R', steps: [[]] }, [], true, settings, devices)).toEqual(['工程1：装置を1台以上選んでください。']);
    expect(recipeProblems({ id: 'R', steps: [[use('')]] }, [], true, settings, devices)).toEqual(['工程1：装置を選んでください。']);
    expect(recipeProblems({ id: 'R', steps: [[use('FR0001', ' ')]] }, [], true, settings, devices)).toEqual(['工程1：FR0001 のデバイスデータの名前を入れてください。']);
    expect(recipeProblems({ id: 'R', steps: [[use('DC0001'), use('DC0001')]] }, [], true, settings, devices)).toEqual(['工程1：DC0001 を2回並べています。']);
    expect(recipeProblems({ id: 'R', steps: [[use('BR0001')]] }, ['R'], true, settings, devices)).toEqual(['R は、もう登録してあります。']);
  });

  it('ワークを扱わない装置、種類のずれ、形がつながらない装置の組を、工程ごとに出す', () => {
    expect(recipeProblems({ id: 'R', steps: [[use('NW0001')], [use('DC0001'), use('GR0001')], [use('BR0001')]] }, [], true, settings, devices)).toEqual([
      '工程1：NW0001 は、ワークを扱う装置ではありません（装置のワークのタブで決めてください）。',
      '工程2：装置の種類がそろっていません（DC、GR）。',
      '工程3：DC0001 が出す形（フレームに載っている）と、BR0001 が受け取る形（そのまま）が合いません。',
      '工程3：GR0001 が出す形（フレームに載っている）と、BR0001 が受け取る形（そのまま）が合いません。',
    ]);
    expect(recipeProblems({ id: 'R', steps: [[use('FR0001')], [use('DC0001')]] }, [], true, settings, devices)).toEqual([]);
  });
});
