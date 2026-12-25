import { say, sayEach } from '../../../shared/i18n/language';
import type { ServerTarget } from '../../../shared/api/serverTarget';
import { forbiddenText, invalidText, noReplyText, notFoundText, postSessionOperation, type Rejection } from '../../../shared/api/postCommand';
import { parseVersion, type Versioned } from '../../../shared/realtime/versioned';
import { readWorkForm, type WorkForm } from '../workConfig';
import { assertRecord, count, date, flag, isRecord, oneOf, positive, text, texts } from '../../../shared/api/wire';

/** 指定が済んだワークの、レシピ・サイズ・優先度と進み具合。 */
export interface WorkDesignation {
  readonly recipe: string;
  readonly size: string;
  /** 優先度の順位（1 が一番先）。順位なしは null。 */
  readonly priority: number | null;
  readonly completedSteps: number;
  readonly totalSteps: number;
}

/** ワークの所在（ローダーの上か、装置の上。装置の上では、加工中か加工が終わったか）。 */
export type WorkLocation =
  | { readonly kind: 'loader'; readonly loader: string }
  | { readonly kind: 'device'; readonly device: string; readonly phase: DevicePhase }
  | { readonly kind: 'agv'; readonly transport: number }
  | { readonly kind: 'unknown'; readonly reason: WorkLostReason };

/**
 * 装置の上のワークの段階（加工中、加工が終わった、要確認）。
 * notTracked は、加工の段階を見ていない（ワークの搬送が上位と連携しているとき。中身は上位が持ち、扱うのは ID と場所だけ。
 * docs/domain/host-link.md「モードごとの原則に合わせて決めたこと」の 2）。場所だけを出す。要確認は、上位と連携していても届く。
 */
export type DevicePhase = 'processing' | 'finished' | 'needsCheck' | 'notTracked';

/** 段階の言葉（場所だけのときは、付けない）。 */
const DEVICE_PHASES: Readonly<Record<DevicePhase, string | null>> = sayEach({ processing: { ja: '加工中', en: 'processing' }, finished: { ja: '加工が終わった', en: 'processing finished' }, needsCheck: { ja: '要確認', en: 'needs checking' }, notTracked: null });

function deviceText(device: string, phase: DevicePhase): string {
  const label = DEVICE_PHASES[phase];
  return label === null ? say({ ja: `装置 ${device}`, en: `Device ${device}` }) : say({ ja: `装置 ${device}（${label}）`, en: `Device ${device} (${label})` });
}

/** 所在がわからなくなったわけ。 */
export type WorkLostReason = 'idMismatch' | 'transferInterrupted' | 'restartedOnAgv';

const LOST_REASONS: Readonly<Record<WorkLostReason, string>> = sayEach({
  idMismatch: { ja: '受け渡しで違う ID が届いた', en: 'an unexpected ID was reported at the transfer' },
  transferInterrupted: { ja: '受け渡しの途中で取りやめた', en: 'canceled during the transfer' },
  restartedOnAgv: { ja: 'AGV の中のまま再起動した', en: 'restarted while on an AGV' },
});

/** 画面に出す、所在の文。 */
export function locationText(location: WorkLocation): string {
  switch (location.kind) {
    case 'loader':
      return say({ ja: `ローダー ${location.loader}`, en: `Loader ${location.loader}` });
    case 'device':
      return deviceText(location.device, location.phase);
    case 'agv':
      return say({ ja: `AGV の中（搬送 #${location.transport}）`, en: `On an AGV (transport #${location.transport})` });
    case 'unknown':
      return say({ ja: `所在不明（${LOST_REASONS[location.reason]}）`, en: `Unknown (${LOST_REASONS[location.reason]})` });
    default:
      throw new Error(`知らない所在です: ${JSON.stringify(location satisfies never)}`);
  }
}

