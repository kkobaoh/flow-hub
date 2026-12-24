import type { Meta, StoryObj } from '@storybook/react-vite';
import { demoRoles, demoUsers } from '../app/demo/demo';
import { UsersPage, type UsersPageProps } from './UsersPage';

const meta = {
  title: 'ユーザーとロールの管理/UsersScreen',
  component: (props: UsersPageProps) => <UsersPage {...props} />,
  args: {
    blocked: null,
    users: demoUsers,
    roles: demoRoles,
    onChangeRole: () => {},
    onUnlock: () => {},
    onResetPassword: () => Promise.resolve('Kp7mWq2xRt9z'),
    onAddUser: () => Promise.resolve('Hn4sLc8vYb3e'),
    onSaveRole: () => {},
    onDeleteRole: () => {},
    onMakeDefault: () => {},
    onSavePermissionChanges: async () => true,
  },
  decorators: [
    (Story) => (
      <div className="flex flex-col gap-4 bg-ground p-5 font-sans text-graphite">
        <Story />
      </div>
    ),
  ],
} satisfies Meta<UsersPageProps>;

export default meta;

type Story = StoryObj<typeof meta>;

/** ユーザーの一覧。maint01 はロック中、admin01 は最後の管理者なのでロールを付け替えられない。 */
export const Default: Story = {};

/** 管理者でないロール。見るだけ。 */
export const Maintainer: Story = {
  render: () => <UsersPage blocked={null} users={demoUsers} roles={demoRoles} />,
};
