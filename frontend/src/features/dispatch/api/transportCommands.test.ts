import { afterEach, describe, expect, it, vi } from 'vitest';
import {
  cancelNotice,
  heldCancelNotice,
  interruptedNotice,
  permissionRetryNotice,
  sendCancelHeldRequest,
  sendCancelInterruptedTransport,
  sendCancelTransport,
  sendRetryTransferPermission,
  sendRetryTransport,
} from './transportCommands';

describe('sendCancelTransport', () => {
  afterEach(() => {
    vi.unstubAllGlobals();
    vi.restoreAllMocks();
  });

  it('搬送の取りやめの窓口へ送り、サーバーが返した結果を返す', async () => {
    const fetch = vi.fn().mockResolvedValueOnce(Response.json({ requestToken: 'csrf' }))
      .mockResolvedValueOnce(Response.json({ result: 'stoppingAfterTransfer' }));
    vi.stubGlobal('fetch', fetch);

    await expect(sendCancelTransport('http://api', 12, 10_000)).resolves.toBe('stoppingAfterTransfer');
    expect(fetch).toHaveBeenCalledWith('http://api/transports/12/cancel', expect.objectContaining({
      method: 'POST', headers: expect.objectContaining({ 'X-FlowHub-CSRF': 'csrf' }),
    }));
  });

  it('サーバーの不具合（500）や応答がないときは failed（やり直さない）', async () => {
    vi.spyOn(console, 'warn').mockImplementation(() => {});
    vi.stubGlobal('fetch', vi.fn().mockResolvedValueOnce(Response.json({ requestToken: 'csrf' })).mockResolvedValueOnce(new Response(null, { status: 500 })));

    await expect(sendCancelTransport('', 12, 10_000)).resolves.toBe('failed');
  });

  it('知らない搬送（200 と notFound。2026-12-21）は、届いたかわからないとせず、もうないと知らせる', async () => {
    vi.spyOn(console, 'warn').mockImplementation(() => {});
    vi.stubGlobal('fetch', vi.fn().mockResolvedValueOnce(Response.json({ requestToken: 'csrf' })).mockResolvedValueOnce(Response.json({ result: 'notFound' })));

    const result = await sendCancelTransport('', 12, 10_000);

    expect(result).toBe('notFound');
    expect(cancelNotice(result)).toBe('その搬送が見つかりませんでした（何も変えていません）。もう終わったか、ほかの画面で取りやめられたかもしれません。表示を確かめてください。');
  });

  it('中断した搬送のやり直し・取りやめも、notFound・400・403 をそれぞれの文にする', async () => {
    vi.spyOn(console, 'warn').mockImplementation(() => {});
    const reply = (status: number) =>
      vi.stubGlobal('fetch', vi.fn().mockResolvedValueOnce(Response.json({ requestToken: 'csrf' })).mockResolvedValueOnce(new Response(null, { status })));

    vi.stubGlobal('fetch', vi.fn().mockResolvedValueOnce(Response.json({ requestToken: 'csrf' })).mockResolvedValueOnce(Response.json({ result: 'notFound' })));
    expect(interruptedNotice(await sendRetryTransport('', 12, 10_000))).toBe('その搬送が見つかりませんでした（何も変えていません）。もう終わったか、ほかの画面で取りやめられたかもしれません。表示を確かめてください。');
    reply(400);
    expect(interruptedNotice(await sendCancelInterruptedTransport('', 12, 10_000))).toBe('送った内容が正しくないので、サーバーが受け付けませんでした（何も変えていません）。表示を確かめてください。');
    reply(403);
    expect(interruptedNotice(await sendRetryTransport('', 12, 10_000))).toBe('中断した搬送をやり直す・取りやめる権限がありません（何も変えていません）。表示を確かめてください。');
  });
  it('上位の頼みの搬送のやり直しをサーバーが断ったら（hostRequested）、やり直せないことと、取りやめて次の頼みを待つことを知らせる', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValueOnce(Response.json({ requestToken: 'csrf' })).mockResolvedValueOnce(Response.json({ result: 'hostRequested' })));

    const result = await sendRetryTransport('', 12, 10_000);

    expect(result).toBe('hostRequested');
    expect(interruptedNotice(result)).toBe('この搬送は、上位システムの頼みなので、やり直せません（何も変えていません）。取りやめて、上位システムの次の頼みを待ってください。');
  });

  it('取りやめの権限が失われた場合は理由を表示する', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValueOnce(Response.json({ requestToken: 'csrf' })).mockResolvedValueOnce(new Response(null, { status: 403 })));
    expect(cancelNotice(await sendCancelTransport('', 12, 10_000))).toBe('搬送を取りやめる権限がありません（何も変えていません）。表示を確かめてください。');
  });
});

