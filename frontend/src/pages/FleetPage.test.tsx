import { act } from 'react';
import { describe, expect, it, vi } from 'vitest';
import { agvId } from '../features/fleet/agv';
import { change, click, render } from '../testing/render';
import type { AgvEntry, AgvType } from '../features/fleet/agvRegistration';
import { FleetPage, type FleetPageProps } from './FleetPage';
import { initialRoles } from '../features/auth/permissions';
import { fleetRevisions } from '../testing/revisions';

const entries: AgvEntry[] = [
  { id: agvId('AG0001'), type: 'type-a', carrier: '[キャリアA]', control: 'auto', registration: 'both' },
  { id: agvId('AG0002'), type: 'type-a', carrier: '[キャリアA]', control: 'detached', registration: 'both' },
  { id: agvId('AG0004'), type: 'type-a', carrier: null, control: null, registration: 'trafficOnly' },
  { id: agvId('AG0009'), type: null, carrier: null, control: null, registration: 'unconfigured' },
];

const types: AgvType[] = [
  { id: 'type-a', name: '[種類A]', forward: 1000, backward: 500, rotation: 45, chargeAt: 20, resumeAt: 80, special: false },
  { id: 'type-b', name: '[種類B]', forward: 800, backward: 400, rotation: 30, chargeAt: 25, resumeAt: 85, special: true },
];

function setup(overrides: Partial<FleetPageProps> = {}) {
  const handlers = {
    onAddAgv: vi.fn<FleetPageProps['onAddAgv']>().mockResolvedValue(null),
    onChangeAgv: vi.fn<FleetPageProps['onChangeAgv']>().mockResolvedValue(null),
    onAlignAgv: vi.fn<FleetPageProps['onAlignAgv']>().mockResolvedValue(null),
    onDeleteAgv: vi.fn<FleetPageProps['onDeleteAgv']>().mockResolvedValue(null),
    onSaveType: vi.fn<FleetPageProps['onSaveType']>().mockResolvedValue(null),
    onDeleteType: vi.fn<FleetPageProps['onDeleteType']>().mockResolvedValue(null),
  };
  const view = render(
    <FleetPage
      revisions={fleetRevisions}
      entries={entries}
      types={types}
      carriers={['[キャリアA]', '[キャリアB]']}
      defaults={{ chargeAt: 20, resumeAt: 80 }}
      permissions={initialRoles.管理者}
      offline={false}
      {...handlers}
      {...overrides}
    />,
  );
  return { ...view, ...handlers };
}

const byText = (root: Element, text: string) => [...root.querySelectorAll<HTMLButtonElement>('button')].find((b) => b.textContent === text)!;
const agvRow = (c: HTMLElement, id: string) => [...c.querySelectorAll('[aria-labelledby="agv-title"] tbody tr')].find((r) => r.querySelector('td')?.textContent === id)!;
const typeRow = (c: HTMLElement, name: string) => [...c.querySelectorAll('[aria-labelledby="type-title"] tbody tr')].find((r) => r.querySelector('td')?.textContent === name)!;
const dialog = (c: HTMLElement) => c.querySelector('[role="dialog"]')!;

