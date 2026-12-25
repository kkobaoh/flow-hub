import { afterEach, expect, it, vi } from 'vitest';
import { fetchOperations, noFilter, queryOf, resultLabel } from './operationLog';

afterEach(() => vi.unstubAllGlobals());

it('絞り込みをサーバーの形にする。終わりの日はその日を含む', () => {
  expect(queryOf(noFilter)).toBe('');
  const query = new URLSearchParams(queryOf({ user: ' sato ', text: '停止', fromDay: '2026-12-31', untilDay: '2026-12-31' }, 41));
  expect(query.get('user')).toBe('sato');
  expect(query.get('text')).toBe('停止');
  expect(new Date(query.get('from')!)).toEqual(new Date(2026, 11, 31));
  expect(new Date(query.get('until')!)).toEqual(new Date(2027, 0, 1));
  expect(query.get('before')).toBe('41');
});

it('記録を読み、時刻を日時にする', async () => {
  const fetched = vi.fn(async () => Response.json({
    operations: [{ id: 3, at: '2026-12-22T00:00:00+00:00', user: 'sato', operation: { ja: '運転を停止する', en: 'Stop the system' }, target: '', detail: '', succeeded: true, result: '204' }], hasMore: true,
  }));
  vi.stubGlobal('fetch', fetched);
  const page = await fetchOperations(noFilter, new AbortController().signal);
  expect(page.hasMore).toBe(true);
  expect(page.entries[0]!.at).toEqual(new Date('2026-12-22T00:00:00Z'));
});

it('読めなければわけを出す', async () => {
  vi.stubGlobal('fetch', async () => new Response(null, { status: 403 }));
  await expect(fetchOperations(noFilter, new AbortController().signal)).rejects.toThrow('操作の記録の閲覧には、操作権限が必要です。');
  vi.stubGlobal('fetch', async () => new Response(null, { status: 500 }));
  await expect(fetchOperations(noFilter, new AbortController().signal)).rejects.toThrow('読み込めません');
});

it('結果を言葉にし、知らない符号はそのまま出す', () => {
  expect(resultLabel({ succeeded: true, result: 'saved' })).toBe('できた');
  expect(resultLabel({ succeeded: false, result: 'notFound' })).toBe('できなかった（見つからない）');
  expect(resultLabel({ succeeded: false, result: 'noRoute' })).toBe('できなかった（noRoute）');
});
