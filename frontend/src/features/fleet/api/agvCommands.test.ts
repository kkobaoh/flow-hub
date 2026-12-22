import { afterEach, describe, expect, it, vi } from 'vitest';
import { agvId } from '../agv';
import { outcomeMessage } from '../manual';
import { heading, panelId } from '../../routing/model';
import { agvCommandRequest, commandNotice, sendAgvCommand, toManualOutcome } from './agvCommands';

const agv = agvId('AG0001');
const P3 = panelId('P3');

describe('agvCommandRequest（送る先と中身）', () => {
  it.each([
    [{ kind: 'emergencyStop' }, '/agvs/AG0001/emergency-stop', {}],
    [{ kind: 'alarmClear' }, '/agvs/AG0001/alarm-clear', {}],
    [{ kind: 'positionReset', position: { panel: P3, heading: heading(90) } }, '/agvs/AG0001/position-reset', { panel: 'P3', heading: 90 }],
    [{ kind: 'control', status: 'locked', position: null }, '/agvs/AG0001/control', { status: 'locked' }],
    [{ kind: 'control', status: 'auto', position: { panel: P3, heading: heading(0) } }, '/agvs/AG0001/control', { status: 'auto', panel: 'P3', heading: 0 }],
    [{ kind: 'manualMove', destination: P3, arrival: null }, '/agvs/AG0001/manual/move', { destination: 'P3' }],
    [{ kind: 'manualMove', destination: P3, arrival: heading(180) }, '/agvs/AG0001/manual/move', { destination: 'P3', arrival: 180 }],
    [{ kind: 'manualStep', step: { kind: 'forward' } }, '/agvs/AG0001/manual/step', { kind: 'forward' }],
    [{ kind: 'manualStep', step: { kind: 'freeRotate', heading: heading(45) } }, '/agvs/AG0001/manual/step', { kind: 'freeRotate', heading: 45 }],
    [{ kind: 'manualCarrier', action: 'lower' }, '/agvs/AG0001/manual/carrier', { action: 'lower' }],
  ] as const)('%j', (command, path, body) => {
    expect(agvCommandRequest(agv, command)).toEqual({ path, body });
  });

  it('ID は URL に使えるように直す', () => {
    expect(agvCommandRequest(agvId('AGV 1/x'), { kind: 'alarmClear' }).path).toBe('/agvs/AGV%201%2Fx/alarm-clear');
  });
});

