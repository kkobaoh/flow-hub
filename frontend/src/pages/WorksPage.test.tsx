import { act } from 'react';
import { describe, expect, it, vi } from 'vitest';
import { change, click, render } from '../testing/render';
import { WorksPage, type WorksPageProps } from './WorksPage';
import { initialRoles } from '../features/auth/permissions';
import { workNotice, type WorkView } from '../features/work/api/worksSnapshot';
import { EMPTY_WORK_WATCH, type WorkWatch } from '../features/work/api/workWatch';
import { ClockContext } from '../shared/utils/clock';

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
    <WorksPage works={[awaiting, designated]} recipes={['R1', 'R2']} sizes={['12インチ', '8インチ']} loaders={['LD0001']} devices={['FR0001', 'DC0001']} screenDesignation="onScreen" workHostLinked={false} hostRole={false} permissions={initialRoles.運用} offline={false} onOperate={onOperate} {...overrides} />,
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

  it('上位が入庫の前に指定したものを、受けた順に並べて出す。なければ、欄ごと出さない', () => {
    expect(setup().container.textContent).not.toContain('入庫を待っている指定');

    const { container } = setup({
      pendingDesignations: [
        { work: 'W-9', recipe: 'R1', size: '12インチ', priority: 2, receivedAt: new Date(2026, 11, 23, 9, 5) },
        { work: 'W-8', recipe: 'R2', size: '8インチ', priority: null, receivedAt: new Date(2026, 11, 23, 9, 10) },
      ],
    });
    const rows = [...container.querySelectorAll('[aria-labelledby="pending-designations-title"] tbody tr')].map((r) => [...r.querySelectorAll('td')].map((c) => c.textContent));
    expect(rows).toEqual([
      ['W-9', 'R1', '12インチ', '2', '12/23 09:05'],
      ['W-8', 'R2', '8インチ', '順位なし', '12/23 09:10'],
    ]);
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
      <WorksPage works={[awaiting, designated]} recipes={[]} sizes={[]} loaders={[]} devices={[]} screenDesignation="onScreen" workHostLinked={false} hostRole={false} permissions={initialRoles.運用} offline={false} onOperate={onOperate} {...o} />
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
      <WorksPage works={works.filter((w) => w.id !== id)} recipes={['R1', 'R2']} sizes={['12インチ', '8インチ']} loaders={['LD0001']} devices={['FR0001', 'DC0001']} screenDesignation="onScreen" workHostLinked={false} hostRole={false} permissions={initialRoles.運用} offline={false} onOperate={onOperate} />,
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
      <WorksPage works={[changed]} recipes={['R1', 'R2']} sizes={['12インチ', '8インチ']} loaders={['LD0001']} devices={['FR0001', 'DC0001']} screenDesignation="onScreen" workHostLinked={false} hostRole={false} permissions={initialRoles.運用} offline={false} onOperate={onOperate} />,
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
    const { container } = setup({ screenDesignation: 'byHost' });
    expect(byText(row(container, 'TMP-000001'), '指定する')).toBeUndefined();
    expect(container.textContent).toContain('上位システムが行います');
    expect(container.querySelector('[data-standing-in]')).toBeNull();
  });

  it('上位とつないでいても、上位が指定するあいだは、指定するを出さない', () => {
    const { container } = setup({ screenDesignation: 'byHost', workHostLinked: true });
    expect(byText(row(container, 'TMP-000001'), '指定する')).toBeUndefined();
    expect(container.textContent).toContain('この現場では、入庫したワークへの指定は上位システムが行います。');
  });
});

