import { describe, expect, it, vi } from 'vitest';
import { agvId } from './agv';
import { heading, panelId } from '../routing/model';
import { act } from 'react';
import { click, render } from '../../testing/render';
import { AgvCard, type AgvCardProps, type AgvDetail } from './AgvCard';
import { initialRoles } from '../auth/permissions';
import { ClockContext } from '../../shared/utils/clock';

const agv: AgvDetail = {
  id: agvId('AG0001'),
  label: '1',
  position: { kind: 'onMap', panel: panelId('P3'), heading: heading(90) },
  status: { activity: 'idle', charging: 'notCharging', carrierMoving: false },
  control: 'auto',
  operation: 'idle',
  transport: null,
  batteryPercent: 72,
};

function props(overrides: Partial<AgvCardProps> = {}): AgvCardProps {
  return {
    agv,
    onChargingPin: false,
    permissions: initialRoles.保守,
    onClose: () => {},
    onEmergencyStop: () => {},
    onChangeControl: () => {},
    onAlarmClear: () => {},
    onPositionReset: () => {},
    panels: [
      { id: panelId('SB'), label: 'SB（待機パネル）' },
      { id: panelId('P3'), label: 'P3' },
    ],
    offline: false,
    sending: false,
    notice: null,
    ...overrides,
  };
}

function byText(root: ParentNode, text: string): HTMLButtonElement {
  const found = [...root.querySelectorAll('button')].find((b) => b.textContent === text);
  if (!found) {
    throw new Error(`「${text}」のボタンがありません`);
  }
  return found;
}

const dialog = (c: HTMLElement) => c.querySelector<HTMLElement>('[role="alertdialog"]');

function choose(el: HTMLSelectElement, value: string) {
  act(() => {
    el.value = value;
    el.dispatchEvent(new Event('change', { bubbles: true }));
  });
}