/** 画面に出す、進み具合の文（指定を待っている、次の工程、すべての工程が終わった）。 */
export function progressText(designation: WorkDesignation | null): string {
  if (designation === null) {
    return say({ ja: '指定を待っている', en: 'Waiting for designation' });
  }
  return designation.completedSteps >= designation.totalSteps
    ? say({ ja: `全 ${designation.totalSteps} 工程が終わった`, en: `All ${designation.totalSteps} steps finished` })
    : say({ ja: `工程 ${designation.completedSteps + 1} / 全 ${designation.totalSteps}`, en: `Step ${designation.completedSteps + 1} of ${designation.totalSteps}` });
}

/** ワークの入庫のもと：入庫したローダーか、上位が「その上にある」と知らせた装置。 */
export interface WorkEntrySource {
  readonly kind: 'loader' | 'device';
  readonly serialNumber: string;
}

/** 画面に出す、入庫のもとの文。 */
export function entrySourceText(source: WorkEntrySource): string {
  switch (source.kind) {
    case 'loader':
      return say({ ja: `ローダー ${source.serialNumber}`, en: `Loader ${source.serialNumber}` });
    case 'device':
      return say({ ja: `装置 ${source.serialNumber}（上位の知らせ）`, en: `Device ${source.serialNumber} (reported by the host system)` });
    default:
      throw new Error(`知らない入庫のもとです: ${JSON.stringify(source.kind satisfies never)}`);
  }
}

/**
 * ワーク1個。designation が null なら、指定がない：指定を待っているか、ワークの中身を上位が持っている
 * （どちらかは、一覧の contentsHeldByHost で決まる。1つの一覧に、両方は混ざらない）。
 */
export interface WorkView {
  readonly id: string;
  /** 仮の ID か（本当の ID に直せる）。 */
  readonly temporary: boolean;
  readonly location: WorkLocation;
  readonly form: WorkForm;
  readonly entrySource: WorkEntrySource;
  readonly designation: WorkDesignation | null;
  readonly enteredAt: Date;
  readonly waitingSince: Date;
}

/** 上位が入庫の前に指定して、サーバーが覚えている指定（まだ当てていない。入庫したら当てる）。 */
export interface PendingDesignation {
  readonly work: string;
  readonly recipe: string;
  readonly size: string;
  /** 優先度の順位（1 が一番先）。順位なしは null。 */
  readonly priority: number | null;
  readonly receivedAt: Date;
}

/** サーバーから届く、ワークの一覧（「ワーク」の画面）。変わるたびに番号が進む。 */
export interface WorksSnapshot extends Versioned {
  /** ワーク（ID の順）。 */
  readonly works: readonly WorkView[];
  /** 指定に使えるレシピの名前。 */
  readonly recipes: readonly string[];
  /** 指定に使えるサイズ。 */
  readonly sizes: readonly string[];
  /** 所在を直すときに選べるローダー（設定のあるもの）。 */
  readonly loaders: readonly string[];
  /** 所在を直すときに選べる装置（ワークを扱うもの）。 */
  readonly devices: readonly string[];
  /** 入庫したワークに指定するのはだれか（設定。heldByHost は、ワークの中身を上位が持つので、指定そのものがない）。画面で指定できるかは、screenDesignation で決める。 */
  readonly designationSource: WorkDesignationSource;
  /** 画面からの入庫の指定を、どう扱うか。「指定する」を出すかは、これで決める（designationSource では決めない）。 */
  readonly screenDesignation: ScreenDesignation;
  /**
   * ワークの中身（段階、レシピ、サイズ、優先度、工程の数、装置の上の加工の段階）を上位が持っていて、サーバーが送っていないか
   * （ワークの搬送が上位と連携しているとき）。true なら、どのワークも指定がなく、レシピとサイズの一覧は空で届く。
   */
  readonly contentsHeldByHost: boolean;
  /** 上位が入庫の前に指定して、覚えている指定（受けた順。上位とつなぐインテグレーテッドのほかでは、空）。 */
  readonly pendingDesignations: readonly PendingDesignation[];
}