describe('WorksPage（上位システムが指定する現場で、上位の代わりに画面で指定できる）', () => {
  const standingIn = (c: HTMLElement) => c.querySelector('[data-standing-in]');

  it('上位との通信が切れているあいだは、指定するを出し、つながったときに報告すると添える', async () => {
    const { container, onOperate } = setup({ screenDesignation: 'standingIn', workHostLinked: true });

    expect(standingIn(container)?.textContent).toBe('上位システムとの通信が切れているので、画面で指定できます。指定したことは、つながったときに上位システムへ報告します。');
    expect(container.textContent).not.toContain('上位システムが行います');
    click(byText(row(container, 'TMP-000001'), '指定する'));
    change(select(dialog(container), 'レシピ'), 'R1');
    change(select(dialog(container), 'サイズ'), '8インチ');
    await clickAndWait(byText(dialog(container), '指定する'));

    expect(onOperate).toHaveBeenCalledWith({ kind: 'designate', work: 'TMP-000001', recipe: 'R1', size: '8インチ', priority: null });
  });

  it('上位とつないでいない設定なら、指定するを出し、そのわけを添える', () => {
    const { container } = setup({ screenDesignation: 'standingIn', workHostLinked: false });

    expect(standingIn(container)?.textContent).toBe('入庫の指定をするもとが「上位システム」ですが、上位システムとつないでいないので、画面で指定できます。');
    expect(byText(row(container, 'TMP-000001'), '指定する').disabled).toBe(false);
  });

  it('画面で指定する現場では、わけを添えない（今までと同じ見た目）', () => {
    const { container } = setup();
    expect(standingIn(container)).toBeNull();
  });

  it('つながり直して上位が指定するようになったら、指定するを引っ込め、開いていた指定の画面も閉じる', () => {
    const { container, rerender, onOperate } = setup({ screenDesignation: 'standingIn', workHostLinked: true });
    click(byText(row(container, 'TMP-000001'), '指定する'));
    expect(container.querySelector('[role="dialog"]')).not.toBeNull();

    rerender(
      <WorksPage works={[awaiting, designated]} recipes={['R1', 'R2']} sizes={['12インチ', '8インチ']} loaders={['LD0001']} devices={['FR0001', 'DC0001']} screenDesignation="byHost" workHostLinked hostRole={false} permissions={initialRoles.運用} offline={false} onOperate={onOperate} />,
    );

    expect(container.querySelector('[role="dialog"]')).toBeNull();
    expect(byText(row(container, 'TMP-000001'), '指定する')).toBeUndefined();
    expect(standingIn(container)).toBeNull();
  });

  it('サーバーが断ったら（つながり直した直後など）、そのわけを出す', async () => {
    const onOperate = vi.fn(() => Promise.resolve(workNotice('hostRole', 'designate')));
    const { container } = setup({ screenDesignation: 'standingIn', workHostLinked: true, onOperate });
    click(byText(row(container, 'TMP-000001'), '指定する'));
    change(select(dialog(container), 'レシピ'), 'R1');
    change(select(dialog(container), 'サイズ'), '8インチ');
    await clickAndWait(byText(dialog(container), '指定する'));

    expect(container.querySelector('[role="alert"]')?.textContent).toBe('この現場では、入庫したワークへの指定は上位システムが行います。画面からは指定できません（何も変えていません）。表示を確かめてください。');
  });
});

