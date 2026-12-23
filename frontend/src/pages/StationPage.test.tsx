import { act } from 'react';
import { describe, expect, it, vi } from 'vitest';
import { equipmentId } from '../features/tool/equipment';
import { panelId } from '../features/routing/model';
import { change, click, render } from '../testing/render';
import { initialRoles } from '../features/auth/permissions';
import type { StationInventory } from '../features/tool/station';
import { StationPage, type StationPageProps } from './StationPage';

const at = new Date('2026-11-20T14:02:00');

const st1: StationInventory = {
  id: equipmentId('ST0001'),
  panel: panelId('ST'),
  summary: [{ variety: '[品種A]', available: 1, reserved: 1, replenishWaiting: 2 }],
  items: [
    { id: 'T-0111', variety: '[品種A]', condition: '新品', receivedAt: at, state: { kind: 'reserved', device: 'AA0001' } },
    { id: 'T-0110', variety: '[品種A]', condition: '新品', receivedAt: at, state: { kind: 'available' } },
    { id: 'X-9001', variety: null, condition: null, receivedAt: at, state: { kind: 'needsCheck', reason: '登録されていない ID として入ってきました。' } },
  ],
  emptyPlates: [],
  plateRequests: [],
};

const st2: StationInventory = {
  id: equipmentId('ST0002'),
  panel: panelId('ST2'),
  summary: [],
  items: [],
  emptyPlates: [{ plateType: 'PL', count: 3 }],
  plateRequests: [
    { request: 4, requestedAt: at, to: 'BB0001 の置き場所2', contents: 'DB-1 1個', state: '応答がない', tone: 'attention', note: 'ステーションを確かめてください。' },
  ],
};

function setup(overrides: Partial<StationPageProps> = {}) {
  const onShip = vi.fn<StationPageProps['onShip']>().mockResolvedValue(null);
  const onCancelShipment = vi.fn<StationPageProps['onCancelShipment']>().mockResolvedValue(null);
  const onFix = vi.fn<StationPageProps['onFix']>().mockResolvedValue(null);
  const onResetReplenishment = vi.fn<StationPageProps['onResetReplenishment']>().mockResolvedValue(null);
  const view = render(
    <StationPage
      stations={[st1]}
      selected={null}
      varieties={['[品種A]', '[品種B]']}
      permissions={initialRoles.運用}
      offline={false}
      onSelect={() => {}}
      onShip={onShip}
      onCancelShipment={onCancelShipment}
      onFix={onFix}
      onResetReplenishment={onResetReplenishment}
      {...overrides}
    />,
  );
  return { ...view, onShip, onCancelShipment, onFix, onResetReplenishment };
}

const summary = (c: HTMLElement) => c.querySelector('[aria-labelledby="summary-title"]')!;

const byText = (root: Element, text: string) => [...root.querySelectorAll<HTMLButtonElement>('button')].find((b) => b.textContent === text)!;
const flush = () =>
  act(async () => {
    await Promise.resolve();
  });
const ids = (c: HTMLElement) => [...c.querySelectorAll('[aria-labelledby="items-title"] tbody tr')].map((r) => r.querySelector('td')?.textContent);
const rowOf = (c: HTMLElement, id: string) => [...c.querySelectorAll('[aria-labelledby="items-title"] tbody tr')].find((r) => r.querySelector('td')?.textContent === id)!;

