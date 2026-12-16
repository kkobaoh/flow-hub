import { afterEach, describe, expect, it, vi } from 'vitest';
import { forbiddenText, invalidText, notFoundText, postCommand, postOperation, postSessionOperation, refusalNotice } from './postCommand';

describe('断りの文の形（docs/screens.md「断りの文の形」：わけ ＋（何も変えていません）＋ 次にすること）', () => {
  it('次にすることは、ふつうは「表示を確かめてください。」', () => {
    expect(refusalNotice('W-1 は、もう指定してあります')).toBe('W-1 は、もう指定してあります（何も変えていません）。表示を確かめてください。');
  });

  it('わけだけで次にすることが明らかなもの（入力の形の誤りなど）は、直し方を書く', () => {
    expect(refusalNotice('その ID は、もう登録してあります', 'ほかの ID を入れてください。')).toBe('その ID は、もう登録してあります（何も変えていません）。ほかの ID を入れてください。');
  });

  it('入力の誤り（400）、知らない相手（404）、権限がない（403）も、同じ形にする', () => {
    expect(invalidText()).toBe('送った内容が正しくないので、サーバーが受け付けませんでした（何も変えていません）。表示を確かめてください。');
    expect(notFoundText('その搬送')).toBe('その搬送が見つかりませんでした（何も変えていません）。ほかの画面で変えられたかもしれません。表示を確かめてください。');
    expect(forbiddenText('搬送を取りやめる')).toBe('搬送を取りやめる権限がありません（何も変えていません）。表示を確かめてください。');
  });
});

describe('サーバーの断り（400・403・404）は、届いたかわからないとしない', () => {
  afterEach(() => {
    vi.unstubAllGlobals();
    vi.restoreAllMocks();
  });

  const reply = (status: number, body?: unknown) =>
    vi.stubGlobal('fetch', vi.fn().mockResolvedValueOnce(Response.json({ requestToken: 'token' }))
      .mockResolvedValueOnce(body === undefined ? new Response(null, { status }) : Response.json(body, { status })));

  it.each([
    [400, 'invalid'],
    [403, 'forbidden'],
    [404, 'notFound'],
  ] as const)('postSessionOperation：%i は %s', async (status, expected) => {
    vi.spyOn(console, 'warn').mockImplementation(() => {});
    reply(status, { result: 'invalid' });
    await expect(postSessionOperation('', '/x', 10_000, {}, ['saved'])).resolves.toBe(expected);
  });

  it.each([
    [400, 'invalid'],
    [403, 'forbidden'],
    [404, 'notFound'],
  ] as const)('postOperation：%i は %s', async (status, expected) => {
    vi.spyOn(console, 'warn').mockImplementation(() => {});
    reply(status);
    await expect(postOperation('', '/agvs/AG0001/alarm-clear', {}, 10_000, new Set(['accepted']))).resolves.toBe(expected);
  });

  it('ほかの失敗（500）は、今までどおり failed（届いたかわからない）', async () => {
    vi.spyOn(console, 'warn').mockImplementation(() => {});
    reply(500);
    await expect(postSessionOperation('', '/x', 10_000, {}, ['saved'])).resolves.toBe('failed');
    reply(500);
    await expect(postOperation('', '/x', {}, 10_000, new Set(['accepted']))).resolves.toBe('failed');
  });
});

describe('postCommand', () => {
  afterEach(() => {
    vi.unstubAllGlobals();
    vi.restoreAllMocks();
  });

  it('POST で送り、受け付けられたら ok', async () => {
    const fetch = vi.fn().mockResolvedValueOnce(Response.json({ requestToken: 'test-token' })).mockResolvedValueOnce(new Response(null, { status: 204 }));
    vi.stubGlobal('fetch', fetch);

    await expect(postCommand('http://api', '/system/start', 10_000)).resolves.toBe('ok');
    expect(fetch).toHaveBeenCalledWith('http://api/system/start', expect.objectContaining({
      method: 'POST', headers: { 'X-FlowHub-CSRF': 'test-token' },
    }));
  });

  it('マップ公開中にスタートを断られたら理由を返す', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValueOnce(Response.json({ requestToken: 'token' }))
      .mockResolvedValueOnce(Response.json({ result: 'mapPublishing' }, { status: 409 })));
    await expect(postCommand('', '/system/start', 10_000)).resolves.toBe('mapPublishing');
  });

  it('マップが今の決まりに合わずスタートを断られたら理由を返す', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValueOnce(Response.json({ requestToken: 'token' }))
      .mockResolvedValueOnce(Response.json({ result: 'mapNeedsRepublish' }, { status: 409 })));
    await expect(postCommand('', '/system/start', 10_000)).resolves.toBe('mapNeedsRepublish');
  });

  it('マップを公開する前でスタートを断られたら理由を返す', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValueOnce(Response.json({ requestToken: 'token' }))
      .mockResolvedValueOnce(Response.json({ result: 'mapNotPublished' }, { status: 409 })));
    await expect(postCommand('', '/system/start', 10_000)).resolves.toBe('mapNotPublished');
  });

  it('スタートを知らないわけで断られたら failed', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValueOnce(Response.json({ requestToken: 'token' }))
      .mockResolvedValueOnce(Response.json({ result: 'somethingElse' }, { status: 409 })));
    await expect(postCommand('', '/system/start', 10_000)).resolves.toBe('failed');
  });

  it('サーバーが断ったら failed', async () => {
    vi.spyOn(console, 'warn').mockImplementation(() => {});
    vi.stubGlobal('fetch', vi.fn().mockResolvedValueOnce(Response.json({ requestToken: 'token' }))
      .mockResolvedValueOnce(new Response(null, { status: 500 })));

    await expect(postCommand('', '/system/stop', 10_000)).resolves.toBe('failed');
  });

  it('権限がなくて断られたら（403）、届いたかわからないとせず forbidden を返す', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValueOnce(Response.json({ requestToken: 'token' }))
      .mockResolvedValueOnce(new Response(null, { status: 403 })));

    await expect(postCommand('', '/system/stop', 10_000)).resolves.toBe('forbidden');
    vi.stubGlobal('fetch', vi.fn().mockResolvedValueOnce(Response.json({ requestToken: 'token' }))
      .mockResolvedValueOnce(new Response(null, { status: 403 })));
    await expect(postCommand('', '/system/start', 10_000)).resolves.toBe('forbidden');
  });

  it('つながらないときや、時間内に応答がないときは failed にして、やり直さない', async () => {
    vi.spyOn(console, 'warn').mockImplementation(() => {});
    const fetch = vi.fn().mockRejectedValue(new DOMException('時間切れ', 'TimeoutError'));
    vi.stubGlobal('fetch', fetch);

    await expect(postCommand('', '/system/stop', 10_000)).resolves.toBe('failed');
    expect(fetch).toHaveBeenCalledTimes(1);
  });

  it('決めた時間であきらめるように、送るときに時間切れの合図を付ける', async () => {
    const timeout = vi.spyOn(AbortSignal, 'timeout');
    const fetch = vi.fn().mockResolvedValueOnce(Response.json({ requestToken: 'token' })).mockResolvedValueOnce(new Response(null, { status: 204 }));
    vi.stubGlobal('fetch', fetch);

    await postCommand('', '/system/start', 10_000);

    expect(timeout).toHaveBeenCalledWith(10_000);
    expect(fetch.mock.calls[1]![1].signal).toBe(fetch.mock.calls[0]![1].signal);
  });
});