describe('待たせている上位の頼みの取りやめ（コネクテッド）', () => {
  afterEach(() => {
    vi.unstubAllGlobals();
    vi.restoreAllMocks();
  });

  it('待たせている頼みの取りやめの窓口へ、コマンド ID を送り、サーバーが返した結果を返す', async () => {
    const fetch = vi.fn().mockResolvedValueOnce(Response.json({ requestToken: 'csrf' })).mockResolvedValueOnce(Response.json({ result: 'canceled' }));
    vi.stubGlobal('fetch', fetch);

    await expect(sendCancelHeldRequest('http://api', 'C-2', 10_000)).resolves.toBe('canceled');
    expect(fetch).toHaveBeenCalledWith(
      'http://api/transports/held/cancel',
      expect.objectContaining({ method: 'POST', body: JSON.stringify({ commandId: 'C-2' }), headers: expect.objectContaining({ 'X-FlowHub-CSRF': 'csrf' }) }),
    );
  });

  it.each(['notHeld', 'unknownCommand'] as const)('サーバーが断った結果（%s）を読む', async (result) => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValueOnce(Response.json({ requestToken: 'csrf' })).mockResolvedValueOnce(Response.json({ result })));

    await expect(sendCancelHeldRequest('', 'C-2', 10_000)).resolves.toBe(result);
  });

  it('コマンド ID が読めない（400）・権限がない（403）・応答がない（500）を、それぞれの結果にする（やり直さない）', async () => {
    vi.spyOn(console, 'warn').mockImplementation(() => {});
    const reply = (response: Response) => vi.stubGlobal('fetch', vi.fn().mockResolvedValueOnce(Response.json({ requestToken: 'csrf' })).mockResolvedValueOnce(response));

    reply(Response.json({ result: 'invalid' }, { status: 400 }));
    await expect(sendCancelHeldRequest('', '', 10_000)).resolves.toBe('invalid');
    reply(new Response(null, { status: 403 }));
    await expect(sendCancelHeldRequest('', 'C-2', 10_000)).resolves.toBe('forbidden');
    reply(new Response(null, { status: 500 }));
    await expect(sendCancelHeldRequest('', 'C-2', 10_000)).resolves.toBe('failed');
  });

  it.each([
    ['canceled', '上位の頼み C-2 を取りやめました。上位システムへ報告します。'],
    ['notHeld', '上位の頼み C-2 は、運び始めたか終わったので、もう待っていません（何も変えていません）。表示を確かめてください。運び始めた搬送は、搬送の行から取りやめてください。'],
    ['unknownCommand', '上位の頼み C-2 が見つかりません（何も変えていません）。表示を確かめてください。'],
    ['notFound', '上位の頼み C-2 が見つかりません（何も変えていません）。表示を確かめてください。'],
    ['forbidden', '搬送を取りやめる権限がありません（何も変えていません）。表示を確かめてください。'],
    ['invalid', '送った内容が正しくないので、サーバーが受け付けませんでした（何も変えていません）。表示を確かめてください。'],
    ['failed', 'サーバーから応答がなく、届いたかわかりません。表示を確かめてください。'],
  ] as const)('結果の知らせ（%s）', (result, text) => {
    expect(heldCancelNotice(result, 'C-2')).toBe(text);
  });
});

