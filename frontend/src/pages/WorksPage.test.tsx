import { act } from 'react';
import { describe, expect, it, vi } from 'vitest';
import { change, click, render } from '../testing/render';
import { WorksPage, type WorksPageProps } from './WorksPage';
import { initialRoles } from '../features/auth/permissions';
import { workNotice, type WorkView } from '../features/work/api/worksSnapshot';

const entered = new Date('2026-12-08T09:00:00Z');
const awaiting: WorkView = { id: 'TMP-000001', temporary: true, location: { kind: 'loader', loader: 'LD0001' }, form: 'bare', entrySource: { kind: 'loader', serialNumber: 'LD0001' }, designation: null, enteredAt: entered, waitingSince: entered };
const designated: WorkView = {
  id: 'W-1',
  temporary: false,
  location: { kind: 'loader', loader: 'LD0001' },
  form: 'bare',
  entrySource: { kind: 'loader', serialNumber: 'LD0001' },
  designation: { recipe: 'R1', size: '12インチ', priority: null, completedSteps: 0, totalSteps: 2 },
  enteredAt: entered,
  waitingSince: entered,
};

function setup(overrides: Partial<WorksPageProps> = {}) {
  const onOperate = vi.fn(() => Promise.resolve<string | null>(null));
  const view = render(
    <WorksPage works={[awaiting, designated]} recipes={['R1', 'R2']} sizes={['12インチ', '8インチ']} loaders={['LD0001']} devices={['FR0001', 'DC0001']} designationSource="screen" permissions={initialRoles.運用} offline={false} onOperate={onOperate} {...overrides} />,
  );
  return { ...view, onOperate };
}

const byText = (root: Element, text: string) => [...root.querySelectorAll<HTMLButtonElement>('button')].find((b) => b.textContent === text)!;
const row = (c: HTMLElement, first: string) => [...c.querySelectorAll('tbody tr')].find((r) => r.querySelector('td')?.textContent?.startsWith(first))!;
const dialog = (c: HTMLElement) => c.querySelector('[role="dialog"]')!;
const input = (root: Element, label: string) => root.querySelector<HTMLInputElement>(`input[aria-label="${label}"]`)!;
const select = (root: Element, label: string) => root.querySelector<HTMLSelectElement>(`select[aria-label="${label}"]`)!;

async function clickAndWait(button: Element) {
  await act(async () => {
    click(button);
    await Promise.resolve();
  });
}

