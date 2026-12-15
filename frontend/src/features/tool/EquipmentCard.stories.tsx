import type { Meta, StoryObj } from '@storybook/react-vite';
import { demoEquipment } from '../../app/demo/demo';
import { EquipmentCard } from './EquipmentCard';
import { initialRoles } from '../auth/permissions';
import { ClockContext } from '../../shared/utils/clock';

const byId = (id: string) => {
  const found = demoEquipment.find((e) => e.id === id);
  if (!found) {
    throw new Error(`${id} がありません`);
  }
  return found;
};

const meta = {
  title: '画面の枠/EquipmentCard',
  component: EquipmentCard,
  args: { equipment: byId('AA0001'), permissions: initialRoles.運用, onClose: () => {}, onOpen: () => {} },
  decorators: [
    (Story) => (
      <div className="w-[380px] bg-ground">
        <Story />
      </div>
    ),
  ],
} satisfies Meta<typeof EquipmentCard>;

export default meta;

type Story = StoryObj<typeof meta>;

/** 装置。回収待ちと ID の食い違いがある。 */
export const Device: Story = {};

/** ステーション。要確認と補充待ちがある。 */
export const Station: Story = {
  args: { equipment: byId('ST0001') },
};

/** 気をつけることがない装置。 */
export const NothingToWatch: Story = {
  args: { equipment: byId('CC0001') },
};

const cc1 = byId('CC0001');

/** ワークのコネクテッド：装置の様子（加工中、加工が終わる見込み、先回りの AGV、待ち時間の実績）を出す。見本の「今」は 10:27。 */
export const WorkWatched: Story = {
  args: {
    equipment:
      cc1.kind === 'device'
        ? {
            ...cc1,
            work: {
              device: {
                serialNumber: 'CC0001',
                acceptSignals: 'heard',
                finishSignals: 'heard',
                accepting: false,
                processing: ['W-0201'],
                finished: [],
                expectedFinishAt: new Date(2026, 11, 15, 10, 30),
                pickupWaits: { todayCount: 4, todayAverageSeconds: 95, latest: { seconds: 70, at: new Date(2026, 11, 15, 10, 5) } },
              },
              preposition: { deviceSerialNumber: 'CC0001', agv: 'AG0002', workId: 'W-0201', basis: { kind: 'forecast', expectedFinishAt: new Date(2026, 11, 15, 10, 30) } },
            },
          }
        : cc1,
  },
  decorators: [
    (Story) => (
      <ClockContext.Provider value={() => new Date(2026, 11, 15, 10, 27)}>
        <Story />
      </ClockContext.Provider>
    ),
  ],
};
