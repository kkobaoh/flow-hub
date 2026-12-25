import { afterEach, describe, expect, it, vi } from 'vitest';
import { consumableCommandRequest, consumableNotice, sendConsumableCommand } from './consumableCommands';

describe('consumableCommandRequest（消耗品の操作を、サーバーの窓口へ送る形にする）', () => {
  it('ストッカーの設定は、品種ごとの個数と装置ごとの優先度を送る', () => {
    expect(consumableCommandRequest({ kind: 'stockerSetting', device: 'AA0001', counts: [{ variety: 'DR-5', count: 2, priority: 1 }], revision: 'b-1' })).toEqual({
      path: '/devices/AA0001/stocker-setting',
      body: { counts: [{ variety: 'DR-5', count: 2, priority: 1 }] },
    });
  });

  it('置き場所の設定も変えるときは、置き場所ごとの品種と個数と優先度も送る', () => {
    expect(
      consumableCommandRequest({
        kind: 'stockerSetting',
        device: 'BB0001',
        counts: [],
        places: [{ place: 1, priority: null, counts: [{ variety: 'DB-1', count: 2 }] }],
        revision: 'b-1',
      }),
    ).toEqual({
      path: '/devices/BB0001/stocker-setting',
      body: { counts: [], places: [{ place: 1, priority: null, counts: [{ variety: 'DB-1', count: 2 }] }] },
    });
  });

  it('指名と、指名の取り消し', () => {
    expect(consumableCommandRequest({ kind: 'designate', consumable: 'T-1', device: 'AA0001' })).toEqual({ path: '/consumables/T-1/designate', body: { deviceSerialNumber: 'AA0001' } });
    expect(consumableCommandRequest({ kind: 'cancelDesignation', consumable: 'T-1' })).toEqual({ path: '/consumables/T-1/cancel-designation', body: {} });
  });

  it('在庫の手入力（登録・直す・消す）', () => {
    const record = { id: 'T-1', variety: 'DR-5', condition: 'new', location: { kind: 'slot', device: 'AA0001', stocker: 1, slot: 2 } } as const;

    expect(consumableCommandRequest({ kind: 'register', record })).toEqual({
      path: '/consumables',
      body: { id: 'T-1', variety: 'DR-5', condition: 'new', location: { kind: 'slot', deviceSerialNumber: 'AA0001', stocker: 1, slot: 2 } },
    });
    expect(consumableCommandRequest({ kind: 'edit', record: { ...record, condition: 'used', location: { kind: 'station', station: 'ST0001' } } })).toEqual({
      path: '/consumables/T-1/edit',
      body: { variety: 'DR-5', condition: 'used', location: { kind: 'station', stationSerialNumber: 'ST0001' } },
    });
    expect(consumableCommandRequest({ kind: 'edit', record: { ...record, location: { kind: 'plate', device: 'CC0001', place: 2 } } }).body.location).toEqual({ kind: 'plate', deviceSerialNumber: 'CC0001', place: 2 });
    expect(consumableCommandRequest({ kind: 'delete', consumable: 'T-1' })).toEqual({ path: '/consumables/T-1/delete', body: {} });
  });

  it('手入力で選べない所在（AGV の中など）は、送らずに例外にする', () => {
    expect(() => consumableCommandRequest({ kind: 'register', record: { id: 'T-1', variety: 'DR-5', condition: 'new', location: { kind: 'unknown' } } })).toThrow();
  });

  it('出庫と、要確認を直す', () => {
    expect(consumableCommandRequest({ kind: 'cancelShipment', consumable: 'T 1/x' })).toEqual({ path: '/consumables/T%201%2Fx/cancel-shipment', body: {} });
    expect(consumableCommandRequest({ kind: 'ship', consumable: 'T-1' })).toEqual({ path: '/consumables/T-1/ship', body: {} });
    expect(consumableCommandRequest({ kind: 'correct', consumable: 'X-1', variety: 'DR-5', condition: 'used' })).toEqual({
      path: '/consumables/X-1/correct',
      body: { variety: 'DR-5', condition: 'used' },
    });
  });

  it('補充の待ちを 0 に戻すのは、品種を URL に入れて送る', () => {
    expect(consumableCommandRequest({ kind: 'resetReplenishment', variety: 'DR 5/x' })).toEqual({ path: '/consumables/replenishments/DR%205%2Fx/reset', body: {} });
  });

  it('ID は URL に使えるように直す', () => {
    expect(consumableCommandRequest({ kind: 'ship', consumable: 'T 1/x' }).path).toBe('/consumables/T%201%2Fx/ship');
  });
});

