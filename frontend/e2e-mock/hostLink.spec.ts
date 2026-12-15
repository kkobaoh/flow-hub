import { expect, test, type Page } from '@playwright/test';

/** 画面で起きたエラー（コンソールとページのエラー）を集める。 */
function collectErrors(page: Page) {
  const errors: string[] = [];
  page.on('pageerror', (error) => errors.push(error.message));
  page.on('console', (message) => {
    if (message.type() === 'error') {
      errors.push(message.text());
    }
  });
  return errors;
}

const hostLink = (page: Page) => page.getByRole('group', { name: '上位システムとの連携' });
const disconnected = (page: Page) => page.getByRole('alert').filter({ hasText: '上位システムとの通信が切れています。' });

// 見本の世界は、URL の ?host= で選ぶ（mockServices.ts）。ハッシュだけ変えて画面を移るので、見本の世界はそのまま
test('ワークがスタンダードのとき、頭に今のモードを出し、上位の役割の画面と操作を出さず、所在だけを手直しできる', async ({ page }) => {
  const errors = collectErrors(page);
  await page.goto('/?host=standard#/works');

  // 頭に、ワークと消耗品それぞれの今のモードを出す（通信は届いているので、切れている知らせは出さない）
  await expect(hostLink(page)).toContainText('ワーク：スタンダード');
  await expect(hostLink(page)).toContainText('消耗品：インテグレーテッド');
  await expect(disconnected(page)).toHaveCount(0);

  // ワークの画面：レシピと進み具合の列、指定・優先度の変更・加工のリクエストの出し直しは出さない。現場の操作は残す
  const table = page.getByRole('table');
  await expect(table.getByRole('columnheader', { name: '入庫のもと' })).toBeVisible();
  await expect(table.getByRole('columnheader', { name: 'レシピ' })).toHaveCount(0);
  await expect(table.getByRole('columnheader', { name: '進み具合' })).toHaveCount(0);
  await expect(page.getByRole('button', { name: '指定する' })).toHaveCount(0);
  await expect(page.getByRole('button', { name: '優先度を変える' })).toHaveCount(0);
  await expect(page.getByRole('button', { name: '加工のリクエストを出し直す' })).toHaveCount(0);
  const onDevice = page.getByRole('row', { name: /W-0201/ });
  await expect(onDevice).toContainText('装置 AA0001（上位の知らせ）');
  // 装置の上のワークは、場所だけを出す（加工の段階は、上位が持つ）
  await expect(onDevice.getByRole('cell').nth(1)).toHaveText('装置 AA0001');
  await expect(onDevice.getByRole('button', { name: '取り除いた' })).toBeEnabled();

  // 所在の手直しは、所在（ローダーか装置と、シリアルナンバー）だけを選ぶ
  const lost = page.getByRole('row', { name: /W-0202/ });
  await expect(lost).toContainText('所在不明');
  await lost.getByRole('button', { name: '所在を直す' }).click();
  const dialog = page.getByRole('dialog');
  await expect(dialog.getByRole('textbox')).toHaveCount(0); // 終わった工程の数は入れない
  await dialog.getByRole('combobox', { name: '所在の種類' }).selectOption('ローダーの上');
  await dialog.getByRole('combobox', { name: 'ローダー' }).selectOption('LD0001');
  await dialog.getByRole('button', { name: '所在を保存する' }).click();
  await expect(dialog).toHaveCount(0);
  await expect(lost).toContainText('ローダー LD0001');
  await expect(lost.getByRole('button', { name: '所在を直す' })).toHaveCount(0);

  // 搬送の一覧：中断した上位の頼みの搬送は、「やり直す」を出さず、取りやめだけ（上位の次の頼みを待つ）
  await page.goto('/?host=standard#/transports');
  const interrupted = page.getByRole('row', { name: /#21/ });
  await expect(interrupted).toContainText('やり直しはできません。取りやめて、上位システムの次の頼みを待ちます。');
  await expect(interrupted.getByRole('cell').nth(2)).toContainText('ワーク W-0201'); // 運ぶものは、ワークの ID だけ
  await expect(interrupted).not.toContainText('レシピ');
  await expect(interrupted.getByRole('button', { name: 'やり直す' })).toHaveCount(0);
  await interrupted.getByRole('button', { name: '取りやめる' }).click();
  await page.getByRole('alertdialog').getByRole('button', { name: '取りやめる' }).click();
  await expect(interrupted).toHaveCount(0);

  // 設定の画面：レシピのタブ（レシピと、入庫の指定をするもとの設定）を出さない。ローダーのタブは残す
  await page.goto('/?host=standard#/consumableConfig');
  await expect(page.getByRole('tab', { name: 'ローダー' })).toBeVisible();
  await expect(page.getByRole('tab', { name: 'レシピ' })).toHaveCount(0);
  await expect(hostLink(page)).toContainText('ワーク：スタンダード');
  expect(errors).toEqual([]);
});

test('上位との通信が切れているあいだは、頭にそのことを出す。インテグレーテッドのときは、頭に何も足さない', async ({ page }) => {
  const errors = collectErrors(page);
  await page.goto('/?host=standardDisconnected');

  await expect(page.getByRole('group', { name: '運転状態' })).toBeVisible();
  await expect(hostLink(page)).toContainText('ワーク：スタンダード');
  await expect(disconnected(page)).toBeVisible();
  // 現場の操作（運転のスタート）は、切れていても残す
  await expect(page.getByRole('group', { name: '運転状態' }).getByRole('button', { name: /スタート/ })).toBeEnabled();

  // ふだんの見本（ワークも消耗品もインテグレーテッド）は、今までと同じ頭のまま。レシピのタブも出す
  await page.goto('/#/consumableConfig');
  await page.reload(); // ? を外したので、見本の世界を作り直す
  await expect(page.getByRole('tab', { name: 'レシピ' })).toBeVisible();
  await expect(hostLink(page)).toHaveCount(0);
  await expect(disconnected(page)).toHaveCount(0);
  expect(errors).toEqual([]);
});
