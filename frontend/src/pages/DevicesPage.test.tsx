import { act } from 'react';
import { describe, expect, it, vi } from 'vitest';
import { equipmentId } from '../features/tool/equipment';
import { panelId } from '../features/routing/model';
import { change, click, render } from '../testing/render';
import type { DeviceInside } from '../features/tool/devices';
import { DevicesPage, type DevicesPageProps } from './DevicesPage';
import { initialRoles } from '../features/auth/permissions';

const dev1: DeviceInside = {
  id: equipmentId('AA0001'),
  panel: panelId('D1'),
  processing: [{ id: 'T-0100', variety: '[品種A]', note: '中古品・取り込み中', tone: 'normal' }],
  stockers: [
    {
      name: 'ストッカー1',
      layout: 'slots',
      slots: [
        { number: 1, content: { kind: 'held', consumable: { id: 'T-0101', variety: '[品種A]', note: '新品', tone: 'normal' } } },
        { number: 2, content: { kind: 'empty' } },
        { number: 3, content: { kind: 'held', consumable: { id: null, variety: '不明な消耗品', note: 'ID が食い違った', tone: 'blocked' } } },
      ],
    },
  ],
  handover: [],
  places: [],
  setting: [
    { variety: '[品種A]', target: 2, have: 1, priority: 1, status: 'short' },
    { variety: '[品種D]', target: 0, have: 1, priority: null, status: 'notInSetting' },
  ],
};

const dev2: DeviceInside = {
  id: equipmentId('BB0001'),
  panel: panelId('D2'),
  processing: [],
  stockers: [
    {
      name: 'ストッカー（プレートの置き場所 2枚）',
      layout: 'plate',
      places: [
        { number: 1, plateType: 'PL', items: [{ id: 'T-0300', variety: '[品種C]', note: '新品', tone: 'normal' }], state: 'プレートがある（まだ使う）', tone: 'ok' },
        { number: 2, plateType: null, items: [], state: 'ステーション ST0002 に頼んでいる（作れると応答）', tone: 'quiet' },
      ],
    },
  ],
  handover: [],
  places: [{ number: 1, counts: [{ variety: '[品種C]', count: 2 }], priority: 1, state: 'プレートがある（まだ使う）', tone: 'ok' }, { number: 2, counts: [], priority: null, state: 'ステーション ST0002 に頼んでいる（作れると応答）', tone: 'quiet' }],
  setting: [],
};

function setup(overrides: Partial<DevicesPageProps> = {}) {
  const onSelect = vi.fn();
  const onSaveSetting = vi.fn<DevicesPageProps['onSaveSetting']>().mockResolvedValue(null);
  const onSavePlaces = vi.fn<DevicesPageProps['onSavePlaces']>().mockResolvedValue(null);
  const onResolvePlaceCheck = vi.fn<DevicesPageProps['onResolvePlaceCheck']>().mockResolvedValue(null);
  const view = render(
    <DevicesPage
      stockerRevision="r-stocker"
      devices={[dev2, dev1]}
      selected={null}
      varieties={['[品種A]', '[品種B]', '[品種C]', '[品種D]']}
      permissions={initialRoles.運用}
      offline={false}
      onSelect={onSelect}
      onSaveSetting={onSaveSetting}
      onSavePlaces={onSavePlaces}
      onResolvePlaceCheck={onResolvePlaceCheck}
      {...overrides}
    />,
  );
  return { ...view, onSelect, onSaveSetting, onSavePlaces, onResolvePlaceCheck };
}

