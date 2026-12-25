import { say } from '../../../shared/i18n/language';
import type { ServerTarget } from '../../../shared/api/serverTarget';
import { forbiddenText, invalidText, postSessionOperation, revisionHeader, staleText, type Rejection } from '../../../shared/api/postCommand';
import { parseRevisions, type Revisions } from '../../../shared/realtime/revisions';
import { parseVersion, type Versioned } from '../../../shared/realtime/versioned';
import { agvId } from '../agv';
import type { AgvEntry, AgvType, ChargeDefaults, Registration } from '../agvRegistration';
import { CONTROL_STATUSES } from '../controlStatus';
import { flag, isRecord, oneOf, optionalText, records, text } from '../../../shared/api/wire';

/** サーバーから届く、AGV と AGV の種類の登録。変わるたびに番号が進む。 */
export interface FleetSnapshot extends Versioned {
  readonly types: readonly AgvType[];
  readonly entries: readonly AgvEntry[];
  /** 充電の残量の既定値（種類を加えるときに省いたら、これで埋める）。 */
  readonly defaults: ChargeDefaults;
  /** AGV に付けられるキャリアの種類（加工の種類にあるもの）。 */
  readonly carriers: readonly string[];
  /** 版（agv：AGV の登録、agvType：AGV の種類。保存するときに、読んだときの版を添える。docs/domain/system.md「設定を2人が同時に保存したとき」）。 */
  readonly revisions: Revisions<FleetTab>;
}

/** AGV と AGV の種類の登録の画面で、版を持つ単位（サーバーの SettingsRevisions.FleetTabs と同じ名前）。 */
const FLEET_TABS = ['agv', 'agvType'] as const;

/** AGV と AGV の種類の登録の画面で、版を持つ単位。 */
export type FleetTab = (typeof FLEET_TABS)[number];

const REGISTRATIONS: readonly Registration[] = ['both', 'trafficOnly', 'dispatchOnly', 'unconfigured'];

function number(value: unknown, what: string): number {
  if (typeof value !== 'number' || !Number.isFinite(value)) {
    throw new TypeError(`${what}が正しくありません（${String(value)}）。`);
  }
  return value;
}

/** サーバーから届いた値を検証して、AGV と AGV の種類の登録にする。形が正しくなければ例外にする。 */
export function parseFleet(value: unknown): FleetSnapshot {
  if (!isRecord(value) || !isRecord(value.defaults) || !Array.isArray(value.carriers)) {
    throw new TypeError('AGV と AGV の種類の登録の形が正しくありません。');
  }
  return {
    version: parseVersion(value.version, 'AGV と AGV の種類の登録'),
    types: records(value.types, 'AGV の種類').map((t) => {
      const id = text(t.id, '種類の ID');
      return {
        id,
        name: text(t.name, `種類 ${id} の名前`),
        forward: number(t.forward, `種類 ${id} の前進の速さ`),
        backward: number(t.backward, `種類 ${id} の後退の速さ`),
        rotation: number(t.rotation, `種類 ${id} の回転の速さ`),
        chargeAt: number(t.chargeAt, `種類 ${id} の充電に向かう残量`),
        resumeAt: number(t.resumeAt, `種類 ${id} の割り当てに戻す残量`),
        special: flag(t.special, `種類 ${id} の、特殊消耗品受け渡しパネルを走れるか`),
      };
    }),
    entries: records(value.agvs, 'AGV').map((a) => {
      const id = text(a.serialNumber, 'AGV のシリアルナンバー');
      return {
        id: agvId(id),
        type: optionalText(a.type, `${id} の種類`),
        carrier: optionalText(a.carrier, `${id} のキャリアの種類`),
        control: a.control === null ? null : oneOf(a.control, CONTROL_STATUSES, `${id} のコントロールステータス`),
        registration: oneOf(a.registration, REGISTRATIONS, `${id} の登録`),
      };
    }),
    defaults: { chargeAt: number(value.defaults.chargeAt, '充電に向かう残量の既定値'), resumeAt: number(value.defaults.resumeAt, '割り当てに戻す残量の既定値') },
    carriers: value.carriers.map((c: unknown) => text(c, 'キャリアの種類')),
    revisions: parseRevisions(value.revisions, FLEET_TABS, say({ ja: 'AGV と AGV の種類の登録', en: 'AGV registration' })),
  };
}

