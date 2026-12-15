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
const deviceCard = (page: Page, device: string) => page.locator(`[data-device-watch="${device}"]`);

// 見本の世界は、URL の ?host= で選ぶ（mockServices.ts）。ハッシュだけ変えて画面を移るので、見本の世界はそのまま
test('ワークがコネクテッドのとき、装置の様子・搬送が待っているわけ・加工が終わる見込みと先回りの AGV・待ち時間の実績を出す', async ({ page }) => {
  const errors = collectErrors(page);
  await page.goto('/?host=connected#/works');

  await expect(hostLink(page)).toContainText('ワーク：コネクテッド');

  // ワークの画面：装置の様子。加工中の装置は、あと何分と、先回りの AGV、待ち時間の実績を出す
  const aa1 = deviceCard(page, 'AA0001');
  await expect(aa1.getByRole('list', { name: '装置の様子' })).toContainText('加工中');
  await expect(aa1).toContainText('W-0201');
  await expect(aa1).toContainText(/あと [34] 分（\d\d:\d\d の見込み）/);
  await expect(aa1).toContainText('AG0002 を近くへ寄せています');
  await expect(aa1).toContainText('今日 4 回（平均 1 分 35 秒）');
  await expect(aa1).toContainText('直近 1 分 10 秒');
  // 持てる数が 2 の装置は、加工中と、加工が終わって取りに来るのを待っている、の両方を出す
  const bb1 = deviceCard(page, 'BB0001');
  await expect(bb1.getByRole('list', { name: '装置の様子' })).toContainText('加工中');
  await expect(bb1.getByRole('list', { name: '装置の様子' })).toContainText('加工が終わって、取りに来るのを待っている');
  await expect(bb1).toContainText('W-0203');
  // ローダーの様子：装置のあとに、入庫して運ばれるのを待っているワークと、出庫を受け入れできるかを出す
  await expect(page.getByRole('heading', { name: '装置とローダーの様子' })).toBeVisible();
  const ld1 = page.locator('[data-loader-watch="LD0001"]');
  await expect(ld1.getByRole('heading', { name: 'ローダー LD0001' })).toBeVisible();
  await expect(ld1.getByRole('list', { name: 'ローダーの様子' })).toContainText('出庫を受け入れできる');
  await expect(ld1.getByRole('list', { name: 'ローダーの様子' })).toContainText('入庫して、運ばれるのを待っている');
  await expect(ld1).toContainText('W-0204');
  // 一覧の所在は、装置の知らせに合わせる。上位の役割の操作は、スタンダードと同じく出さない
  await expect(page.getByRole('row', { name: /W-0203/ })).toContainText('装置 BB0001（加工が終わった）');
  // 装置が「加工が終わった」と知らせていないワークは、場所だけ（加工の段階は、上位が持つ）
  await expect(page.getByRole('row', { name: /W-0206/ })).toContainText('装置 BB0001');
  await expect(page.getByRole('row', { name: /W-0206/ })).not.toContainText('加工中');
  await expect(page.getByRole('button', { name: '優先度を変える' })).toHaveCount(0);

  // 搬送の一覧：待ち行列のタブに、待たせている上位の頼みと、待っているわけを出す
  await page.goto('/?host=connected#/transports');
  await page.getByRole('tab', { name: /待ち行列/ }).click();
  const held = page.getByRole('region', { name: '上位の頼み（待っている）' });
  await expect(held.getByRole('row', { name: /CMD-0031/ })).toContainText('搬送先が受け入れできない');
  await expect(held.getByRole('row', { name: /CMD-0031/ })).toContainText('ローダー LD0001 から 装置 AA0001');
  await expect(held.getByRole('row', { name: /CMD-0032/ })).toContainText('搬送元の加工が終わっていない');
  // ふつうの搬送は、今までどおり、その下の表に並ぶ
  await expect(page.getByRole('row', { name: /#12/ }).getByRole('button', { name: '取りやめる' })).toBeVisible();
  // 待たせている頼みは、行の「取りやめ」で、確かめてから取りやめられる（取りやめたら、待っている一覧から消える）
  await held.getByRole('row', { name: /CMD-0031/ }).getByRole('button', { name: '取りやめ', exact: true }).click();
  const confirm = page.getByRole('alertdialog');
  await expect(confirm).toContainText('上位の頼みを取りやめますか');
  await expect(confirm).toContainText('上位システムの頼み CMD-0031（ワーク W-0204）は、まだ運び始めていません。');
  await confirm.getByRole('button', { name: '取りやめる', exact: true }).click();
  await expect(page.getByRole('main').getByRole('status')).toHaveText('上位の頼み CMD-0031 を取りやめました。上位システムへ報告します。');
  await expect(held.getByRole('row', { name: /CMD-0031/ })).toHaveCount(0);
  await expect(held.getByRole('row', { name: /CMD-0032/ })).toBeVisible();

  // 地図：装置に様子の札、先回りの AGV に「どの装置のためか」の札。カードに中身を出す
  await page.goto('/?host=connected#/');
  await expect(page.getByRole('button', { name: /^AA0001（加工中/ })).toBeVisible();
  await expect(page.getByRole('button', { name: /^BB0001（加工中、取り待ち 1/ })).toBeVisible();
  const prepositioned = page.getByRole('button', { name: /^AG0002（.*AA0001 へ先回り）$/ });
  await prepositioned.click();
  const agvCard = page.getByRole('region', { name: 'AG0002' });
  await expect(agvCard).toContainText('装置 AA0001 の近くへ寄せています');
  await expect(agvCard).toContainText('W-0201 の加工が終わるのを待っています。');
  await page.getByRole('button', { name: /^AA0001（加工中/ }).click();
  const equipmentCard = page.getByRole('region', { name: 'AA0001' });
  await expect(equipmentCard.getByRole('heading', { name: '装置の様子（ワーク）' })).toBeVisible();
  await expect(equipmentCard).toContainText('AG0002 を近くへ寄せています');
  expect(errors).toEqual([]);
});

test('スタンダードとインテグレーテッドのときは、コネクテッドの表示を出さない', async ({ page }) => {
  const errors = collectErrors(page);

  for (const query of ['?host=standard', '']) {
    await page.goto(`/${query}#/works`);
    await page.reload(); // ? が変わったので、見本の世界を作り直す
    await expect(page.getByRole('table')).toBeVisible();
    await expect(page.locator('[data-device-watch], [data-loader-watch]')).toHaveCount(0);
    await expect(page.getByText('装置の様子')).toHaveCount(0);
    await expect(page.getByText('装置とローダーの様子')).toHaveCount(0);

    await page.goto(`/${query}#/transports`);
    await page.getByRole('tab', { name: /待ち行列/ }).click();
    await expect(page.getByRole('row', { name: /#12/ })).toBeVisible();
    await expect(page.locator('[data-host-waiting]')).toHaveCount(0);

    await page.goto(`/${query}#/`);
    await expect(page.getByRole('button', { name: /^AG0002（/ })).toBeVisible();
    await expect(page.locator('[data-condition-tag], [data-preposition-tag]')).toHaveCount(0);
  }
  expect(errors).toEqual([]);
});
