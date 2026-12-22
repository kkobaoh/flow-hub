import type { Meta, StoryObj } from '@storybook/react-vite';
import { demoTransports } from '../app/demo/demo';
import { initialRoles } from '../features/auth/permissions';
import { DispatchPage } from './DispatchPage';

const meta = {
  title: '搬送の一覧/TransportsScreen',
  component: DispatchPage,
  args: {
    transports: demoTransports,
    permissions: initialRoles.運用,
    offline: false,
    onCancel: () => Promise.resolve(null),
    onRetry: () => Promise.resolve(null),
    onCancelInterrupted: () => Promise.resolve(null),
    onRetryPermission: () => Promise.resolve('許可を出しました。受け渡しを進めます。'),
    onCancelHeld: (commandId) => Promise.resolve(`上位の頼み ${commandId} を取りやめました。上位システムへ報告します。`),
  },
  decorators: [
    (Story) => (
      <div className="flex flex-col gap-4 bg-ground p-5 font-sans text-graphite">
        <Story />
      </div>
    ),
  ],
} satisfies Meta<typeof DispatchPage>;

export default meta;

type Story = StoryObj<typeof meta>;

/** 中断した搬送があるので、「中断した」のタブから開く。 */
export const Default: Story = {};

/** 閲覧のみのロール。ボタンは押せず、理由を出す。 */
export const ViewOnly: Story = {
  args: { permissions: initialRoles.閲覧のみ },
};

/** 搬送がないとき。 */
export const Empty: Story = {
  args: { transports: [] },
};

/**
 * 中断した上位の頼みの搬送（ワークの搬送が上位と連携しているとき）：「やり直す」を出さず、取りやめだけにし、
 * 上位システムの次の頼みを待つことを出す。
 */
export const HostRequestedInterrupted: Story = {
  args: {
    transports: [
      ...demoTransports,
      {
        number: 21,
        status: { stage: 'suspended', retry: 'hostRequested', notReady: null },
        kind: 'ワーク',
        method: null,
        from: 'AA0001',
        to: 'LD0001',
        cargo: 'ワーク W-0201',
        neededBy: demoTransports[0]!.neededBy,
        agv: demoTransports.find((t) => t.agv !== null)!.agv,
        step: '中断',
        stepNote: '',
      },
    ],
  },
};

/**
 * ワークのコネクテッド：装置の様子を見て待たせている上位の頼みを、「待ち行列」のタブに、ふつうの搬送と分けて並べる
 * （「待ち行列」のタブを開いて確かめる。搬送の番号がまだないので、行の「取りやめ」は、コマンド ID で取りやめる）。
 */
export const HostRequestsWaiting: Story = {
  args: {
    transports: demoTransports.filter((t) => t.status.stage !== 'suspended'),
    waiting: [
      { commandId: 'CMD-0031', workId: 'W-0204', source: { kind: 'loader', serialNumber: 'LD0001' }, destination: { kind: 'device', serialNumber: 'AA0001' }, reason: 'destinationNotAccepting' },
      { commandId: 'CMD-0032', workId: 'W-0206', source: { kind: 'device', serialNumber: 'BB0001' }, destination: { kind: 'loader', serialNumber: 'LD0001' }, reason: 'sourceNotFinished' },
    ],
  },
};