describe('sendConsumableCommand', () => {
  afterEach(() => {
    vi.unstubAllGlobals();
    vi.restoreAllMocks();
  });

  const respond = (status: number, body?: unknown) =>
    vi.stubGlobal('fetch', vi.fn().mockResolvedValueOnce(Response.json({ requestToken: 'csrf' }))
      .mockResolvedValueOnce(new Response(body === undefined ? null : JSON.stringify(body), { status })));

  it('サーバーが返した結果を返す', async () => {
    respond(200, { result: 'inAssignedTransport' });

    await expect(sendConsumableCommand('', { kind: 'ship', consumable: 'T-1' }, 10_000)).resolves.toBe('inAssignedTransport');
  });
  it('在庫の削除を拒否されたら手入力の権限不足を表示する', async () => {
    respond(403);
    const result = await sendConsumableCommand('', { kind: 'delete', consumable: 'T-1' }, 10_000);
    expect(consumableNotice('delete', result)).toBe('在庫を手入力する権限がありません（何も変えていません）。表示を確かめてください。');
  });
  it('もう出庫を頼んであるという断りを、そのまま返す', async () => {
    respond(200, { result: 'alreadyRequested' });

    await expect(sendConsumableCommand('', { kind: 'ship', consumable: 'T-1' }, 10_000)).resolves.toBe('alreadyRequested');
  });
  it('出庫を拒否されたら権限不足を表示する', async () => {
    respond(403);
    const result = await sendConsumableCommand('', { kind: 'ship', consumable: 'T-1' }, 10_000);
    expect(consumableNotice('ship', result)).toBe('この消耗品を操作する権限がありません（何も変えていません）。表示を確かめてください。');
  });
  it('補充の待ちを 0 に戻すのは、サーバーの結果を返し、拒否されたら権限不足を表示する', async () => {
    respond(200, { result: 'notWaiting' });
    await expect(sendConsumableCommand('', { kind: 'resetReplenishment', variety: 'DR-5' }, 10_000)).resolves.toBe('notWaiting');

    respond(403);
    const result = await sendConsumableCommand('', { kind: 'resetReplenishment', variety: 'DR-5' }, 10_000);
    expect(consumableNotice('resetReplenishment', result)).toBe('補充の待ちを 0 に戻す権限がありません（何も変えていません）。表示を確かめてください。');
  });

  it('ストッカー設定は CSRF トークンと読んだときの版を付け、権限不足を画面に伝える', async () => {
    const fetch = vi.fn().mockResolvedValueOnce(Response.json({ requestToken: 'csrf' }))
      .mockResolvedValueOnce(new Response(null, { status: 403 }));
    vi.stubGlobal('fetch', fetch);
    const result = await sendConsumableCommand('', { kind: 'stockerSetting', device: 'AA0001', counts: [], revision: 'b-1' }, 10_000);
    expect(fetch).toHaveBeenLastCalledWith('/devices/AA0001/stocker-setting', expect.objectContaining({
      headers: expect.objectContaining({ 'X-FlowHub-CSRF': 'csrf', 'X-FlowHub-Revision': 'b-1' }),
    }));
    expect(consumableNotice('stockerSetting', result)).toBe('ストッカーの設定を変更する権限がありません（何も変えていません）。表示を確かめてください。');
  });

  it('ストッカーの設定は、ほかの人が先に保存していたら stale を返す。ほかの操作には版を付けない', async () => {
    respond(200, { result: 'stale' });
    await expect(sendConsumableCommand('', { kind: 'stockerSetting', device: 'AA0001', counts: [], revision: 'b-1' }, 10_000)).resolves.toBe('stale');
    const fetch = vi.fn().mockResolvedValueOnce(Response.json({ requestToken: 'csrf' })).mockResolvedValueOnce(Response.json({ result: 'requested' }));
    vi.stubGlobal('fetch', fetch);
    await sendConsumableCommand('', { kind: 'ship', consumable: 'T-1' }, 10_000);
    expect(fetch.mock.lastCall?.[1].headers).not.toHaveProperty('X-FlowHub-Revision');
  });

  it('知らない結果、断られた、応答がないときは failed（やり直さない）', async () => {
    vi.spyOn(console, 'warn').mockImplementation(() => {});
    respond(200, { result: 'surprise' });
    await expect(sendConsumableCommand('', { kind: 'ship', consumable: 'T-1' }, 10_000)).resolves.toBe('failed');

    respond(500, { result: 'invalid' });
    await expect(sendConsumableCommand('', { kind: 'ship', consumable: 'T-1' }, 10_000)).resolves.toBe('failed');
  });

  it('入力の誤り（400）と知らない相手（404）は、届いたかわからないとせず、それぞれの文にする', async () => {
    vi.spyOn(console, 'warn').mockImplementation(() => {});
    respond(400, { result: 'invalid' });
    const invalid = await sendConsumableCommand('', { kind: 'ship', consumable: 'T-1' }, 10_000);
    expect(consumableNotice('ship', invalid)).toBe('送った内容が正しくないので、サーバーが受け付けませんでした（何も変えていません）。表示を確かめてください。');

    respond(404);
    const unknown = await sendConsumableCommand('', { kind: 'stockerSetting', device: 'AA0009', counts: [], revision: 'b-1' }, 10_000);
    expect(consumableNotice('stockerSetting', unknown)).toBe('その装置が見つかりませんでした（何も変えていません）。ほかの画面で変えられたかもしれません。表示を確かめてください。');
  });
});

