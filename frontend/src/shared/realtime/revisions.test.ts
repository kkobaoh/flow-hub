import { describe, expect, it } from 'vitest';
import { parseRevisions } from './revisions';

describe('parseRevisions', () => {
  it('タブごとの版を読む（知らないタブは捨てる）', () => {
    expect(parseRevisions({ agv: 'b-1', agvType: 'b-2', other: 'x' }, ['agv', 'agvType'], 'AGV の登録')).toEqual({ agv: 'b-1', agvType: 'b-2' });
  });

  it.each([undefined, null, 'b-1', { agv: 'b-1' }, { agv: 'b-1', agvType: '' }, { agv: 'b-1', agvType: 2 }])('形が正しくなければ例外（%j）', (value) => {
    expect(() => parseRevisions(value, ['agv', 'agvType'], 'AGV の登録')).toThrow(TypeError);
  });
});
