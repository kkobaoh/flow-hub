import { act } from 'react';
import { describe, expect, it, vi } from 'vitest';
import { agvId } from '../features/fleet/agv';
import { click, render } from '../testing/render';
import { initialRoles } from '../features/auth/permissions';
import type { Transport } from '../features/dispatch/transports';
import type { WaitingRequest } from '../features/work/api/workWatch';
import { DispatchPage, type DispatchPageProps } from './DispatchPage';

const at = (hhmm: string) => new Date(`2026-11-23T${hhmm}:00`);

const base = {
  kind: '届ける',
  method: 'カンバン',
  from: 'ST0001',
  to: 'AA0001',
  cargo: '[品種A] 1個',
  stepNote: '',
} as const;

const list: Transport[] = [
  { ...base, number: 14, status: { stage: 'queued' }, neededBy: at('10:20'), agv: null, step: '割り当て待ち' },
  { ...base, number: 12, status: { stage: 'running' }, neededBy: at('10:02'), agv: agvId('AG0001'), step: '搬送先へ移動' },
  { ...base, number: 11, status: { stage: 'suspended', retry: 'allowed', notReady: 'positionReset' }, neededBy: at('09:40'), agv: agvId('AG0003'), step: '中断' },
  { ...base, number: 10, status: { stage: 'suspended', retry: 'allowed', notReady: null }, neededBy: at('09:50'), agv: agvId('AG0002'), step: '中断' },
  { ...base, number: 9, status: { stage: 'suspended', retry: 'duringTransfer', notReady: null }, neededBy: at('09:55'), agv: agvId('AG0004'), step: '中断（受け渡しの途中）' },
];

const rows = (c: HTMLElement) => [...c.querySelectorAll('tbody tr')].map((r) => r.querySelector('td')?.textContent);
const tab = (c: HTMLElement, name: string) => [...c.querySelectorAll<HTMLButtonElement>('[role="tab"]')].find((t) => t.textContent?.startsWith(name))!;
const button = (row: Element, name: string) => [...row.querySelectorAll<HTMLButtonElement>('button')].find((b) => b.textContent === name)!;
const rowOf = (c: HTMLElement, number: number) => [...c.querySelectorAll('tbody tr')].find((r) => r.querySelector('td')?.textContent === `#${number}`)!;

function setup(overrides: Partial<DispatchPageProps> = {}) {
  const onCancel = vi.fn<DispatchPageProps['onCancel']>().mockResolvedValue(null);
  const onRetry = vi.fn<DispatchPageProps['onRetry']>().mockResolvedValue(null);
  const onCancelInterrupted = vi.fn<DispatchPageProps['onCancelInterrupted']>().mockResolvedValue(null);
  const onRetryPermission = vi.fn<DispatchPageProps['onRetryPermission']>().mockResolvedValue('許可を出しました。受け渡しを進めます。');
  const view = render(
    <DispatchPage
      transports={list}
      permissions={initialRoles.運用}
      offline={false}
      onCancel={onCancel}
      onRetry={onRetry}
      onCancelInterrupted={onCancelInterrupted}
      onRetryPermission={onRetryPermission}
      {...overrides}
    />,
  );
  return { ...view, onCancel, onRetry, onCancelInterrupted, onRetryPermission };
}

/** 取りやめるを押し、確かめる画面で「取りやめる」を選ぶ。 */
async function cancel(c: HTMLElement, number: number) {
  click(button(rowOf(c, number), '取りやめる'));
  await act(async () => {
    click(button(c.querySelector('[role="alertdialog"]')!, '取りやめる'));
    await Promise.resolve();
  });
}

