import { afterEach, describe, expect, it, vi } from 'vitest';
import { agvRegistrationNotice, agvRegistrationRequest, agvTypeCommandRequest, agvTypeNotice, parseFleet, sendAgvRegistrationCommand, sendAgvTypeCommand } from './fleetSnapshot';

const wire = {
  version: 2,
  types: [{ id: 'small', name: '小さい', forward: 500, backward: 250, rotation: 90, chargeAt: 20, resumeAt: 80, special: false }],
  agvs: [
    { serialNumber: 'AG0001', type: 'small', carrier: 'X', control: 'detached', registration: 'both' },
    { serialNumber: 'AG0002', type: null, carrier: 'X', control: null, registration: 'dispatchOnly' },
  ],
  defaults: { chargeAt: 20, resumeAt: 80 },
  carriers: ['X', 'Y'],
  revisions: { agv: 'b-1', agvType: 'b-2' },
};

describe('parseFleet', () => {
  it('サーバーから届いた AGV と AGV の種類の登録を、型にする', () => {
    expect(parseFleet(wire)).toEqual({
      version: 2,
      types: wire.types,
      entries: [
        { id: 'AG0001', type: 'small', carrier: 'X', control: 'detached', registration: 'both' },
        { id: 'AG0002', type: null, carrier: 'X', control: null, registration: 'dispatchOnly' },
      ],
      defaults: { chargeAt: 20, resumeAt: 80 },
      carriers: ['X', 'Y'],
      revisions: { agv: 'b-1', agvType: 'b-2' },
    });
  });

  it('自動で登録して種類が未定の AGV も読む', () => {
    const parsed = parseFleet({ ...wire, agvs: [{ serialNumber: 'AG0009', type: null, carrier: null, control: null, registration: 'unconfigured' }] });

    expect(parsed.entries).toEqual([{ id: 'AG0009', type: null, carrier: null, control: null, registration: 'unconfigured' }]);
  });

  it.each([
    ['種類の並びがない', { ...wire, types: undefined }],
    ['速さが数でない', { ...wire, types: [{ ...wire.types[0], forward: '速い' }] }],
    ['知らないコントロールステータス', { ...wire, agvs: [{ ...wire.agvs[0], control: 'flying' }] }],
    ['知らない登録', { ...wire, agvs: [{ ...wire.agvs[0], registration: 'maybe' }] }],
    ['既定値がない', { ...wire, defaults: null }],
    ['版がない', { ...wire, revisions: undefined }],
    ['種類の版がない', { ...wire, revisions: { agv: 'b-1' } }],
  ])('形が正しくなければ、例外にする（%s）', (_, value) => {
    expect(() => parseFleet(value)).toThrow();
  });
});

const type = { id: 'small', name: '小さい', forward: 500, backward: 250, rotation: 90, chargeAt: 20, resumeAt: 80, special: true };

describe('agvTypeCommandRequest', () => {
  it('加える・変える・消す', () => {
    expect(agvTypeCommandRequest({ kind: 'add', type })).toEqual({ path: '/agv-types', body: type });
    expect(agvTypeCommandRequest({ kind: 'edit', type })).toEqual({ path: '/agv-types/small/edit', body: type });
    expect(agvTypeCommandRequest({ kind: 'delete', id: 'small' })).toEqual({ path: '/agv-types/small/delete', body: {} });
  });
});

describe('sendAgvTypeCommand', () => {
  afterEach(() => {
    vi.unstubAllGlobals();
    vi.restoreAllMocks();
  });

  it('サーバーが返した結果を返し、知らない結果や応答がなければ failed', async () => {
    const fetch = vi.fn().mockResolvedValueOnce(Response.json({ requestToken: 'csrf' }))
      .mockResolvedValueOnce(Response.json({ result: 'nameTaken' }));
    vi.stubGlobal('fetch', fetch);
    await expect(sendAgvTypeCommand('', { kind: 'add', type }, 'b-2', 10_000)).resolves.toBe('nameTaken');
    expect(fetch).toHaveBeenLastCalledWith('/agv-types', expect.objectContaining({
      headers: expect.objectContaining({ 'X-FlowHub-CSRF': 'csrf', 'X-FlowHub-Revision': 'b-2' }),
    }));
    fetch.mockResolvedValueOnce(Response.json({ requestToken: 'csrf' })).mockResolvedValueOnce(new Response(null, { status: 403 }));
    expect(agvTypeNotice(await sendAgvTypeCommand('', { kind: 'delete', id: 'small' }, 'b-2', 10_000))).toBe('AGV の種類を変更する権限がありません（何も変えていません）。表示を確かめてください。');

    vi.spyOn(console, 'warn').mockImplementation(() => {});
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(new Response(null, { status: 400 })));
    await expect(sendAgvTypeCommand('', { kind: 'add', type }, 'b-2', 10_000)).resolves.toBe('failed');
  });

  it('読んだあとに、ほかの人が保存していたら（stale）、そう知らせる', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValueOnce(Response.json({ requestToken: 'csrf' })).mockResolvedValueOnce(Response.json({ result: 'stale' })));
    const result = await sendAgvTypeCommand('', { kind: 'delete', id: 'small' }, 'b-2', 10_000);
    expect(agvTypeNotice(result)).toBe('読んだあとに、ほかの人が AGV の種類を変えたので、保存しませんでした（何も変えていません）。表示は新しくなっています。確かめてから、もう一度直してください。');
    vi.stubGlobal('fetch', vi.fn().mockResolvedValueOnce(Response.json({ requestToken: 'csrf' })).mockResolvedValueOnce(Response.json({ result: 'stale' })));
    const registration = await sendAgvRegistrationCommand('', { kind: 'delete', id: 'AG0001' }, 'b-1', 10_000);
    expect(agvRegistrationNotice(registration)).toBe('読んだあとに、ほかの人が AGV の登録を変えたので、保存しませんでした（何も変えていません）。表示は新しくなっています。確かめてから、もう一度直してください。');
  });
});

