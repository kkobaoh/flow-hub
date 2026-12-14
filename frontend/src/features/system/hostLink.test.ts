import { describe, expect, it } from 'vitest';
import { hostLinkIndicator, hostLinkModeText, parseHostLink, showsHostLink, workLeftToHost, type HostLinkSnapshot, type HostLinkView } from './hostLink';

const snapshot = (more: Partial<HostLinkSnapshot> = {}): HostLinkSnapshot => ({ version: 1, workMode: 'stage1', consumableMode: 'notLinked', hostConnection: 'connected', ...more });

describe('parseHostLink', () => {
  it('サーバーから届いた、上位との連携の様子を、型にする', () => {
    expect(parseHostLink({ version: 2, workMode: 'stage1', consumableMode: 'notLinked', hostConnection: 'disconnected' })).toEqual(
      snapshot({ version: 2, hostConnection: 'disconnected' }),
    );
  });

  it.each([
    ['null', null],
    ['番号がない', { workMode: 'stage1', consumableMode: 'notLinked', hostConnection: 'connected' }],
    ['知らないワークのモード', { version: 1, workMode: 'stage3', consumableMode: 'notLinked', hostConnection: 'connected' }],
    ['消耗品のモードがない', { version: 1, workMode: 'stage1', hostConnection: 'connected' }],
    ['知らない通信の様子', { version: 1, workMode: 'stage1', consumableMode: 'notLinked', hostConnection: 'lost' }],
  ])('形が正しくなければ、例外にする（%s）', (_, value) => {
    expect(() => parseHostLink(value)).toThrow(TypeError);
  });
});

describe('hostLinkIndicator（画面に出す、上位との連携）', () => {
  it('届くまでは、わからない', () => {
    expect(hostLinkIndicator({ kind: 'waiting' })).toEqual({ kind: 'unknown' });
  });

  it('届いたら、ワークと消耗品のモードと、上位との通信の様子を出す。切れている間は、最後に受け取ったものを出す', () => {
    const known = { kind: 'known', work: 'stage1', consumable: 'notLinked', connection: 'connected' };
    expect(hostLinkIndicator({ kind: 'live', snapshot: snapshot() })).toEqual(known);
    expect(hostLinkIndicator({ kind: 'stale', snapshot: snapshot() })).toEqual(known);
  });
});

describe('showsHostLink（画面の頭に、今のモードを出すか）', () => {
  const of = (view: HostLinkView) => showsHostLink(hostLinkIndicator(view));

  it('届くまでと、ワークも消耗品も連携しないときは、出さない', () => {
    expect(of({ kind: 'waiting' })).toBe(false);
    expect(of({ kind: 'live', snapshot: snapshot({ workMode: 'notLinked', hostConnection: 'notLinked' }) })).toBe(false);
  });

  it('どちらかが上位と連携していれば、出す', () => {
    expect(of({ kind: 'live', snapshot: snapshot() })).toBe(true);
    expect(of({ kind: 'live', snapshot: snapshot({ workMode: 'notLinked', consumableMode: 'stage1' }) })).toBe(true);
  });
});

describe('workLeftToHost（ワークの、上位の役割の画面と操作を出さないか）', () => {
  it('届くまでは、わからない（null）', () => {
    expect(workLeftToHost({ kind: 'unknown' })).toBeNull();
  });

  it('ワークが段階1か段階2なら出さず、連携しないなら出す（消耗品のモードは見ない）', () => {
    expect(workLeftToHost(hostLinkIndicator({ kind: 'live', snapshot: snapshot() }))).toBe(true);
    expect(workLeftToHost(hostLinkIndicator({ kind: 'live', snapshot: snapshot({ workMode: 'stage2' }) }))).toBe(true);
    expect(workLeftToHost(hostLinkIndicator({ kind: 'live', snapshot: snapshot({ workMode: 'notLinked', consumableMode: 'stage1' }) }))).toBe(false);
  });
});

describe('hostLinkModeText（モードの言葉）', () => {
  it('連携しない、上位と連携（段階1）、上位と連携（段階2）', () => {
    expect(hostLinkModeText('notLinked')).toBe('連携しない');
    expect(hostLinkModeText('stage1')).toBe('上位と連携（段階1）');
    expect(hostLinkModeText('stage2')).toBe('上位と連携（段階2）');
  });
});
