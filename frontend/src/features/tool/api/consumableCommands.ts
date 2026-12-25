import type { ServerTarget } from '../../../shared/api/serverTarget';
import { forbiddenText, invalidText, noReplyText, notFoundText, postSessionOperation, refusalNotice, revisionHeader, staleText, type Rejection } from '../../../shared/api/postCommand';
import type { Condition } from '../station';
import type { ConsumableLocation } from '../consumables';

/** 在庫の手入力で送る記録。所在は、ステーションか、ストッカーのスロット。 */
export interface ManualRecord {
  readonly id: string;
  readonly variety: string;
  readonly condition: Condition;
  readonly location: ConsumableLocation;
}

/** 置き場所1つの設定（載せる品種と個数と、装置ごとの優先度。設定しなければ null）。 */
export interface SavedPlace {
  readonly place: number;
  readonly priority: number | null;
  readonly counts: readonly { readonly variety: string; readonly count: number }[];
}

/** 画面から送る消耗品の操作（装置とストッカー、ステーションの在庫の画面）。 */
export type ConsumableCommand =
  | {
      readonly kind: 'stockerSetting';
      readonly device: string;
      /** 品種ごとの個数と、装置ごとの優先度（設定しなければ null）。 */
      readonly counts: readonly { readonly variety: string; readonly count: number; readonly priority: number | null }[];
      /** プレートの置き場所ごとの設定。省いたら、置き場所の設定はそのまま。 */
      readonly places?: readonly SavedPlace[];
      /** ストッカーの設定の、読んだときの版（設定の画面を開いたときの版。ヘッダーで送る）。 */
      readonly revision: string;
    }
  | { readonly kind: 'ship'; readonly consumable: string }
  /** 出庫の頼みを取り消す（頼みが失われたとき。ステーションへは知らせない）。 */
  | { readonly kind: 'cancelShipment'; readonly consumable: string }
  | { readonly kind: 'correct'; readonly consumable: string; readonly variety: string; readonly condition: Condition }
  | { readonly kind: 'designate'; readonly consumable: string; readonly device: string }
  | { readonly kind: 'cancelDesignation'; readonly consumable: string }
  | { readonly kind: 'register'; readonly record: ManualRecord }
  | { readonly kind: 'edit'; readonly record: ManualRecord }
  | { readonly kind: 'delete'; readonly consumable: string }
  /** その品種の、補充を頼んでまだ入っていない数を 0 に戻す（ステーションの在庫の画面）。 */
  | { readonly kind: 'resetReplenishment'; readonly variety: string }
  /** プレートの置き場所の「確かめてください」を解く（装置とストッカーの画面。人が現物を確かめたあと）。 */
  | { readonly kind: 'resolvePlaceCheck'; readonly device: string; readonly place: number };

/**
 * 操作の結果。
 * - saved・requested・corrected・designated・canceled・reset・resolved：受け付けた。
 * - notWaiting：その品種の補充を待っていない（何も変えていない）。notRequested：出庫を頼んでいない（何も変えていない）。
 * - notNeedingCheck は、置き場所の「確かめてください」を解くときは、もう「確かめてください」ではない（何も変えていない）。
 * - exceedsSlots：個数の合計がスロットの数を超えている。noSuchPlace：装置にない置き場所。wrongCarriage：置き場所とスロットの品種の運び方が合わない。
 *   mixedKinds：1つの置き場所に違う消耗品の種類。exceedsPlateCapacity：置き場所の合計がプレート1枚に載る個数を超える。notAtStation：ステーションにない。
 *   inAssignedTransport：AGV を割り当て済みの、届ける搬送に入っている。alreadyRequested：もう出庫を頼んである（2回は頼まない）。notNeedingCheck：もう要確認ではない。
 *   notDesignatable：指名できるものではない。alreadyRegistered・notFound・notEditable・slotTaken：在庫の手入力を断った。
 *   noPlateAtPlace・placeNeedsCheck・plateTypeMismatch・plateMixedKinds・plateFull・plateInTransport：手入力で選んだプレートの置き場所に入れられない。どれも、何も変えていない。
 * - stale：ストッカーの設定を読んだあとに、ほかの人が保存していた（何も変えていない）。
 * - failed：応答がない、または思わない応答（届いたかわからない。やり直さない）。
 */
