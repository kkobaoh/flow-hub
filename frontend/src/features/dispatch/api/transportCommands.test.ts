import { afterEach, describe, expect, it, vi } from 'vitest';
import { cancelNotice, permissionRetryNotice, sendCancelTransport, sendRetryTransferPermission } from './transportCommands';

describe('sendCancelTransport', () => {
  afterEach(() => {
    vi.unstubAllGlobals();
    vi.restoreAllMocks();
  });

  it('搬送の取りやめの窓口へ送り、サーバーが返した結果を返す', async () => {
    const fetch = vi.fn().mockResolvedValueOnce(Response.json({ requestToken: 'csrf' }))
      .mockResolvedValueOnce(Response.json({ result: 'canceling' }));
    vi.stubGlobal('fetch', fetch);

    await expect(sendCancelTransport('http://api', 12, 10_000)).resolves.toBe('canceling');
    expect(fetch).toHaveBeenCalledWith('http://api/transports/12/cancel', expect.objectContaining({
      method: 'POST', headers: expect.objectContaining({ 'X-FlowHub-CSRF': 'csrf' }),
    }));
  });

  it('知らない搬送（404）や応答がないときは failed（やり直さない）', async () => {
    vi.spyOn(console, 'warn').mockImplementation(() => {});
    vi.stubGlobal('fetch', vi.fn().mockResolvedValueOnce(Response.json({ requestToken: 'csrf' })).mockResolvedValueOnce(new Response(null, { status: 404 })));

    await expect(sendCancelTransport('', 12, 10_000)).resolves.toBe('failed');
  });
  it('取りやめの権限が失われた場合は理由を表示する', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValueOnce(Response.json({ requestToken: 'csrf' })).mockResolvedValueOnce(new Response(null, { status: 403 })));
    expect(cancelNotice(await sendCancelTransport('', 12, 10_000))).toBe('搬送を取りやめる権限がありません。');
  });
});

describe('cancelNotice（取りやめの結果の知らせ）', () => {
  it.each([
    ['canceled', null],
    ['canceling', '取りやめを受け付けました。受け渡しの途中なので、キャリアを上げたところで止まります。'],
    ['completing', '搬送先で受け渡しを始めていたので、取りやめずに最後まで終えて完了にします。'],
    ['notCancelable', '中断したか、もう終わった搬送なので、取りやめられませんでした。'],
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
    expect(permissionRetryNotice(result)).toBe('頼み直しませんでした。搬送が一時停止しています（AGV が緊急停止）。アラームクリアのあとに頼み直してください。');
  });

  it('思わない応答は failed（やり直さない）', async () => {
    reply({ result: 'refusedAgain', reason: 'sleeping', consumables: [] });

    await expect(sendRetryTransferPermission('', 7, 10_000)).resolves.toEqual({ kind: 'failed' });
  });
});
