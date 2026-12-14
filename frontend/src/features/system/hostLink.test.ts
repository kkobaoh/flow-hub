import { describe, expect, it } from 'vitest';
import { hostLinkIndicator, hostLinkModeText, parseHostLink, showsHostLink, workLeftToHost, type HostLinkSnapshot, type HostLinkView } from './hostLink';

const snapshot = (more: Partial<HostLinkSnapshot> = {}): HostLinkSnapshot => ({ version: 1, workMode: 'standard', consumableMode: 'integrated', hostConnection: 'connected', ...more });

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
  ])('形が正しくなければ、例外にする（%s）', (_, value) => {
    expect(() => parseHostLink(value)).toThrow(TypeError);
  });
});

describe('hostLinkIndicator（画面に出す、上位との連携）', () => {
  it('届くまでは、わからない', () => {
    expect(hostLinkIndicator({ kind: 'waiting' })).toEqual({ kind: 'unknown' });
  });

  it('届いたら、ワークと消耗品のモードと、上位との通信の様子を出す。切れている間は、最後に受け取ったものを出す', () => {
    const known = { kind: 'known', work: 'standard', consumable: 'integrated', connection: 'connected' };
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

describe('hostLinkModeText（モードの言葉）', () => {
  it('インテグレーテッド、スタンダード、コネクテッド', () => {
    expect(hostLinkModeText('integrated')).toBe('インテグレーテッド');
    expect(hostLinkModeText('standard')).toBe('スタンダード');
    expect(hostLinkModeText('connected')).toBe('コネクテッド');
  });
});
