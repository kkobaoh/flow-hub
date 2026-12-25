import { say, sayEach } from '../shared/i18n/language';
import { Tabs } from '../shared/components/Tabs';
import { BlockedNote, Notice } from '../shared/components/Notice';
import { useState } from 'react';
import type { ConfigurationCommand } from '../features/tool/api/configurationSnapshot';
import type { Permissions } from '../features/auth/permissions';
import type { Revisions } from '../shared/realtime/revisions';
import { shownTabs, tabActions, type Tab } from '../features/tool/settings/tabs';
import type { TabContext, TabProps, ToolSettingsData } from '../features/tool/settings/parts';
import { ProcessTab } from '../features/tool/settings/ProcessTab';
import { KindTab } from '../features/tool/settings/KindTab';
import { PlateTab } from '../features/tool/settings/PlateTab';
import { VarietyTab } from '../features/tool/settings/VarietyTab';
import { DeviceTab } from '../features/tool/settings/DeviceTab';
import { StationTab } from '../features/tool/settings/StationTab';
import { DeviceWorkTab } from '../features/work/settings/DeviceWorkTab';
import { LoaderTab } from '../features/work/settings/LoaderTab';
import { RecipeTab } from '../features/work/settings/RecipeTab';
import { NamesTab } from '../features/work/settings/NamesTab';
import { offlineText, sendBlockedReason } from '../shared/utils/sendBlocked';
import { useCommand } from '../shared/utils/useCommand';

export interface ToolSettingsPageProps extends ToolSettingsData {
  readonly permissions: Permissions;
  /** サーバーとつながっていない（変えられない）。 */
  readonly offline: boolean;
  /**
   * ワークの搬送が上位と連携していて（スタンダード・コネクテッド）、上位の役割を上位に任せているか（docs/domain/host-link.md「上位と連携するときの画面」）。
   * 任せていれば、レシピのタブ（レシピと、入庫の指定をするもとの設定）を出さない。
   */
  readonly workHostRole: boolean;
  /** ワークの搬送が、スタンダードか。スタンダードでは使わない設定に、そのことを添える。 */
  readonly workStandard?: boolean;
  /**
   * 消耗品の搬送がスタンダードで、消耗品の上位の役割を上位に任せているか（docs/domain/host-link.md「消耗品のスタンダード」）。
   * 任せていれば、品種のタブ（品種と入庫の予定）を出さない。省くと、任せていない。
   */
  readonly consumableHostRole?: boolean;
  /** タブごとの今の版（docs/domain/system.md「設定を2人が同時に保存したとき」）。 */
  readonly revisions: Revisions<Tab>;
  /**
   * 消耗品の構成とワークの設定の操作（加える・変える・消す）を、読んだときのタブの版（revision）を添えてサーバーへ送る。
   * 断られたら、その理由の文を返す（受け付けたら null）。加えるか変えるかは、操作の kind で分ける（addDevice・editDevice など）。
   */
  readonly onOperate: (command: ConfigurationCommand, revision: string) => Promise<string | null>;
}

const NO_PERMISSION = { ja: 'このタブで許可されている構成操作はありません。', en: 'There are no configuration operations you are permitted to do on this tab.' };
const offlineNote = () => offlineText(say({ ja: '消耗品の構成を加えたり変えたりできません', en: 'the consumable configuration cannot be changed' }));
const WORK_HOST_ROLE = { ja: 'この現場では、ワークのレシピと、入庫したワークへの指定は、上位システムが受け持ちます（レシピのタブは出しません）。', en: 'At this site, the host system manages workpiece recipes and designations for received workpieces (the recipe tab is not shown).' };
/** スタンダードでは使わない設定（タブごと。設定は残るので、出し続ける）。docs/domain/host-link.md「未決事項から推奨で決定したもの」。 */
const STANDARD_UNUSED: Partial<Record<Tab, string>> = sayEach({ deviceWork: { ja: '持てる数', en: 'Capacity (device)' }, loader: { ja: '置ける数', en: 'Capacity (loader)' }, workSize: { ja: 'ワークのサイズ', en: 'Workpiece sizes' } });
const CONSUMABLE_HOST_ROLE = { ja: 'この現場では、消耗品の品種と、どの装置へ何を届けるかは、上位システムが受け持ちます（品種のタブは出しません）。', en: 'At this site, the host system manages consumable varieties and what is delivered to which device (the variety tab is not shown).' };