/** 画面から送る、AGV の登録の操作。 */
export type AgvRegistrationCommand =
  | { readonly kind: 'add'; readonly id: string; readonly type: string; readonly carrier: string }
  /** 種類とキャリアの種類を変える（種類が未定の AGV に入れるときも）。 */
  | { readonly kind: 'change'; readonly id: string; readonly type: string; readonly carrier: string }
  /** 食い違いをそろえる（足りない側の項目だけ）。 */
  | { readonly kind: 'align'; readonly id: string; readonly type: string | null; readonly carrier: string | null }
  | { readonly kind: 'delete'; readonly id: string };

/**
 * AGV の登録の操作の結果（サーバーの AgvRegistrationEndpoints と同じ言葉）。
 * - saved・deleted：受け付けた。idTaken・notFound・notDetached・loaded：断った（何も変えていない）。
 * - stale：読んだあとに、ほかの人が AGV の登録を保存していた（何も変えていない）。
 * - failed：片方の DB に書けず元に戻した、応答がない、または思わない応答（やり直さない）。
 */
export type AgvRegistrationResult = 'saved' | 'deleted' | 'idTaken' | 'notFound' | 'notDetached' | 'loaded' | 'stale' | 'failed' | Rejection;

export function agvRegistrationRequest(command: AgvRegistrationCommand): { readonly path: string; readonly body: Record<string, unknown> } {
  const base = `/agv-registrations/${encodeURIComponent(command.id)}`;
  switch (command.kind) {
    case 'add':
      return { path: '/agv-registrations', body: { serialNumber: command.id, type: command.type, carrier: command.carrier } };
    case 'change':
      return { path: `${base}/edit`, body: { type: command.type, carrier: command.carrier } };
    case 'align':
      return { path: `${base}/align`, body: { type: command.type, carrier: command.carrier } };
    case 'delete':
      return { path: `${base}/delete`, body: {} };
    default:
      throw new Error(`知らない操作です: ${JSON.stringify(command satisfies never)}`);
  }
}

/**
 * 操作を送る。revision は、AGV の登録の読んだときの版（ダイアログは開いたときの版）。
 * timeoutMs を過ぎても応答がなければ、あきらめて failed にする（やり直さない）。
 */
export async function sendAgvRegistrationCommand(baseUrl: ServerTarget, command: AgvRegistrationCommand, revision: string, timeoutMs: number): Promise<AgvRegistrationResult> {
  const { path, body } = agvRegistrationRequest(command);
  return postSessionOperation(baseUrl, path, timeoutMs, body, ['saved', 'deleted', 'idTaken', 'notFound', 'notDetached', 'loaded', 'stale', 'failed'], revisionHeader(revision));
}

/** 画面に出す、AGV の登録の操作の結果の知らせ（受け付けたときは null）。 */
export function agvRegistrationNotice(result: AgvRegistrationResult): string | null {
  switch (result) {
    case 'forbidden':
      return forbiddenText(say({ ja: 'AGV の登録を変更する', en: 'change AGV registrations' }));
    case 'saved':
    case 'deleted':
      return null;
    case 'idTaken':
      return say({ ja: 'その番号の AGV は、もう登録してあります（何も変えていません）。ほかの番号を入れてください。', en: 'An AGV with that number is already registered (nothing was changed). Enter another number.' });
    case 'notFound':
      return say({ ja: 'その AGV は、もう登録が変わっています（何も変えていません）。表示を確かめてください。', en: 'That AGV\'s registration has already changed (nothing was changed). Check the display.' });
    case 'notDetached':
      return say({ ja: '切り離しでないので、変えたり消したりできませんでした（何も変えていません）。表示を確かめてください。', en: 'The AGV is not detached, so it could not be changed or deleted (nothing was changed). Check the display.' });
    case 'invalid':
      return invalidText();
    case 'loaded':
      return say({ ja: 'ものを積んだまま止まっているので、消せませんでした（何も変えていません）。積んでいるものを届けるか返してから消してください。', en: 'The AGV is stopped with a load on board, so it could not be deleted (nothing was changed). Deliver or return the load first.' });
    case 'stale':
      return staleText(say({ ja: ' AGV の登録', en: 'the AGV registration' }));
    case 'failed':
      return say({ ja: '保存できたかわかりません。サーバーから応答がないか、走行と配車の片方に書けずに元に戻しました。表示を確かめてください。', en: 'It is unknown whether the change was saved. The server did not respond, or only one of traffic control and dispatching could be updated and it was undone. Check the display.' });
    default:
      throw new Error(`知らない結果です: ${JSON.stringify(result satisfies never)}`);
  }
}

