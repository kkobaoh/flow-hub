/**
 * 操作に失敗した例外の、画面に出す文。このアプリが投げた例外（文は日本語）は、その文を出す。
 * 通信が届かなかった・時間切れ・読めない応答（fetch などが投げる TypeError や DOMException）は、文が英語で、わけもわからないので fallback を出す。
 */
export function errorText(error: unknown, fallback: string): string {
  const foreign = error instanceof TypeError || error instanceof SyntaxError || error instanceof DOMException;
  return error instanceof Error && !foreign ? error.message : fallback;
}