describe('WorksPage（ワーク）', () => {
  it('ワークを並べ、指定を待っているワークと仮の ID と進み具合と順位なしを出す', () => {
    const { container } = setup();
    expect(row(container, 'TMP-000001').textContent).toContain('仮の ID');
    expect(row(container, 'TMP-000001').textContent).toContain('指定を待っている');
    expect(row(container, 'W-1').textContent).toContain('工程 1 / 全 2');
    expect(row(container, 'W-1').textContent).toContain('順位なし');
    expect(row(container, 'W-1').textContent).toContain('ローダー LD0001');
    expect([...container.querySelectorAll('th')].map((h) => h.textContent)).toContain('入庫のもと');
  });

  it('指定を待っているワークに、レシピとサイズを選び優先度を入れて指定する（レシピとサイズは必ず選ぶ）', async () => {
    const { container, onOperate } = setup();
    click(byText(row(container, 'TMP-000001'), '指定する'));
    const d = dialog(container);
    expect(d.textContent).toContain('レシピを選んでください。');
    change(select(d, 'レシピ'), 'R1');
    change(select(d, 'サイズ'), '8インチ');
    change(input(d, '優先度（空なら順位なし）'), '0');
    expect(d.textContent).toContain('優先度は、1 以上の整数で入れてください（空なら順位なし）。');
    change(input(d, '優先度（空なら順位なし）'), '3');
    await clickAndWait(byText(d, '指定する'));

    expect(onOperate).toHaveBeenCalledWith({ kind: 'designate', work: 'TMP-000001', recipe: 'R1', size: '8インチ', priority: 3 });
  });

  it('優先度を変え、仮の ID を直し、取り除いたにできる', async () => {
    const { container, onOperate } = setup();
    click(byText(row(container, 'W-1'), '優先度を変える'));
    change(input(dialog(container), '優先度（空なら順位なし）'), '1');
    await clickAndWait(byText(dialog(container), '優先度を保存する'));
    expect(onOperate).toHaveBeenCalledWith({ kind: 'priority', work: 'W-1', priority: 1 });

    expect(byText(row(container, 'W-1'), 'ID を直す')).toBeUndefined();
    click(byText(row(container, 'TMP-000001'), 'ID を直す'));
    change(input(dialog(container), '本当の ID'), 'W-1');
    expect(dialog(container).textContent).toContain('W-1 のワークが、もうあります。');
    change(input(dialog(container), '本当の ID'), 'W-2');
    await clickAndWait(byText(dialog(container), 'ID を保存する'));
    expect(onOperate).toHaveBeenCalledWith({ kind: 'rename', work: 'TMP-000001', id: 'W-2' });

    click(byText(row(container, 'W-1'), '取り除いた'));
    await clickAndWait(byText(container.querySelector('[role="alertdialog"]')!, '取り除いたにする'));
    expect(onOperate).toHaveBeenCalledWith({ kind: 'remove', work: 'W-1' });
  });

  it('取り除いたにするのを確かめているあいだに、つながりが切れたら押せなくし、ワークがなくなったら閉じて知らせる', () => {
    const { container, rerender, onOperate } = setup();
    click(byText(row(container, 'W-1'), '取り除いた'));
    const page = (o: Partial<WorksPageProps>) => (
      <WorksPage works={[awaiting, designated]} recipes={[]} sizes={[]} loaders={[]} devices={[]} designationSource="screen" permissions={initialRoles.運用} offline={false} onOperate={onOperate} {...o} />
    );

    rerender(page({ offline: true }));
    const confirm = container.querySelector('[role="alertdialog"]')!;
    expect(byText(confirm, '取り除いたにする').disabled).toBe(true);
    expect(confirm.textContent).toContain('サーバーとつながっていない');

    rerender(page({ works: [awaiting] }));
    expect(container.querySelector('[role="alertdialog"]')).toBeNull();
    expect(container.querySelector('[role="alert"]')?.textContent).toBe('W-1 は、もう一覧にありません（ほかの画面で変えられたかもしれません）。取り除いたにしませんでした。');
    expect(onOperate).not.toHaveBeenCalled();
  });

  it.each([
    ['指定する', 'TMP-000001', '指定しませんでした。'],
    ['優先度を変える', 'W-1', '優先度を変えませんでした。'],
    ['ID を直す', 'TMP-000001', 'ID を直しませんでした。'],
    ['所在を直す', 'W-L', '所在を直しませんでした。'],
  ])('「%s」の入力の画面を開いたあとに、ワークがなくなったら、送らずに閉じて知らせる', (open, id, result) => {
    const lost: WorkView = { ...designated, id: 'W-L', location: { kind: 'unknown', reason: 'idMismatch' } };
    const works = [awaiting, designated, lost];
    const { container, rerender, onOperate } = setup({ works });
    click(byText(row(container, id), open));
    expect(container.querySelector('[role="dialog"]')).not.toBeNull();

    rerender(
      <WorksPage works={works.filter((w) => w.id !== id)} recipes={['R1', 'R2']} sizes={['12インチ', '8インチ']} loaders={['LD0001']} devices={['FR0001', 'DC0001']} designationSource="screen" permissions={initialRoles.運用} offline={false} onOperate={onOperate} />,
    );

    expect(container.querySelector('[role="dialog"]')).toBeNull();
    expect(container.querySelector('[role="alert"]')?.textContent).toBe(`${id} は、もう一覧にありません（ほかの画面で変えられたかもしれません）。${result}`);
    expect(onOperate).not.toHaveBeenCalled();
  });

  it('入力の画面を開いたあとにワークの様子が変わっても、入力は残し、送るときは今の様子から引き直す', async () => {
    const lost: WorkView = { ...designated, id: 'W-L', location: { kind: 'unknown', reason: 'idMismatch' } };
    const { container, rerender, onOperate } = setup({ works: [lost] });
    click(byText(row(container, 'W-L'), '所在を直す'));
    change(select(dialog(container), '所在の種類'), 'ローダーの上');
    change(select(dialog(container), 'ローダー'), 'LD0001');

    // 開いたあとに、ほかの画面でレシピの工程の数が変わった
    const changed: WorkView = { ...lost, designation: { ...lost.designation!, totalSteps: 3 } };
    rerender(
      <WorksPage works={[changed]} recipes={['R1', 'R2']} sizes={['12インチ', '8インチ']} loaders={['LD0001']} devices={['FR0001', 'DC0001']} designationSource="screen" permissions={initialRoles.運用} offline={false} onOperate={onOperate} />,
    );
    const d = dialog(container);
    expect(select(d, '所在の種類').value).toBe('ローダーの上');
    change(input(d, '終わった工程の数（全 3）'), '3');
    await clickAndWait(byText(d, '所在を保存する'));

    expect(onOperate).toHaveBeenCalledWith({ kind: 'location', work: 'W-L', place: { kind: 'loader', loader: 'LD0001' }, completedSteps: 3 });
  });

  it('ワークがないときは、空の表を出さず、そのことを出す', () => {
    const { container } = setup({ works: [] });
    expect(container.querySelector('table')).toBeNull();
    expect(container.textContent).toContain('ワークはありません。ローダーに入庫すると、ここに出ます。');
  });

  it('パーミッションがなくて押せない操作は、その理由を出す', () => {
    const viewer = setup({ permissions: initialRoles.閲覧のみ });
    expect(viewer.container.textContent).toContain('ワークの操作には、操作権限が必要です（指定、優先度の変更、手直し、加工のリクエストの出し直し）。');

    const operator = setup();
    expect(operator.container.textContent).not.toContain('操作権限が必要です');
  });

  it('閲覧だけのロールは操作できない', () => {
    const { container } = setup({ permissions: initialRoles.閲覧のみ });
    expect(byText(row(container, 'TMP-000001'), '指定する').disabled).toBe(true);
  });

  it('断られたらわけを出す', async () => {
    const onOperate = vi.fn(() => Promise.resolve<string | null>('そのワークは、もう指定してあります。'));
    const { container } = setup({ onOperate });
    click(byText(row(container, 'W-1'), '優先度を変える'));
    await clickAndWait(byText(dialog(container), '優先度を保存する'));
    expect(container.querySelector('[role="alert"]')?.textContent).toBe('そのワークは、もう指定してあります。');
  });
});

