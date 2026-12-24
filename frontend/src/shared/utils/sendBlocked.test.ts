import { describe, expect, it } from 'vitest';
import { needsPermission, offlineText, sendBlockedReason, WAITING_TEXT } from './sendBlocked';

describe('sendBlockedReason', () => {
  const denied = needsPermission('AGV を消す');
  const offline = offlineText('AGV を加えたり変えたりできません');

  it('権限、つながり、送っている途中の順に、1つだけ返す', () => {
    expect(sendBlockedReason(denied, offline, true)).toBe('AGV を消すには、操作権限が必要です。');
    expect(sendBlockedReason(null, offline, true)).toBe('サーバーとつながっていないので、AGV を加えたり変えたりできません。');
    expect(sendBlockedReason(null, null, true)).toBe(WAITING_TEXT);
    expect(sendBlockedReason(null, null, false)).toBeNull();
  });
});
