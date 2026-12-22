import { act } from 'react';
import { describe, expect, it, vi } from 'vitest';
import { change, click, render } from '../testing/render';
import type { ConsumableRecord } from '../features/tool/consumables';
import { ConsumablesPage, type ConsumablesPageProps } from './ConsumablesPage';
import type { HistoryEntry, HistoryPage } from '../features/tool/api/consumableHistory';
import { demoDevices } from '../app/demo/demo';
import { initialRoles } from '../features/auth/permissions';

const base: ConsumableRecord = {
  id: 'T-0101',
  variety: '[品種A]',
  processKind: '[加工の種類A]',
  condition: '新品',
  location: { kind: 'slot', device: 'AA0001', stocker: 1, slot: 1 },
  needsCheck: false,
  reservation: null,
  nomination: null,
  shipping: false,
};

const records: ConsumableRecord[] = [
  base,
  { ...base, id: 'T-0110', location: { kind: 'station', station: 'ST0001' } },
  { ...base, id: 'T-0111', location: { kind: 'station', station: 'ST0001' }, nomination: { device: 'BB0001', assigned: false } },
];

function setup(overrides: Partial<ConsumablesPageProps> = {}) {
  const handlers = {
    onOpen: vi.fn(),
    onNominate: vi.fn<ConsumablesPageProps['onNominate']>().mockResolvedValue(null),
    onCancelNomination: vi.fn<ConsumablesPageProps['onCancelNomination']>().mockResolvedValue(null),
    onRegister: vi.fn<ConsumablesPageProps['onRegister']>().mockResolvedValue(null),
    onEdit: vi.fn<ConsumablesPageProps['onEdit']>().mockResolvedValue(null),
    onDelete: vi.fn<ConsumablesPageProps['onDelete']>().mockResolvedValue(null),
    onLoadHistory: vi.fn<ConsumablesPageProps['onLoadHistory']>().mockResolvedValue({ entries: [], hasMore: false }),
    onLoadDiscarded: vi.fn<ConsumablesPageProps['onLoadDiscarded']>().mockResolvedValue('notFound'),
  };
  const view = render(
    <ConsumablesPage
      records={records}
      selected={null}
      stations={['ST0001']}
      devices={demoDevices}
      varieties={['[品種A]', '[品種B]']}
      permissions={initialRoles.保守}
      offline={false}
      historyStorage={null}
      {...handlers}
      {...overrides}
    />,
  );
  return { ...view, ...handlers };
}

const byText = (root: Element, text: string) => [...root.querySelectorAll<HTMLButtonElement>('button')].find((b) => b.textContent === text)!;
const search = (c: HTMLElement, q: string) => {
  change(c.querySelector<HTMLInputElement>('input[type="search"]')!, q);
  click(byText(c, '探す'));
};

