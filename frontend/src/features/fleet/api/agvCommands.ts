import type { ServerTarget } from '../../../shared/api/serverTarget';
import { forbiddenText, invalidText, noReplyText, notFoundText, postSessionOperation, type Rejection } from '../../../shared/api/postCommand';
import type { ManualStepCommand } from '../ManualPanel';
import type { ManualOutcome } from '../manual';
import type { ControlStatus } from '../controlStatus';
import type { AgvId } from '../agv';
import type { Heading, PanelId } from '../../routing/model';

/** AGV の位置（パネルと向き）。位置リセットと、切り離しから戻すときに指定する。 */
export interface AgvPose {
  readonly panel: PanelId;
  readonly heading: Heading;
}

/** 画面から AGV へ送る操作。 */
export type AgvCommand =
  | { readonly kind: 'emergencyStop' }
  | { readonly kind: 'alarmClear' }
  | { readonly kind: 'positionReset'; readonly position: AgvPose }
  /** position は、切り離しから戻すときだけ指定する（ほかは null）。 */
  | { readonly kind: 'control'; readonly status: ControlStatus; readonly position: AgvPose | null }
  | { readonly kind: 'manualMove'; readonly destination: PanelId; readonly arrival: Heading | null }
  | { readonly kind: 'manualStep'; readonly step: ManualStepCommand }
  | { readonly kind: 'manualCarrier'; readonly action: 'raise' | 'lower' };

/**
 * 操作の結果。
 * - accepted：受け付けた。alreadyThere・noRoute・blocked・arrivalHeadingNotAllowed・notAllowed は、マニュアル操作の結果。
 * - reserved：位置のパネルを、ほかの AGV が予約している。
 * - refused：今の AGV の状態では、受け付けられなかった（何も変えていない）。
 * - forbidden・notFound・invalid：断られた（権限がない、知らない AGV、送った内容の誤り）。
 * - failed：応答がない、または思わない応答（届いたかわからない。やり直さない）。
 */
export type AgvCommandResult =
  | 'accepted'
  | 'alreadyThere'
  | 'noRoute'
  | 'blocked'
  | 'arrivalHeadingNotAllowed'
  | 'notAllowed'
  | 'reserved'
  | 'refused'
  | Rejection
  | 'failed';

const SERVER_RESULTS: readonly Exclude<AgvCommandResult, 'refused' | 'failed' | Rejection>[] = [
  'accepted',
  'alreadyThere',
  'noRoute',
  'blocked',
  'arrivalHeadingNotAllowed',
  'notAllowed',
  'reserved',
];

/** 知らない AGV（200 と notFound）で断られたときの知らせ。 */
export const UNKNOWN_AGV = notFoundText('その AGV ', '登録が変わったかもしれません。', 'AGV の様子を確かめてください。');

/** 送った内容の誤り（400）で断られたときの知らせ。 */
export const INVALID_AGV_COMMAND = invalidText('AGV の様子を確かめてください。');

/** 操作を、サーバーの HTTP の窓口（/agvs/{id}/…）へ送る形にする。 */
export function agvCommandRequest(id: AgvId, command: AgvCommand): { readonly path: string; readonly body: Record<string, unknown> } {
  const base = `/agvs/${encodeURIComponent(id)}`;
  switch (command.kind) {
    case 'emergencyStop':
      return { path: `${base}/emergency-stop`, body: {} };
    case 'alarmClear':
      return { path: `${base}/alarm-clear`, body: {} };
    case 'positionReset':
      return { path: `${base}/position-reset`, body: { panel: command.position.panel, heading: command.position.heading } };
    case 'control':
      return {
        path: `${base}/control`,
        body: command.position === null ? { status: command.status } : { status: command.status, panel: command.position.panel, heading: command.position.heading },
      };
    case 'manualMove':
      return {
        path: `${base}/manual/move`,
        body: command.arrival === null ? { destination: command.destination } : { destination: command.destination, arrival: command.arrival },
      };
    case 'manualStep': {
      const step = command.step;
      return { path: `${base}/manual/step`, body: step.kind === 'rotate' || step.kind === 'freeRotate' ? { kind: step.kind, heading: step.heading } : { kind: step.kind } };
    }
    case 'manualCarrier':
      return { path: `${base}/manual/carrier`, body: { action: command.action } };
    default:
      throw new Error(`知らない操作です: ${JSON.stringify(command satisfies never)}`);
  }
}

/** 操作を送る。今の状態では受け付けられなければ refused。timeoutMs を過ぎても応答がなければ、あきらめて failed にする（やり直さない）。 */
export async function sendAgvCommand(baseUrl: ServerTarget, id: AgvId, command: AgvCommand, timeoutMs: number): Promise<AgvCommandResult> {
  const { path, body } = agvCommandRequest(id, command);
  const result = await postSessionOperation(baseUrl, path, timeoutMs, body, SERVER_RESULTS);
  return result === 'notAllowed' ? 'refused' : result; // 今の状態では受け付けられない（200 と notAllowed）
}

/** カードに出す、操作の結果の知らせ（受け付けたときは null）。マニュアル操作は、マニュアル操作の欄が出す。 */
export function commandNotice(result: AgvCommandResult, kind: AgvCommand['kind']): string | null {
  switch (result) {
    case 'forbidden':
      if (kind === 'emergencyStop') return forbiddenText('緊急停止する');
      if (kind === 'alarmClear') return forbiddenText('アラームクリアする');
      if (kind === 'positionReset') return forbiddenText('位置リセットする');
      if (kind === 'control') return forbiddenText('コントロールステータスを切り替える');
      return forbiddenText('この操作を行う');
    case 'accepted':
      return null;
    case 'reserved':
      return 'そのパネルは、ほかの AGV が予約しています（何も変えていません）。別のパネルを選ぶか、空くのを待ってください。';
    case 'refused':
      return '今の AGV の状態では、受け付けられませんでした（何も変えていません）。AGV の様子を確かめてください。';
    case 'notFound':
      return UNKNOWN_AGV;
    case 'invalid':
      return INVALID_AGV_COMMAND;
    case 'failed':
      return noReplyText('AGV の様子を確かめてください。');
    case 'alreadyThere':
    case 'noRoute':
    case 'blocked':
    case 'arrivalHeadingNotAllowed':
    case 'notAllowed':
      return null; // マニュアル操作の結果（マニュアル操作の欄が出す）
    default:
      throw new Error(`知らない結果です: ${JSON.stringify(result satisfies never)}`);
  }
}

/** 操作の結果を、マニュアル操作の欄の言葉にする。マニュアル操作で返らないはずのもの（reserved）は failed にする。 */
export function toManualOutcome(result: AgvCommandResult): ManualOutcome {
  return result === 'reserved' ? 'failed' : result;
}
