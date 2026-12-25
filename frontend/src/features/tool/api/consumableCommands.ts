import { say } from '../../../shared/i18n/language';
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
        body: { variety: command.variety, condition: command.condition },
      };
    case 'designate':
      return { path: `/consumables/${encodeURIComponent(command.consumable)}/designate`, body: { deviceSerialNumber: command.device } };
    case 'cancelDesignation':
      return { path: `/consumables/${encodeURIComponent(command.consumable)}/cancel-designation`, body: {} };
    case 'register':
      return {
        path: '/consumables',
        body: { id: command.record.id, variety: command.record.variety, condition: command.record.condition, location: locationBody(command.record.location) },
      };
    case 'edit':
      return {
        path: `/consumables/${encodeURIComponent(command.record.id)}/edit`,
        body: { variety: command.record.variety, condition: command.record.condition, location: locationBody(command.record.location) },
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
      if (kind === 'register' || kind === 'edit' || kind === 'delete') return forbiddenText(say({ ja: '在庫を手入力する', en: 'enter stock manually' }));
      if (kind === 'resetReplenishment') return forbiddenText(say({ ja: '補充の待ちを 0 に戻す', en: 'reset waiting replenishment to 0' }));
      if (kind === 'resolvePlaceCheck') return forbiddenText(say({ ja: '置き場所を確かめたことにする', en: 'mark places as checked' }));
      return kind === 'stockerSetting' ? forbiddenText(say({ ja: 'ストッカーの設定を変更する', en: 'change stocker settings' })) : forbiddenText(say({ ja: 'この消耗品を操作する', en: 'operate on this consumable' }));
    case 'saved':
    case 'requested':
    case 'corrected':
    case 'designated':
    case 'canceled':
    case 'reset':
    case 'resolved':
      return null;
    case 'notWaiting':
      return say({ ja: 'その品種の補充を待っていないので、0 に戻しませんでした（何も変えていません）。全部入ったか、ほかの人が戻したかもしれません。表示を確かめてください。', en: 'No replenishment of that variety is pending, so it was not reset to 0 (nothing was changed). It may all have arrived, or someone else reset it. Check the display.' });
    case 'notRequested':
      return say({ ja: '出庫を頼んでいないので、取り消しませんでした（何も変えていません）。もう出たか、ほかの人が取り消したかもしれません。表示を確かめてください。', en: 'No shipment has been requested, so it was not canceled (nothing was changed). It may have been shipped, or someone else canceled it. Check the display.' });
    case 'alreadyRegistered':
      return say({ ja: 'その ID は、もう登録してあります（何も変えていません）。ほかの ID を入れてください。', en: 'That ID is already registered (nothing was changed). Enter another ID.' });
    case 'notFound':
      if (kind === 'stockerSetting' || kind === 'resolvePlaceCheck') return notFoundText(say({ ja: 'その装置', en: 'That device' }));
      return refusalNotice(say({ ja: `記録にないので、${kind === 'delete' ? say({ ja: '消せませんでした', en: 'it could not be deleted' }) : say({ ja: '直せませんでした', en: 'it could not be corrected' })}`, en: `It is not in the records, so ${kind === 'delete' ? say({ ja: '消せませんでした', en: 'it could not be deleted' }) : say({ ja: '直せませんでした', en: 'it could not be corrected' })}` }), say({ ja: 'ほかの人が消したか、出庫したかもしれません。表示を確かめてください。', en: 'Someone may have deleted or shipped it. Check the display.' }));
    case 'notEditable':
      return say({ ja: 'AGV の中や、加工部・受け渡し部にあるもの、出庫を頼んだものは、直したり消したりできません（何も変えていません）。表示を確かめてください。', en: 'Items on an AGV, in a processing or transfer section, or requested for shipment cannot be corrected or deleted (nothing was changed). Check the display.' });
    case 'slotTaken':
      return say({ ja: '選んだスロットには、ほかの消耗品があります（何も変えていません）。別の所在を選んでください。', en: 'The chosen slot holds another consumable (nothing was changed). Choose another location.' });
    case 'noPlateAtPlace':
      return say({ ja: '選んだ置き場所には、プレートがありません（何も変えていません）。別の所在を選んでください。', en: 'There is no plate at the chosen place (nothing was changed). Choose another location.' });
    case 'placeNeedsCheck':
      return say({ ja: '選んだ置き場所は、プレートがあるかの確認を待っています（何も変えていません）。「装置とストッカー」で確かめたことにしてから、入れてください。', en: 'The chosen place is waiting for someone to check whether it has a plate (nothing was changed). Mark it as checked under "Devices and stockers" first.' });
    case 'plateTypeMismatch':
      return say({ ja: '選んだ置き場所のプレートには、その品種を載せられません（何も変えていません）。品種か所在を選び直してください。', en: 'The plate at the chosen place cannot hold that variety (nothing was changed). Choose another variety or location.' });
    case 'plateMixedKinds':
      return say({ ja: '選んだ置き場所のプレートには、違う消耗品の種類のものが載っています（何も変えていません）。別の所在を選んでください。', en: 'The plate at the chosen place holds a different consumable type (nothing was changed). Choose another location.' });
    case 'plateFull':
      return say({ ja: '選んだ置き場所のプレートには、もう1枚に載る個数まで載っています（何も変えていません）。別の所在を選んでください。', en: 'The plate at the chosen place is already full (nothing was changed). Choose another location.' });
    case 'plateInTransport':
      return say({ ja: '選んだ置き場所のプレートは、回収する搬送に AGV を割り当て済みです（何も変えていません）。別の所在を選んでください。', en: 'An AGV is already assigned to collect the plate at the chosen place (nothing was changed). Choose another location.' });
    case 'exceedsSlots':
      return say({ ja: '個数の合計がスロットの数を超えているので、保存できませんでした（何も変えていません）。スロットの数までで入れてください。', en: 'The total exceeds the number of slots, so it could not be saved (nothing was changed). Keep the total within the number of slots.' });
    case 'noSuchPlace':
      return say({ ja: 'この装置にない置き場所があるので、保存できませんでした（何も変えていません）。表示を確かめてください。', en: 'Some places do not exist on this device, so it could not be saved (nothing was changed). Check the display.' });
    case 'wrongCarriage':
      return say({ ja: '置き場所には、プレートで運ぶ品種だけを、スロットにはプレートで運ばない品種だけを設定できるので、保存できませんでした（何も変えていません）。品種を選び直してください。', en: 'Places can hold only varieties carried on plates, and slots only varieties not carried on plates, so it could not be saved (nothing was changed). Choose the varieties again.' });
    case 'mixedKinds':
      return say({ ja: '1つの置き場所に、違う消耗品の種類の品種は設定できないので、保存できませんでした（何も変えていません）。品種を選び直してください。', en: 'One place cannot hold varieties of different consumable types, so it could not be saved (nothing was changed). Choose the varieties again.' });
    case 'exceedsPlateCapacity':
      return say({ ja: '置き場所の個数の合計が、プレート1枚に載る個数を超えているので、保存できませんでした（何も変えていません）。プレート1枚に載る個数までで入れてください。', en: 'The total for a place exceeds what one plate holds, so it could not be saved (nothing was changed). Keep it within one plate.' });
    case 'notAtStation':
      return say({ ja: 'ステーションにないので、出庫できませんでした（何も変えていません）。表示を確かめてください。', en: 'It is not at a station, so it could not be shipped (nothing was changed). Check the display.' });
    case 'inAssignedTransport':
      return kind === 'cancelDesignation'
        ? say({ ja: '届ける搬送に AGV を割り当て済みなので、指名を取り消せませんでした（何も変えていません）。表示を確かめてください。', en: 'An AGV is already assigned to deliver it, so the designation could not be canceled (nothing was changed). Check the display.' })
        : kind === 'edit' || kind === 'delete'
          ? say({ ja: '搬送に AGV を割り当て済みなので、直したり消したりできませんでした（何も変えていません）。表示を確かめてください。', en: 'An AGV is already assigned to transport it, so it could not be corrected or deleted (nothing was changed). Check the display.' })
          : say({ ja: '届ける搬送に AGV を割り当て済みなので、出庫できませんでした（何も変えていません）。表示を確かめてください。', en: 'An AGV is already assigned to deliver it, so it could not be shipped (nothing was changed). Check the display.' });
    case 'alreadyRequested':
      return say({ ja: 'もう出庫を頼んであるので、もう一度は頼みませんでした（何も変えていません）。ほかの人が頼んだかもしれません。表示を確かめてください。', en: 'Its shipment has already been requested, so it was not requested again (nothing was changed). Someone else may have requested it. Check the display.' });
    case 'notDesignatable':
      return say({ ja: '指名できるのは、ステーションにある、要確認でない新品で、届ける予約も出庫の頼みも指名もないものなので、指名できませんでした（何も変えていません）。表示を確かめてください。', en: 'Only new items at a station that do not need checking and have no delivery reservation, shipment request or designation can be designated, so it could not be designated (nothing was changed). Check the display.' });
    case 'notNeedingCheck':
      return kind === 'resolvePlaceCheck'
        ? say({ ja: 'その置き場所は、もう「確かめてください」ではありません（何も変えていません）。ほかの人が確かめたかもしれません。表示を確かめてください。', en: 'That place no longer needs checking (nothing was changed). Someone else may have checked it. Check the display.' })
        : say({ ja: 'もう要確認ではないので、直しませんでした（何も変えていません）。ほかの人が直したか、出庫したかもしれません。表示を確かめてください。', en: 'It no longer needs checking, so it was not corrected (nothing was changed). Someone else may have corrected or shipped it. Check the display.' });
    case 'stale':
      return staleText(say({ ja: 'ストッカーの設定', en: 'the stocker settings' }));
    case 'invalid':
      return invalidText();
    case 'failed':
      return noReplyText();
    default:
      throw new Error(`知らない結果です: ${JSON.stringify(result satisfies never)}`);
  }
}
