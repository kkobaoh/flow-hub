import { say, parseLocalizedText } from '../../../shared/i18n/language';
import { listSeparator } from '../../../shared/i18n/language';
import { getParsed, type ServerTarget } from '../../../shared/api/serverTarget';
import { forbiddenText, invalidText, notFoundText, sendPost, type Rejection } from '../../../shared/api/postCommand';
import type { Rect } from '../drawing';
import type { MapDraft } from '../mapEdit';
import { heading, panelId, type Connection, type Panel, PANEL_TYPES } from '../model';
import { assertRecord, date, flag, int, isRecord, oneOf, records, text } from '../../../shared/api/wire';

/** サーバーから読んだ下書き。 */
export interface MapDraftLoad {
  /** 下書きの番号（保存するときに渡す）。 */
  readonly revision: number;
  /** 下書きを保存した日時。下書きがなく、公開中の版の写しなら null。 */
  readonly savedAt: Date | null;
  /** 公開中の版の番号（まだ公開していなければ 0）。 */
  readonly publishedVersion: number;
  /** 下書き（なければ公開中の版の写し）。どちらもなければ null。 */
  readonly draft: MapDraft | null;
  /** 公開中の版の受け渡しパネルのうち、キャリアの高さの設定があるもの（キーはパネルの ID）。 */
  readonly heights: Readonly<Record<string, CarrierHeight>>;
}

/** 受け渡しパネルごとのキャリアの高さ（版とは別の設定）。 */
export interface CarrierHeight {
  readonly heightMm: number;
  readonly source: 'manual' | 'measured';
  readonly at: Date;
}

/** キャリアの高さを入れた結果。saved なら、今の設定（空にしたら null）も返す。断られたら、そのわけ（Rejection）。 */
export type CarrierHeightOutcome =
  | { readonly result: 'saved'; readonly height: CarrierHeight | null }
  | { readonly result: 'notTransferPanel' | 'noMap' | 'failed' | Rejection };

/** 下書きを保存した結果。stale は、読んだあとにほかの人が保存したか公開した（保存していない）。断られたら、そのわけ（Rejection）。 */
export type MapDraftSaveOutcome = { readonly result: 'saved' | 'stale'; readonly revision: number } | { readonly result: 'failed' | Rejection };

/** 下書きの窓口（保存、検証、公開）が知らない相手（404）で断ったときの文。 */
const unknownDraft = () => notFoundText(say({ ja: 'マップの下書き', en: 'the map draft' }));

const strings = (value: unknown): value is string[] => Array.isArray(value) && value.every((v) => typeof v === 'string');

/** 検証で見つかった問題（サーバーは、言語ごとの文で返す）を、今の画面の言語の文にする。 */
const problemTexts = (problems: readonly unknown[]): readonly string[] => problems.map((problem) => say(parseLocalizedText(problem, '検証で見つかった問題')));

/** サーバーから届いた下書きを検証して、画面の下書きにする（下書きは検証しないので、形だけを確かめる）。外形は、受け渡しパネルの ID をキーにする。 */
export function parseMapDraft(value: unknown): MapDraftLoad {
  assertRecord(value, 'マップの下書き');
  return {
    revision: int(value.revision, '下書きの番号'),
    savedAt: value.savedAt === null ? null : date(value.savedAt, '下書きを保存した日時'),
    publishedVersion: int(value.publishedVersion, '公開中の版の番号'),
    draft: value.draft === null ? null : parseDraft(value.draft),
    heights: Object.fromEntries(records(value.heights, 'キャリアの高さ').map((h) => [text(h.panel, 'キャリアの高さのパネル'), parseHeight(h)])),
  };
}

function parseHeight(value: Record<string, unknown>): CarrierHeight {
  return {
    heightMm: int(value.heightMm, 'キャリアの高さ'),
    source: oneOf(value.source, ['manual', 'measured'] as const, 'キャリアの高さのもと'),
    at: date(value.setAt, 'キャリアの高さを設定した日時'),
  };
}

/** キャリアの高さを入れる（null で設定なしにする。すぐ使う）。応答がなければ failed（やり直さない）。断られたら、そのわけ。 */
export async function saveCarrierHeight(baseUrl: ServerTarget, panel: string, heightMm: number | null, timeoutMs: number): Promise<CarrierHeightOutcome> {
  const outcome = await sendPost<CarrierHeightOutcome>(baseUrl, `/map/carrier-heights/${encodeURIComponent(panel)}`, timeoutMs, { heightMm }, async (response) => {
    const body: unknown = response.ok ? await response.json() : null;
    if (isRecord(body)) {
      if (body.result === 'saved') {
        return { result: 'saved', height: isRecord(body.height) ? parseHeight(body.height) : null };
      }
      if (body.result === 'notTransferPanel' || body.result === 'noMap') {
        return { result: body.result };
      }
    }
    console.warn(`キャリアの高さを保存できませんでした（${response.status}）。`);
    return 'failed';
  });
  return typeof outcome === 'string' ? { result: outcome } : outcome;
}