describe('consumableNotice（断られたときに出す知らせ）', () => {
  it.each([
    ['stockerSetting', 'saved', null],
    ['ship', 'requested', null],
    ['correct', 'corrected', null],
    ['designate', 'designated', null],
    ['cancelDesignation', 'canceled', null],
    ['stockerSetting', 'stale', '読んだあとに、ほかの人がストッカーの設定を変えたので、保存しませんでした（何も変えていません）。表示は新しくなっています。確かめてから、もう一度直してください。'],
    ['stockerSetting', 'exceedsSlots', '個数の合計がスロットの数を超えているので、保存できませんでした（何も変えていません）。スロットの数までで入れてください。'],
    ['stockerSetting', 'noSuchPlace', 'この装置にない置き場所があるので、保存できませんでした（何も変えていません）。表示を確かめてください。'],
    ['stockerSetting', 'wrongCarriage', '置き場所には、プレートで運ぶ品種だけを、スロットにはプレートで運ばない品種だけを設定できるので、保存できませんでした（何も変えていません）。品種を選び直してください。'],
    ['stockerSetting', 'mixedKinds', '1つの置き場所に、違う消耗品の種類の品種は設定できないので、保存できませんでした（何も変えていません）。品種を選び直してください。'],
    ['stockerSetting', 'exceedsPlateCapacity', '置き場所の個数の合計が、プレート1枚に載る個数を超えているので、保存できませんでした（何も変えていません）。プレート1枚に載る個数までで入れてください。'],
    ['ship', 'notAtStation', 'ステーションにないので、出庫できませんでした（何も変えていません）。表示を確かめてください。'],
    ['ship', 'inAssignedTransport', '届ける搬送に AGV を割り当て済みなので、出庫できませんでした（何も変えていません）。表示を確かめてください。'],
    ['ship', 'alreadyRequested', 'もう出庫を頼んであるので、もう一度は頼みませんでした（何も変えていません）。ほかの人が頼んだかもしれません。表示を確かめてください。'],
    ['cancelDesignation', 'inAssignedTransport', '届ける搬送に AGV を割り当て済みなので、指名を取り消せませんでした（何も変えていません）。表示を確かめてください。'],
    ['correct', 'notNeedingCheck', 'もう要確認ではないので、直しませんでした（何も変えていません）。ほかの人が直したか、出庫したかもしれません。表示を確かめてください。'],
    ['designate', 'notDesignatable', '指名できるのは、ステーションにある、要確認でない新品で、届ける予約も出庫の頼みも指名もないものなので、指名できませんでした（何も変えていません）。表示を確かめてください。'],
    ['register', 'saved', null],
    ['register', 'alreadyRegistered', 'その ID は、もう登録してあります（何も変えていません）。ほかの ID を入れてください。'],
    ['edit', 'notFound', '記録にないので、直せませんでした（何も変えていません）。ほかの人が消したか、出庫したかもしれません。表示を確かめてください。'],
    ['delete', 'notFound', '記録にないので、消せませんでした（何も変えていません）。ほかの人が消したか、出庫したかもしれません。表示を確かめてください。'],
    ['edit', 'notEditable', 'AGV の中や、加工部・受け渡し部にあるもの、出庫を頼んだものは、直したり消したりできません（何も変えていません）。表示を確かめてください。'],
    ['edit', 'inAssignedTransport', '搬送に AGV を割り当て済みなので、直したり消したりできませんでした（何も変えていません）。表示を確かめてください。'],
    ['delete', 'inAssignedTransport', '搬送に AGV を割り当て済みなので、直したり消したりできませんでした（何も変えていません）。表示を確かめてください。'],
    ['register', 'slotTaken', '選んだスロットには、ほかの消耗品があります（何も変えていません）。別の所在を選んでください。'],
    ['register', 'noPlateAtPlace', '選んだ置き場所には、プレートがありません（何も変えていません）。別の所在を選んでください。'],
    ['register', 'placeNeedsCheck', '選んだ置き場所は、プレートがあるかの確認を待っています（何も変えていません）。「装置とストッカー」で確かめたことにしてから、入れてください。'],
    ['edit', 'plateTypeMismatch', '選んだ置き場所のプレートには、その品種を載せられません（何も変えていません）。品種か所在を選び直してください。'],
    ['edit', 'plateMixedKinds', '選んだ置き場所のプレートには、違う消耗品の種類のものが載っています（何も変えていません）。別の所在を選んでください。'],
    ['edit', 'plateFull', '選んだ置き場所のプレートには、もう1枚に載る個数まで載っています（何も変えていません）。別の所在を選んでください。'],
    ['register', 'plateInTransport', '選んだ置き場所のプレートは、回収する搬送に AGV を割り当て済みです（何も変えていません）。別の所在を選んでください。'],
    ['ship', 'failed', 'サーバーから応答がなく、届いたかわかりません。表示を確かめてください。'],
    ['cancelShipment', 'canceled', null],
    ['cancelShipment', 'notRequested', '出庫を頼んでいないので、取り消しませんでした（何も変えていません）。もう出たか、ほかの人が取り消したかもしれません。表示を確かめてください。'],
    ['resetReplenishment', 'reset', null],
    ['resetReplenishment', 'notWaiting', 'その品種の補充を待っていないので、0 に戻しませんでした（何も変えていません）。全部入ったか、ほかの人が戻したかもしれません。表示を確かめてください。'],
  ] as const)('%s の %s', (kind, result, notice) => {
    expect(consumableNotice(kind, result)).toBe(notice);
  });
});

