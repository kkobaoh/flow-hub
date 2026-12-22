import { afterEach, describe, expect, it, vi } from 'vitest';
import { loadDiscardedConsumable, parseDiscarded } from './discardedConsumable';

const wire = { result: 'found', id: 'T-1', variety: 'DR-5', condition: 'used', station: 'ST0001', at: '2026-12-22T09:00:00.0000000+00:00' };

describe('廃棄した記録', () => {
  afterEach(() => vi.restoreAllMocks());

  it('記録を読む。品種はわからないこともある', () => {
    expect(parseDiscarded(wire)).toEqual({ id: 'T-1', variety: 'DR-5', condition: 'used', station: 'ST0001', at: new Date('2026-12-22T09:00:00Z') });
    expect(parseDiscarded({ ...wire, variety: null })).toMatchObject({ variety: null });
    expect(parseDiscarded({ result: 'notFound' })).toBe('notFound');
  });

  it('形が正しくなければ例外にする', () => {
    for (const bad of [null, {}, { ...wire, condition: 'old' }, { ...wire, station: '' }, { ...wire, at: 'きのう' }, { ...wire, variety: 3 }]) {
      expect(() => parseDiscarded(bad)).toThrow(TypeError);
    }
  });

  it('ID を URL に使える形にして読み、読めなければ failed', async () => {
    vi.spyOn(console, 'warn').mockImplementation(() => undefined);
    const fetched = vi.spyOn(globalThis, 'fetch').mockResolvedValueOnce(Response.json(wire)).mockResolvedValueOnce(new Response(null, { status: 500 })).mockRejectedValueOnce(new Error('切れた'));

    expect(await loadDiscardedConsumable('', 'T/1', 1000)).toMatchObject({ id: 'T-1' });
    expect(String(fetched.mock.calls[0]![0])).toContain('/consumables/T%2F1/discarded');
    expect(await loadDiscardedConsumable('', 'T-1', 1000)).toBe('failed');
    expect(await loadDiscardedConsumable('', 'T-1', 1000)).toBe('failed');
  });
});
