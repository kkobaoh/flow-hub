import { expect, test } from '@playwright/test';
import { collectErrors, openMenu } from './errors';

const screens: readonly (readonly [string, string])[] = [
  ['transports', '搬送の一覧'],
  ['devices', '装置とストッカー'],
  ['station', 'ステーションの在庫'],
  ['consumables', '消耗品の検索と手入力'],
  ['works', 'ワーク'],
  ['mapEdit', 'マップの編集'],
  ['agvs', 'AGV と AGV の種類の登録'],
  ['consumableConfig', '消耗品の構成'],
  ['users', 'ユーザーとロールの管理'],
];

test('入り口はマップの画面で、メニューからどの画面へもエラーなく移れる', async ({ page }) => {
  const errors = collectErrors(page);
  await page.goto('/');
  await expect(page.getByRole('img', { name: 'マップ' })).toBeVisible();

  for (const [key, title] of screens) {
    await openMenu(page, key);
    await expect(page.getByRole('heading', { level: 1 })).toHaveText(title);
    await expect(page).toHaveURL(new RegExp(`#/${key}$`));
  }
  expect(errors).toEqual([]);
});

test('搬送の一覧：サーバーの搬送の一覧を、段階ごとのタブで出す', async ({ page }) => {
  const errors = collectErrors(page);
  await page.goto('/#/transports');

  // 搬送があるかどうかは、そのときのシミュレーターの動きによるので、タブがそろうことだけを確かめる
  const tabs = page.getByRole('tablist', { name: '搬送の段階' });
  await expect(tabs.getByRole('tab')).toHaveText([/^待ち行列\d+$/, /^走っている\d+$/, /^中断した\d+$/]);
  expect(errors).toEqual([]);
});

test('ユーザーとロールの管理：管理者は、だれが何をしたかの記録を見て絞り込める', async ({ page }) => {
  const errors = collectErrors(page);
  await page.goto('/#/users');
  await page.getByRole('tab', { name: '操作の記録' }).click();

  const log = page.getByRole('region', { name: '操作の記録' });
  await expect(log.getByRole('cell', { name: 'ログインする', exact: true }).first()).toBeVisible();
  await log.getByLabel('操作か相手に含む文字').fill('そんな操作はない');
  await log.getByRole('button', { name: '絞り込む' }).click();
  await expect(log.getByText('当てはまる記録はありません。')).toBeVisible();
  expect(errors).toEqual([]);
});

test('URL で指定した装置を、読み込み直しても出す', async ({ page }) => {
  const errors = collectErrors(page);
  await page.goto('/#/devices/BB0001');

  await expect(page.getByRole('combobox', { name: '装置' })).toHaveValue('BB0001');
  await page.reload();
  await expect(page.getByRole('combobox', { name: '装置' })).toHaveValue('BB0001');
  expect(errors).toEqual([]);
});

test('ステーションの在庫：サーバーの品種ごとの数を出す', async ({ page }) => {
  const errors = collectErrors(page);
  await page.goto('/#/station');

  const summary = page.locator('[aria-labelledby="summary-title"]');
  await expect(summary.getByRole('row', { name: /DR-5/ })).toBeVisible();
  await expect(summary.getByRole('row', { name: /DR-8/ })).toBeVisible();
  expect(errors).toEqual([]);
});

test('消耗品の検索：サーバーの消耗品の記録から探す', async ({ page }) => {
  const errors = collectErrors(page);
  await page.goto('/#/consumables');

  // 初期データには消耗品がないので、見つからないことを確かめる
  await page.getByRole('searchbox').fill('NO-SUCH-ID');
  await page.getByRole('button', { name: '探す' }).click();
  await expect(page.getByText('「NO-SUCH-ID」に合う消耗品はありません。ID を確かめてください。')).toBeVisible();
  expect(errors).toEqual([]);
});
