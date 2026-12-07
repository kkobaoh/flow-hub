import { describe, expect, it } from 'vitest';
import { byIdNumber, matchesQuery, sortForList } from './listing';

describe('byIdNumber（番号の順）', () => {
  it('番号は数として比べる（AG0002 は AG0010 より前）', () => {
    expect(['AG0010', 'AG0002', 'AG0001'].sort(byIdNumber)).toEqual(['AG0001', 'AG0002', 'AG0010']);
  });
});

describe('sortForList（気をつけるものを上、残りは番号の順）', () => {
  it('気をつけるものを上にし、それぞれの中は番号の順にする', () => {
    const items = [
      { id: 'AG0010', watch: false },
      { id: 'AG0003', watch: true },
      { id: 'AG0002', watch: false },
      { id: 'AG0011', watch: true },
    ];

    expect(sortForList(items, (i) => i.watch).map((i) => i.id)).toEqual(['AG0003', 'AG0011', 'AG0002', 'AG0010']);
  });
});

describe('matchesQuery（探す）', () => {
  it('大文字・小文字、区切りの「-」と空白を気にせず、含んでいれば合うとする', () => {
    expect(matchesQuery('AG0002', '2')).toBe(true);
    expect(matchesQuery('AG0002', 'agv2')).toBe(true);
    expect(matchesQuery('AG0002', 'AG0002')).toBe(true);
    expect(matchesQuery('AG0002', '3')).toBe(false);
  });

  it('何も入れていなければ、すべてに合う', () => {
    expect(matchesQuery('AG0002', '')).toBe(true);
    expect(matchesQuery('AG0002', '  ')).toBe(true);
  });
});
