import { act } from 'react';
import { describe, expect, it, vi } from 'vitest';
import { change, click, render } from '../testing/render';
import { ContainersPage, type ContainersPageProps } from './ContainersPage';
import { initialRoles } from '../features/auth/permissions';
import type { ContainerData } from '../features/tool/api/containers';

const atStation: ContainerData = { id: 'P-1', kind: 'BLADE', place: { kind: 'station', serialNumber: 'ST0001' } };
const inAgv: ContainerData = { id: 'P-2', kind: 'BLADE', place: { kind: 'agv', transportId: 7 } };
const lost: ContainerData = { id: 'P-3', kind: 'BOARD', place: { kind: 'lost', lostReason: 'idMismatch' } };

function setup(overrides: Partial<ContainersPageProps> = {}) {
  const onOperate = vi.fn(() => Promise.resolve<string | null>(null));
  const view = render(
    <ContainersPage containers={[atStation, inAgv, lost]} stations={['ST0001']} devices={['AA0001', 'BB0001']} permissions={initialRoles.運用} offline={false} onOperate={onOperate} {...overrides} />,
  );
  return { ...view, onOperate };
}

const byText = (root: Element, text: string) => [...root.querySelectorAll<HTMLButtonElement>('button')].find((b) => b.textContent === text);
const row = (c: HTMLElement, first: string) => [...c.querySelectorAll('tbody tr')].find((r) => r.querySelector('td')?.textContent?.startsWith(first))!;
const dialog = (c: HTMLElement) => c.querySelector('[role="dialog"]')!;
const select = (root: Element, label: string) => root.querySelector<HTMLSelectElement>(`select[aria-label="${label}"]`)!;

async function clickAndWait(button: Element) {
  await act(async () => {
    click(button);
    await Promise.resolve();
  });
}

describe('ContainersPage（入れ物の一覧。消耗品のスタンダード）', () => {
  it('入れ物の ID、種類、所在を並べ、上位システムが受け持つことを出す', () => {
    const { container } = setup();

    expect([...container.querySelectorAll('th')].map((h) => h.textContent)).toEqual(['ID', '種類', '所在', '']);
    expect(row(container, 'P-1').textContent).toContain('ステーション ST0001');
    expect(row(container, 'P-2').textContent).toContain('AGV の中（搬送 #7）');
    expect(row(container, 'P-3').textContent).toContain('所在不明（受け渡しで、約束と違う入れ物の ID が届きました）');
    expect(container.textContent).toContain('この現場では、消耗品の搬送は上位システムが頼みます。このシステムは、入れ物（プレート）の ID と種類と所在だけを持ちます。');
  });

  it('所在を直すのは、所在不明か AGV の中の入れ物だけ。ステーションか装置を選んで直す', async () => {
    const { container, onOperate } = setup();
    expect(byText(row(container, 'P-1'), '所在を直す')).toBeUndefined();
    expect(byText(row(container, 'P-2'), '所在を直す')).toBeDefined();

    click(byText(row(container, 'P-3'), '所在を直す')!);
    const d = dialog(container);
    expect([...select(d, '所在の種類').options].map((o) => o.textContent)).toEqual(['選ぶ', 'ステーション', '装置']);
    expect(d.textContent).toContain('所在の種類を選んでください。');
    change(select(d, '所在の種類'), '装置');
    expect(d.textContent).toContain('装置を選んでください。');
    change(select(d, '装置'), 'BB0001');
    await clickAndWait(byText(d, '所在を保存する')!);

    expect(onOperate).toHaveBeenCalledWith({ kind: 'place', container: 'P-3', place: { kind: 'device', serialNumber: 'BB0001' } });
  });

  it('取り除いたにするときは確かめ、断られたら理由を出す', async () => {
    const onOperate = vi.fn(() => Promise.resolve<string | null>('その入れ物は、もう記録にありません（何も変えていません）。表示を確かめてください。'));
    const { container } = setup({ onOperate });

    click(byText(row(container, 'P-1'), '取り除いた')!);
    await clickAndWait(byText(container.querySelector('[role="alertdialog"]')!, '取り除いたにする')!);

    expect(onOperate).toHaveBeenCalledWith({ kind: 'remove', container: 'P-1' });
    expect(container.querySelector('[role="alert"]')?.textContent).toBe('その入れ物は、もう記録にありません（何も変えていません）。表示を確かめてください。');
  });

  it('修正の権限がなければ、押せず、わけを出す', () => {
    const { container } = setup({ permissions: initialRoles.閲覧のみ });

    expect(byText(row(container, 'P-3'), '所在を直す')!.disabled).toBe(true);
    expect(container.textContent).toContain('入れ物の手直しには、操作権限が必要です。');
  });

  it('つながっていなければ、押せず、わけを出す', () => {
    const { container } = setup({ offline: true });

    expect(byText(row(container, 'P-1'), '取り除いた')!.disabled).toBe(true);
    expect(container.textContent).toContain('サーバーとつながっていないので、入れ物を操作できません。');
  });

  it('入れ物がなければ、上位の頼みで知ると出す', () => {
    const { container } = setup({ containers: [] });

    expect(container.textContent).toContain('入れ物はありません。上位システムから搬送の頼みが届くと、ここに出ます。');
  });
});