/** 画面に出す、キャリアの高さの結果の知らせ（保存できたら null）。 */
export function carrierHeightNotice(panel: string, outcome: CarrierHeightOutcome): string | null {
  switch (outcome.result) {
    case 'forbidden':
      return forbiddenText(say({ ja: 'キャリアの高さを変更する', en: 'change carrier heights' }));
    case 'saved':
      return null;
    case 'notTransferPanel':
      return say({ ja: `${panel} は、公開中の版の受け渡しパネルではないので、保存しませんでした（何も変えていません）。表示を確かめてください。`, en: `${panel} is not a transfer panel in the published version, so it was not saved (nothing was changed). Check the display.` });
    case 'noMap':
      return say({ ja: 'まだマップを公開していないので、保存しませんでした（何も変えていません）。先にマップを公開してください。', en: 'No map has been published yet, so it was not saved (nothing was changed). Publish a map first.' });
    case 'invalid':
      return invalidText();
    case 'notFound':
      return notFoundText(say({ ja: `パネル ${panel} `, en: `Panel ${panel}` }), say({ ja: '公開中の版が変わったかもしれません。', en: 'The published version may have changed. ' }));
    case 'failed':
      return say({ ja: 'キャリアの高さを保存できたかわかりません。サーバーから応答がありません。もう一度保存してください（同じ高さで上書きします）。', en: 'It is unknown whether the carrier height was saved. The server did not respond. Save it again (it will be overwritten with the same height).' });
    default:
      throw new Error(`知らない結果です: ${JSON.stringify(outcome satisfies never)}`);
  }
}

function parseDraft(value: unknown): MapDraft {
  assertRecord(value, '下書き');
  const outlines: Record<string, Rect> = {};
  const panels = records(value.panels, 'パネル').map((p): Panel => {
    const id = text(p.id, 'パネルの ID');
    if (isRecord(p.outline)) {
      outlines[id] = {
        x: int(p.outline.xMm, `${id} の外形の左`),
        y: int(p.outline.yMm, `${id} の外形の上`),
        width: int(p.outline.widthMm, `${id} の外形の幅`),
        height: int(p.outline.heightMm, `${id} の外形の奥行き`),
      };
    }
    return {
      id: panelId(id),
      type: oneOf(p.type, PANEL_TYPES, `${id} の種類`),
      hasChargingPin: flag(p.hasChargingPin, `${id} の充電ピンの有無`),
      ...(p.carrierLoweringHeading === null ? {} : { carrierLoweringHeading: heading(int(p.carrierLoweringHeading, `${id} のキャリアを下ろす角度`)) }),
      column: int(p.column, `${id} の列`),
      row: int(p.row, `${id} の行`),
      crossOffsetMm: { x: int(p.crossOffsetEastMm, `${id} の十字のずれ`), y: int(p.crossOffsetSouthMm, `${id} の十字のずれ`) },
    };
  });
  const connections = records(value.connections, 'つながり').map(
    (c): Connection => ({
      from: panelId(text(c.from, 'つながりの元')),
      to: panelId(text(c.to, 'つながりの先')),
      distanceMm: int(c.distanceMm, 'つながりの距離'),
      heading: heading(int(c.heading, 'つながりの向き')),
      oneWay: c.oneWay === true,
    }),
  );
  return { layout: { panelSizeMm: int(value.panelSizeMm, 'パネルの一辺'), panels, connections }, outlines };
}

/** 画面の下書きを、サーバーへ送る形にする。 */
export function toWireDraft(draft: MapDraft): Record<string, unknown> {
  return {
    panelSizeMm: draft.layout.panelSizeMm,
    panels: draft.layout.panels.map((p) => {
      const outline = draft.outlines[p.id];
      return {
        id: p.id,
        type: p.type,
        hasChargingPin: p.hasChargingPin,
        carrierLoweringHeading: p.carrierLoweringHeading ?? null,
        column: p.column,
        row: p.row,
        crossOffsetEastMm: p.crossOffsetMm.x,
        crossOffsetSouthMm: p.crossOffsetMm.y,
        outline: outline === undefined ? null : { xMm: outline.x, yMm: outline.y, widthMm: outline.width, heightMm: outline.height },
      };
    }),
    connections: draft.layout.connections.map((c) => ({ from: c.from, to: c.to, distanceMm: c.distanceMm, heading: c.heading, oneWay: c.oneWay })),
  };
}