/** 置き場所1が「確かめてください」の装置。 */
const dev3: DeviceInside = {
  ...dev2,
  id: equipmentId('CC0001'),
  stockers: [
    {
      name: 'ストッカー（プレートの置き場所 2枚）',
      layout: 'plate',
      places: [
        { number: 1, plateType: null, items: [], state: '確かめてください（届けるプレートが所在不明になりました）', tone: 'attention', needsCheck: true },
        { number: 2, plateType: null, items: [], state: '空き', tone: 'quiet' },
      ],
    },
  ],
  places: [
    { number: 1, counts: [{ variety: '[品種C]', count: 2 }], priority: null, state: '確かめてください（届けるプレートが所在不明になりました）', tone: 'attention', needsCheck: true },
    { number: 2, counts: [], priority: null, state: '空き', tone: 'quiet' },
  ],
};

describe('DevicesPage（置き場所の確かめてください）', () => {
  const checkButton = (c: HTMLElement) => c.querySelector<HTMLButtonElement>('button[aria-label="置き場所1 を確かめた"]');

  it('確かめてくださいの置き場所にだけ、確かめたボタンを出し、確かめる画面を出してから送る', async () => {
    const { container, onResolvePlaceCheck } = setup({ devices: [dev3], selected: 'CC0001', permissions: initialRoles.保守 });

    expect(container.querySelector('button[aria-label="置き場所2 を確かめた"]')).toBeNull();
    click(checkButton(container)!);
    const dialog = container.querySelector('[role="alertdialog"]')!;
    expect(dialog.textContent).toContain('置き場所1 を確かめましたか？');
    expect(onResolvePlaceCheck).not.toHaveBeenCalled();

    click(byText(container, '確かめたことにする'));
    await flush();

    expect(onResolvePlaceCheck).toHaveBeenCalledWith('CC0001', 1);
    expect(container.querySelector('[role="alertdialog"]')).toBeNull();
  });

  it('確かめる画面でやめたら送らない', () => {
    const { container, onResolvePlaceCheck } = setup({ devices: [dev3], selected: 'CC0001', permissions: initialRoles.保守 });

    click(checkButton(container)!);
    click(byText(container, 'やめる'));

    expect(onResolvePlaceCheck).not.toHaveBeenCalled();
    expect(container.querySelector('[role="alertdialog"]')).toBeNull();
  });

  it('要確認の消耗品の修正のパーミッションがなければ、押せずに理由を出す', () => {
    const { container } = setup({ devices: [dev3], selected: 'CC0001', permissions: initialRoles.閲覧のみ });

    expect(checkButton(container)!.disabled).toBe(true);
    expect(container.textContent).toContain('確かめたことにするには、要確認の消耗品の修正の操作権限が必要です。');
  });

  it('サーバーとつながっていなければ、押せずに理由を出す', () => {
    const { container } = setup({ devices: [dev3], selected: 'CC0001', permissions: initialRoles.保守, offline: true });

    expect(checkButton(container)!.disabled).toBe(true);
    expect(container.textContent).toContain('サーバーとつながっていないので、確かめたことにできません。');
  });

  it('サーバーが断ったら、理由を出す', async () => {
    const onResolvePlaceCheck = vi.fn<DevicesPageProps['onResolvePlaceCheck']>().mockResolvedValue('もう確かめてくださいではありません。');
    const { container } = setup({ devices: [dev3], selected: 'CC0001', permissions: initialRoles.保守, onResolvePlaceCheck });

    click(checkButton(container)!);
    click(byText(container, '確かめたことにする'));
    await flush();

    expect(container.querySelector('[role="alert"]')!.textContent).toBe('もう確かめてくださいではありません。');
  });
});

const byText = (c: HTMLElement, text: string) => [...c.querySelectorAll<HTMLButtonElement>('button')].find((b) => b.textContent === text)!;
const flush = () =>
  act(async () => {
    await Promise.resolve();
  });
const deviceSelect = (c: HTMLElement) => c.querySelector<HTMLSelectElement>('select[aria-label="装置"]')!;

