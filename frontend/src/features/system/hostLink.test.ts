import { describe, expect, it } from 'vitest';
import { consumableLeftToHost, hostLinkIndicator, hostLinkModeText, hostLinkWorkText, parseHostLink, showsHostLink, stoppedByText, workLeftToHost, type HostLinkSnapshot, type HostLinkView } from './hostLink';

const snapshot = (more: Partial<HostLinkSnapshot> = {}): HostLinkSnapshot => ({ version: 1, workMode: 'standard', consumableMode: 'integrated', hostConnection: 'connected', workHost: 'none', stoppedBy: 'none', ...more });
/** ワークのインテグレーテッドで、上位とつないでいる現場の様子。 */
const linked = (more: Partial<HostLinkSnapshot> = {}): HostLinkSnapshot => snapshot({ workMode: 'integrated', workHost: 'linked', ...more });

describe('parseHostLink', () => {
  it('サーバーから届いた、上位との連携の様子を、型にする', () => {
    expect(parseHostLink({ version: 2, workMode: 'standard', consumableMode: 'integrated', hostConnection: 'disconnected' })).toEqual(
      snapshot({ version: 2, hostConnection: 'disconnected' }),
    );
  });

  it.each([
    ['null', null],
    ['番号がない', { workMode: 'standard', consumableMode: 'integrated', hostConnection: 'connected' }],
    ['知らないワークのモード', { version: 1, workMode: 'standard2', consumableMode: 'integrated', hostConnection: 'connected' }],
    ['古い名前のワークのモード（段階の1つめ）', { version: 1, workMode: 'stage1', consumableMode: 'integrated', hostConnection: 'connected' }],
    ['古い名前の消耗品のモード（連携していない）', { version: 1, workMode: 'standard', consumableMode: 'notLinked', hostConnection: 'connected' }],
    ['消耗品のモードがない', { version: 1, workMode: 'standard', hostConnection: 'connected' }],
    ['知らない通信の様子', { version: 1, workMode: 'standard', consumableMode: 'integrated', hostConnection: 'lost' }],
    ['知らない、上位とつないでいるか', { version: 1, workMode: 'integrated', consumableMode: 'integrated', hostConnection: 'connected', workHost: 'yes', stoppedBy: 'none' }],
    ['知らない、だれが止めたか', { version: 1, workMode: 'integrated', consumableMode: 'integrated', hostConnection: 'connected', workHost: 'linked', stoppedBy: 'operator' }],
  ])('形が正しくなければ、例外にする（%s）', (_, value) => {
    expect(() => parseHostLink(value)).toThrow(TypeError);
  });

  it('上位とつなぐインテグレーテッドの、上位とつないでいるかと、だれが運転を止めたかを読む', () => {
    const wire = { version: 3, workMode: 'integrated', consumableMode: 'integrated', hostConnection: 'disconnected', workHost: 'linked', stoppedBy: 'host' };

    expect(parseHostLink(wire)).toEqual(linked({ version: 3, hostConnection: 'disconnected', stoppedBy: 'host' }));
    expect(parseHostLink({ ...wire, stoppedBy: 'screen' }).stoppedBy).toBe('screen');
  });

  it('項目がない（足す前のサーバー）ときは、上位とつないでいない・だれも止めていないとみなす（今までの見た目のまま）', () => {
    const parsed = parseHostLink({ version: 1, workMode: 'integrated', consumableMode: 'integrated', hostConnection: 'notLinked' });

    expect([parsed.workHost, parsed.stoppedBy]).toEqual(['none', 'none']);
  });
});

describe('hostLinkIndicator（画面に出す、上位との連携）', () => {
  it('届くまでは、わからない', () => {
    expect(hostLinkIndicator({ kind: 'waiting' })).toEqual({ kind: 'unknown' });
  });

  it('届いたら、ワークと消耗品のモードと、上位との通信の様子を出す。切れている間は、最後に受け取ったものを出す', () => {
    const known = { kind: 'known', work: 'standard', consumable: 'integrated', connection: 'connected', workHost: 'none', stoppedBy: 'none' };
    expect(hostLinkIndicator({ kind: 'live', snapshot: snapshot() })).toEqual(known);
    expect(hostLinkIndicator({ kind: 'stale', snapshot: snapshot() })).toEqual(known);
  });
});