/** ワークの一覧に付いてくる、入庫の指定をするもと（サーバーの言葉）。 */
export type WorkDesignationSource = 'screen' | 'upstream' | 'heldByHost';

/**
 * 画面からの入庫の指定の扱い（サーバーの言葉。docs/domain/host-link.md「画面からの指定と、入庫の指定をするもと」）。
 * - onScreen：画面で指定する。
 * - byHost：上位システムが指定するので、画面からは指定しない（ワークの中身を上位が持つときも）。
 * - standingIn：上位システムが指定する現場だが、上位の代わりに画面で指定できる（上位との通信が切れているあいだ、または、上位とつないでいない設定のとき）。
 */
export type ScreenDesignation = 'onScreen' | 'byHost' | 'standingIn';

/** 異常のワーク（所在不明、AGV の中、装置の上で要確認）か。所在を直せるのは、このワークだけ。 */
export function isAbnormal(work: WorkView): boolean {
  return work.location.kind === 'unknown' || work.location.kind === 'agv' || (work.location.kind === 'device' && work.location.phase === 'needsCheck');
}

/** 所在を直すときの所在（ローダーの上か、装置の上で加工中・加工が終わった）。 */
export type CorrectedPlace =
  | { readonly kind: 'loader'; readonly loader: string }
  | { readonly kind: 'device'; readonly device: string; readonly phase: 'processing' | 'finished' };

/**
 * ワークの搬送が上位と連携しているときに、所在を直すときの所在（ローダーの上か、装置の上）。
 * レシピを持たないので、加工の段階と終わった工程の数は持たない（docs/domain/host-link.md「上位と連携するときの画面」の「所在の手直し」）。
 */
export interface CorrectedPlaceOnly {
  readonly kind: 'loader' | 'device';
  readonly serialNumber: string;
}

function locationOf(value: unknown, id: string): WorkLocation {
  if (isRecord(value) && value.kind === 'loader') {
    return { kind: 'loader', loader: text(value.loader, `ワーク ${id} の所在のローダー`) };
  }
  if (isRecord(value) && value.kind === 'device' && typeof value.phase === 'string' && value.phase in DEVICE_PHASES) {
    return { kind: 'device', device: text(value.device, `ワーク ${id} の所在の装置`), phase: value.phase as DevicePhase };
  }
  if (isRecord(value) && value.kind === 'agv' && typeof value.transport === 'number' && Number.isInteger(value.transport) && value.transport >= 1) {
    return { kind: 'agv', transport: value.transport };
  }
  if (isRecord(value) && value.kind === 'unknown' && typeof value.reason === 'string' && value.reason in LOST_REASONS) {
    return { kind: 'unknown', reason: value.reason as WorkLostReason };
  }
  throw new TypeError(`ワーク ${id} の所在が正しくありません。`);
}

function entrySourceOf(value: unknown, id: string): WorkEntrySource {
  if (isRecord(value) && (value.kind === 'loader' || value.kind === 'device')) {
    return { kind: value.kind, serialNumber: text(value.serialNumber, `ワーク ${id} の入庫のもとのシリアルナンバー`) };
  }
  throw new TypeError(`ワーク ${id} の入庫のもとが正しくありません。`);
}

/**
 * ワーク1個を読む。contentsHeldByHost（一覧の印）が true なら、どのワークも段階は heldByHost（中身を送らない）、
 * false なら awaiting か designated でなければならない（食い違っていれば、読めない様子として例外にする）。
 */
