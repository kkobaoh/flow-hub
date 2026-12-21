import { afterEach, describe, expect, it, vi } from 'vitest';
import { forbiddenText, invalidText, notFoundText, postCommand, postOperation, postSessionOperation, refusalNotice, revisionHeader } from './postCommand';
import { jsonResponse, type LocalRequest } from './serverTarget';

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

  it.each(['postSessionOperation', 'postOperation'] as const)('%s：200 と notFound（知らない相手。上位の窓口と同じ形。2026-12-21）も notFound', async (send) => {
    reply(200, { result: 'notFound' });
    const result = send === 'postSessionOperation'
      ? postSessionOperation('', '/x', 10_000, {}, ['saved'])
      : postOperation('', '/agvs/AG0001/alarm-clear', {}, 10_000, new Set(['accepted']));
    await expect(result).resolves.toBe('notFound');
  });

  it('postOperation：200 と notAllowed（今の状態では受け付けられない）は refused', async () => {
    reply(200, { result: 'notAllowed' });
    await expect(postOperation('', '/agvs/AG0001/alarm-clear', {}, 10_000, new Set(['accepted']))).resolves.toBe('refused');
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

  it('POST で送り、受け付けられたら ok（スタートは 200 と started、停止は中身なし）', async () => {
    const fetch = vi.fn().mockResolvedValueOnce(Response.json({ requestToken: 'test-token' })).mockResolvedValueOnce(Response.json({ result: 'started' }));
    vi.stubGlobal('fetch', fetch);

    await expect(postCommand('http://api', '/system/start', 10_000)).resolves.toBe('ok');
    vi.stubGlobal('fetch', vi.fn().mockResolvedValueOnce(Response.json({ requestToken: 'token' })).mockResolvedValueOnce(new Response(null, { status: 204 })));
    await expect(postCommand('http://api', '/system/stop', 10_000)).resolves.toBe('ok');
    expect(fetch).toHaveBeenCalledWith('http://api/system/start', expect.objectContaining({
      method: 'POST', headers: { 'X-FlowHub-CSRF': 'test-token' },
    }));
  });

  it('マップ公開中にスタートを断られたら理由を返す', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValueOnce(Response.json({ requestToken: 'token' }))
      .mockResolvedValueOnce(Response.json({ result: 'mapPublishing' })));
    await expect(postCommand('', '/system/start', 10_000)).resolves.toBe('mapPublishing');
  });

  it('マップが今の決まりに合わずスタートを断られたら理由を返す', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValueOnce(Response.json({ requestToken: 'token' }))
      .mockResolvedValueOnce(Response.json({ result: 'mapNeedsRepublish' })));
    await expect(postCommand('', '/system/start', 10_000)).resolves.toBe('mapNeedsRepublish');
  });

  it('マップを公開する前でスタートを断られたら理由を返す', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValueOnce(Response.json({ requestToken: 'token' }))
      .mockResolvedValueOnce(Response.json({ result: 'mapNotPublished' })));
    await expect(postCommand('', '/system/start', 10_000)).resolves.toBe('mapNotPublished');
  });

  it('スタートを知らないわけで断られたら failed', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValueOnce(Response.json({ requestToken: 'token' }))
      .mockResolvedValueOnce(Response.json({ result: 'somethingElse' })));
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

describe('設定の保存には、読んだときの版を添える（docs/domain/system.md「設定を2人が同時に保存したとき」）', () => {
  afterEach(() => vi.unstubAllGlobals());

  it('postSessionOperation：版を X-FlowHub-Revision に入れて送る', async () => {
    const fetch = vi.fn().mockResolvedValueOnce(Response.json({ requestToken: 'csrf' })).mockResolvedValueOnce(Response.json({ result: 'stale' }));
    vi.stubGlobal('fetch', fetch);
    await expect(postSessionOperation('', '/x', 10_000, {}, ['saved', 'stale'], revisionHeader('boot-3'))).resolves.toBe('stale');
    expect(fetch).toHaveBeenLastCalledWith('/x', expect.objectContaining({ headers: expect.objectContaining({ 'X-FlowHub-CSRF': 'csrf', 'X-FlowHub-Revision': 'boot-3' }) }));
  });

  it('版を渡さなければ、ヘッダーを付けない（設定の保存でない操作）', async () => {
    const fetch = vi.fn().mockResolvedValueOnce(Response.json({ requestToken: 'csrf' })).mockResolvedValueOnce(Response.json({ result: 'saved' }));
    vi.stubGlobal('fetch', fetch);
    await postSessionOperation('', '/x', 10_000, {}, ['saved']);
    expect(fetch.mock.lastCall?.[1].headers).not.toHaveProperty('X-FlowHub-Revision');
  });
});

describe('見本のサーバー（モック）の答えも、本物と同じ読み方を通る（R4）', () => {
  const server = (response: Response) => (request: LocalRequest) => {
    seen.push(request);
    return response;
  };
  let seen: LocalRequest[] = [];
  afterEach(() => {
    seen = [];
  });

  it('送る道と JSON を見本に渡し、ログインの確かめはしない', async () => {
    const fetchMock = vi.fn();
    vi.stubGlobal('fetch', fetchMock);

    expect(await postSessionOperation(server(jsonResponse({ result: 'saved' })), '/works/W-1', 1000, { size: '12' }, ['saved'])).toBe('saved');

    expect(seen).toEqual([{ method: 'POST', path: '/works/W-1', body: { size: '12' } }]);
    expect(fetchMock).not.toHaveBeenCalled();
    vi.unstubAllGlobals();
  });

  it('断りと、知らない結果は、本物と同じに読む', async () => {
    expect(await postSessionOperation(server(jsonResponse({}, 400)), '/x', 1000, {}, ['saved'])).toBe('invalid');
    expect(await postSessionOperation(server(jsonResponse({ result: 'notFound' })), '/x', 1000, {}, ['saved'])).toBe('notFound');
    expect(await postSessionOperation(server(jsonResponse({ result: 'somethingElse' })), '/x', 1000, {}, ['saved'])).toBe('failed');
    expect(await postOperation(server(jsonResponse({ result: 'notAllowed' })), '/x', {}, 1000, new Set(['accepted']))).toBe('refused');
  });
});