describe('FleetPage（AGV と AGV の種類の登録）', () => {
  it.each(['agvAdd', 'agvEdit', 'agvDelete', 'agvAlign', 'agvTypeAdd', 'agvTypeEdit', 'agvTypeDelete', 'processTypeAdd'] as const)('%s だけを付与したときは該当する登録操作だけを許可する', (permission) => {
    const { container } = setup({ permissions: new Set([permission]) });
    expect(byText(container, 'AGV を加える').disabled).toBe(permission !== 'agvAdd');
    expect(byText(agvRow(container, 'AG0002'), '変える').disabled).toBe(permission !== 'agvEdit');
    expect(byText(agvRow(container, 'AG0009'), '種類を入れる').disabled).toBe(permission !== 'agvEdit');
    expect(byText(agvRow(container, 'AG0002'), '消す').disabled).toBe(permission !== 'agvDelete');
    expect(byText(agvRow(container, 'AG0004'), '登録をそろえる').disabled).toBe(permission !== 'agvAlign');
    expect(byText(container, '種類を加える').disabled).toBe(permission !== 'agvTypeAdd');
    expect(byText(typeRow(container, '[種類B]'), '変える').disabled).toBe(permission !== 'agvTypeEdit');
    expect(byText(typeRow(container, '[種類B]'), '消す').disabled).toBe(permission !== 'agvTypeDelete');
    expect(byText(typeRow(container, '[種類A]'), '消す').disabled).toBe(true);
  });

  it('AGV を消す確かめる画面を開いたあとに、切り離しでなくなるかつながりが切れたら、押せなくし、理由を出す', () => {
    const { container, rerender, ...handlers } = setup();
    click(byText(agvRow(container, 'AG0002'), '消す'));
    const confirm = () => container.querySelector('[role="alertdialog"]')!;
    const page = (o: Partial<FleetPageProps>) => (
      <FleetPage revisions={fleetRevisions} entries={entries} types={types} carriers={[]} defaults={{ chargeAt: 20, resumeAt: 80 }} permissions={initialRoles.管理者} offline={false} {...handlers} {...o} />
    );

    rerender(page({ entries: entries.map((e) => (e.id === 'AG0002' ? { ...e, control: 'auto' } : e)) }));
    expect(byText(confirm(), 'AGV を消す').disabled).toBe(true);
    rerender(page({ offline: true }));
    expect(byText(confirm(), 'AGV を消す').disabled).toBe(true);
    expect(confirm().textContent).toContain('サーバーとつながっていない');
    rerender(page({}));
    expect(byText(confirm(), 'AGV を消す').disabled).toBe(false);
  });

  it.each([
    ['AG0002', '変える', 'AG0002 は、もう登録にありません（ほかの画面で消されたかもしれません）。変えませんでした。'],
    ['AG0009', '種類を入れる', 'AG0009 は、もう登録にありません（ほかの画面で消されたかもしれません）。変えませんでした。'],
    ['AG0004', '登録をそろえる', 'AG0004 は、もう登録にありません（ほかの画面で消されたかもしれません）。登録をそろえませんでした。'],
  ])('%s の「%s」の入力の画面を開いたあとに、AGV がなくなったら、送らずに閉じて知らせる', (id, open, text) => {
    const { container, rerender, ...handlers } = setup();
    click(byText(agvRow(container, id), open));
    expect(container.querySelector('[role="dialog"]')).not.toBeNull();

    rerender(<FleetPage revisions={fleetRevisions} entries={entries.filter((e) => e.id !== id)} types={types} carriers={[]} defaults={{ chargeAt: 20, resumeAt: 80 }} permissions={initialRoles.管理者} offline={false} {...handlers} />);

    expect(container.querySelector('[role="dialog"]')).toBeNull();
    expect(container.textContent).toContain(text);
    expect(handlers.onChangeAgv).not.toHaveBeenCalled();
    expect(handlers.onAlignAgv).not.toHaveBeenCalled();
  });

  it('種類を変える入力の画面を開いたあとに、種類がなくなったら、送らずに閉じて知らせる。名前が変わっても、入れた値は残す', async () => {
    const { container, rerender, ...handlers } = setup();
    click(byText(typeRow(container, '[種類B]'), '変える'));
    change(dialog(container).querySelector<HTMLInputElement>('input[aria-label="前進の速さ"]')!, '900');
    const page = (t: AgvType[]) => <FleetPage revisions={fleetRevisions} entries={entries} types={t} carriers={[]} defaults={{ chargeAt: 20, resumeAt: 80 }} permissions={initialRoles.管理者} offline={false} {...handlers} />;

    // ほかの画面で名前だけ変えられた：入力は残し、見出しは今の名前で出す
    rerender(page([types[0]!, { ...types[1]!, name: '[種類B2]' }]));
    expect(dialog(container).textContent).toContain('[種類B2] を変える');
    expect(dialog(container).querySelector<HTMLInputElement>('input[aria-label="前進の速さ"]')!.value).toBe('900');

    rerender(page(types.slice(0, 1)));
    expect(container.querySelector('[role="dialog"]')).toBeNull();
    // 知らせの名前は、消すときと同じく開いたときの名前
    expect(container.textContent).toContain('[種類B] は、もう種類にありません（ほかの画面で消されたかもしれません）。変えませんでした。');
    expect(handlers.onSaveType).not.toHaveBeenCalled();
  });

  it('消すのを確かめているあいだに、AGV か種類がなくなったら、閉じて知らせる', () => {
    const { container, rerender, ...handlers } = setup();
    click(byText(typeRow(container, '[種類B]'), '消す'));

    rerender(<FleetPage revisions={fleetRevisions} entries={entries} types={types.slice(0, 1)} carriers={[]} defaults={{ chargeAt: 20, resumeAt: 80 }} permissions={initialRoles.管理者} offline={false} {...handlers} />);

    expect(container.querySelector('[role="alertdialog"]')).toBeNull();
    expect(container.textContent).toContain('[種類B] は、もう種類にありません（ほかの画面で消されたかもしれません）。消しませんでした。');
    expect(handlers.onDeleteType).not.toHaveBeenCalled();
  });

  it('登録が食い違っている AGV を上にし、番号の順に並べる', () => {
    const { container } = setup();

    expect([...container.querySelectorAll('[aria-labelledby="agv-title"] tbody tr')].map((r) => r.querySelector('td')?.textContent)).toEqual(['AG0004', 'AG0009', 'AG0001', 'AG0002']);
    expect(agvRow(container, 'AG0004').textContent).toContain('走行の登録だけ（配車に未登録）');
    expect(agvRow(container, 'AG0001').textContent).toContain('[種類A]'); // 種類は名前で出す
  });

  it('AGV を加える：番号・種類・キャリアの種類を入れて保存する', async () => {
    const { container, onAddAgv } = setup();

    click(byText(container, 'AGV を加える'));
    expect(byText(dialog(container), 'AGV を保存する').disabled).toBe(true);
    change(dialog(container).querySelector<HTMLInputElement>('input[aria-label="AGV の番号"]')!, 'AG0005');
    change(dialog(container).querySelector<HTMLSelectElement>('select[aria-label="AGV の種類"]')!, 'type-b');
    change(dialog(container).querySelector<HTMLSelectElement>('select[aria-label="キャリアの種類"]')!, '[キャリアB]');
    await act(async () => {
      click(byText(dialog(container), 'AGV を保存する'));
      await Promise.resolve();
    });

    expect(onAddAgv).toHaveBeenCalledWith({ id: 'AG0005', type: 'type-b', carrier: '[キャリアB]' }, 'r-agv');
  });

  it('AGV と種類の画面は、開いたあとに新しい版が届いても、開いたときの版を添えて送る', async () => {
    const { container, rerender, ...handlers } = setup();
    const page = (revisions: FleetPageProps['revisions']) => (
      <FleetPage revisions={revisions} entries={entries} types={types} carriers={[]} defaults={{ chargeAt: 20, resumeAt: 80 }} permissions={initialRoles.管理者} offline={false} {...handlers} />
    );
    click(byText(agvRow(container, 'AG0002'), '消す'));
    rerender(page({ agv: 'r-agv-2', agvType: 'r-agvType-2' }));
    await act(async () => {
      click(byText(container.querySelector('[role="alertdialog"]')!, 'AGV を消す'));
      await Promise.resolve();
    });
    expect(handlers.onDeleteAgv).toHaveBeenCalledWith('AG0002', 'r-agv');

    // 開き直したら、そのときの版
    click(byText(typeRow(container, '[種類B]'), '消す'));
    rerender(page({ agv: 'r-agv-3', agvType: 'r-agvType-3' }));
    await act(async () => {
      click(byText(container.querySelector('[role="alertdialog"]')!, '種類を消す'));
      await Promise.resolve();
    });
    expect(handlers.onDeleteType).toHaveBeenCalledWith('type-b', 'r-agvType-2');
  });

  it('切り離しでない AGV は、変えたり消したりできず、理由を出す', () => {
    const { container } = setup();

    expect(byText(agvRow(container, 'AG0001'), '変える').disabled).toBe(true);
    expect(agvRow(container, 'AG0001').textContent).toContain('切り離しのときだけ');
    expect(byText(agvRow(container, 'AG0002'), '変える').disabled).toBe(false);
  });

  it('AGV を消すのは、確かめる画面で選んだときだけ', async () => {
    const { container, onDeleteAgv } = setup();

    click(byText(agvRow(container, 'AG0002'), '消す'));
    await act(async () => {
      click(byText(container.querySelector('[role="alertdialog"]')!, 'AGV を消す'));
      await Promise.resolve();
    });

    expect(onDeleteAgv).toHaveBeenCalledWith('AG0002', 'r-agv');
  });

  it('登録が食い違っている AGV は、足りない側の項目を入れてそろえる', async () => {
    const { container, onAlignAgv } = setup();

    click(byText(agvRow(container, 'AG0004'), '登録をそろえる'));
    expect(dialog(container).querySelector('select[aria-label="AGV の種類"]')).toBeNull();
    change(dialog(container).querySelector<HTMLSelectElement>('select[aria-label="キャリアの種類"]')!, '[キャリアA]');
    await act(async () => {
      click(byText(dialog(container), 'AGV を保存する'));
      await Promise.resolve();
    });

    expect(onAlignAgv).toHaveBeenCalledWith('AG0004', { type: 'type-a', carrier: '[キャリアA]' }, 'r-agv');
  });

  it('種類を加える：ID と名前を入れ、充電の値は空なら既定値で埋める', async () => {
    const { container, onSaveType } = setup();

    click(byText(container, '種類を加える'));
    const d = dialog(container);
    change(d.querySelector<HTMLInputElement>('input[aria-label="種類の ID"]')!, 'type-c');
    change(d.querySelector<HTMLInputElement>('input[aria-label="種類の名前"]')!, '[種類C]');
    change(d.querySelector<HTMLInputElement>('input[aria-label="前進の速さ"]')!, '900');
    change(d.querySelector<HTMLInputElement>('input[aria-label="後退の速さ"]')!, '450');
    change(d.querySelector<HTMLInputElement>('input[aria-label="回転の速さ"]')!, '40');
    expect(d.querySelector<HTMLInputElement>('input[aria-label="充電に向かう残量"]')!.placeholder).toBe('既定値 20');
    click(d.querySelector('input[type="checkbox"]')!);
    await act(async () => {
      click(byText(d, '種類を保存する'));
      await Promise.resolve();
    });

    expect(onSaveType).toHaveBeenCalledWith(null, { id: 'type-c', name: '[種類C]', forward: 900, backward: 450, rotation: 40, chargeAt: 20, resumeAt: 80, special: true }, 'r-agvType');
  });

  it('種類を変える：ID は変えられず、名前と値を変えて保存する', async () => {
    const { container, onSaveType } = setup();

    click(byText(typeRow(container, '[種類B]'), '変える'));
    const d = dialog(container);
    expect(d.querySelector('input[aria-label="種類の ID"]')).toBeNull();
    expect(d.textContent).toContain('type-b');
    change(d.querySelector<HTMLInputElement>('input[aria-label="種類の名前"]')!, '[種類B2]');
    await act(async () => {
      click(byText(d, '種類を保存する'));
      await Promise.resolve();
    });

    expect(onSaveType).toHaveBeenCalledWith('type-b', { id: 'type-b', name: '[種類B2]', forward: 800, backward: 400, rotation: 30, chargeAt: 25, resumeAt: 85, special: true }, 'r-agvType');
  });

  it('サーバーが断ったら、理由を出す', async () => {
    const onDeleteType = vi.fn<FleetPageProps['onDeleteType']>().mockResolvedValue('その種類を使う AGV があるので、消せませんでした（何も変えていません）。表示を確かめてください。');
    const { container } = setup({ onDeleteType });

    click(byText(typeRow(container, '[種類B]'), '消す'));
    await act(async () => {
      click(byText(container.querySelector('[role="alertdialog"]')!, '種類を消す'));
      await Promise.resolve();
    });

    expect(container.querySelector('[aria-labelledby="type-title"] [role="alert"]')?.textContent).toBe('その種類を使う AGV があるので、消せませんでした（何も変えていません）。表示を確かめてください。');
  });

  it('自動で登録して種類が未定の AGV は、種類とキャリアの種類を入れる', async () => {
    const { container, onChangeAgv } = setup();
    expect(agvRow(container, 'AG0009').textContent).toContain('種類が未定（自動で登録）');

    click(byText(agvRow(container, 'AG0009'), '種類を入れる'));
    change(dialog(container).querySelector<HTMLSelectElement>('select[aria-label="AGV の種類"]')!, 'type-b');
    change(dialog(container).querySelector<HTMLSelectElement>('select[aria-label="キャリアの種類"]')!, '[キャリアA]');
    await act(async () => {
      click(byText(dialog(container), 'AGV を保存する'));
      await Promise.resolve();
    });

    expect(onChangeAgv).toHaveBeenCalledWith('AG0009', { type: 'type-b', carrier: '[キャリアA]' }, 'r-agv');
  });

  it('AGV の登録をサーバーが断ったら、AGV の欄に理由を出す', async () => {
    const onDeleteAgv = vi.fn<FleetPageProps['onDeleteAgv']>().mockResolvedValue('ものを積んだまま止まっているので、消せませんでした。');
    const { container } = setup({ onDeleteAgv });

    click(byText(agvRow(container, 'AG0002'), '消す'));
    await act(async () => {
      click(byText(container.querySelector('[role="alertdialog"]')!, 'AGV を消す'));
      await Promise.resolve();
    });

    expect(container.querySelector('[aria-labelledby="agv-title"] [role="alert"]')?.textContent).toBe('ものを積んだまま止まっているので、消せませんでした。');
  });

  it('サーバーとつながっていないときは、押せず理由を出す', () => {
    const { container } = setup({ offline: true });

    expect(byText(container, 'AGV を加える').disabled).toBe(true);
    expect(byText(agvRow(container, 'AG0002'), '変える').disabled).toBe(true);
    expect(container.textContent).toContain('サーバーとつながっていないので、AGV を加えたり変えたりできません。');
    expect(byText(container, '種類を加える').disabled).toBe(true);
    expect(container.textContent).toContain('サーバーとつながっていないので、種類を加えたり変えたりできません。');
  });

  it('使う AGV がある種類は消せず、理由を出す', async () => {
    const { container, onDeleteType } = setup();

    expect(byText(typeRow(container, '[種類A]'), '消す').disabled).toBe(true);
    expect(typeRow(container, '[種類A]').textContent).toContain('AG0001、AG0002、AG0004 が使っているので、消せません。');

    click(byText(typeRow(container, '[種類B]'), '消す'));
    await act(async () => {
      click(byText(container.querySelector('[role="alertdialog"]')!, '種類を消す'));
      await Promise.resolve();
    });
    expect(onDeleteType).toHaveBeenCalledWith('type-b', 'r-agvType');
  });

  it('登録の作業権限がなければ、どの操作も使えず、理由を出す', () => {
    const { container } = setup({ permissions: initialRoles.保守 });

    expect(byText(container, 'AGV を加える').disabled).toBe(true);
    expect(byText(container, '種類を加える').disabled).toBe(true);
    expect(container.textContent).toContain('操作権限が必要です');
  });
});