describe('cancelNotice（取りやめの結果の知らせ）', () => {
  it.each([
    ['canceled', null],
    ['stoppingAfterTransfer', '取りやめを受け付けました。受け渡しの途中なので、キャリアを上げたところで止まります。'],
    ['completingTransport', '搬送先で受け渡しを始めていたので、取りやめずに最後まで終えて完了にします。'],
    ['notCancelable', '中断したか、もう終わった搬送なので、取りやめられませんでした（何も変えていません）。表示を確かめてください。'],
    ['failed', 'サーバーから応答がなく、届いたかわかりません。表示を確かめてください。'],
  ] as const)('%s', (result, notice) => {
    expect(cancelNotice(result)).toBe(notice);
  });
});

describe('sendRetryTransferPermission（許可の頼み直し）', () => {
  afterEach(() => {
    vi.unstubAllGlobals();
    vi.restoreAllMocks();
  });

  const reply = (body: unknown) =>
    vi.stubGlobal('fetch', vi.fn().mockResolvedValueOnce(Response.json({ requestToken: 'csrf' })).mockResolvedValueOnce(Response.json(body)));

  it('許可の頼み直しの窓口へ送り、許可したかを返す', async () => {
    reply({ result: 'granted' });

    await expect(sendRetryTransferPermission('http://api', 7, 10_000)).resolves.toEqual({ kind: 'granted' });
    expect(vi.mocked(fetch)).toHaveBeenCalledWith('http://api/transports/7/retry-permission', expect.objectContaining({ method: 'POST' }));
  });

  it('また断ったら、わけと消耗品を返す', async () => {
    reply({ result: 'refusedAgain', reason: 'notInStocker', consumables: ['C-1'] });

    const result = await sendRetryTransferPermission('', 7, 10_000);

    expect(result).toEqual({ kind: 'refusedAgain', reason: 'notInStocker', consumables: ['C-1'] });
    expect(permissionRetryNotice(result)).toBe('また許可を断りました（回収する消耗品が記録上ストッカーにありません：C-1）。ストッカーを確かめてください。');
  });

  it('いま頼み直せないときは、そのわけを返す', async () => {
    reply({ result: 'notNow', reason: 'paused' });

    const result = await sendRetryTransferPermission('', 7, 10_000);

    expect(result).toEqual({ kind: 'notNow', reason: 'paused' });
    expect(permissionRetryNotice(result)).toBe('頼み直しませんでした（何も変えていません）。搬送が一時停止しています（AGV が緊急停止）。アラームクリアのあとに頼み直してください。');
  });

  it('知らない搬送（404）、入力の誤り（400）、権限がない（403）は、それぞれの文にする', async () => {
    vi.spyOn(console, 'warn').mockImplementation(() => {});
    const status = (code: number) =>
      vi.stubGlobal('fetch', vi.fn().mockResolvedValueOnce(Response.json({ requestToken: 'csrf' })).mockResolvedValueOnce(new Response(null, { status: code })));

    status(404);
    expect(permissionRetryNotice(await sendRetryTransferPermission('', 7, 10_000))).toBe('その搬送が見つかりませんでした（何も変えていません）。もう終わったか、ほかの画面で取りやめられたかもしれません。表示を確かめてください。');
    status(400);
    expect(permissionRetryNotice(await sendRetryTransferPermission('', 7, 10_000))).toBe('送った内容が正しくないので、サーバーが受け付けませんでした（何も変えていません）。表示を確かめてください。');
    status(403);
    expect(permissionRetryNotice(await sendRetryTransferPermission('', 7, 10_000))).toBe('許可を頼み直す権限がありません（何も変えていません）。表示を確かめてください。');
  });

  it('思わない応答は failed（やり直さない）', async () => {
    reply({ result: 'refusedAgain', reason: 'sleeping', consumables: [] });

    await expect(sendRetryTransferPermission('', 7, 10_000)).resolves.toEqual({ kind: 'failed' });
  });
});
