/** 入力欄の文字が、0 以上の整数か（前後の空白は見ない。「1e3」「1.0」「+1」は、数として読めても通さない）。 */
export function isWholeNumber(text: string): boolean {
  return /^\d+$/.test(text.trim());
}

/** 入力欄の文字が、1 以上の整数か（決まりは {@link isWholeNumber} と同じ）。 */
export function isPositiveWholeNumber(text: string): boolean {
  return isWholeNumber(text) && Number(text) >= 1;
}