/** 下書きを読む。timeoutMs を過ぎても応答がないか、形が正しくなければ failed（やり直さない）。 */
export function loadMapDraft(baseUrl: ServerTarget, timeoutMs: number): Promise<MapDraftLoad | 'failed'> {
  return getParsed(baseUrl, '/map/draft', timeoutMs, parseMapDraft, say({ ja: 'マップの下書き', en: 'the map draft' }));
}

const SAVE_RESULTS: ReadonlySet<'saved' | 'stale'> = new Set(['saved', 'stale'] as const);

/** 下書きを保存する（読んだときの番号を渡す）。応答がなければ failed（やり直さない）。断られたら、そのわけ。 */
export async function saveMapDraft(baseUrl: ServerTarget, revision: number, draft: MapDraft, timeoutMs: number): Promise<MapDraftSaveOutcome> {
  const outcome = await sendPost<MapDraftSaveOutcome>(baseUrl, '/map/draft', timeoutMs, { revision, draft: toWireDraft(draft) }, async (response) => {
    const body: unknown = response.ok ? await response.json() : null;
    if (isRecord(body) && typeof body.result === 'string' && (SAVE_RESULTS as ReadonlySet<string>).has(body.result) && typeof body.revision === 'number') {
      return { result: body.result as 'saved' | 'stale', revision: body.revision };
    }
    console.warn(`マップの下書きを保存できませんでした（${response.status}）。`);
    return 'failed';
  });
  return typeof outcome === 'string' ? { result: outcome } : outcome;
}

/** 検証できなかったとき（応答がない、思わない応答）に、問題の代わりに出す文。公開できないようにするため、問題として扱う。 */
export const VALIDATION_FAILED = { ja: '検証できませんでした。サーバーから応答がありません。もう一度確かめてください。', en: 'Validation failed. The server did not respond. Try again.' };

/**
 * 下書きをサーバーで検証し、見つかった問題を返す（保存はしない）。検証できなければ、そのことを問題として返す（やり直さない）。
 * 断られたら、そのわけの文を問題として返す（公開できないようにするため）。
 */
export async function validateMapDraft(baseUrl: ServerTarget, draft: MapDraft, timeoutMs: number): Promise<readonly string[]> {
  const outcome = await sendPost<readonly string[]>(baseUrl, '/map/draft/validate', timeoutMs, { draft: toWireDraft(draft) }, async (response) => {
    const body: unknown = response.ok ? await response.json() : null;
    if (isRecord(body) && Array.isArray(body.problems)) {
      return problemTexts(body.problems);
    }
    console.warn(`マップの下書きを検証できませんでした（${response.status}）。`);
    return 'failed';
  });
  switch (outcome) {
    case 'forbidden':
      return [say({ ja: 'マップを検証する権限がありません。', en: 'You do not have permission to validate the map.' })];
    case 'invalid':
      return [invalidText()];
    case 'notFound':
      return [unknownDraft()];
    case 'failed':
      return [say(VALIDATION_FAILED)];
    default:
      return outcome;
  }
}

/**
 * 下書きを公開した結果（サーバーの MapDraftEndpoints と同じ言葉）。
 * - published：公開して、すぐにその版に切り替えた（agvs は、切り離しにした AGV）。
 * - stale・running・agvMoving（agvs は走っている AGV）・problems（検証の問題）：公開していない。
 * - failed：応答がない、または思わない応答（公開したかわからない。やり直さない）。
 */
export type MapPublishOutcome =
  | { readonly result: 'published'; readonly version: number; readonly agvs: readonly string[] }
  | { readonly result: 'noSavedDraft' | 'stale' | 'running' | 'failed' | Rejection }
  | { readonly result: 'agvMoving'; readonly agvs: readonly string[] }
  | { readonly result: 'problems'; readonly problems: readonly string[] };

/** 下書きを公開する（読んだときの番号を渡す）。応答がなければ failed（やり直さない）。断られたら、そのわけ。 */
export async function publishMapDraft(baseUrl: ServerTarget, revision: number, draft: MapDraft | null, timeoutMs: number): Promise<MapPublishOutcome> {
  const body = draft === null ? { revision } : { revision, draft: toWireDraft(draft) };
  const outcome = await sendPost<MapPublishOutcome>(baseUrl, '/map/draft/publish', timeoutMs, body, readPublished);
  return typeof outcome === 'string' ? { result: outcome } : outcome;
}