describe('DevicesPage（装置とストッカー）', () => {
  it('装置を番号の順に選べ、選んだ装置を知らせる', () => {
    const { container, onSelect } = setup();

    expect([...deviceSelect(container).options].map((o) => o.text)).toEqual(['AA0001（受け渡しパネル D1）', 'BB0001（受け渡しパネル D2）']);
    expect(deviceSelect(container).value).toBe('AA0001');

    change(deviceSelect(container), 'BB0001');
    expect(onSelect).toHaveBeenCalledWith('BB0001');
  });

  it('加工部、スロット、受け渡し部の中身を出す', () => {
    const { container } = setup();
    const inside = container.querySelector('[aria-labelledby="inside-title"]')!;

    expect(inside.textContent).toContain('T-0100');
    expect(inside.textContent).toContain('スロット2');
    expect(inside.textContent).toContain('不明な消耗品');
    expect(inside.textContent).toContain('受け渡し部空き');
  });

  it('プレートの置き場所は、置き場所ごとにプレートの種類と載っているものと様子を並べる', () => {
    const { container } = setup({ selected: 'BB0001' });
    const places = [...container.querySelectorAll('[aria-label^="置き場所"]')].map((p) => p.textContent);

    expect(container.textContent).toContain('ストッカー（プレートの置き場所 2枚）');
    expect(places).toEqual(['置き場所1PL[品種C]T-0300新品プレートがある（まだ使う）', '置き場所2ステーション ST0002 に頼んでいる（作れると応答）']);
    expect(container.textContent).not.toContain('スロット1');
  });

  it('設定の様子を、品種ごとに出す', () => {
    const { container } = setup();
    const rows = [...container.querySelectorAll('[aria-labelledby="setting-title"] tbody tr')].map((r) => r.textContent);

    expect(rows).toEqual(['[品種A]21足りない（届ける）1', '[品種D]－1設定にない（回収する）－']);
  });

  it('設定を変えて保存する。0個の品種は外し、外すボタンでも外せる', async () => {
    const { container, onSaveSetting } = setup();

    click(byText(container, '設定を変える（段取り替え）'));
    change(container.querySelector<HTMLInputElement>('input[aria-label="[品種A] の設定の個数"]')!, '0');
    change(container.querySelector<HTMLSelectElement>('select[aria-label="加える品種"]')!, '[品種B]');
    click(byText(container, '加える'));
    change(container.querySelector<HTMLInputElement>('input[aria-label="[品種B] の設定の個数"]')!, '2');
    change(container.querySelector<HTMLSelectElement>('select[aria-label="加える品種"]')!, '[品種C]');
    click(byText(container, '加える'));
    click(container.querySelector('button[aria-label="[品種C] を設定から外す"]')!);
    click(byText(container, '設定を保存する'));
    await flush();

    expect(onSaveSetting).toHaveBeenCalledWith('AA0001', [{ variety: '[品種B]', target: 2, priority: null }], 'r-stocker');
    expect(container.querySelector('input[type="number"]')).toBeNull();
  });

  it('設定を変え始めたあとに新しい版が届いても、変え始めたときの版を添えて保存する', async () => {
    const { container, rerender, onSaveSetting, onSavePlaces, onSelect, onResolvePlaceCheck } = setup();
    const page = (stockerRevision: string) => (
      <DevicesPage
        stockerRevision={stockerRevision}
        devices={[dev2, dev1]}
        selected={null}
        varieties={['[品種A]', '[品種B]', '[品種C]', '[品種D]']}
        permissions={initialRoles.運用}
        offline={false}
        onSelect={onSelect}
        onSaveSetting={onSaveSetting}
        onSavePlaces={onSavePlaces}
        onResolvePlaceCheck={onResolvePlaceCheck}
      />
    );
    click(byText(container, '設定を変える（段取り替え）'));
    rerender(page('r-stocker-2'));
    click(byText(container, '設定を保存する'));
    await flush();
    expect(onSaveSetting).toHaveBeenLastCalledWith('AA0001', expect.anything(), 'r-stocker');

    // 変え直すときは、そのときの版
    click(byText(container, '設定を変える（段取り替え）'));
    click(byText(container, '設定を保存する'));
    await flush();
    expect(onSaveSetting).toHaveBeenLastCalledWith('AA0001', expect.anything(), 'r-stocker-2');
  });

  it('装置ごとの優先度を入れて保存する。空なら設定しない', async () => {
    const { container, onSaveSetting } = setup();

    click(byText(container, '設定を変える（段取り替え）'));
    const priority = container.querySelector<HTMLInputElement>('input[aria-label="[品種A] の優先度"]')!;
    expect(priority.value).toBe('1');
    change(priority, '3');
    click(byText(container, '設定を保存する'));
    await flush();

    expect(onSaveSetting).toHaveBeenCalledWith('AA0001', [{ variety: '[品種A]', target: 2, priority: 3 }], 'r-stocker');
  });

  it('優先度が 1 以上の整数でなければ、保存できず理由を出す', () => {
    const { container } = setup();

    click(byText(container, '設定を変える（段取り替え）'));
    change(container.querySelector<HTMLInputElement>('input[aria-label="[品種A] の優先度"]')!, '0');

    expect(container.textContent).toContain('[品種A] の優先度は、空か 1 以上の整数で入れてください。');
    expect(byText(container, '設定を保存する').disabled).toBe(true);
  });

  it('サーバーが断ったら、変えた内容のまま理由を出す', async () => {
    const onSaveSetting = vi.fn<DevicesPageProps['onSaveSetting']>().mockResolvedValue('個数の合計がスロットの数を超えているので、保存できませんでした（何も変えていません）。スロットの数までで入れてください。');
    const { container } = setup({ onSaveSetting });

    click(byText(container, '設定を変える（段取り替え）'));
    click(byText(container, '設定を保存する'));
    await flush();

    expect(container.querySelector('[role="alert"]')?.textContent).toBe('個数の合計がスロットの数を超えているので、保存できませんでした（何も変えていません）。スロットの数までで入れてください。');
    expect(container.querySelector<HTMLInputElement>('input[aria-label="[品種A] の設定の個数"]')?.value).toBe('2');
  });

  it('送って結果が返るまでは、もう一度保存できない', async () => {
    let answer: (notice: string | null) => void = () => {};
    const onSaveSetting = vi.fn<DevicesPageProps['onSaveSetting']>(() => new Promise((resolve) => (answer = resolve)));
    const { container } = setup({ onSaveSetting });

    click(byText(container, '設定を変える（段取り替え）'));
    click(byText(container, '設定を保存する'));
    expect(byText(container, '保存しています').disabled).toBe(true);

    await act(async () => answer(null));
    expect(container.querySelector('input[type="number"]')).toBeNull();
  });

  it('サーバーとつながっていないときは、設定を変えられず、理由を出す', () => {
    const { container } = setup({ offline: true });

    expect(byText(container, '設定を変える（段取り替え）').disabled).toBe(true);
    expect(container.textContent).toContain('サーバーとつながっていないので、設定を変えられません。');
  });

  it('スロットごとに、番号と中身（ある消耗品か空き）を出す', () => {
    const { container } = setup();
    const slots = [...container.querySelectorAll('[aria-labelledby="inside-title"] [data-slot]')].map((s) => s.textContent);

    expect(slots).toEqual(['スロット1[品種A]T-0101新品', 'スロット2空き', 'スロット3不明な消耗品ID が食い違った']);
  });

  it('合計がスロットの数を超えたら、保存できず理由を出す', () => {
    const { container } = setup();

    click(byText(container, '設定を変える（段取り替え）'));
    change(container.querySelector<HTMLInputElement>('input[aria-label="[品種A] の設定の個数"]')!, '4');

    expect(byText(container, '設定を保存する').disabled).toBe(true);
    expect(container.textContent).toContain('合計 4個が、スロットの数（3）を超えています。');
  });

  it('やめると、変えた内容を捨てる', () => {
    const { container, onSaveSetting } = setup();

    click(byText(container, '設定を変える（段取り替え）'));
    change(container.querySelector<HTMLInputElement>('input[aria-label="[品種A] の設定の個数"]')!, '1');
    click(byText(container, 'やめる'));

    expect(onSaveSetting).not.toHaveBeenCalled();
    click(byText(container, '設定を変える（段取り替え）'));
    expect(container.querySelector<HTMLInputElement>('input[aria-label="[品種A] の設定の個数"]')!.value).toBe('2');
  });

  it('パーミッションがなければ、設定を変えられず、理由を出す', () => {
    const { container } = setup({ permissions: initialRoles.閲覧のみ });

    expect(byText(container, '設定を変える（段取り替え）').disabled).toBe(true);
    expect(container.textContent).toContain('操作権限が必要です');
  });

  it('置き場所ごとの設定と様子を出す。スロットのない装置には、品種ごとの設定を出さない', () => {
    const { container } = setup({ selected: 'BB0001' });
    const rows = [...container.querySelectorAll('[aria-labelledby="place-setting-title"] tbody tr')].map((r) => r.textContent);

    expect(rows).toEqual(['置き場所1[品種C] 2個1プレートがある（まだ使う）', '置き場所2－－ステーション ST0002 に頼んでいる（作れると応答）']);
    expect(container.querySelector('[aria-labelledby="setting-title"]')).toBeNull();
  });

  it('置き場所ごとに品種と個数と優先度を変えて保存する。品種のない置き場所は送らない', async () => {
    const { container, onSavePlaces } = setup({ selected: 'BB0001' });

    click(byText(container, '置き場所の設定を変える（段取り替え）'));
    change(container.querySelector<HTMLInputElement>('input[aria-label="置き場所1 の [品種C] の個数"]')!, '3');
    change(container.querySelector<HTMLSelectElement>('select[aria-label="置き場所2 に加える品種"]')!, '[品種C]');
    click(container.querySelector('button[aria-label="置き場所2 に品種を加える"]')!);
    change(container.querySelector<HTMLInputElement>('input[aria-label="置き場所2 の [品種C] の個数"]')!, '1');
    change(container.querySelector<HTMLInputElement>('input[aria-label="置き場所2 の優先度"]')!, '2');
    click(byText(container, '置き場所の設定を保存する'));
    await flush();

    expect(onSavePlaces).toHaveBeenCalledWith('BB0001', [], [
      { place: 1, priority: 1, counts: [{ variety: '[品種C]', count: 3 }] },
      { place: 2, priority: 2, counts: [{ variety: '[品種C]', count: 1 }] },
    ], 'r-stocker');
  });

  it('置き場所から品種を外し、個数が 1 以上でなければ保存できず理由を出す', async () => {
    const onSavePlaces = vi.fn<DevicesPageProps['onSavePlaces']>().mockResolvedValue('1つの置き場所に、違う消耗品の種類の品種は設定できないので、保存できませんでした（何も変えていません）。品種を選び直してください。');
    const { container } = setup({ selected: 'BB0001', onSavePlaces });

    click(byText(container, '置き場所の設定を変える（段取り替え）'));
    change(container.querySelector<HTMLInputElement>('input[aria-label="置き場所1 の [品種C] の個数"]')!, '0');
    expect(container.textContent).toContain('置き場所1 の [品種C] の個数を、1 以上の整数で入れてください。');
    expect(byText(container, '置き場所の設定を保存する').disabled).toBe(true);

    click(container.querySelector('button[aria-label="置き場所1 から [品種C] を外す"]')!);
    click(byText(container, '置き場所の設定を保存する'));
    await flush();

    expect(onSavePlaces).toHaveBeenCalledWith('BB0001', [], [], 'r-stocker');
    expect(container.querySelector('[role="alert"]')?.textContent).toBe('1つの置き場所に、違う消耗品の種類の品種は設定できないので、保存できませんでした（何も変えていません）。品種を選び直してください。');
  });
});