describe('DispatchPage（搬送の一覧）', () => {
  it('種類の横に、搬送の方式の札を出す（わからなければ出さない）', () => {
    const { container } = setup({ transports: [{ ...list[0]!, method: '1回きり' }, { ...list[1]!, method: null }] });

    click(tab(container, '待ち行列'));
    expect(rowOf(container, 14).textContent).toContain('届ける1回きり');
    expect(rowOf(container, 14).querySelector('[data-method]')?.textContent).toBe('1回きり');
    click(tab(container, '走っている'));
    expect(rowOf(container, 12).querySelector('[data-method]')).toBeNull();
  });

  it('タブに件数を出し、中断した搬送があれば「中断した」を開く', () => {
    const { container } = setup();

    expect(tab(container, '待ち行列').textContent).toBe('待ち行列1');
    expect(tab(container, '中断した').getAttribute('aria-selected')).toBe('true');
    expect(rows(container)).toEqual(['#11', '#10', '#9']);
  });

  it('タブを切り替える', () => {
    const { container } = setup();

    click(tab(container, '走っている'));

    expect(rows(container)).toEqual(['#12']);
  });

  it('取りやめるは、確かめる画面で「取りやめる」を選んだときだけ送る', async () => {
    const { container, onCancel } = setup();
    click(tab(container, '走っている'));

    click(button(rowOf(container, 12), '取りやめる'));
    expect(container.querySelector('[role="alertdialog"]')?.textContent).toContain('#12');
    click(button(container.querySelector('[role="alertdialog"]')!, 'やめる'));
    expect(onCancel).not.toHaveBeenCalled();

    await cancel(container, 12);
    expect(onCancel).toHaveBeenCalledWith(12);
    expect(container.querySelector('[role="alertdialog"]')).toBeNull();
  });

  it('取りやめの結果の知らせがあれば、一覧の上に出す', async () => {
    const onCancel = vi.fn<DispatchPageProps['onCancel']>().mockResolvedValue('取りやめを受け付けました。');
    const { container } = setup({ onCancel });
    click(tab(container, '待ち行列'));

    await cancel(container, 14);

    expect(container.querySelector('[role="status"]')?.textContent).toBe('取りやめを受け付けました。');
  });

  it('中断した搬送は、AGV がまだ動かせなければ、やり直すも取りやめるも押せず、理由を出す', () => {
    const { container } = setup();

    expect(button(rowOf(container, 11), 'やり直す').disabled).toBe(true);
    expect(button(rowOf(container, 11), '取りやめる').disabled).toBe(true);
    expect(rowOf(container, 11).textContent).toContain('位置リセットのあとに選べます。');
  });

  it('中断した搬送のやり直すは、確かめる画面で「やり直す」を選んだときだけ送る', async () => {
    const { container, onRetry } = setup();

    click(button(rowOf(container, 10), 'やり直す'));
    expect(container.querySelector('[role="alertdialog"]')?.textContent).toContain('#10 をやり直しますか');
    await act(async () => {
      click(button(container.querySelector('[role="alertdialog"]')!, 'やり直す'));
      await Promise.resolve();
    });

    expect(onRetry).toHaveBeenCalledWith(10);
  });

  it('中断した搬送の取りやめるは、中断した搬送の取りやめとして送る', async () => {
    const { container, onCancel, onCancelInterrupted } = setup();

    await cancel(container, 10);

    expect(onCancelInterrupted).toHaveBeenCalledWith(10);
    expect(onCancel).not.toHaveBeenCalled();
  });

  it('受け渡しの途中で中断した搬送は、やり直せず、取りやめだけ押せる', () => {
    const { container } = setup();

    expect(button(rowOf(container, 9), 'やり直す').disabled).toBe(true);
    expect(button(rowOf(container, 9), '取りやめる').disabled).toBe(false);
    expect(rowOf(container, 9).textContent).toContain('受け渡しの途中で中断したので、やり直せません');
  });

  describe('中断した上位の頼みの搬送（やり直さず、上位に返す）', () => {
    const NOTE = 'この搬送は、上位システムの頼みです。中断したことは、上位システムへ報告してあります。やり直しはできません。取りやめて、上位システムの次の頼みを待ちます。';
    const host: Transport = { ...base, number: 8, status: { stage: 'suspended', retry: 'leftToHost', notReady: null }, neededBy: at('09:30'), agv: agvId('AG0005'), step: '中断' };

    it('「やり直す」を出さず、取りやめだけを出し、上位システムの次の頼みを待つことを出す', async () => {
      const { container, onCancelInterrupted, onRetry } = setup({ transports: [...list, host] });

      expect(button(rowOf(container, 8), 'やり直す')).toBeUndefined();
      expect(button(rowOf(container, 8), '取りやめる').disabled).toBe(false);
      expect(rowOf(container, 8).querySelector('[data-left-to-host]')?.textContent).toBe(NOTE);

      await cancel(container, 8);
      expect(onCancelInterrupted).toHaveBeenCalledWith(8);
      expect(onRetry).not.toHaveBeenCalled();
    });

    it('上位の頼みでない中断した搬送には、その文を出さず、今までどおり「やり直す」を出す', () => {
      const { container } = setup({ transports: [...list, host] });

      expect(rowOf(container, 10).querySelector('[data-left-to-host]')).toBeNull();
      expect(button(rowOf(container, 10), 'やり直す').disabled).toBe(false);
    });

    it('AGV がまだ動かせなければ、取りやめも押せず、その理由も出す', () => {
      const { container } = setup({ transports: [{ ...host, status: { stage: 'suspended', retry: 'leftToHost', notReady: 'positionReset' } }] });

      expect(button(rowOf(container, 8), 'やり直す')).toBeUndefined();
      expect(button(rowOf(container, 8), '取りやめる').disabled).toBe(true);
      expect(rowOf(container, 8).textContent).toContain('位置リセットのあとに選べます。');
      expect(rowOf(container, 8).textContent).toContain(NOTE);
    });
  });

  it('サーバーとつながっていないときは、取りやめを押せない', () => {
    const { container } = setup({ offline: true });
    click(tab(container, '走っている'));

    expect(button(rowOf(container, 12), '取りやめる').disabled).toBe(true);
    expect(rowOf(container, 12).textContent).toContain('サーバーとつながっていないので、送れません。');
  });

  it('パーミッションがなければ、ボタンを押せず、理由を出す', () => {
    const { container } = setup({ permissions: initialRoles.閲覧のみ });
    click(tab(container, '走っている'));

    expect(button(rowOf(container, 12), '取りやめる').disabled).toBe(true);
    expect(container.textContent).toContain('操作権限が必要です');
  });

  it('許可を断った搬送は、行にわけを出し、確かめる画面で選んだときだけ頼み直して結果を一覧の上に出す', async () => {
    const refused = { ...list[1]!, refusal: '受け渡しの許可を断りました（ストッカーに空いているスロットが足りません：T-1）' };
    const { container, onRetryPermission } = setup({ transports: [refused, { ...list[1]!, number: 13 }] });
    click(tab(container, '走っている'));

    expect(rowOf(container, 12).querySelector('[data-refusal]')?.textContent).toBe('受け渡しの許可を断りました（ストッカーに空いているスロットが足りません：T-1）');
    expect(button(rowOf(container, 13), '許可を頼み直す')).toBeUndefined(); // 断っていない搬送には出さない

    click(button(rowOf(container, 12), '許可を頼み直す'));
    expect(onRetryPermission).not.toHaveBeenCalled();
    await act(async () => {
      click(button(container.querySelector('[role="alertdialog"]')!, '許可を頼み直す'));
      await Promise.resolve();
    });

    expect(onRetryPermission).toHaveBeenCalledWith(12);
    expect(container.querySelector('[role="status"]')?.textContent).toBe('許可を出しました。受け渡しを進めます。');
  });

  it('許可をいま頼み直せないときは、押せず、その理由を出す', () => {
    const refused = { ...list[1]!, refusal: '受け渡しの許可を断りました（ストッカーに空いているスロットが足りません）', refusalBlocked: '停止中は受け渡しの許可を出しません。スタートしてから頼み直してください。' };
    const { container } = setup({ transports: [refused] });
    click(tab(container, '走っている'));

    expect(button(rowOf(container, 12), '許可を頼み直す').disabled).toBe(true);
    expect(rowOf(container, 12).textContent).toContain('停止中は受け渡しの許可を出しません。スタートしてから頼み直してください。');
  });

  it('許可を頼み直すは、パーミッションがないかつながっていなければ押せない', () => {
    const refused = { ...list[1]!, refusal: '受け渡しの許可を断りました（ストッカーに空いているスロットが足りません）' };
    const denied = setup({ transports: [refused], permissions: initialRoles.閲覧のみ });
    click(tab(denied.container, '走っている'));
    expect(button(rowOf(denied.container, 12), '許可を頼み直す').disabled).toBe(true);

    const offline = setup({ transports: [refused], offline: true });
    click(tab(offline.container, '走っている'));
    expect(button(rowOf(offline.container, 12), '許可を頼み直す').disabled).toBe(true);
  });

  it('確かめる画面を開いたあとに、つながりが切れたかパーミッションを失ったら、実行を押せなくし、理由を出す', () => {
    const { container, rerender, onCancel } = setup();
    click(tab(container, '走っている'));
    click(button(rowOf(container, 12), '取りやめる'));
    const dialog = () => container.querySelector('[role="alertdialog"]')!;
    const props = { transports: list, onCancel, onRetry: vi.fn(), onCancelInterrupted: vi.fn(), onRetryPermission: vi.fn() };

    rerender(<DispatchPage {...props} permissions={initialRoles.運用} offline />);
    expect(button(dialog(), '取りやめる').disabled).toBe(true);
    expect(dialog().textContent).toContain('サーバーとつながっていないので、送れません。');

    rerender(<DispatchPage {...props} permissions={initialRoles.閲覧のみ} offline={false} />);
    expect(button(dialog(), '取りやめる').disabled).toBe(true);
    expect(dialog().textContent).toContain('操作権限が必要です');

    rerender(<DispatchPage {...props} permissions={initialRoles.運用} offline={false} />);
    expect(button(dialog(), '取りやめる').disabled).toBe(false);
  });

  it('確かめる画面を開いたあとに搬送が中断したら、送るときに今の様子から引き直し、中断した搬送の取りやめとして送る', async () => {
    const { container, rerender, onCancel, onCancelInterrupted } = setup();
    click(tab(container, '走っている'));
    click(button(rowOf(container, 12), '取りやめる'));
    const suspended: Transport = { ...list[1]!, status: { stage: 'suspended', retry: 'allowed', notReady: null }, step: '中断' };

    rerender(
      <DispatchPage transports={[suspended]} permissions={initialRoles.運用} offline={false} onCancel={onCancel} onRetry={vi.fn()} onCancelInterrupted={onCancelInterrupted} onRetryPermission={vi.fn()} />,
    );
    await act(async () => {
      click(button(container.querySelector('[role="alertdialog"]')!, '取りやめる'));
      await Promise.resolve();
    });

    expect(onCancelInterrupted).toHaveBeenCalledWith(12);
    expect(onCancel).not.toHaveBeenCalled();
  });

  it('確かめる画面を開いたあとに搬送が一覧から消えたら、確かめる画面を閉じて知らせる', () => {
    const { container, rerender, onCancel } = setup();
    click(tab(container, '走っている'));
    click(button(rowOf(container, 12), '取りやめる'));

    rerender(
      <DispatchPage transports={list.filter((t) => t.number !== 12)} permissions={initialRoles.運用} offline={false} onCancel={onCancel} onRetry={vi.fn()} onCancelInterrupted={vi.fn()} onRetryPermission={vi.fn()} />,
    );

    expect(container.querySelector('[role="alertdialog"]')).toBeNull();
    expect(container.querySelector('[role="status"]')?.textContent).toBe('搬送 #12 は、もう一覧にありません（終わったか、ほかの画面で取りやめられたかもしれません）。送りませんでした。');
    expect(onCancel).not.toHaveBeenCalled();
  });

  it('確かめる画面を開いたあとに搬送が選べなくなったら（やり直せない段階になった）、実行を押せなくし、理由を出す', () => {
    const { container, rerender } = setup();
    click(button(rowOf(container, 10), 'やり直す'));
    const notReady: Transport = { ...list[3]!, status: { stage: 'suspended', retry: 'allowed', notReady: 'positionReset' } };

    rerender(
      <DispatchPage transports={[notReady]} permissions={initialRoles.運用} offline={false} onCancel={vi.fn()} onRetry={vi.fn()} onCancelInterrupted={vi.fn()} onRetryPermission={vi.fn()} />,
    );

    const dialog = container.querySelector('[role="alertdialog"]')!;
    expect(button(dialog, 'やり直す').disabled).toBe(true);
    expect(dialog.textContent).toContain('位置リセットのあとに選べます。');
  });

  it('タブに搬送がないときは、そのことを出す', () => {
    const { container } = setup({ transports: [] });

    expect(container.textContent).toContain('走っている搬送はありません');
  });

  describe('上位の頼み（待っている）：ワークのコネクテッドで、装置の様子を見て待たせている頼み', () => {
    const waiting: readonly WaitingRequest[] = [
      { commandId: 'CMD-0031', workId: 'W-0204', source: { kind: 'loader', serialNumber: 'LD0001' }, destination: { kind: 'device', serialNumber: 'AA0001' }, reason: 'destinationNotAccepting' },
      { commandId: 'CMD-0032', workId: 'W-0206', source: { kind: 'device', serialNumber: 'BB0001' }, destination: { kind: 'loader', serialNumber: 'LD0001' }, reason: 'sourceNotFinished' },
    ];
    const held = (c: HTMLElement) => c.querySelector('[data-host-waiting]');
    const heldRows = (c: HTMLElement) => [...(held(c)?.querySelectorAll('tbody tr') ?? [])].map((r) => [...r.querySelectorAll('td')].map((d) => d.textContent));

    it('待ち行列のタブに、ふつうの搬送と分けて並べ、待っているわけを出す', () => {
      const { container } = setup({ waiting });
      expect(held(container)).toBeNull(); // 開いたときのタブ（中断した）には出さない

      click(tab(container, '待ち行列'));

      expect(held(container)?.querySelector('h2')?.textContent).toBe('上位の頼み（待っている）');
      expect(heldRows(container)).toEqual([
        ['CMD-0031', 'W-0204', 'ローダー LD0001 から 装置 AA0001', '搬送先が受け入れできない'],
        ['CMD-0032', 'W-0206', '装置 BB0001 から ローダー LD0001', '搬送元の加工が終わっていない'],
      ]);
      // ふつうの搬送の表には、混ぜない
      expect(rows(container).filter((r) => r?.startsWith('#'))).toEqual(['#14']);
    });

    it('待ち行列のタブの件数に数える', () => {
      const { container } = setup({ waiting });

      expect(tab(container, '待ち行列').textContent).toBe('待ち行列3');
      expect(tab(container, '走っている').textContent).toBe('走っている1');
    });

    it('取りやめの操作は出さず、上位システムから取りやめることを添える', () => {
      const { container } = setup({ waiting });
      click(tab(container, '待ち行列'));

      expect(held(container)?.querySelectorAll('button')).toHaveLength(0);
      expect(held(container)?.textContent).toContain('この画面からは取りやめられません');
    });

    it('待ち行列に搬送がなくても、待たせている頼みは出す', () => {
      const { container } = setup({ transports: [], waiting });
      click(tab(container, '待ち行列'));

      expect(heldRows(container)).toHaveLength(2);
      expect(container.textContent).toContain('待ち行列にある搬送はありません。');
    });

    it('待たせている頼みがなければ（コネクテッドでない、権限がない）、何も足さない', () => {
      const { container } = setup();
      click(tab(container, '待ち行列'));

      expect(held(container)).toBeNull();
      expect(tab(container, '待ち行列').textContent).toBe('待ち行列1');
    });
  });
});
