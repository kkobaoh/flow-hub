import { describe, expect, it } from 'vitest';
import { byIdNumber, chooseById, matchesQuery, sortForList } from './listing';

describe('byIdNumber（番号の順）', () => {
  it('番号は数として比べる（A-2 は A-10 より前）', () => {
    expect(['A-10', 'A-2', 'A-1'].sort(byIdNumber)).toEqual(['A-1', 'A-2', 'A-10']);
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
    expect(matchesQuery('AB-0002', '2')).toBe(true);
    expect(matchesQuery('AB-0002', 'ab0002')).toBe(true);
    expect(matchesQuery('AB-0002', 'AB-0002')).toBe(true);
    expect(matchesQuery('AB-0002', '3')).toBe(false);
  });

  it('何も入れていなければ、すべてに合う', () => {
    expect(matchesQuery('AG0002', '')).toBe(true);
    expect(matchesQuery('AG0002', '  ')).toBe(true);
  });
});

describe('chooseById（出す1つを選ぶ）', () => {
  const items = [{ id: 'AB0001' }, { id: 'BB0001' }, { id: 'AA0001' }];

  it('指定したものがあれば、それを出す', () => {
    expect(chooseById(items, 'BB0001')?.id).toBe('BB0001');
  });

  it('指定がないときや、ないものを指定したときは、番号がいちばん小さいもの', () => {
    expect(chooseById(items, null)?.id).toBe('AA0001');
    expect(chooseById(items, 'ZZ0001')?.id).toBe('AA0001');
  });

  it('1つもなければ null', () => {
    expect(chooseById([], null)).toBeNull();
  });
});
