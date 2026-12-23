import { describe, expect, it } from 'vitest';
import { consumableHostRole, hostLinkIndicator, hostLinkModeText, hostLinkWorkText, showsHostLink, stoppedByText, workHostRole, type HostLinkView } from './hostLink';
import { parseHostLink, type HostLinkSnapshot } from './api/hostLinkSnapshot';

/** サーバーが決めて送る、連携の判定（ワークがスタンダードで、消耗品がインテグレーテッドのとき）。 */
const workStandard = { workLinked: true, consumableLinked: false, workCellLinked: false, sendsReports: true } as const;
/** どちらもインテグレーテッドで、上位とつながないときの判定。 */
const standalone = { workLinked: false, consumableLinked: false, workCellLinked: false, sendsReports: false } as const;
const snapshot = (more: Partial<HostLinkSnapshot> = {}): HostLinkSnapshot => ({
  version: 1,
  workMode: 'standard',
  consumableMode: 'integrated',
  hostConnection: 'connected',
  workHost: 'none',
  stoppedBy: 'none',
  ...workStandard,
  ...more,
});
/** ワークのインテグレーテッドで、上位とつないでいる現場の様子。 */
const linked = (more: Partial<HostLinkSnapshot> = {}): HostLinkSnapshot => snapshot({ workMode: 'integrated', workHost: 'linked', ...standalone, workCellLinked: true, sendsReports: true, ...more });

describe('parseHostLink', () => {
  it('サーバーから届いた、上位との連携の様子を、型にする', () => {
    expect(parseHostLink({ version: 2, workMode: 'standard', consumableMode: 'integrated', hostConnection: 'disconnected', ...workStandard })).toEqual(
      snapshot({ version: 2, hostConnection: 'disconnected' }),
    );
  });

  it('連携の判定（上位と連携しているか、上位とつないでいるか、報告を送るか）は、サーバーが送ったものを読む（モードから決め直さない）', () => {
    const parsed = parseHostLink({ version: 1, workMode: 'standard', consumableMode: 'integrated', hostConnection: 'connected', workLinked: false, consumableLinked: true, workCellLinked: true, sendsReports: false });

    expect([parsed.workLinked, parsed.consumableLinked, parsed.workCellLinked, parsed.sendsReports]).toEqual([false, true, true, false]);
  });

  it.each([
    ['ワークが連携しているかがない', { workLinked: undefined }],
    ['消耗品が連携しているかが真偽でない', { consumableLinked: 'yes' }],
    ['上位とつないでいるかがない', { workCellLinked: undefined }],
    ['報告を送るかが真偽でない', { sendsReports: 1 }],
  ])('連携の判定が読めなければ、例外にする（%s）', (_, more) => {
    expect(() => parseHostLink({ version: 1, workMode: 'standard', consumableMode: 'integrated', hostConnection: 'connected', ...workStandard, ...more })).toThrow(TypeError);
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
    const wire = { version: 3, workMode: 'integrated', consumableMode: 'integrated', hostConnection: 'disconnected', workHost: 'linked', stoppedBy: 'host', ...standalone, workCellLinked: true, sendsReports: true };

    expect(parseHostLink(wire)).toEqual(linked({ version: 3, hostConnection: 'disconnected', stoppedBy: 'host' }));
    expect(parseHostLink({ ...wire, stoppedBy: 'screen' }).stoppedBy).toBe('screen');
  });

  it('項目がない（足す前のサーバー）ときは、上位とつないでいない・だれも止めていないとみなす（今までの見た目のまま）', () => {
    const parsed = parseHostLink({ version: 1, workMode: 'integrated', consumableMode: 'integrated', hostConnection: 'notLinked', ...standalone });

    expect([parsed.workHost, parsed.stoppedBy]).toEqual(['none', 'none']);
  });
});

describe('hostLinkIndicator（画面に出す、上位との連携）', () => {
  it('届くまでは、わからない', () => {
    expect(hostLinkIndicator({ kind: 'waiting' })).toEqual({ kind: 'unknown' });
  });

  it('届いたら、ワークと消耗品のモードと、上位との通信の様子を出す。切れている間は、最後に受け取ったものを出す', () => {
    const known = { kind: 'known', work: 'standard', consumable: 'integrated', connection: 'connected', workHost: 'none', stoppedBy: 'none', ...workStandard };
    expect(hostLinkIndicator({ kind: 'live', snapshot: snapshot() })).toEqual(known);
    expect(hostLinkIndicator({ kind: 'stale', snapshot: snapshot() })).toEqual(known);
  });
});

