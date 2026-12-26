import { act } from 'react';
import { describe, expect, it } from 'vitest';
import { render } from '../../testing/render';
import { createFakeLink } from '../../testing/fakeLink';
import { useServer, type ServerView } from './useServer';
import type { ServerLink } from './link';
import { configurationRevisions, equipmentRevisions } from '../../testing/revisions';

function Probe({ link, onView }: { readonly link: ServerLink; readonly onView: (view: ServerView) => void }) {
  onView(useServer(link));
  return null;
}

function watch(link: ServerLink) {
  const views: ServerView[] = [];
  const rendered = render(<Probe link={link} onView={(v) => views.push(v)} />);
  return { latest: () => views[views.length - 1]!, rendered };
}

describe('useServer', () => {
  it('描いたらつなぎ、つながるまでは「つないでいる」で、運転状態はわからない', () => {
    const link = createFakeLink();
    const { latest } = watch(link);

    expect(link.connected).toBe(true);
    expect(latest()).toEqual({ connection: 'connecting', status: { kind: 'waiting' }, hostLink: { kind: 'waiting' }, agvs: { kind: 'waiting' }, messages: { kind: 'waiting' }, map: { kind: 'waiting' }, equipment: { kind: 'waiting' }, transports: { kind: 'waiting' }, consumables: { kind: 'waiting' }, fleet: { kind: 'waiting' }, configuration: { kind: 'waiting' }, works: { kind: 'waiting' }, workWatch: { kind: 'waiting' }, containers: { kind: 'waiting' }, unreadable: [] });
  });

  it('届いた運転状態の様子と、つながりの様子を持つ', () => {
    const link = createFakeLink();
    const { latest } = watch(link);

    act(() => {
      link.emitConnection('connected');
      link.emitSystemStatus({ version: 1, state: 'started' });
    });

    expect(latest()).toMatchObject({ connection: 'connected', status: { kind: 'live', snapshot: { version: 1, state: 'started' } } });
  });

  it('古い番号の様子は捨てる', () => {
    const link = createFakeLink();
    const { latest } = watch(link);

    act(() => {
      link.emitSystemStatus({ version: 3, state: 'stopped' });
      link.emitSystemStatus({ version: 2, state: 'started' });
    });

    expect(latest().status).toEqual({ kind: 'live', snapshot: { version: 3, state: 'stopped' } });
  });

  it('切れたら、最後の様子を古いものにし、つなぎ直したら届いた様子を番号にかかわらず使う', () => {
    const link = createFakeLink();
    const { latest } = watch(link);
    act(() => {
      link.emitConnection('connected');
      link.emitSystemStatus({ version: 7, state: 'started' });
    });

    act(() => link.emitConnection('reconnecting'));
    expect(latest()).toMatchObject({ connection: 'reconnecting', status: { kind: 'stale', snapshot: { version: 7, state: 'started' } } });

    act(() => {
      link.emitConnection('connected');
      link.emitSystemStatus({ version: 1, state: 'stopped' }); // サーバーが起動し直した
    });
    expect(latest().status).toEqual({ kind: 'live', snapshot: { version: 1, state: 'stopped' } });
  });

  it('AGV の様子も、番号の古いものは捨て、切れたら古いものにする', () => {
    const link = createFakeLink();
    const { latest } = watch(link);
    const agv = { id: 'AG0001', panel: 'P3', heading: 90, state: 'idle', control: 'auto', carrierMoving: false, batteryPercent: 50, reservedPanels: [], route: [], transport: null, manual: 'none' } as const;

    act(() => {
      link.emitAgvs({ version: 2, agvs: [agv] });
      link.emitAgvs({ version: 1, agvs: [] });
    });
    expect(latest().agvs).toEqual({ kind: 'live', snapshot: { version: 2, agvs: [agv] } });

    act(() => link.emitConnection('reconnecting'));
    expect(latest().agvs).toEqual({ kind: 'stale', snapshot: { version: 2, agvs: [agv] } });
  });

  it('メッセージの様子も、番号の古いものは捨て、切れたら古いものにする', () => {
    const link = createFakeLink();
    const { latest } = watch(link);
    const message = { sequence: 1, at: new Date('2026-11-24T01:00:00Z'), title: { ja: '搬送を中断しました', en: 'Transport interrupted' }, detail: { ja: '', en: '' } };

    act(() => {
      link.emitMessages({ version: 2, messages: [message] });
      link.emitMessages({ version: 1, messages: [] });
    });
    expect(latest().messages).toEqual({ kind: 'live', snapshot: { version: 2, messages: [message] } });

    act(() => link.emitConnection('reconnecting'));
    expect(latest().messages).toEqual({ kind: 'stale', snapshot: { version: 2, messages: [message] } });
  });

  it('マップの様子も、番号の古いものは捨て、切れたら古いものにする', () => {
    const link = createFakeLink();
    const { latest } = watch(link);
    const map = { version: 2, mapVersion: 1, layout: { panelSizeMm: 1000, panels: [], connections: [] }, equipment: [] };

    act(() => {
      link.emitMap(map);
      link.emitMap({ ...map, version: 1 });
    });
    expect(latest().map).toEqual({ kind: 'live', snapshot: map });

    act(() => link.emitConnection('reconnecting'));
    expect(latest().map).toEqual({ kind: 'stale', snapshot: map });
  });

  it('装置とステーションの様子も、番号の古いものは捨て、切れたら古いものにする', () => {
    const link = createFakeLink();
    const { latest } = watch(link);
    const equipment = { version: 2, revisions: equipmentRevisions, devices: [], stations: [{ id: 'ST0001', panel: 'ST', needsCheck: 1, replenishWaiting: 0, stock: [], items: [], emptyPlates: [], plateRequests: [] }], varieties: [] };

    act(() => {
      link.emitEquipment(equipment);
      link.emitEquipment({ ...equipment, version: 1, stations: [] });
    });
    expect(latest().equipment).toEqual({ kind: 'live', snapshot: equipment });

    act(() => link.emitConnection('reconnecting'));
    expect(latest().equipment).toEqual({ kind: 'stale', snapshot: equipment });
  });

  it('搬送の一覧も、番号の古いものは捨て、切れたら古いものにする', () => {
    const link = createFakeLink();
    const { latest } = watch(link);
    const transports = { version: 2, transports: [] };

    act(() => {
      link.emitTransports(transports);
      link.emitTransports({ version: 1, transports: [] });
    });
    expect(latest().transports).toEqual({ kind: 'live', snapshot: transports });

    act(() => link.emitConnection('reconnecting'));
    expect(latest().transports).toEqual({ kind: 'stale', snapshot: transports });
  });

  it('消耗品の記録も、番号の古いものは捨て、切れたら古いものにする', () => {
    const link = createFakeLink();
    const { latest } = watch(link);
    const consumables = { version: 2, consumables: [] };

    act(() => {
      link.emitConsumables(consumables);
      link.emitConsumables({ version: 1, consumables: [] });
    });
    expect(latest().consumables).toEqual({ kind: 'live', snapshot: consumables });

    act(() => link.emitConnection('reconnecting'));
    expect(latest().consumables).toEqual({ kind: 'stale', snapshot: consumables });
  });

  it('消耗品の構成も、番号の古いものは捨て、切れたら古いものにする', () => {
    const link = createFakeLink();
    const { latest } = watch(link);
    const configuration = { version: 2, revisions: configurationRevisions, processKinds: [], kinds: [], plateTypes: [], varieties: [], devices: [], stations: [], stationSelection: 'nearest' as const, plateCarrier: null, workSizes: [], frameTypes: [], deviceWorkSettings: [], loaders: [], recipes: [], workCarriers: { framed: null, bare: null }, workDesignationSource: 'screen' as const, upstreamDesignation: 'selectable' as const };

    act(() => {
      link.emitConfiguration(configuration);
      link.emitConfiguration({ revisions: configurationRevisions, version: 1, processKinds: [], kinds: [], plateTypes: [], varieties: [], devices: [], stations: [], stationSelection: 'nearest', plateCarrier: null, workSizes: [], frameTypes: [], deviceWorkSettings: [], loaders: [], recipes: [], workCarriers: { framed: null, bare: null }, workDesignationSource: 'screen' as const, upstreamDesignation: 'selectable' as const });
    });
    expect(latest().configuration).toEqual({ kind: 'live', snapshot: configuration });

    act(() => link.emitConnection('reconnecting'));
    expect(latest().configuration).toEqual({ kind: 'stale', snapshot: configuration });
  });

  it('消したら切る', () => {
    const link = createFakeLink();
    const { rendered } = watch(link);

    rendered.rerender(null);

    expect(link.connected).toBe(false);
  });

  it('使えなかった様子の種類を「最新ではない」として持ち、その種類の正しい様子が届いたら外す', () => {
    const link = createFakeLink();
    const { latest } = watch(link);

    act(() => {
      link.emitConnection('connected');
      link.emitUnreadable('agvs');
      link.emitUnreadable('transports');
      link.emitUnreadable('agvs');
    });
    expect(latest().unreadable).toEqual(['agvs', 'transports']);

    act(() => link.emitSystemStatus({ version: 1, state: 'started' }));
    expect(latest().unreadable).toEqual(['agvs', 'transports']); // ほかの種類が届いても外さない

    act(() => link.emitAgvs({ version: 1, agvs: [] }));
    expect(latest().unreadable).toEqual(['transports']);
  });
});