describe('ConsumablesPage（消耗品の検索と手入力）', () => {
  it.each(['stockCreate', 'stockUpdate', 'stockDelete'] as const)('手入力の %s だけを許可できる', (permission) => {
    const { container } = setup({ selected: base.id, permissions: new Set([permission]) });
    expect(byText(container, '手入力で登録する').disabled).toBe(permission !== 'stockCreate');
    expect(byText(container, '記録を直す').disabled).toBe(permission !== 'stockUpdate');
    expect(byText(container, '記録を消す').disabled).toBe(permission !== 'stockDelete');
  });

  it('記録を消す確かめる画面を開いたあとに、つながりが切れるか消せない様子になったら、押せなくし、理由を出す', () => {
    const { container, rerender, ...handlers } = setup({ selected: base.id });
    click(byText(container, '記録を消す'));
    const dialog = () => container.querySelector('[role="alertdialog"]')!;
    const page = (o: Partial<ConsumablesPageProps>) => (
      <ConsumablesPage records={records} selected={base.id} stations={['ST0001']} devices={demoDevices} varieties={['[品種A]']} permissions={initialRoles.保守} offline={false} historyStorage={null} {...handlers} {...o} />
    );

    rerender(page({ offline: true }));
    expect(byText(dialog(), '記録を消す').disabled).toBe(true);
    expect(dialog().textContent).toContain('サーバーとつながっていないので、在庫の手入力はできません。');

    rerender(page({ records: [{ ...base, location: { kind: 'agv', agv: 'AG0001' } }, ...records.slice(1)] }));
    expect(byText(dialog(), '記録を消す').disabled).toBe(true);
    expect(dialog().textContent).toContain('AGV に積んでいる');

    rerender(page({}));
    expect(byText(dialog(), '記録を消す').disabled).toBe(false);
  });

  it('記録を消す確かめる画面を開いたあとに、記録がなくなったら、閉じて知らせる', () => {
    const { container, rerender, ...handlers } = setup({ selected: base.id });
    click(byText(container, '記録を消す'));

    rerender(
      <ConsumablesPage records={records.slice(1)} selected={base.id} stations={['ST0001']} devices={demoDevices} varieties={['[品種A]']} permissions={initialRoles.保守} offline={false} historyStorage={null} {...handlers} />,
    );

    expect(container.querySelector('[role="alertdialog"]')).toBeNull();
    expect(container.querySelector('[data-manual-notice]')?.textContent).toBe('T-0101 は、もう記録にありません（ほかの人が消したか、出庫したかもしれません）。消しませんでした。');
    expect(handlers.onDelete).not.toHaveBeenCalled();
  });

  it('記録を直す入力の画面を開いたあとに、記録がなくなったら、送らずに閉じて知らせる', () => {
    const { container, rerender, ...handlers } = setup({ selected: base.id });
    click(byText(container, '記録を直す'));
    expect(container.querySelector('[role="dialog"]')).not.toBeNull();

    rerender(
      <ConsumablesPage records={records.slice(1)} selected={base.id} stations={['ST0001']} devices={demoDevices} varieties={['[品種A]']} permissions={initialRoles.保守} offline={false} historyStorage={null} {...handlers} />,
    );

    expect(container.querySelector('[role="dialog"]')).toBeNull();
    expect(container.querySelector('[data-manual-notice]')?.textContent).toBe('T-0101 は、もう記録にありません（ほかの人が消したか、出庫したかもしれません）。直しませんでした。');
    expect(handlers.onEdit).not.toHaveBeenCalled();
  });

  it('記録を直す入力の画面は、入れた値を残し、所在の候補は今の記録から引き直す', async () => {
    const { container, rerender, ...handlers } = setup({ selected: base.id });
    click(byText(container, '記録を直す'));
    const dialog = () => container.querySelector('[role="dialog"]')!;
    change(dialog().querySelector<HTMLSelectElement>('select[aria-label="品種"]')!, '[品種B]');

    // 開いたあとに、ほかの画面でストッカー2 の 1 へ動かされた（空いていないので、今の所在として候補に入る）
    const movedTo = { kind: 'slot', device: 'AA0001', stocker: 2, slot: 1 } as const;
    rerender(
      <ConsumablesPage records={[{ ...base, location: movedTo }, ...records.slice(1)]} selected={base.id} stations={['ST0001']} devices={demoDevices} varieties={['[品種A]', '[品種B]']} permissions={initialRoles.保守} offline={false} historyStorage={null} {...handlers} />,
    );
    const place = dialog().querySelector<HTMLSelectElement>('select[aria-label="所在"]')!;
    expect(dialog().querySelector<HTMLSelectElement>('select[aria-label="品種"]')!.value).toBe('[品種B]');
    expect([...place.options].map((o) => o.value)).toContain(JSON.stringify(movedTo));
    change(place, JSON.stringify({ kind: 'station', station: 'ST0001' }));
    await act(async () => {
      click(byText(dialog(), '記録を保存する'));
      await Promise.resolve();
    });

    expect(handlers.onEdit).toHaveBeenCalledWith({ id: 'T-0101', variety: '[品種B]', condition: '新品', location: { kind: 'station', station: 'ST0001' } });
  });

  it('ID がぴったり合うものがあれば、すぐに開く', () => {
    const { container, onOpen } = setup();

    search(container, 't-0110');

    expect(onOpen).toHaveBeenCalledWith('T-0110');
  });

  it('一部だけ合うときは、候補を ID の順に並べ、選んで開く', () => {
    const { container, onOpen } = setup();

    search(container, '011');
    const candidates = [...container.querySelectorAll('[aria-label="見つかった消耗品"] button')].map((b) => b.textContent);
    expect(candidates.map((t) => t?.slice(0, 6))).toEqual(['T-0110', 'T-0111']);

    click(container.querySelector('[aria-label="見つかった消耗品"] button')!);
    expect(onOpen).toHaveBeenCalledWith('T-0110');
  });

  it('合うものがなければ、そのことを出す', () => {
    const { container } = setup();

    search(container, 'Z');

    expect(container.textContent).toContain('「Z」に合う消耗品はありません。');
  });

  it('開いた消耗品の所在、予約、指名を出し、これまでの動きを読み始める', () => {
    const { container } = setup({ selected: 'T-0101' });
    const item = container.querySelector('[aria-labelledby="item-title"]')!;

    expect(item.textContent).toContain('AA0001 のストッカー1・スロット1');
    expect(item.textContent).toContain('[加工の種類A]');
    expect(container.querySelector('[aria-labelledby="history-title"]')?.textContent).toContain('これまでの動きを読んでいます。');
  });

  it('予約は、入っている搬送の番号と目的を出す。番号がわからなければ目的だけ', () => {
    const reserved = (transport: number | null): ConsumableRecord => ({ ...base, reservation: { transport, assigned: false, purpose: 'AA0001 へ届ける' } });

    expect(setup({ records: [reserved(3)], selected: 'T-0101' }).container.textContent).toContain('搬送 #3（AA0001 へ届ける）');
    expect(setup({ records: [reserved(null)], selected: 'T-0101' }).container.textContent).toContain('予約AA0001 へ届ける');
  });

  it('ステーションにある新品は、装置を選んで指名できる', async () => {
    const { container, onNominate } = setup({ selected: 'T-0110' });
    const nominate = byText(container, '指名する');

    expect(nominate.disabled).toBe(true);
    change(container.querySelector<HTMLSelectElement>('select[aria-label="届ける装置"]')!, 'BB0001');
    await act(async () => {
      click(byText(container, '指名する'));
      await Promise.resolve();
    });

    expect(onNominate).toHaveBeenCalledWith('T-0110', 'BB0001');
  });

  it('指名をサーバーが断ったら、理由を出す', async () => {
    const onNominate = vi.fn<ConsumablesPageProps['onNominate']>().mockResolvedValue('指名できませんでした。');
    const { container } = setup({ selected: 'T-0110', onNominate });

    change(container.querySelector<HTMLSelectElement>('select[aria-label="届ける装置"]')!, 'BB0001');
    await act(async () => {
      click(byText(container, '指名する'));
      await Promise.resolve();
    });

    expect(container.querySelector('[aria-labelledby="item-title"] [role="alert"]')?.textContent).toBe('指名できませんでした。');
  });

  it('サーバーとつながっていないときは、指名も取り消しもできず、理由を出す', () => {
    const { container } = setup({ selected: 'T-0110', offline: true });

    expect(container.querySelector<HTMLSelectElement>('select[aria-label="届ける装置"]')!.disabled).toBe(true);
    expect(container.textContent).toContain('サーバーとつながっていないので、指名も取り消しもできません。');
  });

  it('サーバーとつながっていないときは、登録も直すも消すも押せず、理由を出す', () => {
    const { container } = setup({ selected: 'T-0110', offline: true });

    expect(byText(container, '手入力で登録する').disabled).toBe(true);
    expect(byText(container, '記録を直す').disabled).toBe(true);
    expect(byText(container, '記録を消す').disabled).toBe(true);
    expect(container.textContent).toContain('サーバーとつながっていないので、在庫の手入力はできません。');
  });

  it('在庫の手入力をサーバーが断ったら、理由を出す', async () => {
    const onDelete = vi.fn<ConsumablesPageProps['onDelete']>().mockResolvedValue('記録にないので、消せませんでした。');
    const { container } = setup({ selected: 'T-0110', onDelete });

    click(byText(container, '記録を消す'));
    await act(async () => {
      click(byText(container.querySelector('[role="alertdialog"]')!, '記録を消す'));
      await Promise.resolve();
    });

    expect(container.querySelector('[data-manual-notice]')?.textContent).toBe('記録にないので、消せませんでした。');
  });

  it('装置にあるものは指名できず、理由を出す', () => {
    const { container } = setup({ selected: 'T-0101' });

    expect(byText(container, '指名する').disabled).toBe(true);
    expect(container.textContent).toContain('指名できるのは、ステーションにある');
  });

  it('指名してあれば、取り消せる', async () => {
    const { container, onCancelNomination } = setup({ selected: 'T-0111' });

    expect(container.textContent).toContain('BB0001 へ届けるものに指名');
    await act(async () => {
      click(byText(container, '指名を取り消す'));
      await Promise.resolve();
    });

    expect(onCancelNomination).toHaveBeenCalledWith('T-0111');
  });

  it('記録を直す：いまの記録を入れておき、変えたものを保存する', () => {
    const { container, onEdit } = setup({ selected: 'T-0110' });

    click(byText(container, '記録を直す'));
    const dialog = container.querySelector('[role="dialog"]')!;
    const save = byText(dialog, '記録を保存する');
    expect(dialog.querySelector<HTMLSelectElement>('select[aria-label="品種"]')!.value).toBe('[品種A]');
    expect(save.disabled).toBe(true);

    click(dialog.querySelector<HTMLInputElement>('input[value="中古品"]')!);
    click(save);

    expect(onEdit).toHaveBeenCalledWith({ id: 'T-0110', variety: '[品種A]', condition: '中古品', location: { kind: 'station', station: 'ST0001' } });
  });

  it('記録を消すのは、確かめる画面で選んだときだけ', () => {
    const { container, onDelete } = setup({ selected: 'T-0110' });

    click(byText(container, '記録を消す'));
    click(byText(container.querySelector('[role="alertdialog"]')!, '記録を消す'));

    expect(onDelete).toHaveBeenCalledWith('T-0110');
  });

  it('手入力で登録する：すべて入れるまで保存できない', () => {
    const { container, onRegister } = setup();

    click(byText(container, '手入力で登録する'));
    const dialog = container.querySelector('[role="dialog"]')!;
    const save = byText(dialog, '記録を保存する');
    expect(save.disabled).toBe(true);

    change(dialog.querySelector<HTMLInputElement>('input[aria-label="ID"]')!, 'T-0500');
    change(dialog.querySelector<HTMLSelectElement>('select[aria-label="品種"]')!, '[品種B]');
    click(dialog.querySelector<HTMLInputElement>('input[value="新品"]')!);
    const where = dialog.querySelector<HTMLSelectElement>('select[aria-label="所在"]')!;
    change(where, [...where.options].find((o) => o.text === 'BB0001 のストッカー1・スロット4')?.value ?? '');
    expect(save.disabled).toBe(true);
    change(where, [...where.options].find((o) => o.text === 'ST0001')!.value);
    click(save);

    expect(onRegister).toHaveBeenCalledWith({ id: 'T-0500', variety: '[品種B]', condition: '新品', location: { kind: 'station', station: 'ST0001' } });
  });

  it('保守より下のロールでは、手入力を使えず、理由を出す', () => {
    const { container } = setup({ selected: 'T-0110', permissions: initialRoles.運用 });

    expect(byText(container, '手入力で登録する').disabled).toBe(true);
    expect(byText(container, '記録を直す').disabled).toBe(true);
    expect(container.textContent).toContain('操作権限が必要です');
  });

  // ---- これまでの動き ----

  const at = (hour: number) => new Date(2026, 10, 18, hour, 5);
  const page = (hasMore: boolean, ...entries: HistoryEntry[]): HistoryPage => ({ entries, hasMore });
  const moved: HistoryEntry = { at: at(10), category: 'location', change: { kind: 'moved', from: { kind: 'agv', transport: 12 }, to: { kind: 'handover', device: 'AA0001' } } };
  const planned: HistoryEntry = { at: at(9), category: 'plannedSlot', change: { kind: 'slotPlanned', device: 'AA0001', stocker: 1, slot: 1 } };
  const designated: HistoryEntry = { at: at(8), category: 'designation', change: { kind: 'designated', operator: 'alice', device: 'AA0001' } };
  const flush = () => act(async () => { await Promise.resolve(); await Promise.resolve(); });
  const rows = (c: HTMLElement) => [...c.querySelectorAll('ol[aria-label="これまでの動き（新しい順）"] li')].map((li) => li.textContent);
  const checkbox = (c: HTMLElement, label: string) =>
    [...c.querySelectorAll('label')].find((l) => l.textContent === label)!.querySelector<HTMLInputElement>('input')!;

  it('開いた消耗品のこれまでの動きを新しい順に出し、入れ先のスロットと要確認は最初は出さない', async () => {
    const onLoadHistory = vi.fn<ConsumablesPageProps['onLoadHistory']>().mockResolvedValue(page(false, moved, planned, designated));
    const { container } = setup({ selected: base.id, onLoadHistory });
    await flush();

    expect(onLoadHistory).toHaveBeenCalledWith(base.id, 0);
    expect(rows(container)).toEqual(['2026/11/18 10:05所在AGV（搬送 #12） から AA0001 の受け渡し部 へ', '2026/11/18 08:05指名AA0001 に指名した（alice）']);
    expect(checkbox(container, '入れ先のスロット').checked).toBe(false);
    expect(checkbox(container, '要確認').checked).toBe(false);
  });

  it('出す種類を切り替えると、すぐに出し分け、このブラウザーで覚える', async () => {
    const storage = new Map<string, string>();
    const historyStorage = { getItem: (k: string) => storage.get(k) ?? null, setItem: (k: string, v: string) => void storage.set(k, v) } as unknown as Storage;
    const onLoadHistory = vi.fn<ConsumablesPageProps['onLoadHistory']>().mockResolvedValue(page(false, moved, planned, designated));
    const { container } = setup({ selected: base.id, onLoadHistory, historyStorage });
    await flush();

    click(checkbox(container, '入れ先のスロット'));
    click(checkbox(container, '所在'));

    expect(rows(container)).toEqual(['2026/11/18 09:05入れ先のスロット入れ先を AA0001 のストッカー1 のスロット1 に決めた', '2026/11/18 08:05指名AA0001 に指名した（alice）']);
    expect(JSON.parse(storage.get('flowhub.consumableHistory.categories')!)).toEqual(['manualEntry', 'condition', 'designation', 'plannedSlot', 'shipment']);
  });

  it('「もっと見る」で、読んだ件数を読み飛ばして古いほうを足す', async () => {
    const onLoadHistory = vi.fn<ConsumablesPageProps['onLoadHistory']>().mockResolvedValueOnce(page(true, moved, planned)).mockResolvedValueOnce(page(false, designated));
    const { container } = setup({ selected: base.id, onLoadHistory });
    await flush();

    click(byText(container, 'もっと見る'));
    await flush();

    expect(onLoadHistory).toHaveBeenLastCalledWith(base.id, 2);
    expect(rows(container)).toHaveLength(2); // 入れ先のスロットは出さない
    expect(rows(container)[1]).toContain('指名した');
    expect(byText(container, 'もっと見る')).toBeUndefined();
  });

  it('記録がなければそう出し、読めなければ読めなかったと出す', async () => {
    const empty = setup({ selected: base.id });
    await flush();
    expect(empty.container.textContent).toContain('まだ記録がありません。');

    const failed = setup({ selected: base.id, onLoadHistory: vi.fn<ConsumablesPageProps['onLoadHistory']>().mockResolvedValue('failed') });
    await flush();
    expect(failed.container.querySelector('[role="alert"]')?.textContent).toContain('これまでの動きを読めませんでした');
  });
});

