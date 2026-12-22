import type { Meta, StoryObj } from '@storybook/react-vite';
import { agvId } from './agv';
import { heading, panelId } from '../routing/model';
import { AgvCard, type AgvDetail } from './AgvCard';
import { ManualPanel } from './ManualPanel';
import { initialRoles } from '../auth/permissions';
import { ClockContext } from '../../shared/utils/clock';

const agv: AgvDetail = {
  id: agvId('AG0001'),
  label: '1',
  position: { kind: 'onMap', panel: panelId('P3'), heading: heading(90) },
  status: { activity: 'moving', charging: 'notCharging', carrierMoving: false },
  control: 'auto',
  operation: 'traveling',
  transport: { label: '#12 ST0001 から AA0001 へ', step: '搬送先へ移動' },
  batteryPercent: 72,
};

const meta = {
  title: '画面の枠/AgvCard',
  component: AgvCard,
  args: {
    agv,
    onChargingPin: false,
    permissions: initialRoles.運用,
    onClose: () => {},
    onEmergencyStop: () => {},
    onChangeControl: () => {},
    onAlarmClear: () => {},
    onPositionReset: () => {},
    panels: [
      { id: panelId('SB'), label: 'SB（待機パネル）' },
      { id: panelId('P3'), label: 'P3' },
    ],
    offline: false,
    sending: false,
    notice: null,
  },
  decorators: [
    (Story) => (
      <div className="w-[380px] bg-ground">
        <Story />
      </div>
    ),
  ],
} satisfies Meta<typeof AgvCard>;

export default meta;

type Story = StoryObj<typeof meta>;

/** 運用のロールで、走っている AGV。マニュアル・ロック・切り離しは選べず、理由を出す。 */
export const OperatorTraveling: Story = {};

/** ワークのコネクテッド：先回りで、装置の近くへ寄せている AGV（加工が終わる見込みを待っている。見本の「今」は 10:27）。 */
export const Prepositioned: Story = {
  args: {
    agv: {
      ...agv,
      status: { ...agv.status, activity: 'idle' },
      operation: 'idle',
      transport: null,
      preposition: { deviceSerialNumber: 'AA0001', agv: 'AG0001', workId: 'W-0201', basis: { kind: 'forecast', expectedFinishAt: new Date(2026, 11, 15, 10, 30) } },
    },
  },
  decorators: [
    (Story) => (
      <ClockContext.Provider value={() => new Date(2026, 11, 15, 10, 27)}>
        <Story />
      </ClockContext.Provider>
    ),
  ],
};

/** ワークのコネクテッド：「加工が終わった」の知らせで寄せた AGV（上位の、積む頼みを待っている）。 */
export const PrepositionedAfterFinish: Story = {
  args: {
    agv: {
      ...agv,
      status: { ...agv.status, activity: 'idle' },
      operation: 'idle',
      transport: null,
      preposition: { deviceSerialNumber: 'AA0001', agv: 'AG0001', workId: 'W-0201', basis: { kind: 'finished', finishedAt: new Date(2026, 11, 15, 10, 20) } },
    },
  },
};

/** 保守のロールで、待機中の AGV。復旧のボタンが出る。 */
export const MaintainerIdle: Story = {
  args: {
    permissions: initialRoles.保守,
    agv: { ...agv, status: { ...agv.status, activity: 'idle' }, operation: 'idle', transport: null },
  },
};

/** 充電パネルで充電中。 */
export const Charging: Story = {
  args: {
    onChargingPin: true,
    agv: { ...agv, position: { kind: 'onMap', panel: panelId('SB2'), heading: heading(90) }, status: { activity: 'idle', charging: 'charging', carrierMoving: false }, operation: 'idle', transport: null, batteryPercent: 35 },
  },
};

/** 保守のロールで、マニュアルの AGV。カードからマニュアル操作を送る。 */
export const MaintainerManual: Story = {
  args: {
    permissions: initialRoles.保守,
    agv: { ...agv, control: 'manual', status: { ...agv.status, activity: 'idle' }, operation: 'idle', transport: null },
    manual: (
      <ManualPanel
        permissions={initialRoles.保守}
        input={{ operation: 'idle', activity: 'none', heading: heading(90) }}
        destinations={[
          { id: panelId('SB'), label: 'SB（待機パネル）' },
          { id: panelId('SB2'), label: 'SB2（待機パネル・充電ピンあり）' },
          { id: panelId('D1'), label: 'D1（AA0001 の受け渡しパネル）' },
        ]}
        onMove={() => Promise.resolve('blocked')}
        onStep={() => Promise.resolve('accepted')}
        onCarrier={() => Promise.resolve('accepted')}
        offline={false}
      />
    ),
  },
};

/** 切り離し中。どのコマンドも送らない。 */
export const Detached: Story = {
  args: {
    permissions: initialRoles.保守,
    agv: { ...agv, control: 'detached', operation: 'idle', transport: null, batteryPercent: null },
  },
};

/** 操作が受け付けられなかったときは、カードの中に理由を出す。 */
export const Notice: Story = {
  args: { permissions: initialRoles.保守, notice: 'そのパネルは、ほかの AGV が予約しています（何も変えていません）。別のパネルを選ぶか、空くのを待ってください。' },
};

/** 操作を送って結果を待っているあいだは、緊急停止のほかは押せない。 */
export const Sending: Story = {
  args: { permissions: initialRoles.保守, sending: true },
};
