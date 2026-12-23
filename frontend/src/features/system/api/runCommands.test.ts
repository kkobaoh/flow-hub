import { afterEach, describe, expect, it, vi } from 'vitest';
import { sendRunCommand } from './runCommands';

describe('sendRunCommand（運転のスタートと停止）', () => {
  afterEach(() => {
    vi.unstubAllGlobals();
    vi.restoreAllMocks();
  });

  it('POST で送り、受け付けられたら ok（スタートは 200 と started、停止は中身なし）', async () => {
    const fetch = vi.fn().mockResolvedValueOnce(Response.json({ requestToken: 'test-token' })).mockResolvedValueOnce(Response.json({ result: 'started' }));
    vi.stubGlobal('fetch', fetch);

    await expect(sendRunCommand('http://api', 'start', 10_000)).resolves.toBe('ok');
    vi.stubGlobal('fetch', vi.fn().mockResolvedValueOnce(Response.json({ requestToken: 'token' })).mockResolvedValueOnce(new Response(null, { status: 204 })));
    await expect(sendRunCommand('http://api', 'stop', 10_000)).resolves.toBe('ok');
    expect(fetch).toHaveBeenCalledWith('http://api/system/start', expect.objectContaining({
      method: 'POST', headers: { 'X-FlowHub-CSRF': 'test-token' },
    }));
  });

  it('マップ公開中にスタートを断られたら理由を返す', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValueOnce(Response.json({ requestToken: 'token' }))
      .mockResolvedValueOnce(Response.json({ result: 'mapPublishing' })));
    await expect(sendRunCommand('', 'start', 10_000)).resolves.toBe('mapPublishing');
  });

  it('マップが今の決まりに合わずスタートを断られたら理由を返す', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValueOnce(Response.json({ requestToken: 'token' }))
      .mockResolvedValueOnce(Response.json({ result: 'mapNeedsRepublish' })));
    await expect(sendRunCommand('', 'start', 10_000)).resolves.toBe('mapNeedsRepublish');
  });

  it('マップを公開する前でスタートを断られたら理由を返す', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValueOnce(Response.json({ requestToken: 'token' }))
      .mockResolvedValueOnce(Response.json({ result: 'mapNotPublished' })));
    await expect(sendRunCommand('', 'start', 10_000)).resolves.toBe('mapNotPublished');
  });

  it('スタートを知らないわけで断られたら failed', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValueOnce(Response.json({ requestToken: 'token' }))
      .mockResolvedValueOnce(Response.json({ result: 'somethingElse' })));
    await expect(sendRunCommand('', 'start', 10_000)).resolves.toBe('failed');
  });

  it('サーバーが断ったら failed', async () => {
    vi.spyOn(console, 'warn').mockImplementation(() => {});
    vi.stubGlobal('fetch', vi.fn().mockResolvedValueOnce(Response.json({ requestToken: 'token' }))
      .mockResolvedValueOnce(new Response(null, { status: 500 })));

    await expect(sendRunCommand('', 'stop', 10_000)).resolves.toBe('failed');
  });

  it('権限がなくて断られたら（403）、届いたかわからないとせず forbidden を返す', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValueOnce(Response.json({ requestToken: 'token' }))
      .mockResolvedValueOnce(new Response(null, { status: 403 })));

    await expect(sendRunCommand('', 'stop', 10_000)).resolves.toBe('forbidden');
    vi.stubGlobal('fetch', vi.fn().mockResolvedValueOnce(Response.json({ requestToken: 'token' }))
      .mockResolvedValueOnce(new Response(null, { status: 403 })));
    await expect(sendRunCommand('', 'start', 10_000)).resolves.toBe('forbidden');
  });

  it('つながらないときや、時間内に応答がないときは failed にして、やり直さない', async () => {
    vi.spyOn(console, 'warn').mockImplementation(() => {});
    const fetch = vi.fn().mockRejectedValue(new DOMException('時間切れ', 'TimeoutError'));
    vi.stubGlobal('fetch', fetch);

    await expect(sendRunCommand('', 'stop', 10_000)).resolves.toBe('failed');
    expect(fetch).toHaveBeenCalledTimes(1);
  });

  it('決めた時間であきらめるように、送るときに時間切れの合図を付ける', async () => {
    const timeout = vi.spyOn(AbortSignal, 'timeout');
    const fetch = vi.fn().mockResolvedValueOnce(Response.json({ requestToken: 'token' })).mockResolvedValueOnce(new Response(null, { status: 204 }));
    vi.stubGlobal('fetch', fetch);

    await sendRunCommand('', 'start', 10_000);

    expect(timeout).toHaveBeenCalledWith(10_000);
    expect(fetch.mock.calls[1]![1].signal).toBe(fetch.mock.calls[0]![1].signal);
  });
});