describe('StationPage（ステーションの在庫）', () => {
  it('品種ごとの数を出す', () => {
    const { container } = setup();

    expect(container.querySelector('[aria-labelledby="summary-title"] tbody tr')?.textContent).toBe('[品種A]112');
  });

  it('補充を待っている品種の待ちは、確かめる画面で選んだときだけ 0 に戻す', async () => {
    const { container, onResetReplenishment } = setup({ permissions: initialRoles.管理者 });

    click(byText(summary(container), '[品種A] の補充の待ち（2個）を 0 に戻す'));
    const dialog = container.querySelector('[role="alertdialog"]')!;
    expect(dialog.textContent).toContain('[品種A]');
    expect(dialog.textContent).toContain('次の判断で、足りない数をまた頼みます');
    click(byText(dialog, '0 に戻す'));
    await flush();

    expect(onResetReplenishment).toHaveBeenCalledWith('[品種A]');
  });

  it('補充の待ちを 0 に戻すのをサーバーが断ったら、品種ごとの数の上に理由を出す', async () => {
    const onResetReplenishment = vi.fn<StationPageProps['onResetReplenishment']>().mockResolvedValue('その品種の補充を待っていないので、0 に戻しませんでした。');
    const { container } = setup({ permissions: initialRoles.管理者, onResetReplenishment });

    click(byText(summary(container), '[品種A] の補充の待ち（2個）を 0 に戻す'));
    click(byText(container.querySelector('[role="alertdialog"]')!, '0 に戻す'));
    await flush();

    expect(summary(container).querySelector('[role="alert"]')?.textContent).toBe('その品種の補充を待っていないので、0 に戻しませんでした。');
  });

  it('補充の待ちを 0 に戻すのを確かめているあいだも、待ちの数を今の様子から引き直し、つながりが切れたら押せなくする', () => {
    const { container, rerender, onResetReplenishment } = setup({ permissions: initialRoles.管理者 });
    click(byText(summary(container), '[品種A] の補充の待ち（2個）を 0 に戻す'));
    const page = (o: Partial<StationPageProps>) => (
      <StationPage stations={[st1]} selected={null} varieties={[]} permissions={initialRoles.管理者} offline={false} onSelect={() => {}} onShip={async () => null} onCancelShipment={async () => null} onFix={async () => null} onResetReplenishment={onResetReplenishment} {...o} />
    );

    rerender(page({ stations: [{ ...st1, summary: [{ variety: '[品種A]', available: 1, reserved: 1, replenishWaiting: 5 }] }] }));
    expect(container.querySelector('[role="alertdialog"]')?.textContent).toContain('（5個）');

    rerender(page({ offline: true }));
    const dialog = container.querySelector('[role="alertdialog"]')!;
    expect(byText(dialog, '0 に戻す').disabled).toBe(true);
    expect(dialog.textContent).toContain('サーバーとつながっていない');
    click(byText(dialog, '0 に戻す'));
    expect(onResetReplenishment).not.toHaveBeenCalled();
  });

  it('補充の待ちを 0 に戻すのを確かめているあいだに、待ちがなくなったら、送らずに閉じて知らせる', () => {
    const { container, rerender, onResetReplenishment } = setup({ permissions: initialRoles.管理者 });
    click(byText(summary(container), '[品種A] の補充の待ち（2個）を 0 に戻す'));

    rerender(
      <StationPage
        stations={[{ ...st1, summary: [{ variety: '[品種A]', available: 3, reserved: 1, replenishWaiting: 0 }] }]}
        selected={null}
        varieties={[]}
        permissions={initialRoles.管理者}
        offline={false}
        onSelect={() => {}}
        onShip={async () => null}
        onCancelShipment={async () => null}
        onFix={async () => null}
        onResetReplenishment={onResetReplenishment}
      />,
    );

    expect(container.querySelector('[role="alertdialog"]')).toBeNull();
    expect(summary(container).querySelector('[role="alert"]')?.textContent).toBe(
      '[品種A] の補充の待ちは、もうありません（補充が入ったか、ほかの画面で 0 に戻したかもしれません）。0 に戻しませんでした。',
    );
    expect(onResetReplenishment).not.toHaveBeenCalled();
  });

  it('補充を待っていない品種には、0 に戻すボタンを出さない', () => {
    const waitingNone: StationInventory = { ...st1, summary: [{ variety: '[品種A]', available: 1, reserved: 1, replenishWaiting: 0 }] };
    const { container } = setup({ permissions: initialRoles.管理者, stations: [waitingNone] });

    expect(summary(container).querySelector('button')).toBeNull();
  });

  it('パーミッションがないか、サーバーとつながっていなければ、補充の待ちを 0 に戻せず、理由を出す', () => {
    const { container } = setup();
    expect(byText(summary(container), '[品種A] の補充の待ち（2個）を 0 に戻す').disabled).toBe(true);
    expect(summary(container).textContent).toContain('補充の待ちを 0 に戻すには操作権限が必要です。');
    container.remove();

    const offline = setup({ permissions: initialRoles.管理者, offline: true });
    expect(byText(summary(offline.container), '[品種A] の補充の待ち（2個）を 0 に戻す').disabled).toBe(true);
    expect(summary(offline.container).textContent).toContain('サーバーとつながっていないので、補充の待ちを 0 に戻せません。');
  });

  it('消耗品を、要確認を上にして ID の順に並べ、要確認だけにも絞れる', () => {
    const { container } = setup();

    expect(ids(container)).toEqual(['X-9001', 'T-0110', 'T-0111']);

    click(byText(container, '要確認だけ（1）'));
    expect(ids(container)).toEqual(['X-9001']);
  });

  it('出庫は、確かめる画面で選んだときだけ頼む', async () => {
    const { container, onShip } = setup();

    click(byText(rowOf(container, 'T-0110'), '出庫する'));
    const dialog = container.querySelector('[role="alertdialog"]')!;
    expect(dialog.textContent).toContain('T-0110');
    click(byText(dialog, '出庫する'));
    await flush();

    expect(onShip).toHaveBeenCalledWith('ST0001', 'T-0110');
  });

  it('出庫を確かめているあいだに、つながりが切れたら押せなくし、消耗品がなくなったら閉じて知らせる', () => {
    const { container, rerender, onShip, onFix } = setup();
    click(byText([...container.querySelectorAll('tbody tr')].find((r) => r.textContent?.includes('T-0110'))!, '出庫する'));
    const page = (o: Partial<StationPageProps>) => (
      <StationPage stations={[st1]} selected={null} varieties={[]} permissions={initialRoles.運用} offline={false} onSelect={() => {}} onShip={onShip} onCancelShipment={async () => null} onFix={onFix} onResetReplenishment={async () => null} {...o} />
    );

    rerender(page({ offline: true }));
    const dialog = container.querySelector('[role="alertdialog"]')!;
    expect(byText(dialog, '出庫する').disabled).toBe(true);
    expect(dialog.textContent).toContain('サーバーとつながっていない');

    rerender(page({ stations: [{ ...st1, items: st1.items.filter((i) => i.id !== 'T-0110') }] }));
    expect(container.querySelector('[role="alertdialog"]')).toBeNull();
    expect(container.querySelector('[role="alert"]')?.textContent).toBe('T-0110 は、もうこのステーションにありません（ほかの画面で出庫したか、運ばれたかもしれません）。出庫しませんでした。');
    expect(onShip).not.toHaveBeenCalled();
  });

  const shippingItem = { id: 'T-0112', variety: '[品種A]', condition: '新品', receivedAt: at, state: { kind: 'shipping' } } as const;
  const withShipping: StationInventory = { ...st1, items: [...st1.items, shippingItem] };

  it('出庫を頼んだものは、確かめてから、頼みを取り消せる', async () => {
    const { container, onCancelShipment, onShip } = setup({ stations: [withShipping] });
    expect(byText(rowOf(container, 'T-0112'), '出庫する')).toBeUndefined();

    click(byText(rowOf(container, 'T-0112'), '出庫の頼みを取り消す'));
    const dialog = container.querySelector('[role="alertdialog"]')!;
    expect(dialog.textContent).toContain('ステーションへは取り消しを知らせない');
    expect(onCancelShipment).not.toHaveBeenCalled();
    click(byText(dialog, '頼みを取り消す'));
    await flush();

    expect(onCancelShipment).toHaveBeenCalledWith('ST0001', 'T-0112');
    expect(onShip).not.toHaveBeenCalled();
  });

  it('要確認のまま出庫を頼んだものも、頼みを取り消せる（直すこともできる）', async () => {
    const checked = { ...shippingItem, state: { kind: 'needsCheck', reason: 'わけ', shipmentRequested: true } } as const;
    const { container, onCancelShipment } = setup({ stations: [{ ...st1, items: [checked] }] });
    expect(rowOf(container, 'T-0112').textContent).toContain('要確認（出庫を頼んだ）');
    expect(byText(rowOf(container, 'T-0112'), '確かめて直す').disabled).toBe(false);

    click(byText(rowOf(container, 'T-0112'), '出庫の頼みを取り消す'));
    click(byText(container.querySelector('[role="alertdialog"]')!, '頼みを取り消す'));
    await flush();

    expect(onCancelShipment).toHaveBeenCalledWith('ST0001', 'T-0112');
  });

  it('出庫の頼みの取り消しは、出庫の権限がなければ押せず、理由を出す', () => {
    const { container } = setup({ stations: [withShipping], permissions: initialRoles.閲覧のみ });

    expect(byText(rowOf(container, 'T-0112'), '出庫の頼みを取り消す').disabled).toBe(true);
  });

  it('出庫の頼みの取り消しを確かめているあいだに出たら、送らずに閉じて知らせる', () => {
    const { container, rerender, onCancelShipment } = setup({ stations: [withShipping] });
    click(byText(rowOf(container, 'T-0112'), '出庫の頼みを取り消す'));

    rerender(
      <StationPage stations={[st1]} selected={null} varieties={[]} permissions={initialRoles.運用} offline={false} onSelect={() => {}} onShip={async () => null} onCancelShipment={onCancelShipment} onFix={async () => null} onResetReplenishment={async () => null} />,
    );

    expect(container.querySelector('[role="alertdialog"]')).toBeNull();
    expect(container.querySelector('[role="alert"]')?.textContent).toBe('T-0112 は、もう出庫を頼んでいません（出たか、ほかの画面で取り消したかもしれません）。取り消しませんでした。');
    expect(onCancelShipment).not.toHaveBeenCalled();
  });

  it('要確認の消耗品を直す入力の画面を開いたあとに、消耗品がなくなったら、送らずに閉じて知らせる', () => {
    const { container, rerender, onShip, onFix } = setup();
    click(byText([...container.querySelectorAll('tbody tr')].find((r) => r.textContent?.includes('X-9001'))!, '確かめて直す'));
    expect(container.querySelector('[role="dialog"]')).not.toBeNull();

    rerender(
      <StationPage stations={[{ ...st1, items: st1.items.filter((i) => i.id !== 'X-9001') }]} selected={null} varieties={[]} permissions={initialRoles.運用} offline={false} onSelect={() => {}} onShip={onShip} onCancelShipment={async () => null} onFix={onFix} onResetReplenishment={async () => null} />,
    );

    expect(container.querySelector('[role="dialog"]')).toBeNull();
    expect(container.querySelector('[role="alert"]')?.textContent).toBe('X-9001 は、もうこのステーションにありません（ほかの画面で出庫したか、運ばれたかもしれません）。直しませんでした。');
    expect(onFix).not.toHaveBeenCalled();
  });

  it('届ける予約が付いているものは、届け先を出し、出庫は送ってサーバーが断ったら理由を出す', async () => {
    const onShip = vi.fn<StationPageProps['onShip']>().mockResolvedValue('届ける搬送に AGV を割り当て済みなので、出庫できませんでした（何も変えていません）。表示を確かめてください。');
    const { container } = setup({ onShip });
    expect(rowOf(container, 'T-0111').textContent).toContain('届ける予約あり（AA0001 へ）');

    click(byText(rowOf(container, 'T-0111'), '出庫する'));
    click(byText(container.querySelector('[role="alertdialog"]')!, '出庫する'));
    await flush();

    expect(onShip).toHaveBeenCalledWith('ST0001', 'T-0111');
    expect(container.querySelector('[aria-labelledby="items-title"] [role="alert"]')?.textContent).toBe('届ける搬送に AGV を割り当て済みなので、出庫できませんでした（何も変えていません）。表示を確かめてください。');
  });

  it('直すのをサーバーが断ったら、理由を出す', async () => {
    const onFix = vi.fn<StationPageProps['onFix']>().mockResolvedValue('もう要確認ではないので、直しませんでした。');
    const { container } = setup({ onFix });

    click(byText(rowOf(container, 'X-9001'), '確かめて直す'));
    const dialog = container.querySelector('[role="dialog"]')!;
    change(dialog.querySelector<HTMLSelectElement>('select')!, '[品種B]');
    click(dialog.querySelector<HTMLInputElement>('input[value="新品"]')!);
    click(byText(dialog, '直して、要確認を外す'));
    await flush();

    expect(container.querySelector('[aria-labelledby="items-title"] [role="alert"]')?.textContent).toBe('もう要確認ではないので、直しませんでした。');
  });

  it('サーバーとつながっていないときは、出庫も直すのもできず、理由を出す', () => {
    const { container } = setup({ offline: true });

    expect(byText(rowOf(container, 'T-0110'), '出庫する').disabled).toBe(true);
    expect(byText(rowOf(container, 'X-9001'), '確かめて直す').disabled).toBe(true);
    expect(container.textContent).toContain('サーバーとつながっていないので、出庫も、要確認を直すこともできません。');
  });

  it('要確認の消耗品を直す。品種と新品・中古品を選ぶまで保存できない', async () => {
    const { container, onFix } = setup();

    click(byText(rowOf(container, 'X-9001'), '確かめて直す'));
    const dialog = container.querySelector('[role="dialog"]')!;
    expect(dialog.textContent).toContain('登録されていない ID として入ってきました。');
    const save = byText(dialog, '直して、要確認を外す');
    expect(save.disabled).toBe(true);

    change(dialog.querySelector<HTMLSelectElement>('select')!, '[品種B]');
    expect(save.disabled).toBe(true);
    click(dialog.querySelector<HTMLInputElement>('input[value="中古品"]')!);
    click(save);
    await flush();

    expect(onFix).toHaveBeenCalledWith('ST0001', 'X-9001', { variety: '[品種B]', condition: '中古品' });
    expect(container.querySelector('[role="dialog"]')).toBeNull();
  });

  it('パーミッションがなければ、出庫も直すのもできない', () => {
    const { container } = setup({ permissions: initialRoles.閲覧のみ });

    expect(byText(rowOf(container, 'T-0110'), '出庫する').disabled).toBe(true);
    expect(byText(rowOf(container, 'X-9001'), '確かめて直す').disabled).toBe(true);
    expect(container.textContent).toContain('操作権限が必要です');
  });

  it('プレートを扱うステーションは、空のプレートの枚数と、頼んでいるプレートを出す', () => {
    const { container } = setup({ stations: [st1, st2], selected: 'ST0002' });
    const empty = [...container.querySelectorAll('[aria-labelledby="empty-plate-title"] tbody tr')].map((r) => r.textContent);
    const requests = [...container.querySelectorAll('[aria-labelledby="plate-request-title"] tbody tr')].map((r) => r.textContent);

    expect(empty).toEqual(['PL3']);
    expect(requests).toEqual(['11/20 14:02BB0001 の置き場所2DB-1 1個応答がないステーションを確かめてください。']);
  });

  it('プレートを扱わないステーションには、プレートの欄を出さない', () => {
    const { container } = setup();

    expect(container.querySelector('[aria-labelledby="empty-plate-title"]')).toBeNull();
    expect(container.querySelector('[aria-labelledby="plate-request-title"]')).toBeNull();
  });
});
