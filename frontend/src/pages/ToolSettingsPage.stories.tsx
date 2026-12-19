import type { Meta, StoryObj } from '@storybook/react-vite';
import { ToolSettingsPage } from './ToolSettingsPage';
import { demoConfigVarieties, demoDeviceConfigs, demoKinds, demoPlateTypes, demoProcessKinds, demoStationConfigs } from '../app/demo/demo';
import { initialRoles } from '../features/auth/permissions';

const meta = {
  title: '消耗品の構成/ConfigScreen',
  component: ToolSettingsPage,
  args: {
    processKinds: demoProcessKinds,
    kinds: demoKinds,
    varieties: demoConfigVarieties,
    devices: demoDeviceConfigs,
    stations: demoStationConfigs,
    transferPanels: ['D1', 'D2', 'SP', 'ST'],
    permissions: initialRoles.管理者,
    offline: false,
    workHostRole: false,
    onOperate: () => Promise.resolve(null),
    revisions: { process: 'r', kind: 'r', plate: 'r', variety: 'r', device: 'r', station: 'r', deviceWork: 'r', loader: 'r', recipe: 'r', workSize: 'r', frameType: 'r' },
    plateTypes: demoPlateTypes,
    plateCarrier: '[キャリアの種類P]',
    workCarriers: { framed: '[キャリアの種類F]', bare: null },
    workDesignationSource: 'screen',
    upstreamDesignation: 'selectable',
    stationSelection: 'nearest',
    workSizes: ['[サイズA]', '[サイズB]'],
    frameTypes: ['[フレームA]'],
    deviceWorkSettings: [],
    loaders: [],
    recipes: [],
  },
  decorators: [
    (Story) => (
      <div className="flex flex-col gap-4 bg-ground p-5 font-sans text-graphite">
        <Story />
      </div>
    ),
  ],
} satisfies Meta<typeof ToolSettingsPage>;

export default meta;

type Story = StoryObj<typeof meta>;

/** 加工の種類、品種、装置、ステーションをタブで切り替える。 */
export const Default: Story = {};

/** 管理者でないロール。見るだけ。 */
export const Maintainer: Story = {
  args: { permissions: initialRoles.保守 },
};

/** ワークの搬送が上位と連携している（スタンダード・コネクテッド）。レシピのタブを出さない。 */
export const WorkHostRole: Story = {
  args: { workHostRole: true },
};

/** サーバーとつながっていない。加工の種類と品種は変えられない。 */
export const Offline: Story = {
  args: { offline: true },
};
