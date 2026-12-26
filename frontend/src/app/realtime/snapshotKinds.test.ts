import { afterEach, describe, expect, it, vi } from 'vitest';
import { deliverSnapshot, handlerName, SNAPSHOT_KINDS, snapshotKinds, type SnapshotReceiver } from './snapshotKinds';

/** すべての種類の受け取り口を、呼ばれたものを覚える関数にする。 */
function receiver() {
  const handlers = Object.fromEntries(snapshotKinds.map((kind) => [handlerName(kind), vi.fn()]));
  return { ...handlers, onUnreadable: vi.fn() } as unknown as SnapshotReceiver & Record<string, ReturnType<typeof vi.fn>>;
}

afterEach(() => {
  vi.restoreAllMocks();
});

describe('SNAPSHOT_KINDS（様子の種類の表）', () => {
  it('サーバーが送る13種類の名前を、届く順に持つ', () => {
    expect(snapshotKinds).toEqual(['systemStatus', 'hostLink', 'agvs', 'messages', 'map', 'equipment', 'transports', 'consumables', 'fleet', 'configuration', 'works', 'workWatch', 'containers']);
  });

  it('種類ごとに、画面に出す名前を持つ', () => {
    expect(snapshotKinds.map((kind) => SNAPSHOT_KINDS[kind].label.ja)).toEqual([
      '運転状態',
      '上位との連携',
      'AGV',
      'メッセージ',
      'マップ',
      '装置とストッカー',
      '搬送の一覧',
      '消耗品',
      'AGV の登録',
      '消耗品の構成',
      'ワーク',
      'ワークの見える化',
      '入れ物',
    ]);
  });

  it('受け取り口の名前は、種類の名前の頭を大文字にして on を付けたもの', () => {
    expect(handlerName('systemStatus')).toBe('onSystemStatus');
    expect(handlerName('agvs')).toBe('onAgvs');
  });
});

describe('deliverSnapshot（届いた値を読んで渡す）', () => {
  it('形が正しければ、その種類の parse… を通した様子を、その種類の受け取り口へ渡す', () => {
    const handlers = receiver();

    deliverSnapshot(handlers, 'systemStatus', { version: 3, state: 'started' });

    expect(handlers.onSystemStatus).toHaveBeenCalledWith({ version: 3, state: 'started' });
    expect(handlers.onUnreadable).not.toHaveBeenCalled();
  });

  it('形が正しくなければ、受け取り口へは渡さず、使えなかった種類を知らせてログに残す', () => {
    const handlers = receiver();
    const error = vi.spyOn(console, 'error').mockImplementation(() => {});

    deliverSnapshot(handlers, 'agvs', { version: 1 });

    expect(handlers.onAgvs).not.toHaveBeenCalled();
    expect(handlers.onUnreadable).toHaveBeenCalledWith('agvs');
    expect(error.mock.calls[0]![0]).toBe('サーバーから届いた AGV の様子を使えませんでした。');
  });

  it('どの種類も、形の正しくない値は使えなかったことにする', () => {
    vi.spyOn(console, 'error').mockImplementation(() => {});
    for (const kind of snapshotKinds) {
      const handlers = receiver();

      deliverSnapshot(handlers, kind, null);

      expect(handlers.onUnreadable).toHaveBeenCalledWith(kind);
      expect(handlers[handlerName(kind)]).not.toHaveBeenCalled();
    }
  });
});
