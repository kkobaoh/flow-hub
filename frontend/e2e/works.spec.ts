import { expect, test } from '@playwright/test';
import { collectErrors, openMenu } from './errors';

// 初期データのローダー LD0001 へ、ワークの仮の相手が短い間隔で入庫する（playwright.config.ts の Simulator__WorkEntryInterval）。
// 置ける数は 2 なので、SIM-000001 と SIM-000002 が入る。指定するのはこのテストだけ（ほかのテストのワークの様子を変えないため）。
test('ワーク：入庫したワークにレシピを指定すると、運び始め、搬送の一覧にワークの搬送が出る', async ({ page }) => {
  const errors = collectErrors(page);
  await page.goto('/#/works');
  await expect(page.getByRole('heading', { level: 1 })).toHaveText('ワーク');

  const row = page.getByRole('row', { name: /SIM-000001/ });
  await expect(row).toContainText('ローダー LD0001', { timeout: 30_000 });
  await expect(row).toContainText('指定を待っている');

  await row.getByRole('button', { name: '指定する' }).click();
  const dialog = page.getByRole('dialog');
  await dialog.getByRole('combobox', { name: 'レシピ' }).selectOption('R-STD');
  await dialog.getByRole('combobox', { name: 'サイズ' }).selectOption('12インチ');
  await dialog.getByRole('textbox', { name: '優先度（空なら順位なし）' }).fill('1');
  await dialog.getByRole('button', { name: '指定する' }).click();

  await expect(dialog).toHaveCount(0);
  await expect(row).toContainText('工程 1 / 全 2');
  await expect(row).toContainText('R-STD');
  await expect(row.getByRole('button', { name: '優先度を変える' })).toBeVisible();

  // AA0001 は起動したときに「受け入れできる」を知らせているので、搬送を頼む（AGV がつながっていなければ、待ち行列にいる）
  await openMenu(page, 'transports');
  const tabs = page.getByRole('tablist', { name: '搬送の段階' });
  await expect(async () => {
    for (const tab of await tabs.getByRole('tab').all()) {
      await tab.click();
      if ((await page.getByRole('row', { name: /SIM-000001/ }).count()) > 0) {
        return;
      }
    }
    throw new Error('搬送の一覧に、SIM-000001 の搬送がありません。');
  }).toPass({ timeout: 15_000 });
  await expect(page.getByRole('row', { name: /SIM-000001/ })).toContainText('ワーク');
  expect(errors).toEqual([]);
});
