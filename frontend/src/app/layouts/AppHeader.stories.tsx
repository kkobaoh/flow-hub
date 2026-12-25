import type { Meta, StoryObj } from '@storybook/react-vite';
import { AppHeader } from './AppHeader';

const meta = {
  title: '画面の枠/AppHeader',
  component: AppHeader,
  args: {
    run: 'running',
    user: { name: '[ユーザー名]', role: '運用' },
    current: 'map',
    mapVersion: 'マップ 版3（公開済み）',
    onNavigate: () => {},
    onChangePassword: () => {},
    onLogout: () => {},
    onChooseLanguage: () => {},
  },
  decorators: [
    (Story) => (
      <div className="min-h-[520px] bg-ground">
        <Story />
      </div>
    ),
  ],
} satisfies Meta<typeof AppHeader>;

export default meta;

type Story = StoryObj<typeof meta>;

/** 運転中。右のメニューを押すと、画面の一覧が開く。 */
export const Running: Story = {};

/** 停止中。 */
export const Stopped: Story = {
  args: { run: 'stopped' },
};

/** ワークの搬送が上位と連携している（スタンダード）。今のモードを、ワークと消耗品それぞれ出す。 */
export const HostLinked: Story = {
  args: { hostLink: { kind: 'known', work: 'standard', consumable: 'integrated', connection: 'connected', workHost: 'none', stoppedBy: 'none', workLinked: true, consumableLinked: false, workCellLinked: false, sendsReports: true } },
};

/** 上位との通信が切れている。帯のすぐ下に、目立つ形で知らせる。 */
export const HostDisconnected: Story = {
  args: { hostLink: { kind: 'known', work: 'standard', consumable: 'integrated', connection: 'disconnected', workHost: 'none', stoppedBy: 'none', workLinked: true, consumableLinked: false, workCellLinked: false, sendsReports: true } },
};

/** ワークのインテグレーテッドで、上位とつないでいる。人が画面で止めたので、上位からはスタートできない。 */
export const WorkHostLinkedStopped: Story = {
  args: { run: 'stopped', hostLink: { kind: 'known', work: 'integrated', consumable: 'integrated', connection: 'connected', workHost: 'linked', stoppedBy: 'screen', workLinked: false, consumableLinked: false, workCellLinked: true, sendsReports: true } },
};

/** サーバーから運転状態が届く前。 */
export const Unknown: Story = {
  args: { run: 'unknown' },
};