function workOf(value: unknown, contentsHeldByHost: boolean): WorkView {
  assertRecord(value, 'ワーク');
  const id = text(value.id, 'ワークの ID');
  const location = locationOf(value.location, id);
  const stage = oneOf(value.stage, ['awaiting', 'designated', 'heldByHost'] as const, `ワーク ${id} の進み具合`);
  if ((stage === 'heldByHost') !== contentsHeldByHost) {
    throw new TypeError(`ワーク ${id} の進み具合（${stage}）が、ワークの中身を上位が持つかの印と合いません。`);
  }
  const priority = priorityOf(value.priority, id);
  return {
    id,
    temporary: flag(value.temporary, `ワーク ${id} の、仮の ID かどうか`),
    location,
    form: readWorkForm(value.form, `ワーク ${id} の形`),
    entrySource: entrySourceOf(value.entrySource, id),
    designation:
      stage !== 'designated'
        ? null
        : {
            recipe: text(value.recipe, `ワーク ${id} のレシピ`),
            size: text(value.size, `ワーク ${id} のサイズ`),
            priority,
            completedSteps: count(value.completedSteps, `ワーク ${id} の終わった工程の数`),
            totalSteps: count(value.totalSteps, `ワーク ${id} の工程の数`),
          },
    enteredAt: date(value.enteredAt, `ワーク ${id} を入庫した時刻`),
    waitingSince: date(value.waitingSince, `ワーク ${id} の待ち始めた時刻`),
  };
}

/** 優先度の順位（1 以上の整数）を読む。順位なし（null か、項目がない）は null。 */
function priorityOf(value: unknown, work: string): number | null {
  return value === null || value === undefined ? null : positive(value, `ワーク ${work} の優先度`);
}

/** 覚えている入庫の前の指定を読む。項目がなければ（項目を足す前のサーバー）、ないものとする。 */
function pendingOf(value: unknown): readonly PendingDesignation[] {
  if (value === undefined) {
    return [];
  }
  if (!Array.isArray(value)) {
    throw new TypeError('覚えている入庫の前の指定の形が正しくありません。');
  }
  return value.map((item: unknown) => {
    assertRecord(item, '覚えている入庫の前の指定');
    const work = text(item.work, '入庫の前の指定のワークの ID');
    return {
      work,
      recipe: text(item.recipe, `ワーク ${work} のレシピ`),
      size: text(item.size, `ワーク ${work} のサイズ`),
      priority: priorityOf(item.priority, work),
      receivedAt: date(item.receivedAt, `ワーク ${work} の指定を受けた時刻`),
    };
  });
}

/** サーバーから届いた値を検証して、ワークの一覧にする。形が正しくなければ例外にする。 */
export function parseWorks(value: unknown): WorksSnapshot {
  if (!isRecord(value) || !Array.isArray(value.works)) {
    throw new TypeError('ワークの一覧の形が正しくありません。');
  }
  const contentsHeldByHost = contentsFlag(value.contentsHeldByHost);
  const designationSource = designationSourceOf(value.designationSource);
  if ((designationSource === 'heldByHost') !== contentsHeldByHost) {
    throw new TypeError(`入庫の指定をするもと（${designationSource}）が、ワークの中身を上位が持つかの印と合いません。`);
  }
  return {
    version: parseVersion(value.version, 'ワークの一覧'),
    works: value.works.map((w: unknown) => workOf(w, contentsHeldByHost)),
    recipes: texts(value.recipes, 'レシピ'),
    sizes: texts(value.sizes, 'サイズ'),
    loaders: texts(value.loaders, 'ローダー'),
    devices: texts(value.devices, '装置'),
    designationSource,
    screenDesignation: screenDesignationOf(value.screenDesignation, designationSource),
    contentsHeldByHost,
    pendingDesignations: pendingOf(value.pendingDesignations),
  };
}

/**
 * 画面からの入庫の指定の扱いを読む。項目がなければ（項目を足す前のサーバー）、入庫の指定をするもとから、今までどおりに決める
 * （画面なら画面で指定する、ほかは指定しない。「上位の代わりに指定できる」とは、推測で決めない）。
 * 入庫の指定をするもとと食い違う値（画面の現場なのに指定しない、上位の現場・中身を上位が持つのに画面で指定する、など）は、読めない様子として例外にする。
 */