/** タブごとの部品（消耗品は features/tool/settings/、ワークは features/work/settings/）。 */
function TabContent({ tab, ...props }: TabProps & { readonly tab: Tab }) {
  switch (tab) {
    case 'process':
      return <ProcessTab {...props} />;
    case 'kind':
      return <KindTab {...props} />;
    case 'plate':
      return <PlateTab {...props} />;
    case 'variety':
      return <VarietyTab {...props} />;
    case 'device':
      return <DeviceTab {...props} />;
    case 'station':
      return <StationTab {...props} />;
    case 'deviceWork':
      return <DeviceWorkTab {...props} />;
    case 'loader':
      return <LoaderTab {...props} />;
    case 'recipe':
      return <RecipeTab {...props} />;
    case 'workSize':
    case 'frameType':
      return <NamesTab {...props} which={tab} />;
    default:
      throw new Error(`知らないタブです: ${JSON.stringify(tab satisfies never)}`);
  }
}

/**
 * 消耗品の構成（docs/screens.md の「8 消耗品の構成」）。加工の種類、品種、装置、ステーション、ワークの設定を登録する。
 * タブを選び、送っている途中か、断られた理由を持つ。タブの中身は、タブごとの部品（消耗品は features/tool/settings/、ワークは features/work/settings/）。
 */
export function ToolSettingsPage({ permissions, offline, workHostRole, consumableHostRole = false, workStandard = false, revisions, onOperate, ...data }: ToolSettingsPageProps) {
  const [chosen, setTab] = useState<Tab>('process');
  const tabs = shownTabs(workHostRole, consumableHostRole);
  // 開いていたタブを出さなくなったら（上位に任せることになった）、最初のタブを出す
  const tab = tabs.some(([key]) => key === chosen) ? chosen : 'process';
  const actions = tabActions(tab, permissions);
  const blocked = actions.allowed ? null : say(NO_PERMISSION);
  // サーバーへ送る。送って結果を待つあいだは押せなくし、断られたら理由を出す（次に送ったら消す）
  const { sending, notice, setNotice, send: run } = useCommand();
  const send = (command: ConfigurationCommand, revision: string) => run(() => onOperate(command, revision));
  const context: TabContext = {
    actions,
    permissions,
    sendBlocked: sendBlockedReason(null, offline ? offlineNote() : null, sending),
    notice: <Notice text={notice} />,
    revision: revisions[tab],
    operate: (command, revision) => void send(command, revision),
    inform: setNotice,
  };

  return (
    <>
      <BlockedNote text={blocked} />
      {blocked === null && offline && <p className="m-0 text-sm font-bold">{offlineNote()}</p>}
      {workHostRole && <p className="m-0 text-sm text-ink-muted">{say(WORK_HOST_ROLE)}</p>}
      {consumableHostRole && <p className="m-0 text-sm text-ink-muted">{say(CONSUMABLE_HOST_ROLE)}</p>}
      <Tabs label={say({ ja: '登録するもの', en: 'What to register' })} tabs={tabs} current={tab} onSelect={setTab} />
      {workStandard && STANDARD_UNUSED[tab] !== undefined && (
        <p data-standard-unused="" className="m-0 text-sm font-bold">
          {say({ ja: `${STANDARD_UNUSED[tab]}は、スタンダードでは使いません。`, en: `${STANDARD_UNUSED[tab]}: not used in Standard mode.` })}
        </p>
      )}
      {/* タブを移ったら、開いていたダイアログは閉じる（ワークのサイズとフレームの種類は同じ部品なので、key で分ける） */}
      <TabContent key={tab} tab={tab} data={data} context={context} />
    </>
  );
}
