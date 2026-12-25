import { say } from '../../shared/i18n/language';
/** 装置の中の場所の呼び方。どの画面でも同じにする（docs/screens.md「場所の呼び方」）。 */

/** ストッカーのスロット（「ストッカー1 のスロット2」）。 */
export const slotName = (stocker: number, slot: number): string => say({ ja: `ストッカー${stocker} のスロット${slot}`, en: `stocker ${stocker} slot ${slot}` });
