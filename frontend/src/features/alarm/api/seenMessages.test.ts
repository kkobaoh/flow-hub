import { afterEach, describe, expect, it, vi } from 'vitest';
import { loadSeenMessages, markMessagesSeen } from './seenMessages';

describe('どこまで見たかを、サーバーに残す（ログインした人ごと）', () => {
  afterEach(() => {
    vi.unstubAllGlobals();
    vi.restoreAllMocks();
  });

  it('読むときは GET /messages/seen の番号を返す', async () => {
    const fetch = vi.fn().mockResolvedValueOnce(Response.json({ seenUpTo: 7 }));
    vi.stubGlobal('fetch', fetch);

    await expect(loadSeenMessages('', 10_000)).resolves.toBe(7);
    expect(fetch.mock.calls[0]?.[0]).toBe('/messages/seen');
  });

  it('進めるときは CSRF トークンを付けて POST し、サーバーが残した番号を返す（前より小さければ、サーバーは戻さない）', async () => {
    const fetch = vi.fn().mockResolvedValueOnce(Response.json({ requestToken: 'token' })).mockResolvedValueOnce(Response.json({ seenUpTo: 9 }));
    vi.stubGlobal('fetch', fetch);

    await expect(markMessagesSeen('', 5, 10_000)).resolves.toBe(9);
    const [path, init] = fetch.mock.calls[1] as [string, RequestInit];
    expect(path).toBe('/messages/seen');
    expect(init.method).toBe('POST');
    expect((init.headers as Record<string, string>)['X-FlowHub-CSRF']).toBe('token');
    expect(JSON.parse(init.body as string)).toEqual({ seenUpTo: 5 });
  });

  it.each([
    ['読めない応答', () => vi.fn().mockResolvedValueOnce(Response.json({ seenUpTo: -1 }))],
    ['番号がない', () => vi.fn().mockResolvedValueOnce(Response.json({}))],
    ['サーバーの誤り', () => vi.fn().mockResolvedValueOnce(new Response(null, { status: 500 }))],
    ['つながらない', () => vi.fn().mockRejectedValueOnce(new TypeError('network'))],
  ])('読めなければ failed にする（%s）', async (_, fetch) => {
    vi.spyOn(console, 'warn').mockImplementation(() => {});
    vi.stubGlobal('fetch', fetch());

    await expect(loadSeenMessages('', 10_000)).resolves.toBe('failed');
  });

  it('まだ知らせていない番号で断られたら（200 と notYetPosted。2026-12-21）、failed にする', async () => {
    const warn = vi.spyOn(console, 'warn').mockImplementation(() => {});
    vi.stubGlobal('fetch', vi.fn().mockResolvedValueOnce(Response.json({ requestToken: 'token' })).mockResolvedValueOnce(Response.json({ result: 'notYetPosted' })));

    await expect(markMessagesSeen('', 99, 10_000)).resolves.toBe('failed');
    expect(warn).toHaveBeenCalledWith(expect.stringContaining('まだ知らせていない'));
  });
});
