/**
 * マップに描くものの大きさ。どれも、パネルの一辺を 1 とした割合（デザインの試作に合わせた値）。
 * 形の位置そのものを決める割合（穴、充電ピン、位置がわからない AGV の列）は、計算する側（drawing.ts、unplaced.ts）に置く。
 */

/** 床（パネル、ライン、穴、番号）と、その上の予約と経路。 */
export const FLOOR = {
  tileEdge: 0.012,
  line: 0.08,
  stopBar: 0.06,
  pinEdge: 0.014,
  holeEdge: 0.028,
  /** キャリアを下ろす向きの矢印の長さ。 */
  loweringArrow: 0.3,
  labelFont: 0.17,
  labelInset: 0.07,
  /** 予約しているパネルの枠の太さ。 */
  reservedEdge: 0.05,
} as const;

/** 装置とステーション（外形と札）。 */
export const EQUIPMENT = {
  corner: 0.04,
  /** 外形の下に敷く濃い線（床の色によらず見えるように）。 */
  backEdge: 0.05,
  edge: 0.03,
  selectedEdge: 0.05,
  dash: [0.08, 0.05],
  nameFont: 0.15,
  tagFont: 0.11,
  chipPad: 0.04,
  chipGap: 0.03,
  /** 外形の端から札までの間。 */
  chipInset: 0.06,
  chipCorner: 0.03,
  conditionEdge: 0.01,
} as const;

/** AGV の印（AGV の画像に差し替えるまでの仮の印）。 */
export const AGV = {
  radius: 0.28,
  edge: 0.03,
  /** 選んでいる・マウスを乗せている AGV のまわりの輪。 */
  ringEdge: 0.05,
  ringDash: [0.08, 0.06],
  /** 位置がわからない AGV の点線の枠。 */
  unplacedDash: [0.06, 0.04],
  lightEdge: 0.02,
  tagFont: 0.11,
  tagPad: 0.04,
  tagCorner: 0.03,
} as const;

/** 点線の書き方（線と間の長さ）。 */
export const dashOf = (size: number, [on, off]: readonly [number, number]): string => `${size * on} ${size * off}`;