function screenDesignationOf(value: unknown, source: WorkDesignationSource): ScreenDesignation {
  if (value === undefined) {
    return source === 'screen' ? 'onScreen' : 'byHost';
  }
  if (value !== 'onScreen' && value !== 'byHost' && value !== 'standingIn') {
    throw new TypeError(`画面からの入庫の指定の扱いが正しくありません（${String(value)}）。`);
  }
  const fits = source === 'screen' ? value === 'onScreen' : source === 'upstream' ? value !== 'onScreen' : value === 'byHost';
  if (!fits) {
    throw new TypeError(`画面からの入庫の指定の扱い（${value}）が、入庫の指定をするもと（${source}）と合いません。`);
  }
  return value;
}

/** ワークの中身を上位が持つかの印。項目がなければ（印を足す前のサーバー）、持たない（今までどおり、中身が届く）ものとみなす。 */
function contentsFlag(value: unknown): boolean {
  return value === undefined ? false : flag(value, 'ワークの中身を上位が持つかの印');
}

function designationSourceOf(value: unknown): WorkDesignationSource {
  return oneOf(value, ['screen', 'upstream', 'heldByHost'] as const, '入庫の指定をするもと');
}

/** 画面から送る、ワークの操作。優先度は順位（1 以上）か、順位なしの null。 */
export type WorkCommand =
  | { readonly kind: 'designate'; readonly work: string; readonly recipe: string; readonly size: string; readonly priority: number | null }
  | { readonly kind: 'priority'; readonly work: string; readonly priority: number | null }
  | { readonly kind: 'rename'; readonly work: string; readonly id: string }
  | { readonly kind: 'remove'; readonly work: string }
  | { readonly kind: 'location'; readonly work: string; readonly place: CorrectedPlace; readonly completedSteps: number }
  | { readonly kind: 'place'; readonly work: string; readonly place: CorrectedPlaceOnly }
  | { readonly kind: 'retryProcessing'; readonly work: string };

const SERVER_RESULTS = [
  'designated',
  'saved',
  'notFound',
  'alreadyDesignated',
  'recipeNotFound',
  'sizeNotFound',
  'inputFormMismatch',
  'outputFormMismatch',
  'notDesignated',
  'notTemporary',
  'alreadyRegistered',
  'corrected',
  'notAbnormal',
  'placeNotConfigured',
  'stepsOutOfRange',
  'doesNotFitRecipe',
  'accepted',
  'refused',
  'noReply',
  'notNeedsCheck',
  'entrySourceNotLoader',
  'hostRole',
] as const;

/** 操作の結果（サーバーの WorkEndpoints と同じ言葉）。forbidden・notFound・invalid は断られた（403・404・400）、failed は応答がない。 */
export type WorkResult = (typeof SERVER_RESULTS)[number] | Rejection | 'failed';

const segment = encodeURIComponent;

export function workRequest(command: WorkCommand): { readonly path: string; readonly body: Record<string, unknown> } {
  const priority = (p: number | null) => (p === null ? {} : { priority: p });
  switch (command.kind) {
    case 'designate':
      return { path: `/works/${segment(command.work)}/designate`, body: { recipe: command.recipe, size: command.size, ...priority(command.priority) } };
    case 'priority':
      return { path: `/works/${segment(command.work)}/priority`, body: priority(command.priority) };
    case 'rename':
      return { path: `/works/${segment(command.work)}/rename`, body: { id: command.id } };
    case 'remove':
      return { path: `/works/${segment(command.work)}/remove`, body: {} };
    case 'location':
      return {
        path: `/works/${segment(command.work)}/location`,
        body:
          command.place.kind === 'loader'
            ? { kind: 'loader', serialNumber: command.place.loader, completedSteps: command.completedSteps }
            : { kind: 'device', serialNumber: command.place.device, phase: command.place.phase, completedSteps: command.completedSteps },
      };
    case 'place':
      // 上位と連携しているときは、所在だけを送る（加工の段階や終わった工程の数を添えると、サーバーが 400 で断る）
      return { path: `/works/${segment(command.work)}/location`, body: { kind: command.place.kind, serialNumber: command.place.serialNumber } };
    case 'retryProcessing':
      return { path: `/works/${segment(command.work)}/retry-processing`, body: {} };
    default:
      throw new Error(`知らない操作です: ${JSON.stringify(command satisfies never)}`);
  }
}

