import { describe, expect, it } from 'vitest';
import { DEFAULT_HISTORY_CATEGORIES, historyText, parseHistoryPage, readHistoryCategories, writeHistoryCategories } from './consumableHistory';

const wire = {
  hasMore: true,
  entries: [
    { at: '2026-11-18T09:00:00.0000000+00:00', category: 'designation', kind: 'designated', operator: 'alice', deviceSerialNumber: 'AA0001' },
    {
      at: '2026-11-18T08:00:00.0000000+00:00',
      category: 'location',
      kind: 'moved',
      from: { kind: 'agv', transport: 12 },
      to: { kind: 'handover', deviceSerialNumber: 'AA0001', stocker: 1, slot: 2 },
    },
    { at: '2026-11-18T07:00:00.0000000+00:00', category: 'condition', kind: 'conditionChanged', condition: 'used', fromCondition: 'new' },
  ],
};

class MemoryStorage implements Storage {
  private readonly items = new Map<string, string>();
  get length() {
    return this.items.size;
  }
  clear() {
    this.items.clear();
  }
  getItem(key: string) {
    return this.items.get(key) ?? null;
  }
  key(index: number) {
    return [...this.items.keys()][index] ?? null;
  }
  removeItem(key: string) {
    this.items.delete(key);
  }
  setItem(key: string, value: string) {
    this.items.set(key, value);
  }
}

describe('プレートの置き場所', () => {
  it('置き場所のプレートの上にあったことを読み、文にする', () => {
    const page = parseHistoryPage({
      entries: [{ at: '2026-12-04T00:00:00Z', category: 'location', kind: 'moved', from: { kind: 'agv', transport: 3 }, to: { kind: 'plate', deviceSerialNumber: 'DD0001', place: 2 } }],
      hasMore: false,
    });

    expect(page.entries[0]?.change).toEqual({ kind: 'moved', from: { kind: 'agv', transport: 3 }, to: { kind: 'plate', device: 'DD0001', place: 2 } });
    expect(historyText(page.entries[0]!.change).text).toContain('DD0001 の置き場所2');
  });
});

describe('parseHistoryPage', () => {
  it('サーバーから届いたこれまでの動きを、型にする', () => {
    const page = parseHistoryPage(wire);

    expect(page.hasMore).toBe(true);
    expect(page.entries.map((e) => e.category)).toEqual(['designation', 'location', 'condition']);
    expect(page.entries[0]?.at.toISOString()).toBe('2026-11-18T09:00:00.000Z');
    expect(page.entries[1]?.change).toEqual({ kind: 'moved', from: { kind: 'agv', transport: 12 }, to: { kind: 'handover', device: 'AA0001' } });
  });

  it.each([
    ['並びがない', { hasMore: false }],
    ['日時が読めない', { hasMore: false, entries: [{ ...wire.entries[0], at: 'yesterday' }] }],
    ['知らない種類', { hasMore: false, entries: [{ ...wire.entries[0], category: 'weather' }] }],
    ['知らない中身', { hasMore: false, entries: [{ ...wire.entries[0], kind: 'flew' }] }],
    ['操作した利用者がない', { hasMore: false, entries: [{ ...wire.entries[0], operator: null }] }],
    ['知らない所在', { hasMore: false, entries: [{ ...wire.entries[1], to: { kind: 'moon' } }] }],
  ])('形が正しくなければ、例外にする（%s）', (_, value) => {
    expect(() => parseHistoryPage(value)).toThrow();
  });
});

describe('historyText', () => {
  it('何が起きたかを文にし、操作した利用者は分けて返す', () => {
    expect(historyText({ kind: 'moved', from: { kind: 'outside' }, to: { kind: 'station', station: 'ST0001' } })).toEqual({ text: 'システムの外 から ST0001 へ', operator: null });
    expect(historyText({ kind: 'moved', from: { kind: 'slot', device: 'AA0001', stocker: 1, slot: 2 }, to: { kind: 'processing', device: 'AA0001' } }).text).toBe(
      'AA0001 のストッカー1 のスロット2 から AA0001 の加工部 へ',
    );
    expect(historyText({ kind: 'conditionChanged', from: 'new', to: 'used' }).text).toBe('新品から中古品になった');
    expect(historyText({ kind: 'checkRaised', reason: 'idMismatch' }).text).toBe('要確認になった（装置で ID が食い違った）');
    expect(historyText({ kind: 'edited', operator: 'alice', variety: 'DR-5', condition: 'used', location: { kind: 'unknown' } })).toEqual({
      text: '手入力で直した（DR-5、中古品、所在不明）',
      operator: 'alice',
    });
    expect(historyText({ kind: 'designationCanceled', operator: 'bob', device: 'BB0001' })).toEqual({ text: 'BB0001 への指名を取り消した', operator: 'bob' });
  });
});

describe('出す種類の覚え方', () => {
  it('まだ選んでいなければ、入れ先のスロットと要確認を除いて出す', () => {
    expect(readHistoryCategories(new MemoryStorage())).toEqual(DEFAULT_HISTORY_CATEGORIES);
    expect(readHistoryCategories(null)).toEqual(DEFAULT_HISTORY_CATEGORIES);
  });

  it('選んだ種類を残し、次に読むとその種類にする（知らない種類は捨てる）', () => {
    const storage = new MemoryStorage();

    writeHistoryCategories(storage, ['check', 'location']);
    const read = readHistoryCategories(storage);
    storage.setItem('flowhub.consumableHistory.categories', '["weather","shipment"]');

    expect(read).toEqual(['location', 'check']);
    expect(readHistoryCategories(storage)).toEqual(['shipment']);
  });

  it('置き場が壊れていれば、最初の種類にする', () => {
    const storage = new MemoryStorage();
    storage.setItem('flowhub.consumableHistory.categories', '{');

    expect(readHistoryCategories(storage)).toEqual(DEFAULT_HISTORY_CATEGORIES);
  });
});