describe('AgvCard', () => {
  it('見出しに AGV の名前を出し、閉じるボタンで閉じる', () => {
    const onClose = vi.fn();
    const { container } = render(<AgvCard {...props({ onClose })} />);

    expect(container.querySelector('h2')?.textContent).toBe('AG0001');
    click(container.querySelector('button[aria-label="閉じる"]')!);
    expect(onClose).toHaveBeenCalledTimes(1);
  });

  it('状態、コントロールステータス、位置、搬送、充電残量を出す', () => {
    const { container } = render(<AgvCard {...props({ agv: { ...agv, transport: { label: '#12 ST0001 から AA0001 へ', step: '搬送先へ移動' } } })} />);
    const text = container.textContent ?? '';

    expect(text).toContain('待機中');
    expect(text).toContain('オート');
    expect(text).toContain('P3');
    expect(text).toContain('90°（東）');
    expect(text).toContain('#12 ST0001 から AA0001 へ');
    expect(text).toContain('搬送先へ移動');
    expect(text).toContain('72%');
  });

  it('充電残量がまだ届いていなければ「不明」、搬送がなければ「なし」と出す', () => {
    const { container } = render(<AgvCard {...props({ agv: { ...agv, batteryPercent: null } })} />);

    expect(container.textContent).toContain('不明（届くまで搬送を割り当てません）');
    expect(container.textContent).toContain('なし');
  });

  it('搬送を隠した印があれば、搬送は「（閲覧の権限がありません）」と出し、搬送で決まるマニュアル・ロックの切り替えを押せず、わけを出す', () => {
    const { container } = render(<AgvCard {...props({ agv: { ...agv, transportHidden: true } })} />);
    const transport = [...container.querySelectorAll('dt')].find((dt) => dt.textContent === '搬送')?.nextElementSibling;

    expect(transport?.textContent).toBe('（閲覧の権限がありません）');
    expect(byText(container, 'マニュアル').disabled).toBe(true);
    expect(byText(container, 'ロック').disabled).toBe(true);
    expect(byText(container, '割り当て停止').disabled).toBe(false);
    expect(container.textContent).toContain('搬送の閲覧の権限がないので、割り当て済みの搬送があるかわかりません。');
  });

  it('走る途中で待っていれば、待っているわけを出す。待っていなければ欄を出さない', () => {
    const { container, rerender } = render(<AgvCard {...props({ agv: { ...agv, waiting: '順番待ち（AG0002 が P5 を通るのを待っています）' } })} />);
    expect(container.textContent).toContain('順番待ち（AG0002 が P5 を通るのを待っています）');

    rerender(<AgvCard {...props({ agv: { ...agv, waiting: null } })} />);
    expect(container.textContent).not.toContain('待ち');
  });

  it('通信が切れているおそれがあれば、そのことと割り当てないことを出す。なければ欄を出さない', () => {
    const { container, rerender } = render(<AgvCard {...props({ agv: { ...agv, contactMaybeLost: true } })} />);
    expect(container.textContent).toContain('通信が切れているおそれ（新しい搬送を割り当てません）');

    rerender(<AgvCard {...props({ agv: { ...agv, contactMaybeLost: false } })} />);
    expect(container.textContent).not.toContain('通信が切れているおそれ');
  });

  it('充電パネルで充電しているときは、状態を「充電中」と出す', () => {
    const { container } = render(
      <AgvCard {...props({ onChargingPin: true, agv: { ...agv, status: { ...agv.status, charging: 'charging' } } })} />,
    );

    expect(container.textContent).toContain('充電中');
  });

  it('緊急停止を押すと、その AGV に緊急停止を送る', () => {
    const onEmergencyStop = vi.fn();
    const { container } = render(<AgvCard {...props({ onEmergencyStop })} />);

    click(byText(container, '緊急停止'));

    expect(onEmergencyStop).toHaveBeenCalledWith('AG0001');
  });

  it('切り離し中は、どのコマンドも送らない', () => {
    const { container } = render(<AgvCard {...props({ agv: { ...agv, control: 'detached' } })} />);

    expect(byText(container, '緊急停止').disabled).toBe(true);
    expect(byText(container, 'アラームクリア').disabled).toBe(true);
    expect(byText(container, '位置リセット').disabled).toBe(true);
    expect(container.textContent).toContain('切り離し中の AGV には、コマンドを送りません。');
  });

  it('コントロールステータスを選ぶと知らせる。今のものは押された状態、選べないものは理由を出す', () => {
    const onChangeControl = vi.fn();
    const { container } = render(<AgvCard {...props({ onChangeControl, agv: { ...agv, operation: 'traveling' } })} />);

    expect(byText(container, 'オート').getAttribute('aria-pressed')).toBe('true');
    expect(byText(container, 'マニュアル').disabled).toBe(true);
    expect(container.textContent).toContain('走っているあいだは切り替えられません。');

    click(byText(container, '割り当て停止'));
    expect(onChangeControl).toHaveBeenCalledWith('AG0001', 'assignmentPaused', null); // オートと割り当て停止の間は、確かめずに送る
    expect(dialog(container)).toBeNull();
  });

  it('保守の操作になる切り替えは、確かめる画面を出してから送る', () => {
    const onChangeControl = vi.fn();
    const { container } = render(<AgvCard {...props({ onChangeControl })} />);

    click(byText(container, 'マニュアル'));
    expect(onChangeControl).not.toHaveBeenCalled();
    expect(dialog(container)?.textContent).toContain('AG0001 を「マニュアル」に切り替えますか');

    click(byText(dialog(container)!, 'マニュアルに切り替える'));
    expect(onChangeControl).toHaveBeenCalledWith('AG0001', 'manual', null);
    expect(dialog(container)).toBeNull();
  });

  it('切り離しから戻すときは、位置を選ぶ画面を出し、選んだ位置を付けて送る', () => {
    const onChangeControl = vi.fn();
    const { container } = render(<AgvCard {...props({ onChangeControl, agv: { ...agv, control: 'detached', position: { kind: 'unknown' }, operation: 'positionUnknown' } })} />);

    click(byText(container, 'オート'));
    const d = dialog(container)!;
    expect(d.textContent).toContain('AG0001 を「オート」に戻しますか');
    choose(d.querySelector<HTMLSelectElement>('select[aria-label="パネル"]')!, 'SB');
    expect(byText(d, 'オートに戻す').disabled).toBe(true); // 位置がわからないので、向きも選ぶまで戻せない
    choose(d.querySelector<HTMLSelectElement>('select[aria-label="向き"]')!, '90');
    click(byText(d, 'オートに戻す'));

    expect(onChangeControl).toHaveBeenCalledWith('AG0001', 'auto', { panel: 'SB', heading: 90 });
  });

  it('アラームクリアは確かめてから送り、位置リセットは位置を選んでから送る（今の位置を最初から選んでおく）', () => {
    const onAlarmClear = vi.fn();
    const onPositionReset = vi.fn();
    const { container } = render(<AgvCard {...props({ onAlarmClear, onPositionReset })} />);

    click(byText(container, 'アラームクリア'));
    expect(dialog(container)?.textContent).toContain('続きを走り出します');
    click(byText(dialog(container)!, 'アラームクリアする'));
    expect(onAlarmClear).toHaveBeenCalledWith('AG0001');

    click(byText(container, '位置リセット'));
    click(byText(dialog(container)!, '位置リセットする'));
    expect(onPositionReset).toHaveBeenCalledWith('AG0001', { panel: 'P3', heading: 90 });
  });

  it('確かめる画面を開いたあとに、その切り替えのパーミッションを失うか、切り替えられない様子になったら、確かめる画面を閉じる', () => {
    const onChangeControl = vi.fn();
    const { container, rerender } = render(<AgvCard {...props({ onChangeControl })} />);
    click(byText(container, 'マニュアル'));

    rerender(<AgvCard {...props({ onChangeControl, permissions: initialRoles.運用 })} />);
    expect(dialog(container)).toBeNull();

    rerender(<AgvCard {...props({ onChangeControl })} />);
    click(byText(container, 'ロック'));
    rerender(<AgvCard {...props({ onChangeControl, agv: { ...agv, operation: 'traveling' } })} />); // 走り出した
    expect(dialog(container)).toBeNull();
    expect(onChangeControl).not.toHaveBeenCalled();
  });

  it('アラームクリアを確かめているあいだにロックか切り離しになったら、確かめる画面を閉じる', () => {
    const onAlarmClear = vi.fn();
    const { container, rerender } = render(<AgvCard {...props({ onAlarmClear })} />);
    click(byText(container, 'アラームクリア'));

    rerender(<AgvCard {...props({ onAlarmClear, agv: { ...agv, control: 'locked' } })} />);

    expect(dialog(container)).toBeNull();
    expect(onAlarmClear).not.toHaveBeenCalled();
  });

  it('切り離しから戻す位置を選んでいるあいだに、ほかの画面で戻されたら、選ぶ画面を閉じる', () => {
    const detached = { ...agv, control: 'detached', position: { kind: 'unknown' }, operation: 'positionUnknown' } as const;
    const { container, rerender } = render(<AgvCard {...props({ agv: detached })} />);
    click(byText(container, 'オート'));

    rerender(<AgvCard {...props({ agv: { ...agv, control: 'auto' } })} />);

    expect(dialog(container)).toBeNull();
  });

  it('送っている途中は、緊急停止のほかの操作を押せない。緊急停止は押せる', () => {
    const { container } = render(<AgvCard {...props({ sending: true })} />);

    expect(byText(container, '緊急停止').disabled).toBe(false);
    expect(byText(container, '割り当て停止').disabled).toBe(true);
    expect(byText(container, 'アラームクリア').disabled).toBe(true);
    expect(byText(container, '位置リセット').disabled).toBe(true);
  });

  it('サーバーとつながっていないときは、緊急停止も含めて押せない', () => {
    const { container } = render(<AgvCard {...props({ offline: true })} />);

    expect(byText(container, '緊急停止').disabled).toBe(true);
    expect(byText(container, '割り当て停止').disabled).toBe(true);
    expect(byText(container, 'アラームクリア').disabled).toBe(true);
  });

  it('操作が受け付けられなかったときの知らせを、カードの中に出す', () => {
    const { container } = render(<AgvCard {...props({ notice: 'そのパネルは、ほかの AGV が予約しています。' })} />);

    expect(container.querySelector('[role="status"][data-agv-notice]')?.textContent).toBe('そのパネルは、ほかの AGV が予約しています。');
  });

  it('ロック中は、アラームクリアを送らない（位置リセットは送れる）', () => {
    const { container } = render(<AgvCard {...props({ agv: { ...agv, control: 'locked' } })} />);

    expect(byText(container, 'アラームクリア').disabled).toBe(true);
    expect(byText(container, '位置リセット').disabled).toBe(false);
  });

  it.each(['alarmClear', 'positionReset'] as const)('%s だけを許可した場合は対応する復旧操作だけを押せる', (permission) => {
    const { container, rerender } = render(<AgvCard {...props({ permissions: new Set([permission]) })} />);
    expect(byText(container, 'アラームクリア').disabled).toBe(permission !== 'alarmClear');
    expect(byText(container, '位置リセット').disabled).toBe(permission !== 'positionReset');
    click(byText(container, permission === 'alarmClear' ? 'アラームクリア' : '位置リセット'));
    expect(dialog(container)).not.toBeNull();
    rerender(<AgvCard {...props({ permissions: new Set() })} />);
    expect(dialog(container)).toBeNull();
  });

  it('運用のロールには、復旧のボタンを出さず、1行の注記にする', () => {
    const { container } = render(<AgvCard {...props({ permissions: initialRoles.運用 })} />);

    expect([...container.querySelectorAll('button')].some((b) => b.textContent === 'アラームクリア')).toBe(false);
    expect(container.textContent).toContain('アラームクリアと位置リセットには復旧の権限が必要です。');
  });

  it('保守のロールで、AGV がマニュアルのときだけ、マニュアル操作の欄を出す', () => {
    const manual = <div data-testid="manual">マニュアル操作の欄</div>;

    const auto = render(<AgvCard {...props({ manual })} />);
    expect(auto.container.querySelector('[data-testid="manual"]')).toBeNull();
    expect(auto.container.textContent).toContain('マニュアルに切り替えると、ここから行き先や1つずつの動作を送れます。');

    for (const permission of ['manualMove', 'manualStep', 'manualCarrier'] as const) {
      const manualAgv = render(<AgvCard {...props({ manual, permissions: new Set([permission]), agv: { ...agv, control: 'manual' } })} />);
      expect(manualAgv.container.querySelector('[data-testid="manual"]')).not.toBeNull();
    }

    const operator = render(<AgvCard {...props({ manual, permissions: initialRoles.運用, agv: { ...agv, control: 'manual' } })} />);
    expect(operator.container.querySelector('[data-testid="manual"]')).toBeNull();
  });

  describe('先回り（ワークのコネクテッド）', () => {
    const at = (minute: number) => new Date(2026, 11, 15, 10, minute);
    const renderAt = (detail: AgvDetail) =>
      render(
        <ClockContext.Provider value={() => at(27)}>
          <AgvCard {...props({ agv: detail })} />
        </ClockContext.Provider>,
      );

    it('見積もりで寄せている AGV は、どの装置のためかと、加工が終わる見込みを出す', () => {
      const { container } = renderAt({ ...agv, preposition: { deviceSerialNumber: 'AA0001', agv: 'AG0001', workId: 'W-0201', basis: { kind: 'forecast', expectedFinishAt: at(30) } } });

      const row = container.querySelector('[data-agv-preposition]')!;
      expect(row.textContent).toBe('装置 AA0001 の近くへ寄せていますW-0201 の加工が終わるのを待っています。あと 3 分（10:30 の見込み）');
    });

    it('加工が終わった知らせで寄せている AGV は、積む頼みを待っていることを出す（見込みは出さない）', () => {
      const { container } = renderAt({ ...agv, preposition: { deviceSerialNumber: 'AA0001', agv: 'AG0001', workId: 'W-0201', basis: { kind: 'finished', finishedAt: at(20) } } });

      const row = container.querySelector('[data-agv-preposition]')!;
      expect(row.textContent).toBe('装置 AA0001 の近くへ寄せていますW-0201 の加工は終わっています。上位システムからの、積む頼みを待っています。');
      expect(row.querySelector('[data-forecast]')).toBeNull();
    });

    it('先回りでなければ、その行を出さない', () => {
      const { container } = renderAt(agv);

      expect(container.querySelector('[data-agv-preposition]')).toBeNull();
      expect(container.textContent).not.toContain('先回り');
    });
  });

  it('閲覧のみのロールは、緊急停止を押せない', () => {
    const { container } = render(<AgvCard {...props({ permissions: initialRoles.閲覧のみ })} />);

    expect(byText(container, '緊急停止').disabled).toBe(true);
  });
});