describe('sendAgvCommand', () => {
  afterEach(() => {
    vi.unstubAllGlobals();
    vi.restoreAllMocks();
  });

  const respond = (status: number, body?: unknown) =>
    vi.stubGlobal('fetch', vi.fn().mockResolvedValueOnce(Response.json({ requestToken: 'csrf' }))
      .mockResolvedValueOnce(new Response(body === undefined ? null : JSON.stringify(body), { status })));

  it('受け付けられたら、サーバーが返した結果', async () => {
    respond(200, { result: 'reserved' });

    await expect(sendAgvCommand('', agv, { kind: 'positionReset', position: { panel: P3, heading: heading(90) } }, 10_000)).resolves.toBe('reserved');
  });

  it.each([
    [{ kind: 'emergencyStop' }, 'emergency-stop', '緊急停止する権限がありません（何も変えていません）。表示を確かめてください。'],
    [{ kind: 'alarmClear' }, 'alarm-clear', 'アラームクリアする権限がありません（何も変えていません）。表示を確かめてください。'],
    [{ kind: 'positionReset', position: { panel: P3, heading: heading(90) } }, 'position-reset', '位置リセットする権限がありません（何も変えていません）。表示を確かめてください。'],
    [{ kind: 'control', status: 'auto', position: null }, 'control', 'コントロールステータスを切り替える権限がありません（何も変えていません）。表示を確かめてください。'],
  ] as const)('%s は CSRF トークンを送り、権限がなければカードに理由を出す', async (command, path, message) => {
    const fetch = vi.fn().mockResolvedValueOnce(Response.json({ requestToken: 'csrf' }))
      .mockResolvedValueOnce(new Response(null, { status: 403 }));
    vi.stubGlobal('fetch', fetch);
    const result = await sendAgvCommand('', agv, command, 10_000);
    expect(fetch).toHaveBeenLastCalledWith(`/agvs/AG0001/${path}`, expect.objectContaining({
      headers: expect.objectContaining({ 'X-FlowHub-CSRF': 'csrf' }),
    }));
    expect(commandNotice(result, command.kind)).toBe(message);
  });

  it('今の状態で受け付けられなかった（200 と notAllowed。2026-12-21）ときは refused', async () => {
    respond(200, { result: 'notAllowed' });

    await expect(sendAgvCommand('', agv, { kind: 'alarmClear' }, 10_000)).resolves.toBe('refused');
  });

  it('知らない結果、ほかの応答、応答がないときは failed（やり直さない）', async () => {
    vi.spyOn(console, 'warn').mockImplementation(() => {});
    respond(200, { result: 'surprise' });
    await expect(sendAgvCommand('', agv, { kind: 'alarmClear' }, 10_000)).resolves.toBe('failed');

    respond(500);
    await expect(sendAgvCommand('', agv, { kind: 'alarmClear' }, 10_000)).resolves.toBe('failed');

    const fetch = vi.fn().mockRejectedValue(new DOMException('時間切れ', 'TimeoutError'));
    vi.stubGlobal('fetch', fetch);
    await expect(sendAgvCommand('', agv, { kind: 'alarmClear' }, 10_000)).resolves.toBe('failed');
    expect(fetch).toHaveBeenCalledTimes(1);
  });

  it('知らない AGV（404）と入力の誤り（400）は、届いたかわからないとせず、それぞれの文にする', async () => {
    vi.spyOn(console, 'warn').mockImplementation(() => {});
    respond(404);
    const unknown = await sendAgvCommand('', agv, { kind: 'alarmClear' }, 10_000);
    expect(commandNotice(unknown, 'alarmClear')).toBe('その AGV が見つかりませんでした（何も変えていません）。登録が変わったかもしれません。AGV の様子を確かめてください。');
    expect(outcomeMessage('move', toManualOutcome(unknown))).toBe('その AGV が見つかりませんでした（何も変えていません）。登録が変わったかもしれません。AGV の様子を確かめてください。');

    respond(400, { result: 'invalid' });
    const invalid = await sendAgvCommand('', agv, { kind: 'positionReset', position: { panel: P3, heading: heading(0) } }, 10_000);
    expect(commandNotice(invalid, 'positionReset')).toBe('送った内容が正しくないので、サーバーが受け付けませんでした（何も変えていません）。AGV の様子を確かめてください。');
    expect(outcomeMessage('step', toManualOutcome(invalid))).toBe('送った内容が正しくないので、サーバーが受け付けませんでした（何も変えていません）。AGV の様子を確かめてください。');
  });

  it.each([
    ['move', { kind: 'manualMove', destination: P3, arrival: null }],
    ['step', { kind: 'manualStep', step: { kind: 'forward' } }],
    ['carrier', { kind: 'manualCarrier', action: 'raise' }],
  ] as const)('マニュアル操作 %s の権限不足を操作欄に表示する', async (kind, command) => {
    respond(403);
    const result = await sendAgvCommand('', agv, command, 1000);
    expect(outcomeMessage(kind, toManualOutcome(result))).toBe('マニュアル操作を行う権限がありません。');
  });

  it('JSON を POST で送り、決めた時間であきらめる', async () => {
    const timeout = vi.spyOn(AbortSignal, 'timeout');
    const fetch = vi.fn().mockResolvedValueOnce(Response.json({ requestToken: 'csrf' }))
      .mockResolvedValueOnce(Response.json({ result: 'accepted' }));
    vi.stubGlobal('fetch', fetch);

    await sendAgvCommand('http://api', agv, { kind: 'manualCarrier', action: 'raise' }, 10_000);

    expect(fetch).toHaveBeenCalledWith(
      'http://api/agvs/AG0001/manual/carrier',
      expect.objectContaining({ method: 'POST', body: JSON.stringify({ action: 'raise' }), headers: { 'Content-Type': 'application/json', 'X-FlowHub-CSRF': 'csrf' } }),
    );
    expect(timeout).toHaveBeenCalledWith(10_000);
  });
});

describe('commandNotice（カードに出す知らせ）', () => {
  it('受け付けたときは、何も出さない', () => {
    expect(commandNotice('accepted', 'alarmClear')).toBeNull();
  });

  it.each(['reserved', 'refused', 'failed'] as const)('%s は、理由を出す', (result) => {
    expect(commandNotice(result, 'positionReset')).not.toBeNull();
  });
});

describe('toManualOutcome', () => {
  it('マニュアル操作の結果の言葉にする', () => {
    expect(toManualOutcome('accepted')).toBe('accepted');
    expect(toManualOutcome('arrivalHeadingNotAllowed')).toBe('arrivalHeadingNotAllowed');
    expect(toManualOutcome('refused')).toBe('refused');
    expect(toManualOutcome('reserved')).toBe('failed'); // マニュアル操作では返らないはずのもの
  });
});
