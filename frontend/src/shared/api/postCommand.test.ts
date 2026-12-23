import { afterEach, describe, expect, it, vi } from 'vitest';
import { forbiddenText, invalidText, notFoundText, postSessionOperation, refusalNotice, revisionHeader } from './postCommand';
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

  it('200 と notFound（知らない相手。上位の窓口と同じ形。2026-12-21）も notFound', async () => {
    reply(200, { result: 'notFound' });
    await expect(postSessionOperation('', '/x', 10_000, {}, ['saved'])).resolves.toBe('notFound');
  });

  it('ほかの失敗（500）は、今までどおり failed（届いたかわからない）', async () => {
    vi.spyOn(console, 'warn').mockImplementation(() => {});
    reply(500);
    await expect(postSessionOperation('', '/x', 10_000, {}, ['saved'])).resolves.toBe('failed');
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
  });
});
