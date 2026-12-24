import type { Meta, StoryObj } from '@storybook/react-vite';
import { initialRoles } from '../features/auth/permissions';
import { FirstMapPage } from './FirstMapPage';

const meta = {
  title: 'マップの編集/FirstMapPage',
  component: FirstMapPage,
  args: { permissions: initialRoles.管理者, onStart: () => {} },
} satisfies Meta<typeof FirstMapPage>;
export default meta;
type Story = StoryObj<typeof meta>;

export const 最初のマップを作る: Story = {};
export const 編集のパーミッションがない: Story = { args: { permissions: new Set(['viewMapEdit', 'mapPublish']) } };
