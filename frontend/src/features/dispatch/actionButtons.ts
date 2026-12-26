/** 搬送の一覧の行のボタンの見た目。 */
const actionButton =
  'min-h-11 rounded-lg px-3.5 text-sm font-bold whitespace-nowrap focus-visible:outline-3 focus-visible:outline-offset-2 focus-visible:outline-focus disabled:cursor-not-allowed';

/** やり直す・許可を頼み直す。 */
export const darkAction = `${actionButton} bg-graphite text-white disabled:bg-disabled-border disabled:text-disabled-text`;
/** 取りやめる。 */
export const plainAction = `${actionButton} border border-control-border bg-white text-graphite disabled:border-disabled-border disabled:bg-ground disabled:text-disabled-text`;