/** 画面から送る、AGV の種類の操作。 */
export type AgvTypeCommand = { readonly kind: 'add' | 'edit'; readonly type: AgvType } | { readonly kind: 'delete'; readonly id: string };

/**
 * 操作の結果（サーバーの FleetEndpoints と同じ言葉）。
 * - saved・deleted：受け付けた。idTaken・nameTaken・notFound・inUse：断った（何も変えていない）。
 * - stale：読んだあとに、ほかの人が AGV の種類を保存していた（何も変えていない）。
 * - failed：片方の DB に書けず元に戻した、応答がない、または思わない応答（やり直さない）。
 */
export type AgvTypeCommandResult = 'saved' | 'deleted' | 'idTaken' | 'nameTaken' | 'notFound' | 'inUse' | 'stale' | 'failed' | Rejection;

export function agvTypeCommandRequest(command: AgvTypeCommand): { readonly path: string; readonly body: Record<string, unknown> } {
  switch (command.kind) {
    case 'add':
      return { path: '/agv-types', body: { ...command.type } };
    case 'edit':
      return { path: `/agv-types/${encodeURIComponent(command.type.id)}/edit`, body: { ...command.type } };
    case 'delete':
      return { path: `/agv-types/${encodeURIComponent(command.id)}/delete`, body: {} };
    default:
      throw new Error(`知らない操作です: ${JSON.stringify(command satisfies never)}`);
  }
}

/**
 * 操作を送る。revision は、AGV の種類の読んだときの版（ダイアログは開いたときの版）。
 * timeoutMs を過ぎても応答がなければ、あきらめて failed にする（やり直さない）。
 */
export async function sendAgvTypeCommand(baseUrl: ServerTarget, command: AgvTypeCommand, revision: string, timeoutMs: number): Promise<AgvTypeCommandResult> {
  const { path, body } = agvTypeCommandRequest(command);
  return postSessionOperation(baseUrl, path, timeoutMs, body, ['saved', 'deleted', 'idTaken', 'nameTaken', 'notFound', 'inUse', 'stale', 'failed'], revisionHeader(revision));
}

/** 画面に出す、操作の結果の知らせ（受け付けたときは null）。 */
export function agvTypeNotice(result: AgvTypeCommandResult): string | null {
  switch (result) {
    case 'forbidden':
      return forbiddenText(say({ ja: 'AGV の種類を変更する', en: 'change AGV types' }));
    case 'saved':
    case 'deleted':
      return null;
    case 'idTaken':
      return say({ ja: 'その ID の種類は、もう登録してあります（何も変えていません）。ほかの ID を入れてください。', en: 'A type with that ID is already registered (nothing was changed). Enter another ID.' });
    case 'nameTaken':
      return say({ ja: 'その名前の種類は、もう登録してあります（何も変えていません）。ほかの名前を入れてください。', en: 'A type with that name is already registered (nothing was changed). Enter another name.' });
    case 'notFound':
      return say({ ja: 'その種類は、もうありません（何も変えていません）。表示を確かめてください。', en: 'That type no longer exists (nothing was changed). Check the display.' });
    case 'inUse':
      return say({ ja: 'その種類を使う AGV があるので、消せませんでした（何も変えていません）。表示を確かめてください。', en: 'Some AGVs use that type, so it could not be deleted (nothing was changed). Check the display.' });
    case 'stale':
      return staleText(say({ ja: ' AGV の種類', en: 'the AGV types' }));
    case 'invalid':
      return invalidText();
    case 'failed':
      return say({ ja: '保存できたかわかりません。サーバーから応答がないか、走行と配車の片方に書けずに元に戻しました。表示を確かめてください。', en: 'It is unknown whether the change was saved. The server did not respond, or only one of traffic control and dispatching could be updated and it was undone. Check the display.' });
    default:
      throw new Error(`知らない結果です: ${JSON.stringify(result satisfies never)}`);
  }
}
