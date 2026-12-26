import { expect, test, type Page } from '@playwright/test';
import { collectErrors, startRun } from './page';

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

test('消耗品がスタンダードのとき、入れ物の ID・種類・所在を出して所在を手直しでき、上位の役割の画面は出さない', async ({ page }) => {
  const errors = collectErrors(page);
  await page.goto('/?host=consumableStandard#/consumables');

  await expect(hostLink(page)).toContainText('消耗品：スタンダード');
  // 消耗品の検索の画面：消耗品の記録の代わりに、入れ物の一覧
  const table = page.getByRole('table');
  await expect(table.getByRole('columnheader', { name: '種類' })).toBeVisible();
  await expect(page.getByRole('row', { name: /P-0001/ })).toContainText('ステーション ST0001');
  await expect(page.getByRole('row', { name: /P-0002/ })).toContainText('AGV の中（搬送 #31）');
  const lost = page.getByRole('row', { name: /P-0003/ });
  await expect(lost).toContainText('所在不明（受け渡しで、約束と違う入れ物の ID が届きました）');
  await lost.getByRole('button', { name: '所在を直す' }).click();
  const dialog = page.getByRole('dialog');
  await dialog.getByRole('combobox', { name: '所在の種類' }).selectOption('装置');
  await dialog.getByRole('combobox', { name: '装置' }).selectOption('BB0001');
  await dialog.getByRole('button', { name: '所在を保存する' }).click();
  await expect(dialog).toHaveCount(0);
  await expect(lost).toContainText('装置 BB0001');
  await expect(lost.getByRole('button', { name: '所在を直す' })).toHaveCount(0);

  // 搬送の一覧：入れ物の搬送は、運ぶものに入れ物の ID と種類を出す
  await page.goto('/?host=consumableStandard#/transports');
  await expect(page.getByRole('row', { name: /#31/ })).toContainText('入れ物 P-0002（BLADE-PLATE）');

  // 装置とストッカーの画面は、上位システムが受け持つことだけを出す。設定の画面は、品種のタブを出さない
  await page.goto('/?host=consumableStandard#/devices');
  await expect(page.getByRole('main')).toContainText('装置のストッカーの設定とステーションの在庫は、上位システムが受け持ちます');
  await page.goto('/?host=consumableStandard#/consumableConfig');
  await expect(page.getByRole('tab', { name: 'プレートの種類' })).toBeVisible();
  await expect(page.getByRole('tab', { name: '品種' })).toHaveCount(0);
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

test('上位とつなぐインテグレーテッドのとき、だれが運転を止めたかを出し、入庫の指定は上位に任せて、覚えている指定を出す', async ({ page }) => {
  const errors = collectErrors(page);
  await page.goto('/?host=cell');

  await expect(hostLink(page)).toContainText('ワーク：インテグレーテッド（上位とつないでいる）');
  await expect(hostLink(page)).toContainText('消耗品：インテグレーテッド');
  await expect(disconnected(page)).toHaveCount(0);

  // 画面で止めてある。スタートすると消え、画面で止め直すと、また出る
  const stoppedOnScreen = page.getByText('画面で停止（上位システムからは、スタートできません）');
  await expect(stoppedOnScreen).toBeVisible();
  await startRun(page);
  await expect(stoppedOnScreen).toHaveCount(0);
  await page.getByRole('group', { name: '運転状態' }).getByRole('button', { name: '停止', exact: true }).click();
  await page.getByRole('alertdialog').getByRole('button', { name: '停止する' }).click();
  await expect(stoppedOnScreen).toBeVisible();

  // ワークの画面：入庫したワークへの指定は出さず、上位が入庫の前に指定したものを出す
  await page.goto('/?host=cell#/works');
  await expect(page.getByRole('row', { name: /W-0301/ })).toContainText('指定を待っている');
  await expect(page.getByRole('button', { name: '指定する' })).toHaveCount(0);
  await expect(page.getByRole('heading', { name: '入庫を待っている指定' })).toBeVisible();
  await expect(page.getByRole('row', { name: /W-0302/ })).toContainText('R-STD');

  // レシピは、このシステムが持つ。入庫の指定をするもとも、上位を選べる
  await page.goto('/?host=cell#/consumableConfig');
  await page.getByRole('tab', { name: 'レシピ' }).click();
  await expect(page.getByRole('cell', { name: 'R-STD' })).toBeVisible();
  expect(errors).toEqual([]);
});

test('上位とつなぐインテグレーテッドで、上位との通信が切れているあいだは、画面で入庫の指定ができる', async ({ page }) => {
  const errors = collectErrors(page);
  await page.goto('/?host=cellDisconnected#/works');

  await expect(disconnected(page)).toContainText('つながるまで、画面で指定できます。');
  await expect(page.getByText('上位システムとの通信が切れているので、画面で指定できます。')).toBeVisible();

  const entered = page.getByRole('row', { name: /W-0301/ });
  await entered.getByRole('button', { name: '指定する' }).click();
  const dialog = page.getByRole('dialog');
  await dialog.getByRole('combobox', { name: 'レシピ' }).selectOption('R-STD');
  await dialog.getByRole('combobox', { name: 'サイズ' }).selectOption('12インチ');
  await dialog.getByRole('button', { name: '指定する' }).click();

  await expect(entered).toContainText('R-STD');
  await expect(entered.getByRole('button', { name: '指定する' })).toHaveCount(0);
  expect(errors).toEqual([]);
});
