import { needsPermission } from '../../shared/utils/sendBlocked';
import type { Permissions } from '../auth/permissions';
import type { ManualActivity } from './manual';

/** コントロールステータス（docs/domain/traffic.md「コントロールステータス」）。 */
export const CONTROL_STATUSES = ['auto', 'assignmentPaused', 'manual', 'locked', 'detached'] as const;
export type ControlStatus = (typeof CONTROL_STATUSES)[number];

/** AGV の動きの状態。positionUnknown は、位置がわからない（位置リセットの前など。サーバーの「未登録」）。 */
export type AgvOperation = 'idle' | 'traveling' | 'emergencyStopped' | 'fault' | 'awaitingPositionReset' | 'positionUnknown';

export const controlStatusLabel: Record<ControlStatus, string> = {
  auto: 'オート',
  assignmentPaused: '割り当て停止',
  manual: 'マニュアル',
  locked: 'ロック',
  detached: '切り離し',
};

const ORDER: readonly ControlStatus[] = ['auto', 'assignmentPaused', 'manual', 'locked', 'detached'];
/** 保守の操作になるステータス（ここへ切り替えるのも、ここから切り替えるのも）。 */
const ADVANCED: ReadonlySet<ControlStatus> = new Set(['manual', 'locked', 'detached']);

export interface ControlInput {
  readonly current: ControlStatus;
  readonly operation: AgvOperation;
  /** 割り当て済みの搬送があるか。搬送の閲覧の権限がなくて隠されていれば、わからない（'unknown'）。 */
  readonly hasAssignedTransport: boolean | 'unknown';
  /** マニュアルで、今走らせているもの（なければ 'none'）。走っている途中は、オートと割り当て停止へ切り替えない。 */
  readonly manualActivity: ManualActivity;
  readonly permissions: Permissions;
}

export interface ControlOption {
  readonly status: ControlStatus;
  readonly label: string;
  /** 今のステータスか。 */
  readonly current: boolean;
  /** 切り替えられるか。今のステータスは false。 */
  readonly allowed: boolean;
  /** 切り替えられない理由（ユーザーに見せる文）。 */
  readonly reason: string | null;
  /** 切り離しから戻すので、位置（パネルと角度）の指定が要るか。 */
  readonly needsPosition: boolean;
}

/** 保守の操作になる切り替えか（マニュアル・ロック・切り離しへ、またはそこから）。確かめる画面を出し、保守以上のロールに限る。 */
export function isMaintenanceChange(current: ControlStatus, target: ControlStatus): boolean {
  return ADVANCED.has(target) || ADVANCED.has(current);
}

function denialReason(target: ControlStatus, input: ControlInput): string | null {
  const advanced = isMaintenanceChange(input.current, target);
  if (advanced ? !input.permissions.has('controlAdvanced') : !input.permissions.has('controlBasic')) {
    return advanced ? needsPermission('マニュアル・ロック・切り離しの切り替え') : needsPermission('オート・割り当て停止の切り替え');
  }
  if (input.current === 'detached') {
    return null; // 戻すときは、位置を指定してもらう
  }
  if ((target === 'auto' || target === 'assignmentPaused') && input.current === 'manual' && input.manualActivity !== 'none') {
    // 渡した区間とシステムの計画が食い違うので、走り終えるまで断る（docs/domain/traffic.md「コントロールステータス」。緊急停止中で続きが残っているときも）
    return 'マニュアルで走っている途中なので、走り終えてから切り替えてください。';
  }
  if (ADVANCED.has(target) && input.hasAssignedTransport === 'unknown') {
    // わからないものは、ないとみなさない（基本の原則2）
    return '搬送の閲覧の権限がないので、割り当て済みの搬送があるかわかりません。';
  }
  if (ADVANCED.has(target) && input.hasAssignedTransport) {
    return '割り当て済みの搬送があります。先に割り当て停止で搬送を終えるか、搬送を取りやめてください。';
  }
  if (target === 'detached' && input.current !== 'locked') {
    return 'ロック中のときだけ切り替えられます。先にロックにしてください。';
  }
  if ((target === 'manual' || target === 'locked') && input.operation !== 'idle' && input.operation !== 'emergencyStopped') {
    return input.operation === 'traveling' ? '走っているあいだは切り替えられません。' : '待機中か緊急停止中のときだけ切り替えられます。';
  }
  return null;
}

/**
 * コントロールステータスの、それぞれに切り替えられるかと、できない理由を返す。
 * 切り替えの条件は docs/domain/traffic.md「コントロールステータス」、ロールごとの操作は docs/screens.md のとおり。
 */
export function controlOptions(input: ControlInput): ControlOption[] {
  return ORDER.map((status) => {
    const current = status === input.current;
    const reason = current ? null : denialReason(status, input);
    return {
      status,
      label: controlStatusLabel[status],
      current,
      allowed: !current && reason === null,
      reason,
      needsPosition: !current && input.current === 'detached',
    };
  });
}

/** AGV で気をつけるもの（緊急停止中、異常、位置リセット待ち）。 */
export function needsAttention(operation: AgvOperation): boolean {
  return operation === 'emergencyStopped' || operation === 'fault' || operation === 'awaitingPositionReset' || operation === 'positionUnknown';
}
