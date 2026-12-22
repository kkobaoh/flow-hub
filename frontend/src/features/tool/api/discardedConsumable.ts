import { getFrom, type ServerTarget } from '../../../shared/api/serverTarget';

/** 「廃棄した」消耗品の記録（ステーションが廃棄品として排出したもの。今の在庫にはない）。 */
export interface DiscardedConsumable {
  readonly id: string;
  /** 品種。わからなければ null。 */
  readonly variety: string | null;
  readonly condition: 'new' | 'used';
  /** 排出したステーション。 */
  readonly station: string;
  /** 排出の知らせを受けた日時。 */
  readonly at: Date;
}

const isRecord = (value: unknown): value is Record<string, unknown> => typeof value === 'object' && value !== null && !Array.isArray(value);
const isText = (value: unknown): value is string => typeof value === 'string' && value.trim() !== '';

/** 届いた「廃棄した」記録を確かめる。形が正しくなければ例外。 */
export function parseDiscarded(value: unknown): DiscardedConsumable | 'notFound' {
  if (isRecord(value) && value.result === 'notFound') {
    return 'notFound';
  }
  if (
    !isRecord(value) ||
    value.result !== 'found' ||
    !isText(value.id) ||
    !(value.variety === null || isText(value.variety)) ||
    !(value.condition === 'new' || value.condition === 'used') ||
    !isText(value.station) ||
    !isText(value.at) ||
    Number.isNaN(Date.parse(value.at))
  ) {
    throw new TypeError('廃棄した記録の形が正しくありません。');
  }
  return { id: value.id, variety: value.variety, condition: value.condition, station: value.station, at: new Date(value.at) };
}

/** その ID の「廃棄した」記録を読む。timeoutMs を過ぎても応答がないか、形が正しくなければ failed（やり直さない）。 */
export async function loadDiscardedConsumable(baseUrl: ServerTarget, id: string, timeoutMs: number): Promise<DiscardedConsumable | 'notFound' | 'failed'> {
  try {
    const response = await getFrom(baseUrl, `/consumables/${encodeURIComponent(id)}/discarded`, { signal: AbortSignal.timeout(timeoutMs) });
    if (!response.ok) {
      console.warn(`廃棄した記録を読めませんでした（${response.status}）。`);
      return 'failed';
    }
    return parseDiscarded(await response.json());
  } catch (error) {
    console.warn('廃棄した記録を読めませんでした。', error);
    return 'failed';
  }
}
