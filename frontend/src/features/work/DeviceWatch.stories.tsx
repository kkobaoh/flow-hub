import type { Meta, StoryObj } from '@storybook/react-vite';
import { ClockContext } from '../../shared/utils/clock';
import type { Preposition, WatchedDevice, WatchedLoader } from './api/workWatch';
import { DeviceWatchSection } from './DeviceWatch';

/** 見本の「今」は、2026-12-15 10:27（時計を差し替えて、「あと何分」を決める）。 */
const at = (hour: number, minute: number) => new Date(2026, 11, 15, hour, minute);
const now = () => at(10, 27);

const processing: WatchedDevice = {
  serialNumber: 'AA0001',
  acceptSignals: 'heard',
  finishSignals: 'heard',
  accepting: false,
  processing: ['W-0201'],
  finished: [],
  expectedFinishAt: at(10, 30),
  pickupWaits: { todayCount: 4, todayAverageSeconds: 95, latest: { seconds: 70, at: at(10, 5) } },
};
const overdue: WatchedDevice = { ...processing, serialNumber: 'BB0001', processing: ['W-0206'], finished: ['W-0203'], expectedFinishAt: at(10, 25), pickupWaits: { todayCount: 2, todayAverageSeconds: 210, latest: { seconds: 260, at: at(9, 40) } } };
const accepting: WatchedDevice = { ...processing, serialNumber: 'CC0001', accepting: true, processing: [], expectedFinishAt: null, pickupWaits: { todayCount: 0, todayAverageSeconds: null, latest: { seconds: 30, at: new Date(2026, 11, 14, 17, 5) } } };
const notAccepting: WatchedDevice = { ...accepting, serialNumber: 'DD0001', accepting: false, pickupWaits: { todayCount: 0, todayAverageSeconds: null, latest: null } };
const neverHeard: WatchedDevice = { ...notAccepting, serialNumber: 'EE0001', acceptSignals: 'neverHeard', finishSignals: 'neverHeard' };
/** 「受け入れできる」だけを送る装置と、「加工が終わった」だけを送る装置（送ってくる種類の知らせだけを待つ）。 */
const acceptOnly: WatchedDevice = { ...accepting, serialNumber: 'FF0001', finishSignals: 'neverHeard', processing: ['W-0210'] };
const finishOnly: WatchedDevice = { ...notAccepting, serialNumber: 'GG0001', acceptSignals: 'neverHeard', finished: ['W-0211'] };

const loaderWaiting: WatchedLoader = { serialNumber: 'LD0001', signals: 'heard', accepting: true, entered: ['W-0204', 'W-0205'] };
const loaderNotAccepting: WatchedLoader = { serialNumber: 'LD0002', signals: 'heard', accepting: false, entered: [] };
const loaderNeverHeard: WatchedLoader = { serialNumber: 'LD0003', signals: 'neverHeard', accepting: false, entered: [] };

const byForecast: Preposition = { deviceSerialNumber: 'AA0001', agv: 'AG0002', workId: 'W-0201', basis: { kind: 'forecast', expectedFinishAt: at(10, 30) } };
const byFinished: Preposition = { deviceSerialNumber: 'BB0001', agv: 'AG0003', workId: 'W-0203', basis: { kind: 'finished', finishedAt: at(10, 20) } };

const meta = {
  title: 'ワーク/DeviceWatchSection',
  component: DeviceWatchSection,
  args: { devices: [processing, overdue, accepting, notAccepting, neverHeard, acceptOnly, finishOnly], loaders: [loaderWaiting, loaderNotAccepting, loaderNeverHeard], prepositions: [byForecast, byFinished] },
  decorators: [
    (Story) => (
      <ClockContext.Provider value={now}>
        <div className="flex flex-col gap-4 bg-ground p-5 font-sans text-graphite">
          <Story />
        </div>
      </ClockContext.Provider>
    ),
  ],
} satisfies Meta<typeof DeviceWatchSection>;

export default meta;

type Story = StoryObj<typeof meta>;

/**
 * 装置の様子（ワークのコネクテッド）。加工中（あと 3 分。見積もりで寄せた AGV）、見込みを過ぎた加工と取り待ち（加工が終わった知らせで寄せた AGV）、
 * 受け入れできる、受け入れできない、知らせをまだ受けていない。
 */
export const Default: Story = {};

/** 装置が1台のとき。 */
export const OneDevice: Story = {
  args: { devices: [processing], prepositions: [byForecast] },
};

/** スマートフォンの幅では、縦に1列に並べる。 */
export const Narrow: Story = {
  decorators: [
    (Story) => (
      <div className="w-[360px]">
        <Story />
      </div>
    ),
  ],
};