describe('showsHostLink（画面の頭に、今のモードを出すか）', () => {
  const of = (view: HostLinkView) => showsHostLink(hostLinkIndicator(view));

  it('届くまでと、ワークも消耗品もインテグレーテッドのとき（サーバーが、報告を送らないと送る）は、出さない', () => {
    expect(of({ kind: 'waiting' })).toBe(false);
    expect(of({ kind: 'live', snapshot: snapshot({ workMode: 'integrated', hostConnection: 'notLinked', ...standalone }) })).toBe(false);
  });

  it('どちらかが上位と連携していれば（サーバーが、報告を送ると送る）、出す', () => {
    expect(of({ kind: 'live', snapshot: snapshot() })).toBe(true);
    expect(of({ kind: 'live', snapshot: snapshot({ workMode: 'integrated', consumableMode: 'standard', workLinked: false, consumableLinked: true }) })).toBe(true);
  });

  it('モードではなく、サーバーが送った判定で決める', () => {
    expect(of({ kind: 'live', snapshot: snapshot({ sendsReports: false }) })).toBe(false);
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
    expect(of(snapshot({ workMode: 'integrated', consumableMode: 'standard', workLinked: false, consumableLinked: true }))).toBe('インテグレーテッド');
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
    expect(of({ kind: 'live', snapshot: snapshot({ workMode: 'integrated', stoppedBy: 'screen', ...standalone }) }, 'stopped')).toBeNull();
    expect(of({ kind: 'live', snapshot: linked({ stoppedBy: 'none' }) }, 'stopped')).toBeNull();
    expect(of({ kind: 'live', snapshot: linked({ stoppedBy: 'screen' }) }, 'running')).toBeNull(); // 運転状態の様子と入れ違いに届いた
    expect(of({ kind: 'live', snapshot: linked({ stoppedBy: 'host' }) }, 'unknown')).toBeNull();
    expect(of({ kind: 'waiting' }, 'stopped')).toBeNull();
  });
});

describe('workHostRole（ワークの、上位の役割の画面と操作を出さないか）', () => {
  it('届くまでは、わからない（null）', () => {
    expect(workHostRole({ kind: 'unknown' })).toBeNull();
  });

  it('サーバーが、ワークが上位と連携している（スタンダードかコネクテッド）と送れば出さず、していないと送れば出す（消耗品の判定は見ない）', () => {
    expect(workHostRole(hostLinkIndicator({ kind: 'live', snapshot: snapshot() }))).toBe(true);
    expect(workHostRole(hostLinkIndicator({ kind: 'live', snapshot: snapshot({ workMode: 'connected' }) }))).toBe(true);
    expect(workHostRole(hostLinkIndicator({ kind: 'live', snapshot: snapshot({ workMode: 'integrated', consumableMode: 'standard', workLinked: false, consumableLinked: true }) }))).toBe(false);
  });

  it('モードではなく、サーバーが送った判定で決める', () => {
    expect(workHostRole(hostLinkIndicator({ kind: 'live', snapshot: snapshot({ workMode: 'standard', workLinked: false }) }))).toBe(false);
  });
});

describe('consumableHostRole（消耗品の、上位の役割の画面と操作を出さないか）', () => {
  it('届くまでは、わからない（null）', () => {
    expect(consumableHostRole({ kind: 'unknown' })).toBeNull();
  });

  it('サーバーが、消耗品が上位と連携していると送れば出さず、していないと送れば出す（ワークの判定は見ない）', () => {
    expect(consumableHostRole(hostLinkIndicator({ kind: 'live', snapshot: snapshot({ consumableMode: 'standard', workMode: 'integrated', workLinked: false, consumableLinked: true }) }))).toBe(true);
    expect(consumableHostRole(hostLinkIndicator({ kind: 'live', snapshot: snapshot({ consumableMode: 'integrated', workMode: 'standard' }) }))).toBe(false);
  });
});

describe('hostLinkModeText（モードの言葉）', () => {
  it('インテグレーテッド、スタンダード、コネクテッド', () => {
    expect(hostLinkModeText('integrated')).toBe('インテグレーテッド');
    expect(hostLinkModeText('standard')).toBe('スタンダード');
    expect(hostLinkModeText('connected')).toBe('コネクテッド');
  });
});
