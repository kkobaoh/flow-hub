import { say, sayEach } from '../../shared/i18n/language';
import type { Heading, PanelId } from '../routing/model';

declare const agvIdBrand: unique symbol;

/** AGV のシリアルナンバー。空でない文字列。 */
export type AgvId = string & { readonly [agvIdBrand]: true };

export function agvId(value: string): AgvId {
  if (value.trim() === '') {
    throw new RangeError('AGV のシリアルナンバーが空です。');
  }
  return value as AgvId;
}

/** AGV が走っているか（走行動作中）、止まっているか。 */
export type Activity = 'moving' | 'idle';

/**
 * 充電しているか。AGV からは知らせがないので、今は、いつもわからない（docs/screens.md「画面とサーバーの通信」）。
 * わからないときは、充電ピンのあるパネルでも、充電中（緑）とも充電できていない（紫）とも出さない。
 */
export type Charging = 'charging' | 'notCharging' | 'unknown';

export interface AgvStatus {
  readonly activity: Activity;
  readonly charging: Charging;
  /** キャリアを上げ下げしているか。 */
  readonly carrierMoving: boolean;
}

/** マップの上に描く AGV。 */
export interface AgvOnMap {
  readonly id: AgvId;
  /** 印に書く短い名前（番号）。 */
  readonly label: string;
  readonly panel: PanelId;
  readonly heading: Heading;
  readonly status: AgvStatus;
  /** 先回りで寄せているなら、どの装置のためか（装置のシリアルナンバー。ワークのコネクテッド）。先回りでなければ、ない。 */
  readonly prepositionFor?: string;
}

/** マップの下の列に描く、位置がわからない AGV（マップにないパネルにいるものも含む）。向きは描かない。 */
export interface UnplacedAgv {
  readonly id: AgvId;
  /** 印に書く短い名前。 */
  readonly label: string;
  readonly status: AgvStatus;
}

/**
 * AGV のいる位置。
 * - onMap：描いているマップの上のパネルにいる。
 * - unknown：位置がわからない（位置リセットの前など）。
 * - offMap：サーバーからはパネルが届いたが、描いているマップにそのパネルがない。
 */
export type AgvPosition =
  | { readonly kind: 'onMap'; readonly panel: PanelId; readonly heading: Heading }
  | { readonly kind: 'unknown' }
  | { readonly kind: 'offMap'; readonly panel: PanelId; readonly heading: Heading };

/** 標示灯の色。青：走行動作中、黄：待機中、緑：充電中、紫：充電できるはずなのにできていない。 */
export type LightColor = 'moving' | 'waiting' | 'charging' | 'chargeFailed';

export interface IndicatorLight {
  readonly color: LightColor;
  readonly blinking: boolean;
}

/**
 * 標示灯を、AGV の状態といるパネルから決める。
 * - 走行動作中は、青の点滅。
 * - 充電ピンのないパネルで待機しているときは、黄。
 * - 充電ピンのあるパネルでは、充電していれば緑、していなければ紫。キャリアを上げ下げしているあいだは点滅する。
 * - 充電しているかがわからなければ、充電ピンのあるパネルでも黄。
 */
export function indicatorLight(status: AgvStatus, onChargingPin: boolean): IndicatorLight {
  if (status.activity === 'moving') {
    return { color: 'moving', blinking: true };
  }
  if (!onChargingPin || status.charging === 'unknown') {
    return { color: 'waiting', blinking: false };
  }
  return { color: status.charging === 'charging' ? 'charging' : 'chargeFailed', blinking: status.carrierMoving };
}

/** 状態の灯の、背景の色（Tailwind のクラス）。 */
export const LIGHT_BACKGROUND: Readonly<Record<LightColor, string>> = {
  moving: 'bg-light-moving',
  waiting: 'bg-light-waiting',
  charging: 'bg-light-charging',
  chargeFailed: 'bg-light-charge-failed',
};

/** 東西南北の角度と名前。 */
export const CARDINALS = sayEach([
  [0, { ja: '北', en: 'N' }],
  [90, { ja: '東', en: 'E' }],
  [180, { ja: '南', en: 'S' }],
  [270, { ja: '西', en: 'W' }],
]);

/** 標示灯の状態を、読み上げる言葉にする。 */
export function lightLabel(color: LightColor): string {
  switch (color) {
    case 'moving':
      return say({ ja: '走行動作中', en: 'Running' });
    case 'waiting':
      return say({ ja: '待機中', en: 'Idle' });
    case 'charging':
      return say({ ja: '充電中', en: 'Charging' });
    case 'chargeFailed':
      return say({ ja: '充電できていない', en: 'Not charging' });
  }
}