describe('置き場所の確かめてくださいを解く', () => {
  afterEach(() => {
    vi.unstubAllGlobals();
    vi.restoreAllMocks();
  });

  it('装置と置き場所の番号を URL に入れて送る', () => {
    expect(consumableCommandRequest({ kind: 'resolvePlaceCheck', device: 'BB 1/x', place: 2 })).toEqual({ path: '/devices/BB%201%2Fx/plate-places/2/resolve-check', body: {} });
  });

  it('サーバーの結果を返し、断られたわけを文にする', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValueOnce(Response.json({ requestToken: 'csrf' })).mockResolvedValueOnce(Response.json({ result: 'resolved' })));
    await expect(sendConsumableCommand('', { kind: 'resolvePlaceCheck', device: 'BB0001', place: 1 }, 10_000)).resolves.toBe('resolved');

    expect(consumableNotice('resolvePlaceCheck', 'resolved')).toBeNull();
    expect(consumableNotice('resolvePlaceCheck', 'notNeedingCheck')).toBe('その置き場所は、もう「確かめてください」ではありません（何も変えていません）。ほかの人が確かめたかもしれません。表示を確かめてください。');
    expect(consumableNotice('resolvePlaceCheck', 'forbidden')).toBe('置き場所を確かめたことにする権限がありません（何も変えていません）。表示を確かめてください。');
    expect(consumableNotice('resolvePlaceCheck', 'notFound')).toBe('その装置が見つかりませんでした（何も変えていません）。ほかの画面で変えられたかもしれません。表示を確かめてください。');
  });
});