describe('showsHostLink（画面の頭に、今のモードを出すか）', () => {
  const of = (view: HostLinkView) => showsHostLink(hostLinkIndicator(view));

  it('届くまでと、ワークも消耗品もインテグレーテッドのときは、出さない', () => {
    expect(of({ kind: 'waiting' })).toBe(false);
    expect(of({ kind: 'live', snapshot: snapshot({ workMode: 'integrated', hostConnection: 'notLinked' }) })).toBe(false);
  });

  it('どちらかが上位と連携していれば、出す', () => {
    expect(of({ kind: 'live', snapshot: snapshot() })).toBe(true);
    expect(of({ kind: 'live', snapshot: snapshot({ workMode: 'integrated', consumableMode: 'standard' }) })).toBe(true);
  });

  it('ワークも消耗品もインテグレーテッドでも、ワークが上位とつないでいれば、出す', () => {
    expect(of({ kind: 'live', snapshot: linked() })).toBe(true);
    expect(of({ kind: 'live', snapshot: linked({ hostConnection: 'disconnected' }) })).toBe(true);
  });
});

describe('hostLinkWorkText（頭に出す、ワークのモードの言葉）', () => {
  const of = (s: HostLinkSnapshot) => {
    const indicator = hostLinkIndicator({ kind: 'live', snapshot: s });
    return indicator.kind === 'known' ? hostLinkWorkText(indicator) : null;
  };

  it('インテグレーテッドで上位とつないでいれば、そのことを添える。ほかは、モードの名前だけ', () => {
    expect(of(linked())).toBe('インテグレーテッド（上位とつないでいる）');
    expect(of(snapshot({ workMode: 'integrated', consumableMode: 'standard' }))).toBe('インテグレーテッド');
    expect(of(snapshot())).toBe('スタンダード');
    expect(of(snapshot({ workMode: 'connected' }))).toBe('コネクテッド');
  });
});

describe('stoppedByText（だれが運転を止めたか）', () => {
  const of = (view: HostLinkView, run: 'running' | 'stopped' | 'unknown') => stoppedByText(hostLinkIndicator(view), run);

  it('上位とつなぐインテグレーテッドで停止中なら、人が画面で止めたか、上位が止めたかを出す', () => {
    expect(of({ kind: 'live', snapshot: linked({ stoppedBy: 'screen' }) }, 'stopped')).toBe('画面で停止（上位システムからは、スタートできません）');
    expect(of({ kind: 'live', snapshot: linked({ stoppedBy: 'host' }) }, 'stopped')).toBe('上位システムが停止');
  });

  it('上位とつないでいない、スタートしている、運転状態がわからない、届いていないときは、何も足さない', () => {
    expect(of({ kind: 'live', snapshot: snapshot({ workMode: 'integrated', stoppedBy: 'screen' }) }, 'stopped')).toBeNull();
    expect(of({ kind: 'live', snapshot: linked({ stoppedBy: 'none' }) }, 'stopped')).toBeNull();
    expect(of({ kind: 'live', snapshot: linked({ stoppedBy: 'screen' }) }, 'running')).toBeNull(); // 運転状態の様子と入れ違いに届いた
    expect(of({ kind: 'live', snapshot: linked({ stoppedBy: 'host' }) }, 'unknown')).toBeNull();
    expect(of({ kind: 'waiting' }, 'stopped')).toBeNull();
  });
});

describe('workLeftToHost（ワークの、上位の役割の画面と操作を出さないか）', () => {
  it('届くまでは、わからない（null）', () => {
    expect(workLeftToHost({ kind: 'unknown' })).toBeNull();
  });

  it('ワークがスタンダードかコネクテッドなら出さず、インテグレーテッドなら出す（消耗品のモードは見ない）', () => {
    expect(workLeftToHost(hostLinkIndicator({ kind: 'live', snapshot: snapshot() }))).toBe(true);
    expect(workLeftToHost(hostLinkIndicator({ kind: 'live', snapshot: snapshot({ workMode: 'connected' }) }))).toBe(true);
    expect(workLeftToHost(hostLinkIndicator({ kind: 'live', snapshot: snapshot({ workMode: 'integrated', consumableMode: 'standard' }) }))).toBe(false);
  });
});

describe('consumableLeftToHost（消耗品の、上位の役割の画面と操作を出さないか）', () => {
  it('届くまでは、わからない（null）', () => {
    expect(consumableLeftToHost({ kind: 'unknown' })).toBeNull();
  });

  it('消耗品がスタンダードなら出さず、インテグレーテッドなら出す（ワークのモードは見ない）', () => {
    expect(consumableLeftToHost(hostLinkIndicator({ kind: 'live', snapshot: snapshot({ consumableMode: 'standard', workMode: 'integrated' }) }))).toBe(true);
    expect(consumableLeftToHost(hostLinkIndicator({ kind: 'live', snapshot: snapshot({ consumableMode: 'integrated', workMode: 'standard' }) }))).toBe(false);
  });
});

describe('hostLinkModeText（モードの言葉）', () => {
  it('インテグレーテッド、スタンダード、コネクテッド', () => {
    expect(hostLinkModeText('integrated')).toBe('インテグレーテッド');
    expect(hostLinkModeText('standard')).toBe('スタンダード');
    expect(hostLinkModeText('connected')).toBe('コネクテッド');
  });
});
