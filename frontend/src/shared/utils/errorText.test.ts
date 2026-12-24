import { expect, it } from 'vitest';
import { errorText } from './errorText';

it('自分で投げた例外の文は出し、通信が届かない・時間切れの英語の文は出さない', () => {
  expect(errorText(new Error('最後の管理者のロールは変更できません。'), '届いたかわかりません。')).toBe('最後の管理者のロールは変更できません。');
  expect(errorText(new TypeError('Failed to fetch'), '届いたかわかりません。')).toBe('届いたかわかりません。');
  expect(errorText(new DOMException('signal timed out', 'TimeoutError'), '届いたかわかりません。')).toBe('届いたかわかりません。');
  expect(errorText(new SyntaxError('Unexpected end of JSON input'), '届いたかわかりません。')).toBe('届いたかわかりません。');
  expect(errorText('x', '届いたかわかりません。')).toBe('届いたかわかりません。');
});
