import type { PlatePlaceBox } from '../devices';

/** 置き場所の様子の字の色。 */
export const placeTone: Record<PlatePlaceBox['tone'], string> = {
  ok: 'text-running',
  quiet: 'text-ink-muted',
  attention: 'text-attention',
};
