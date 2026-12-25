import { say, sayEach } from '../../../shared/i18n/language';
import type { ServerTarget } from '../../../shared/api/serverTarget';
import { forbiddenText, invalidText, noReplyText, postSessionOperation, type Rejection } from '../../../shared/api/postCommand';
import { parseVersion, type Versioned } from '../../../shared/realtime/versioned';
import { assertRecord, isRecord, oneOf, positive, text } from '../../../shared/api/wire';

/**
 * 消耗品の入れ物（プレート）の一覧（消耗品のスタンダード。docs/domain/host-link.md「消耗品のスタンダード」）。
 * サーバーのハブの <c>containers</c> と同じ形。このシステムは、入れ物の ID と種類と所在だけを持つ（載っている消耗品は知らない）。
 */

/** 入れ物を所在不明にしたわけ。 */
export type ContainerLostReason = 'idMismatch' | 'transferInterrupted' | 'restarted';

/** 入れ物の所在。 */
export type ContainerPlace =
  | { readonly kind: 'station'; readonly serialNumber: string }
  | { readonly kind: 'device'; readonly serialNumber: string }
  | { readonly kind: 'agv'; readonly transportId: number }
  | { readonly kind: 'lost'; readonly lostReason: ContainerLostReason };

/** 1つの入れ物。 */
export interface ContainerData {
  readonly id: string;
  /** 入れ物の種類（プレートの種類）。 */
  readonly kind: string;
  readonly place: ContainerPlace;
}

/** サーバーから届く、入れ物の一覧。変わるたびに番号が進む。 */
export interface ContainersSnapshot extends Versioned {
  readonly containers: readonly ContainerData[];
}

const LOST_REASONS: Readonly<Record<ContainerLostReason, string>> = sayEach({
  idMismatch: { ja: '受け渡しで、約束と違う入れ物の ID が届きました', en: 'an unexpected container ID was reported at the transfer' },
  transferInterrupted: { ja: '受け渡しの途中で、搬送を取りやめました', en: 'the transport was canceled during the transfer' },
  restarted: { ja: 'AGV の中にあったまま、システムを再起動しました', en: 'the system was restarted while it was on an AGV' },
});

function place(value: unknown): ContainerPlace {
  assertRecord(value, '入れ物の所在');
  switch (value.kind) {
    case 'station':
    case 'device':
      return { kind: value.kind, serialNumber: text(value.serialNumber, 'シリアルナンバー') };
    case 'agv':
      return { kind: 'agv', transportId: positive(value.transportId, '積んだ搬送の番号') };
    case 'lost':
      return { kind: 'lost', lostReason: oneOf(value.lostReason, Object.keys(LOST_REASONS) as ContainerLostReason[], '所在不明のわけ') };
    default:
      throw new TypeError(`知らない、入れ物の所在です（${String(value.kind)}）。`);
  }
}

/** サーバーから届いた値を検証して、入れ物の一覧にする。形が正しくなければ例外にする。 */
export function parseContainers(value: unknown): ContainersSnapshot {
  if (!isRecord(value) || !Array.isArray(value.containers)) {
    throw new TypeError('入れ物の一覧の形が正しくありません。');
  }
  return {
    version: parseVersion(value.version, '入れ物の一覧'),
    containers: value.containers.map((item: unknown) => {
      assertRecord(item, '入れ物');
      return { id: text(item.id, '入れ物の ID'), kind: text(item.kind, '入れ物の種類'), place: place(item.place) };
    }),
  };
}

/** 所在の言葉（画面の一覧に出す）。 */
export function containerPlaceText(value: ContainerPlace): string {
  switch (value.kind) {
    case 'station':
      return say({ ja: `ステーション ${value.serialNumber}`, en: `Station ${value.serialNumber}` });
    case 'device':
      return say({ ja: `装置 ${value.serialNumber}`, en: `Device ${value.serialNumber}` });
    case 'agv':
      return say({ ja: `AGV の中（搬送 #${value.transportId}）`, en: `On an AGV (transport #${value.transportId})` });
    case 'lost':
      return say({ ja: `所在不明（${LOST_REASONS[value.lostReason]}）`, en: `Unknown (${LOST_REASONS[value.lostReason]})` });
    default:
      throw new Error(`知らない所在です: ${JSON.stringify(value satisfies never)}`);
  }
}

/** 所在を直せる入れ物か（所在不明か、AGV の中。ワークの所在の手直しと同じ）。 */
export function correctable(value: ContainerPlace): boolean {
  return value.kind === 'lost' || value.kind === 'agv';
}

/** 入れ物の現場の操作（所在を直す、取り除いた）。 */
export type ContainerCommand =
  | { readonly kind: 'place'; readonly container: string; readonly place: { readonly kind: 'station' | 'device'; readonly serialNumber: string } }
  | { readonly kind: 'remove'; readonly container: string };

const SERVER_RESULTS = ['corrected', 'saved', 'notFound', 'notCorrectable', 'placeNotRegistered'] as const;

/** 入れ物の操作の結果。 */
export type ContainerResult = (typeof SERVER_RESULTS)[number] | Rejection | 'failed';

/** 操作を、入れ物の窓口へ送る形（道と中身）にする。 */
export function containerRequest(command: ContainerCommand): { readonly path: string; readonly body: Record<string, unknown> } {
  const id = encodeURIComponent(command.container);
  switch (command.kind) {
    case 'place':
      return { path: `/consumables/containers/${id}/location`, body: { kind: command.place.kind, serialNumber: command.place.serialNumber } };
    case 'remove':
      return { path: `/consumables/containers/${id}/remove`, body: {} };
    default:
      throw new Error(`知らない操作です: ${JSON.stringify(command satisfies never)}`);
  }
}

export async function sendContainerCommand(baseUrl: ServerTarget, command: ContainerCommand, timeoutMs: number): Promise<ContainerResult> {
  const { path, body } = containerRequest(command);
  return postSessionOperation(baseUrl, path, timeoutMs, body, SERVER_RESULTS);
}

/** 画面に出す、操作の結果の知らせ（受け付けたときは null）。 */
export function containerNotice(result: ContainerResult): string | null {
  switch (result) {
    case 'corrected':
    case 'saved':
      return null;
    case 'notCorrectable':
      return say({ ja: 'その入れ物は、所在不明か AGV の中ではないので、所在を直せませんでした（何も変えていません）。表示を確かめてください。', en: 'The container\'s location is not unknown and it is not on an AGV, so its location could not be corrected (nothing was changed). Check the display.' });
    case 'placeNotRegistered':
      return say({ ja: 'そのステーションか装置は、登録にないので、所在を直せませんでした（何も変えていません）。表示を確かめてください。', en: 'That station or device is not registered, so the location could not be corrected (nothing was changed). Check the display.' });
    case 'notFound':
      return say({ ja: 'その入れ物は、もう記録にありません（何も変えていません）。表示を確かめてください。', en: 'That container is no longer in the records (nothing was changed). Check the display.' });
    case 'forbidden':
      return forbiddenText(say({ ja: '入れ物を手直しする', en: 'correct containers' }));
    case 'invalid':
      return invalidText();
    case 'failed':
      return noReplyText();
    default:
      throw new Error(`知らない結果です: ${JSON.stringify(result satisfies never)}`);
  }
}
