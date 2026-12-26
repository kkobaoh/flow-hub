import { say, sayEach } from '../../shared/i18n/language';
import { invalidText, noReplyText, notFoundText } from '../../shared/api/postCommand';
import type { Heading } from '../routing/model';
import type { AgvOperation } from './controlStatus';

/** マニュアルで、今走らせているもの。 */
export type ManualActivity = 'none' | 'destination' | 'steps';

export interface ManualInput {
  readonly operation: AgvOperation;
  readonly activity: ManualActivity;
  /** 向き。位置がわからなければ unknown。 */
  readonly heading: Heading | 'unknown';
}

export interface Availability {
  readonly allowed: boolean;
  readonly reason: string | null;
}

export interface ManualAvailability {
  readonly destination: Availability;
  /** 1つずつの動作（回転を含む）。 */
  readonly step: Availability;
  /** 前進と後退（1つずつの動作のうち、向きの決まりがあるもの）。 */
  readonly forwardBackward: Availability;
  readonly carrier: Availability;
}

const ok: Availability = { allowed: true, reason: null };
const no = (reason: string): Availability => ({ allowed: false, reason });

const STOPPED_REASON: Partial<Record<AgvOperation, string>> = sayEach({
  emergencyStopped: { ja: '緊急停止中は送れません。アラームクリアのあとに送ってください。', en: 'Not available during an emergency stop. Clear the alarm first.' },
  fault: { ja: '異常のあいだは送れません。', en: 'Not available during a fault.' },
  awaitingPositionReset: { ja: '位置リセットのあとに送ってください。', en: 'Reset the position first.' },
  positionUnknown: { ja: '位置がわからないので送れません。位置リセットのあとに送ってください。', en: 'The position is unknown. Reset the position first.' },
});

const CARDINAL = new Set([0, 90, 180, 270]);

/**
 * マニュアルで送れるものと、送れない理由（docs/domain/traffic.md「コントロールステータス」）。
 * 画面でも先に防ぐが、最後に確かめるのはサーバー。
 */
export function manualAvailability(input: ManualInput): ManualAvailability {
  const stopped = STOPPED_REASON[input.operation];
  if (stopped) {
    const blocked = no(stopped);
    return { destination: blocked, step: blocked, forwardBackward: blocked, carrier: blocked };
  }
  const destination =
    input.activity === 'destination'
      ? no(say({ ja: '行き先へ走っている途中は、ほかの指示を送れません。', en: 'No other commands can be sent while the AGV is moving to a destination.' }))
      : input.activity === 'steps'
        ? no(say({ ja: '1つずつの動作を走らせている途中は、行き先を送れません。', en: 'No destination can be sent while single steps are running.' }))
        : ok;
  const step = input.activity === 'destination' ? no(say({ ja: '行き先へ走っている途中は、ほかの指示を送れません。', en: 'No other commands can be sent while the AGV is moving to a destination.' })) : ok;
  const forwardBackward = !step.allowed
    ? step
    : input.heading === 'unknown'
      ? no(say({ ja: '向きがわからないので、前進と後退は送れません。位置リセットのあとに送ってください。', en: 'The heading is unknown, so forward and backward are not available. Reset the position first.' }))
      : CARDINAL.has(input.heading)
      ? ok
      : no(say({ ja: '前進と後退は、0・90・180・270度のどれかを向いているときだけ送れます。先に「回転」でラインの向きに合わせてください。', en: 'Forward and backward are available only when the AGV faces 0, 90, 180 or 270 degrees. Use "Rotate" first to align it to a line.' }));
  const carrier = input.activity === 'none' ? ok : no(say({ ja: '走っている途中は、キャリアを上げ下げできません。', en: 'The carrier cannot be raised or lowered while the AGV is moving.' }));
  return { destination, step, forwardBackward, carrier };
}

/** サーバーが返した、送った結果。 */
export type ManualOutcome =
  | 'accepted'
  | 'alreadyThere'
  | 'noRoute'
  | 'blocked'
  | 'notAllowed'
  /** 特殊消耗品受け渡しパネルで、キャリアを下ろす角度と違う「着いたときの向き」を指定した。 */
  | 'arrivalHeadingNotAllowed'
  /** 今の AGV の状態では、受け付けられなかった。 */
  | 'refused'
  | 'forbidden'
  /** 知らない AGV（404）。 */
  | 'notFound'
  /** 送った内容の誤り（400）。 */
  | 'invalid'
  /** 応答がなく、届いたかわからない。 */
  | 'failed';

/** 送った結果を、ユーザーにわかる言葉にする（受け付けたときは null）。 */
export function outcomeMessage(kind: 'move' | 'step' | 'carrier', outcome: ManualOutcome): string | null {
  switch (outcome) {
    case 'accepted':
      return null;
    case 'alreadyThere':
      return say({ ja: 'すでにそのパネルにいます。', en: 'The AGV is already on that panel.' });
    case 'noRoute':
      return say({ ja: 'マップの上に、そのパネルまでの経路がありません。', en: 'There is no route to that panel on the map.' });
    case 'blocked':
      return kind === 'move' ? say({ ja: 'ほかの AGV に塞がれていて、今は行けません。', en: 'Other AGVs are blocking the way, so it cannot go there now.' }) : say({ ja: '動く先のパネルを予約できないので、送りませんでした。', en: 'The panel to move to could not be reserved, so the command was not sent.' });
    case 'notAllowed':
      return say({ ja: 'マップの決まりを守れない動作なので、送りませんでした。', en: 'The step would break the map rules, so it was not sent.' });
    case 'arrivalHeadingNotAllowed':
      return say({ ja: 'このパネルでは、着いたらキャリアを下ろす角度を向きます。ほかの向きは指定できません。', en: 'On this panel, the AGV turns to the angle for lowering the carrier on arrival. No other heading can be specified.' });
    case 'refused':
      return say({ ja: '今の AGV の状態では、受け付けられませんでした（何も変えていません）。AGV の様子を確かめてください。', en: 'The command was not accepted in the current AGV state (nothing was changed). Check the AGV.' });
    case 'forbidden':
      return say({ ja: 'マニュアル操作を行う権限がありません。', en: 'You do not have permission for manual operation.' });
    case 'notFound':
      return notFoundText(say({ ja: 'その AGV ', en: 'That AGV' }), say({ ja: '登録が変わったかもしれません。', en: 'Its registration may have changed. ' }), say({ ja: 'AGV の様子を確かめてください。', en: 'Check the AGV.' }));
    case 'invalid':
      return invalidText(say({ ja: 'AGV の様子を確かめてください。', en: 'Check the AGV.' }));
    case 'failed':
      return noReplyText(say({ ja: 'AGV の様子を確かめてください。', en: 'Check the AGV.' }));
  }
}