/** 公開の応答を読む（思わない応答なら failed）。 */
async function readPublished(response: Response): Promise<MapPublishOutcome | 'failed'> {
  const body: unknown = response.ok ? await response.json() : null;
  if (isRecord(body) && Array.isArray(body.problems) && strings(body.agvs)) {
    switch (body.result) {
      case 'published':
        return { result: 'published', version: int(body.version, '公開した版の番号'), agvs: body.agvs };
      case 'noSavedDraft':
      case 'stale':
      case 'running':
        return { result: body.result };
      case 'agvMoving':
        return { result: 'agvMoving', agvs: body.agvs };
      case 'problems':
        return { result: 'problems', problems: problemTexts(body.problems) };
      default:
        break;
    }
  }
  console.warn(`マップの下書きを公開できたかわかりません（${response.status}）。`);
  return 'failed';
}

/** 画面に出す、公開の結果の知らせ（公開できたら null）。 */
export function mapPublishNotice(outcome: MapPublishOutcome): string | null {
  switch (outcome.result) {
    case 'forbidden':
      return forbiddenText(say({ ja: 'マップを公開する', en: 'publish the map' }));
    case 'published':
      return null;
    case 'noSavedDraft':
      return say({ ja: '保存済みの共有下書きがないので、公開しませんでした（何も変えていません）。編集担当者が保存すると公開できます。', en: 'There is no saved shared draft, so the map was not published (nothing was changed). It can be published after someone with editing permission saves one.' });
    case 'stale':
      return say({ ja: '読んだあとに、ほかの人が下書きを保存したか公開したので、公開しませんでした（何も変えていません）。「サーバーから読み直す」で読み直してください。', en: 'Someone else saved the draft or published it after you loaded it, so the map was not published (nothing was changed). Use "Reload from server".' });
    case 'running':
      return say({ ja: '運転中なので、公開しませんでした（何も変えていません）。運転状態を停止にしてから、公開してください。', en: 'The system is running, so the map was not published (nothing was changed). Stop the system, then publish.' });
    case 'agvMoving':
      return say({ ja: `${outcome.agvs.join(listSeparator())} が走っているか、途中で止まって指示が残っているので、公開しませんでした（何も変えていません）。走り終えるか、位置リセットしてから、公開してください。`, en: `${outcome.agvs.join(listSeparator())} are moving, or stopped partway with instructions remaining, so the map was not published (nothing was changed). Publish after they finish or their positions are reset.` });
    case 'problems':
      return say({ ja: `公開しませんでした。${outcome.problems.join(' ')}`, en: `The map was not published. ${outcome.problems.join(' ')}` });
    case 'invalid':
      return invalidText();
    case 'notFound':
      return unknownDraft();
    case 'failed':
      return say({ ja: '公開できたかわかりません。サーバーから応答がありません。「サーバーから読み直す」で、公開中の版を確かめてください。', en: 'It is unknown whether the map was published. The server did not respond. Use "Reload from server" to check the published version.' });
    default:
      throw new Error(`知らない結果です: ${JSON.stringify(outcome satisfies never)}`);
  }
}

/** 画面に出す、下書きの保存の結果の知らせ（保存できたら null）。 */
export function mapDraftNotice(outcome: MapDraftSaveOutcome): string | null {
  switch (outcome.result) {
    case 'forbidden':
      return forbiddenText(say({ ja: 'マップの下書きを保存する', en: 'save the map draft' }));
    case 'saved':
      return null;
    case 'stale':
      return say({ ja: '読んだあとに、ほかの人が下書きを保存したか公開したので、保存しませんでした（何も変えていません）。「サーバーから読み直す」で読み直してください。', en: 'Someone else saved the draft or published it after you loaded it, so it was not saved (nothing was changed). Use "Reload from server".' });
    case 'invalid':
      return invalidText();
    case 'notFound':
      return unknownDraft();
    case 'failed':
      return say({ ja: '下書きを保存できたかわかりません。サーバーから応答がありません。もう一度保存してください（保存できていたときは、読んだあとに変わったとして断られるので、「サーバーから読み直す」で確かめてください）。', en: 'It is unknown whether the draft was saved. The server did not respond. Save it again (if it had been saved, you will be told it changed after loading; then check with "Reload from server").' });
    default:
      throw new Error(`知らない結果です: ${JSON.stringify(outcome satisfies never)}`);
  }
}