describe('WorksPage（上位システムが指定する現場）', () => {
  it('指定するを出さず、上位システムが指定すると書く', () => {
    const { container } = setup({ designationSource: 'upstream' });
    expect(byText(row(container, 'TMP-000001'), '指定する')).toBeUndefined();
    expect(container.textContent).toContain('上位システムが行います');
  });
});

describe('WorksPage（異常のワークの手直し）', () => {
  const lost: WorkView = { ...designated, id: 'W-L', location: { kind: 'unknown', reason: 'idMismatch' } };
  const needsCheck: WorkView = { ...designated, id: 'W-N', location: { kind: 'device', device: 'FR0001', phase: 'needsCheck' } };

  it('異常のワークだけに所在を直すを出し、所在と終わった工程の数を送る', async () => {
    const { container, onOperate } = setup({ works: [designated, lost] });
    expect(byText(row(container, 'W-1'), '所在を直す')).toBeUndefined();

    click(byText(row(container, 'W-L'), '所在を直す'));
    const d = dialog(container);
    expect(d.textContent).toContain('所在の種類を選んでください。');
    change(select(d, '所在の種類'), '装置の上で加工が終わった');
    change(select(d, '装置'), 'FR0001');
    change(input(d, '終わった工程の数（全 2）'), '3');
    expect(d.textContent).toContain('0 から 2 までの整数');
    change(input(d, '終わった工程の数（全 2）'), '1');
    await clickAndWait(byText(d, '所在を保存する'));

    expect(onOperate).toHaveBeenCalledWith({ kind: 'location', work: 'W-L', place: { kind: 'device', device: 'FR0001', phase: 'finished' }, completedSteps: 1 });
  });

  it('装置の上で要確認のワークに、加工のリクエストを出し直す（パーミッションがなければ押せない）', async () => {
    const { container, onOperate } = setup({ works: [needsCheck] });
    await clickAndWait(byText(row(container, 'W-N'), '加工のリクエストを出し直す'));
    expect(onOperate).toHaveBeenCalledWith({ kind: 'retryProcessing', work: 'W-N' });

    const viewer = setup({ works: [needsCheck], permissions: initialRoles.閲覧のみ });
    expect(byText(row(viewer.container, 'W-N'), '加工のリクエストを出し直す').disabled).toBe(true);
  });

  it('加工のリクエストの出し直しが通ったら、装置が受けたことを出す', () => {
    expect(workNotice('accepted', 'retryProcessing')).toBe('装置が、加工のリクエストを受けました。加工が始まるのを待ちます。');
    expect(workNotice('accepted', 'designate')).toBeNull();
  });
});
