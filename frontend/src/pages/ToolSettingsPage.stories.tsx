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
    onAddProcessKind: () => Promise.resolve(null),
    onDeleteProcessKind: () => Promise.resolve(null),
    onSaveKind: () => Promise.resolve(null),
    onSavePlateType: () => Promise.resolve(null),
    onDeletePlateType: () => Promise.resolve(null),
    plateTypes: demoPlateTypes,
    plateCarrier: '[キャリアの種類P]',
    onSetPlateCarrier: () => Promise.resolve(null),
    workCarriers: { framed: '[キャリアの種類F]', bare: null },
    onSetWorkCarrier: () => Promise.resolve(null),
    workDesignationSource: 'screen',
    onSetDesignationSource: () => Promise.resolve(null),
    onSaveVariety: () => Promise.resolve(null),
    onDeleteVariety: () => Promise.resolve(null),
    onAddId: () => Promise.resolve(null),
    onRemoveId: () => Promise.resolve(null),
    onSaveDevice: () => Promise.resolve(null),
    onDeleteDevice: () => Promise.resolve(null),
    onSaveStation: () => Promise.resolve(null),
    onDeleteStation: () => Promise.resolve(null),
    onSetStationSelection: () => Promise.resolve(null),
    stationSelection: 'nearest',
    workSizes: ['[サイズA]', '[サイズB]'],
    frameTypes: ['[フレームA]'],
    onAddWorkSize: () => Promise.resolve(null),
    onDeleteWorkSize: () => Promise.resolve(null),
    onAddFrameType: () => Promise.resolve(null),
    onDeleteFrameType: () => Promise.resolve(null),
    deviceWorkSettings: [],
    onSaveDeviceWork: () => Promise.resolve(null),
    onDeleteDeviceWork: () => Promise.resolve(null),
    loaders: [],
    onSaveLoader: () => Promise.resolve(null),
    onDeleteLoader: () => Promise.resolve(null),
    recipes: [],
    onSaveRecipe: () => Promise.resolve(null),
    onDeleteRecipe: () => Promise.resolve(null),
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

/** サーバーとつながっていない。加工の種類と品種は変えられない。 */
export const Offline: Story = {
  args: { offline: true },
};