describe('WorksPage（ワークの搬送が上位と連携している。スタンダード・コネクテッド）', () => {
  // 上位と連携しているときのワークは、中身（レシピ、加工の段階）を持たない。装置の上は、場所だけが届く（要確認は届く）
  const onDevice: WorkView = { ...awaiting, id: 'W-D', temporary: false, location: { kind: 'device', device: 'FR0001', phase: 'notTracked' }, entrySource: { kind: 'device', serialNumber: 'FR0001' } };
  const needsCheck: WorkView = { ...onDevice, id: 'W-N', location: { kind: 'device', device: 'FR0001', phase: 'needsCheck' } };
  const lost: WorkView = { ...onDevice, id: 'W-L', location: { kind: 'unknown', reason: 'transferInterrupted' } };
  const linked = (overrides: Partial<WorksPageProps> = {}) => setup({ hostRole: true, works: [awaiting, onDevice, needsCheck, lost], recipes: [], sizes: [], ...overrides });
  const labels = (r: Element) => [...r.querySelectorAll('button')].map((b) => b.textContent);

  it('レシピ・進み具合・サイズ・優先度の列を出さず、運ぶ先は上位システムが決めると書く', () => {
    const { container } = linked();

    expect([...container.querySelectorAll('th')].map((h) => h.textContent)).toEqual(['ID', '所在', '形', '入庫のもと', '入庫した時刻', '待ち始めた時刻', '']);
    expect(container.textContent).not.toContain('指定を待っている');
    expect(container.textContent).toContain('この現場では、ワークを運ぶ先は上位システムが決めます。レシピの指定、優先度の変更、加工のリクエストの出し直しは、この画面ではできません。');
    expect(row(container, 'W-D').textContent).toContain('装置 FR0001（上位の知らせ）');
  });

  describe('装置の上のワークの所在（場所だけ）', () => {
    const place = (c: HTMLElement, id: string) => row(c, id).querySelectorAll('td')[1]?.textContent;
    const device = (finished: readonly string[]) => ({
      serialNumber: 'FR0001',
      acceptSignals: 'heard' as const,
      finishSignals: 'heard' as const,
      accepting: false,
      processing: ['W-D'],
      finished,
      expectedFinishAt: null,
      pickupWaits: { todayCount: 0, todayAverageSeconds: null, latest: null },
    });

    it('場所だけを出す（「（加工中）」を付けない）。要確認は、今までどおり出す', () => {
      const { container } = linked();

      expect(place(container, 'W-D')).toBe('装置 FR0001');
      expect(place(container, 'W-N')).toBe('装置 FR0001（要確認）');
    });

    it('コネクテッドで、装置が「加工が終わった」と知らせたワークは「（加工が終わった）」と出す。加工中と知らせているだけなら、場所だけ', () => {
      const finished = linked({ watch: { devices: [device(['W-D'])], loaders: [], waiting: [], prepositions: [] } });
      expect(place(finished.container, 'W-D')).toBe('装置 FR0001（加工が終わった）');

      const processing = linked({ watch: { devices: [device([])], loaders: [], waiting: [], prepositions: [] } });
      expect(place(processing.container, 'W-D')).toBe('装置 FR0001');
    });
  });

  it('上位の役割の操作（指定する、優先度を変える、加工のリクエストを出し直す）を出さず、現場の操作（ID を直す、所在を直す、取り除いた）は残す', () => {
    const { container } = linked({ works: [awaiting, designated, onDevice, needsCheck, lost] });

    expect(labels(row(container, 'TMP-000001'))).toEqual(['ID を直す', '取り除いた']);
    expect(labels(row(container, 'W-1'))).toEqual(['取り除いた']); // レシピのあるワーク（モードを変えて残ったもの）にも、優先度を変えるを出さない
    expect(labels(row(container, 'W-D'))).toEqual(['取り除いた']);
    expect(labels(row(container, 'W-N'))).toEqual(['所在を直す', '取り除いた']);
    expect(labels(row(container, 'W-L'))).toEqual(['所在を直す', '取り除いた']);
  });

  it('所在の手直しは、所在（ローダーか装置と、シリアルナンバー）だけを選んで送る（工程の進み具合は出さない）', async () => {
    const { container, onOperate } = linked();
    click(byText(row(container, 'W-L'), '所在を直す'));
    const d = dialog(container);

    expect(d.textContent).not.toContain('工程');
    expect(d.textContent).not.toContain('レシピ');
    expect([...select(d, '所在の種類').options].map((o) => o.textContent)).toEqual(['選ぶ', 'ローダーの上', '装置の上']);
    expect(d.textContent).toContain('所在の種類を選んでください。');
    change(select(d, '所在の種類'), '装置の上');
    expect(d.textContent).toContain('装置を選んでください。');
    change(select(d, '装置'), 'DC0001');
    await clickAndWait(byText(d, '所在を保存する'));

    expect(onOperate).toHaveBeenCalledWith({ kind: 'place', work: 'W-L', place: { kind: 'device', serialNumber: 'DC0001' } });
  });

  it('ローダーの上にも直せる。所在の種類を選び直したら、選んだ相手は消す', async () => {
    const { container, onOperate } = linked();
    click(byText(row(container, 'W-N'), '所在を直す'));
    const d = dialog(container);
    change(select(d, '所在の種類'), '装置の上');
    change(select(d, '装置'), 'FR0001');
    change(select(d, '所在の種類'), 'ローダーの上');
    expect(d.textContent).toContain('ローダーを選んでください。');
    change(select(d, 'ローダー'), 'LD0001');
    await clickAndWait(byText(d, '所在を保存する'));

    expect(onOperate).toHaveBeenCalledWith({ kind: 'place', work: 'W-N', place: { kind: 'loader', serialNumber: 'LD0001' } });
  });

  it('パーミッションがなくて押せない操作は、残した現場の操作（手直し）だけを出す', () => {
    const { container } = linked({ permissions: initialRoles.閲覧のみ });

    expect(container.textContent).toContain('ワークの操作には、操作権限が必要です（手直し）。');
    expect(byText(row(container, 'W-L'), '所在を直す').disabled).toBe(true);
  });

  it('ワークがないときは、上位システムの頼みで出ると書く', () => {
    const { container } = linked({ works: [] });

    expect(container.querySelector('table')).toBeNull();
    expect(container.textContent).toContain('ワークはありません。上位システムから搬送の頼みが届くと、ここに出ます。');
  });

  it('サーバーが「上位に任せている」と断ったら、そのことを出す（古い画面や競合のため）', () => {
    expect(workNotice('hostRole')).toBe('この現場では、その操作は上位システムが行います。画面からはできません（何も変えていません）。表示を確かめてください。');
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

  describe('装置の様子（ワークのコネクテッドの見える化）', () => {
    const watch: WorkWatch = {
      ...EMPTY_WORK_WATCH,
      devices: [
        {
          serialNumber: 'FR0001',
          acceptSignals: 'heard',
          finishSignals: 'heard',
          accepting: false,
          processing: ['W-1'],
          finished: [],
          expectedFinishAt: new Date(2026, 11, 15, 10, 30),
          pickupWaits: { todayCount: 3, todayAverageSeconds: 90, latest: { seconds: 45, at: new Date(2026, 11, 15, 9, 50) } },
        },
        { serialNumber: 'DC0001', acceptSignals: 'neverHeard', finishSignals: 'neverHeard', accepting: false, processing: [], finished: [], expectedFinishAt: null, pickupWaits: { todayCount: 0, todayAverageSeconds: null, latest: null } },
      ],
      loaders: [{ serialNumber: 'LD0001', signals: 'heard', accepting: true, entered: ['W-7'] }],
      prepositions: [{ deviceSerialNumber: 'FR0001', agv: 'AG0002', workId: 'W-1', basis: { kind: 'forecast', expectedFinishAt: new Date(2026, 11, 15, 10, 30) } }],
    };
    const card = (c: HTMLElement, device: string) => c.querySelector(`[data-device-watch="${device}"]`);

    it('装置ごとに、様子、加工が終わる見込み（あと何分）、先回りの AGV、待ち時間の実績を、一覧の上に出す', () => {
      const view = render(
        <ClockContext.Provider value={() => new Date(2026, 11, 15, 10, 27)}>
          <WorksPage works={[designated]} recipes={[]} sizes={[]} loaders={['LD0001']} devices={['FR0001', 'DC0001']} screenDesignation="onScreen" workHostLinked={false} hostRole permissions={initialRoles.運用} offline={false} onOperate={vi.fn()} watch={watch} />
        </ClockContext.Provider>,
      );

      const fr1 = card(view.container, 'FR0001')!;
      expect(fr1.textContent).toContain('加工中');
      expect(fr1.textContent).toContain('あと 3 分（10:30 の見込み）');
      expect(fr1.textContent).toContain('AG0002 を近くへ寄せています');
      expect(fr1.textContent).toContain('今日 3 回（平均 1 分 30 秒）');
      expect(fr1.textContent).toContain('直近 45 秒（12/15 09:50）');
      expect(card(view.container, 'DC0001')?.textContent).toContain('知らせをまだ受けていない');
      // ローダーの様子も、同じ欄に出す（入庫して運ばれるのを待っているワークと、出庫を受け入れできるか）
      const ld1 = view.container.querySelector('[data-loader-watch="LD0001"]')!;
      expect(ld1.textContent).toContain('出庫を受け入れできる');
      expect(ld1.textContent).toContain('W-7');
      // ワークの一覧より前に置く
      const section = view.container.querySelector('[aria-labelledby="device-watch-title"]')!;
      expect(section.compareDocumentPosition(view.container.querySelector('table')!) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    });

    it('見える化がなければ（コネクテッドでない、まだ届いていない、権限がない）、何も足さない', () => {
      const { container } = setup({ hostRole: true });

      expect(container.querySelector('[data-device-watch]')).toBeNull();
      expect(container.textContent).not.toContain('装置の様子');
    });
  });
});