/** 操作を送る。timeoutMs を過ぎても応答がなければ、あきらめて failed にする（やり直さない）。 */
export async function sendWorkCommand(baseUrl: ServerTarget, command: WorkCommand, timeoutMs: number): Promise<WorkResult> {
  const { path, body } = workRequest(command);
  return postSessionOperation(baseUrl, path, timeoutMs, body, SERVER_RESULTS);
}

/**
 * 画面に出す、操作の結果の知らせ（受け付けたときは null）。
 * 加工のリクエストの出し直しは、装置が受けたことも出す（結果を出す決まり。docs/screens.md「10 ワーク」）。
 */
export function workNotice(result: WorkResult, kind?: WorkCommand['kind']): string | null {
  switch (result) {
    case 'accepted':
      return kind === 'retryProcessing' ? say({ ja: '装置が、加工のリクエストを受けました。加工が始まるのを待ちます。', en: 'The device accepted the processing request. Waiting for processing to start.' }) : null;
    case 'designated':
    case 'saved':
    case 'corrected':
      return null;
    case 'notAbnormal':
      return say({ ja: 'そのワークは、所在不明・AGV の中・要確認ではないので、所在を直せませんでした（何も変えていません）。表示を確かめてください。', en: 'The workpiece\'s location is not unknown, it is not on an AGV and it does not need checking, so its location could not be corrected (nothing was changed). Check the display.' });
    case 'placeNotConfigured':
      return say({ ja: 'そのローダーか装置に、ワークの設定がないので、所在を直せませんでした（何も変えていません）。表示を確かめてください。', en: 'That loader or device has no workpiece settings, so the location could not be corrected (nothing was changed). Check the display.' });
    case 'stepsOutOfRange':
      return say({ ja: '終わった工程の数が、0 からレシピの工程の数までにないので、所在を直せませんでした（何も変えていません）。0 からレシピの工程の数までで入れてください。', en: 'The number of finished steps is not between 0 and the number of steps in the recipe, so the location could not be corrected (nothing was changed). Enter a number in that range.' });
    case 'doesNotFitRecipe':
      return say({ ja: '所在と終わった工程の数が、レシピと合わないので、直せませんでした（何も変えていません）。加工中なら次の工程の装置、加工が終わったなら最後に終えた工程の装置、ローダーなら工程がないか、すべて終わったときの数で入れてください。', en: 'The location and the number of finished steps do not fit the recipe, so it could not be corrected (nothing was changed). Use the device of the next step if processing, the device of the last finished step if processing finished, or, for a loader, a count of zero steps or all steps finished.' });
    case 'refused':
      return say({ ja: '装置が、加工のリクエストを断りました。ワークは要確認のままです。装置を確かめてください。', en: 'The device refused the processing request. The workpiece still needs checking. Check the device.' });
    case 'noReply':
      return say({ ja: '装置から、加工のリクエストの返事がありませんでした。ワークは要確認のままです。装置を確かめてください。', en: 'The device did not answer the processing request. The workpiece still needs checking. Check the device.' });
    case 'hostRole':
      // 上位の役割の操作を断った。指定は、上位が指定する現場で、上位とつながり直した直後に入れ違いに送ったときにも届く
      return kind === 'designate'
        ? say({ ja: 'この現場では、入庫したワークへの指定は上位システムが行います。画面からは指定できません（何も変えていません）。表示を確かめてください。', en: 'At this site, the host system makes designations for received workpieces. They cannot be made from the screen (nothing was changed). Check the display.' })
        : say({ ja: 'この現場では、その操作は上位システムが行います。画面からはできません（何も変えていません）。表示を確かめてください。', en: 'At this site, the host system does that operation. It is not available from the screen (nothing was changed). Check the display.' });
    case 'notNeedsCheck':
      return say({ ja: 'そのワークは、装置の上で要確認ではないので、出し直せませんでした（何も変えていません）。表示を確かめてください。', en: 'The workpiece is not on a device needing a check, so the request could not be resent (nothing was changed). Check the display.' });
    case 'notFound':
      return notFoundText(say({ ja: 'そのワーク', en: 'That workpiece' }));
    case 'alreadyDesignated':
      return say({ ja: 'そのワークは、もう指定してあります（何も変えていません）。表示を確かめてください。', en: 'That workpiece already has a designation (nothing was changed). Check the display.' });
    case 'recipeNotFound':
      return say({ ja: 'そのレシピが見つかりませんでした（何も変えていません）。消耗品の構成の画面で確かめてください。', en: 'That recipe was not found (nothing was changed). Check the consumable configuration screen.' });
    case 'sizeNotFound':
      return say({ ja: 'そのサイズが見つかりませんでした（何も変えていません）。消耗品の構成の画面で確かめてください。', en: 'That size was not found (nothing was changed). Check the consumable configuration screen.' });
    case 'inputFormMismatch':
      return say({ ja: 'レシピの最初の工程の装置が受け取る形が、ワークの形と合わないので、指定できませんでした（何も変えていません）。ほかのレシピを選んでください。', en: 'The input shape of the device in the first step does not match the workpiece shape, so it could not be designated (nothing was changed). Choose another recipe.' });
    case 'outputFormMismatch':
      return say({ ja: 'レシピの最後の工程の装置が出す形が、入庫したローダーの出庫する形と合わない（出庫は入庫したローダーへ戻します）ので、指定できませんでした（何も変えていません）。ほかのレシピを選んでください。', en: 'The output shape of the device in the last step does not match the shipping shape of the loader it was received at (it is shipped back to that loader), so it could not be designated (nothing was changed). Choose another recipe.' });
    case 'entrySourceNotLoader':
      return say({ ja: 'ローダーから入庫したワークではない（上位が、装置の上にあると知らせた）ので、出庫先が決まらず、指定できませんでした（何も変えていません）。表示を確かめてください。', en: 'The workpiece was not received at a loader (the host system reported it on a device), so it has no shipping destination and could not be designated (nothing was changed). Check the display.' });
    case 'notDesignated':
      return say({ ja: 'そのワークは、まだ指定を待っているので、優先度を変えられませんでした（何も変えていません）。先に指定してください。', en: 'That workpiece is still waiting for a designation, so its priority could not be changed (nothing was changed). Designate it first.' });
    case 'notTemporary':
      return say({ ja: '仮の ID のワークではないので、ID を直せませんでした（何も変えていません）。表示を確かめてください。', en: 'That workpiece does not have a temporary ID, so its ID could not be corrected (nothing was changed). Check the display.' });
    case 'alreadyRegistered':
      return say({ ja: 'その ID のワークが、もうあります（何も変えていません）。ほかの ID を入れてください。', en: 'A workpiece with that ID already exists (nothing was changed). Enter another ID.' });
    case 'forbidden':
      return forbiddenText(say({ ja: 'ワークを操作する', en: 'operate on workpieces' }));
    case 'invalid':
      return invalidText();
    case 'failed':
      return noReplyText();
    default:
      throw new Error(`知らない結果です: ${JSON.stringify(result satisfies never)}`);
  }
}