export type ConsumableCommandResult =
  | Rejection
  | 'saved'
  | 'exceedsSlots'
  | 'noSuchPlace'
  | 'wrongCarriage'
  | 'mixedKinds'
  | 'exceedsPlateCapacity'
  | 'requested'
  | 'notAtStation'
  | 'inAssignedTransport'
  | 'alreadyRequested'
  | 'corrected'
  | 'notNeedingCheck'
  | 'designated'
  | 'notDesignatable'
  | 'canceled'
  | 'alreadyRegistered'
  | 'notFound'
  | 'notEditable'
  | 'slotTaken'
  | 'noPlateAtPlace'
  | 'placeNeedsCheck'
  | 'plateTypeMismatch'
  | 'plateMixedKinds'
  | 'plateFull'
  | 'plateInTransport'
  | 'reset'
  | 'notWaiting'
  | 'notRequested'
  | 'resolved'
  | 'stale'
  | 'failed';

/** 新品・中古品を、サーバーへ送る文字にする。 */
const conditionCode = (condition: Condition): 'new' | 'used' => (condition === '新品' ? 'new' : 'used');

/** 手入力の所在を、サーバーへ送る形にする。ステーション、ストッカーのスロット、プレートの置き場所のほかは、送れない（呼ぶ側の誤り）。 */
function locationBody(location: ConsumableLocation): Record<string, unknown> {
  switch (location.kind) {
    case 'station':
      return { kind: 'station', stationSerialNumber: location.station };
    case 'slot':
      return { kind: 'slot', deviceSerialNumber: location.device, stocker: location.stocker, slot: location.slot };
    case 'plate':
      return { kind: 'plate', deviceSerialNumber: location.device, place: location.place };
    default:
      throw new Error(`手入力で選べる所在は、ステーションか、ストッカーのスロットか、プレートの置き場所です: ${JSON.stringify(location)}`);
  }
}

/** 操作を、サーバーの HTTP の窓口へ送る形にする。 */
export function consumableCommandRequest(command: ConsumableCommand): { readonly path: string; readonly body: Record<string, unknown> } {
  switch (command.kind) {
    case 'stockerSetting':
      return {
        path: `/devices/${encodeURIComponent(command.device)}/stocker-setting`,
        body: command.places === undefined ? { counts: command.counts } : { counts: command.counts, places: command.places },
      };
    case 'ship':
      return { path: `/consumables/${encodeURIComponent(command.consumable)}/ship`, body: {} };
    case 'cancelShipment':
      return { path: `/consumables/${encodeURIComponent(command.consumable)}/cancel-shipment`, body: {} };
    case 'correct':
      return {
        path: `/consumables/${encodeURIComponent(command.consumable)}/correct`,
        body: { variety: command.variety, condition: conditionCode(command.condition) },
      };
    case 'designate':
      return { path: `/consumables/${encodeURIComponent(command.consumable)}/designate`, body: { deviceSerialNumber: command.device } };
    case 'cancelDesignation':
      return { path: `/consumables/${encodeURIComponent(command.consumable)}/cancel-designation`, body: {} };
    case 'register':
      return {
        path: '/consumables',
        body: { id: command.record.id, variety: command.record.variety, condition: conditionCode(command.record.condition), location: locationBody(command.record.location) },
      };
    case 'edit':
      return {
        path: `/consumables/${encodeURIComponent(command.record.id)}/edit`,
        body: { variety: command.record.variety, condition: conditionCode(command.record.condition), location: locationBody(command.record.location) },
      };
    case 'delete':
      return { path: `/consumables/${encodeURIComponent(command.consumable)}/delete`, body: {} };
    case 'resetReplenishment':
      return { path: `/consumables/replenishments/${encodeURIComponent(command.variety)}/reset`, body: {} };
    case 'resolvePlaceCheck':
      return { path: `/devices/${encodeURIComponent(command.device)}/plate-places/${command.place}/resolve-check`, body: {} };
    default:
      throw new Error(`知らない操作です: ${JSON.stringify(command satisfies never)}`);
  }
}

