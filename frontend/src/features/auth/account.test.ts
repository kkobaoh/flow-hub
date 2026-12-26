import { expect, it } from 'vitest';
import { parseAccount } from './account';

const account = { userId: 'ops01', roleName: '運用', permissions: ['viewMap', 'systemStart'], timeZone: 'Asia/Tokyo', language: 'en' };

it('本人情報を読む（ほかの項目は使わない）', () => {
  expect(parseAccount({ ...account, extra: 1 })).toEqual(account);
  expect(parseAccount({ ...account, permissions: [] }).permissions).toEqual([]);
});

it('サーバーの地域がわからなければ null にする', () => {
  expect(parseAccount({ ...account, timeZone: null }).timeZone).toBeNull();
  expect(parseAccount({ ...account, timeZone: undefined }).timeZone).toBeNull();
});

it.each(['notChosen', 'fr', undefined])('画面の言語を選んでいないか、知らない言語なら、選んでいないことにする（%s）', (language) => {
  expect(parseAccount({ ...account, language }).language).toBeUndefined();
});

it('知らないパーミッションは外し、残りで画面を開く', () => {
  expect(parseAccount({ ...account, permissions: ['viewMap', 'newPermission'] }).permissions).toEqual(['viewMap']);
});

it.each([null, 'ops01', [], { ...account, userId: '' }, { ...account, roleName: undefined }, { ...account, permissions: undefined }, { ...account, permissions: [1] }, { ...account, timeZone: 9 }])(
  '形が正しくなければ例外にする（%j）',
  (value) => {
    expect(() => parseAccount(value)).toThrow(TypeError);
  },
);