describe('廃棄した消耗品', () => {
  const discarded = { id: 'T-0999', variety: '[品種A]', condition: 'used' as const, station: 'ST0001', at: new Date(2026, 11, 22, 9, 5) };
  const found = () => vi.fn<ConsumablesPageProps['onLoadDiscarded']>().mockResolvedValue(discarded);
  const settle = () =>
    act(async () => {
      await Promise.resolve();
    });

  it('ID を全部入れて探すと、廃棄した日時とステーションと、これまでの動きを出す', async () => {
    const onLoadDiscarded = found();
    const { container, onLoadHistory, onOpen } = setup({ onLoadDiscarded });
    search(container, ' T-0999 ');
    await settle();

    expect(onLoadDiscarded).toHaveBeenCalledWith('T-0999');
    const record = container.querySelector('[aria-labelledby="discarded-title"]')!;
    expect(record.textContent).toContain('T-0999[品種A]・中古品廃棄した');
    expect(record.textContent).toContain('2026/12/22 09:05 に、ステーション ST0001 が廃棄品として排出しました。');
    expect(onLoadHistory).toHaveBeenCalledWith('T-0999', 0);
    expect(container.textContent).not.toContain('合う消耗品はありません');
    expect(onOpen).not.toHaveBeenCalled();
  });

  it('URL で開いた ID が今の記録になければ、廃棄した記録を探す', async () => {
    const { container } = setup({ selected: 'T-0999', onLoadDiscarded: found() });
    expect(container.textContent).toContain('T-0999 は、記録にありません。');
    await settle();
    expect(container.querySelector('[aria-labelledby="discarded-title"]')).not.toBeNull();
  });

  it('今の記録にある ID では探さず、読めなければそのことを出す', async () => {
    const onLoadDiscarded = vi.fn<ConsumablesPageProps['onLoadDiscarded']>().mockResolvedValue('failed');
    const { container } = setup({ selected: null, onLoadDiscarded });
    search(container, 'T-0101');
    expect(onLoadDiscarded).not.toHaveBeenCalled();
    search(container, 'Z');
    await settle();
    expect(container.textContent).toContain('「Z」に合う消耗品はありません。');
    expect(container.querySelector('[role="alert"]')?.textContent).toContain('廃棄した記録があるかを、読めませんでした。');
  });
});