/** 操作を送る。timeoutMs を過ぎても応答がなければ、あきらめて failed にする（やり直さない）。 */
export async function sendConsumableCommand(baseUrl: ServerTarget, command: ConsumableCommand, timeoutMs: number): Promise<ConsumableCommandResult> {
  const { path, body } = consumableCommandRequest(command);
  switch (command.kind) {
    case 'stockerSetting':
      return postSessionOperation(
        baseUrl, path, timeoutMs, body, ['saved', 'exceedsSlots', 'noSuchPlace', 'wrongCarriage', 'mixedKinds', 'exceedsPlateCapacity', 'stale'], revisionHeader(command.revision),
      );
    case 'ship':
      return postSessionOperation(baseUrl, path, timeoutMs, body, ['requested', 'notAtStation', 'inAssignedTransport', 'alreadyRequested']);
    case 'cancelShipment':
      return postSessionOperation(baseUrl, path, timeoutMs, body, ['canceled', 'notRequested']);
    case 'correct':
      return postSessionOperation(baseUrl, path, timeoutMs, body, ['corrected', 'notNeedingCheck']);
    case 'designate':
      return postSessionOperation(baseUrl, path, timeoutMs, body, ['designated', 'notDesignatable']);
    case 'cancelDesignation':
      return postSessionOperation(baseUrl, path, timeoutMs, body, ['canceled', 'inAssignedTransport']);
    case 'register':
    case 'edit':
    case 'delete':
      return postSessionOperation(baseUrl, path, timeoutMs, body, ['saved', 'alreadyRegistered', 'notFound', 'notEditable', 'inAssignedTransport', 'slotTaken', 'noPlateAtPlace', 'placeNeedsCheck', 'plateTypeMismatch', 'plateMixedKinds', 'plateFull', 'plateInTransport']);
    case 'resetReplenishment':
      return postSessionOperation(baseUrl, path, timeoutMs, body, ['reset', 'notWaiting']);
    case 'resolvePlaceCheck':
      return postSessionOperation(baseUrl, path, timeoutMs, body, ['resolved', 'notNeedingCheck']);
  }
}