describe('agvRegistrationRequest', () => {
  afterEach(() => vi.unstubAllGlobals());

  it('登録をそろえる要求にトークンを付け、拒否されたら権限不足を伝える', async () => {
    const fetch = vi.fn().mockResolvedValueOnce(Response.json({ requestToken: 'csrf' }))
      .mockResolvedValueOnce(new Response(null, { status: 403 }));
    vi.stubGlobal('fetch', fetch);
    const result = await sendAgvRegistrationCommand('', { kind: 'align', id: 'AG0001', type: null, carrier: 'X' }, 'b-1', 1000);
    expect(fetch).toHaveBeenLastCalledWith('/agv-registrations/AG0001/align', expect.objectContaining({
      headers: expect.objectContaining({ 'X-FlowHub-CSRF': 'csrf', 'X-FlowHub-Revision': 'b-1' }),
    }));
    expect(agvRegistrationNotice(result)).toBe('AGV の登録を変更する権限がありません（何も変えていません）。表示を確かめてください。');
  });
  it('加える・変える・そろえる・消す', () => {
    expect(agvRegistrationRequest({ kind: 'add', id: 'AG0005', type: 'small', carrier: 'X' })).toEqual({ path: '/agv-registrations', body: { serialNumber: 'AG0005', type: 'small', carrier: 'X' } });
    expect(agvRegistrationRequest({ kind: 'change', id: 'AG0005', type: 'small', carrier: 'X' })).toEqual({ path: '/agv-registrations/AG0005/edit', body: { type: 'small', carrier: 'X' } });
    expect(agvRegistrationRequest({ kind: 'align', id: 'AG0005', type: null, carrier: 'X' })).toEqual({ path: '/agv-registrations/AG0005/align', body: { type: null, carrier: 'X' } });
    expect(agvRegistrationRequest({ kind: 'delete', id: 'AGV 5' })).toEqual({ path: '/agv-registrations/AGV%205/delete', body: {} });
  });
});

describe('agvRegistrationNotice', () => {
  it.each([
    ['saved', null],
    ['deleted', null],
    ['idTaken', 'その番号の AGV は、もう登録してあります（何も変えていません）。ほかの番号を入れてください。'],
    ['notDetached', '切り離しでないので、変えたり消したりできませんでした（何も変えていません）。表示を確かめてください。'],
    ['loaded', 'ものを積んだまま止まっているので、消せませんでした（何も変えていません）。積んでいるものを届けるか返してから消してください。'],
  ] as const)('%s', (result, notice) => {
    expect(agvRegistrationNotice(result)).toBe(notice);
  });
});

describe('agvTypeNotice', () => {
  it.each([
    ['saved', null],
    ['deleted', null],
    ['idTaken', 'その ID の種類は、もう登録してあります（何も変えていません）。ほかの ID を入れてください。'],
    ['nameTaken', 'その名前の種類は、もう登録してあります（何も変えていません）。ほかの名前を入れてください。'],
    ['notFound', 'その種類は、もうありません（何も変えていません）。表示を確かめてください。'],
    ['inUse', 'その種類を使う AGV があるので、消せませんでした（何も変えていません）。表示を確かめてください。'],
    ['failed', '保存できたかわかりません。サーバーから応答がないか、走行と配車の片方に書けずに元に戻しました。表示を確かめてください。'],
  ] as const)('%s', (result, notice) => {
    expect(agvTypeNotice(result)).toBe(notice);
  });
});