/** 画面に出す、操作の結果の知らせ（受け付けたときは null）。同じ結果でも、操作によって文を変える。 */
export function consumableNotice(kind: ConsumableCommand['kind'], result: ConsumableCommandResult): string | null {
  switch (result) {
    case 'forbidden':
      if (kind === 'register' || kind === 'edit' || kind === 'delete') return forbiddenText('在庫を手入力する');
      if (kind === 'resetReplenishment') return forbiddenText('補充の待ちを 0 に戻す');
      if (kind === 'resolvePlaceCheck') return forbiddenText('置き場所を確かめたことにする');
      return kind === 'stockerSetting' ? forbiddenText('ストッカーの設定を変更する') : forbiddenText('この消耗品を操作する');
    case 'saved':
    case 'requested':
    case 'corrected':
    case 'designated':
    case 'canceled':
    case 'reset':
    case 'resolved':
      return null;
    case 'notWaiting':
      return 'その品種の補充を待っていないので、0 に戻しませんでした（何も変えていません）。全部入ったか、ほかの人が戻したかもしれません。表示を確かめてください。';
    case 'notRequested':
      return '出庫を頼んでいないので、取り消しませんでした（何も変えていません）。もう出たか、ほかの人が取り消したかもしれません。表示を確かめてください。';
    case 'alreadyRegistered':
      return 'その ID は、もう登録してあります（何も変えていません）。ほかの ID を入れてください。';
    case 'notFound':
      if (kind === 'stockerSetting' || kind === 'resolvePlaceCheck') return notFoundText('その装置');
      return refusalNotice(`記録にないので、${kind === 'delete' ? '消せませんでした' : '直せませんでした'}`, 'ほかの人が消したか、出庫したかもしれません。表示を確かめてください。');
    case 'notEditable':
      return 'AGV の中や、加工部・受け渡し部にあるもの、出庫を頼んだものは、直したり消したりできません（何も変えていません）。表示を確かめてください。';
    case 'slotTaken':
      return '選んだスロットには、ほかの消耗品があります（何も変えていません）。別の所在を選んでください。';
    case 'noPlateAtPlace':
      return '選んだ置き場所には、プレートがありません（何も変えていません）。別の所在を選んでください。';
    case 'placeNeedsCheck':
      return '選んだ置き場所は、プレートがあるかの確認を待っています（何も変えていません）。「装置とストッカー」で確かめたことにしてから、入れてください。';
    case 'plateTypeMismatch':
      return '選んだ置き場所のプレートには、その品種を載せられません（何も変えていません）。品種か所在を選び直してください。';
    case 'plateMixedKinds':
      return '選んだ置き場所のプレートには、違う消耗品の種類のものが載っています（何も変えていません）。別の所在を選んでください。';
    case 'plateFull':
      return '選んだ置き場所のプレートには、もう1枚に載る個数まで載っています（何も変えていません）。別の所在を選んでください。';
    case 'plateInTransport':
      return '選んだ置き場所のプレートは、回収する搬送に AGV を割り当て済みです（何も変えていません）。別の所在を選んでください。';
    case 'exceedsSlots':
      return '個数の合計がスロットの数を超えているので、保存できませんでした（何も変えていません）。スロットの数までで入れてください。';
    case 'noSuchPlace':
      return 'この装置にない置き場所があるので、保存できませんでした（何も変えていません）。表示を確かめてください。';
    case 'wrongCarriage':
      return '置き場所には、プレートで運ぶ品種だけを、スロットにはプレートで運ばない品種だけを設定できるので、保存できませんでした（何も変えていません）。品種を選び直してください。';
    case 'mixedKinds':
      return '1つの置き場所に、違う消耗品の種類の品種は設定できないので、保存できませんでした（何も変えていません）。品種を選び直してください。';
    case 'exceedsPlateCapacity':
      return '置き場所の個数の合計が、プレート1枚に載る個数を超えているので、保存できませんでした（何も変えていません）。プレート1枚に載る個数までで入れてください。';
    case 'notAtStation':
      return 'ステーションにないので、出庫できませんでした（何も変えていません）。表示を確かめてください。';
    case 'inAssignedTransport':
      return kind === 'cancelDesignation'
        ? '届ける搬送に AGV を割り当て済みなので、指名を取り消せませんでした（何も変えていません）。表示を確かめてください。'
        : kind === 'edit' || kind === 'delete'
          ? '搬送に AGV を割り当て済みなので、直したり消したりできませんでした（何も変えていません）。表示を確かめてください。'
          : '届ける搬送に AGV を割り当て済みなので、出庫できませんでした（何も変えていません）。表示を確かめてください。';
    case 'alreadyRequested':
      return 'もう出庫を頼んであるので、もう一度は頼みませんでした（何も変えていません）。ほかの人が頼んだかもしれません。表示を確かめてください。';
    case 'notDesignatable':
      return '指名できるのは、ステーションにある、要確認でない新品で、届ける予約も出庫の頼みも指名もないものなので、指名できませんでした（何も変えていません）。表示を確かめてください。';
    case 'notNeedingCheck':
      return kind === 'resolvePlaceCheck'
        ? 'その置き場所は、もう「確かめてください」ではありません（何も変えていません）。ほかの人が確かめたかもしれません。表示を確かめてください。'
        : 'もう要確認ではないので、直しませんでした（何も変えていません）。ほかの人が直したか、出庫したかもしれません。表示を確かめてください。';
    case 'stale':
      return staleText('ストッカーの設定');
    case 'invalid':
      return invalidText();
    case 'failed':
      return noReplyText();
    default:
      throw new Error(`知らない結果です: ${JSON.stringify(result satisfies never)}`);
  }
}
