import { say } from '../shared/i18n/language';
import { useCallback, useMemo } from 'react';
import type { Permissions } from '../features/auth/permissions';
import { cancelNotice, heldCancelNotice, interruptedNotice, permissionRetryNotice } from '../features/dispatch/api/transportCommands';
import { agvRegistrationNotice, agvTypeNotice, type AgvRegistrationCommand } from '../features/fleet/api/fleetSnapshot';
import { consumableHostRole, workHostLinked, workHostRole } from '../features/system/hostLink';
import { configurationNotice, type ConfigurationCommand } from '../features/tool/api/configurationSnapshot';
import { consumableNotice, type ConsumableCommand } from '../features/tool/api/consumableCommands';
import { containerNotice } from '../features/tool/api/containers';
import type { SavedRow } from '../features/tool/devices';
import { fixProblem } from '../features/tool/station';
import { workNotice } from '../features/work/api/worksSnapshot';
import { emptyBox } from '../shared/components/forms';
import { snapshotOf } from '../shared/realtime/versioned';
import type { ScreenData } from './hooks/useScreenData';
import { ConsumablesPage, ContainersPage, DevicesPage, DispatchPage, FleetPage, StationPage, ToolSettingsPage, UserDirectoryPage, WorksPage } from './lazyPages';
import { Loading } from './Loading';
import { MapEditScreen } from './MapEditScreen';
import type { ServerLink } from './realtime/link';
import type { ServerView } from './realtime/useServer';
import type { Route } from './router';
import type { ScreenKey } from './screens';

/** 消耗品のスタンダードのときに、装置とストッカー、ステーションの在庫の画面に出す文（上位の役割の画面なので、中身は出さない）。 */
const CONSUMABLE_STANDARD_NOTE =
  { ja: 'この現場では、装置のストッカーの設定とステーションの在庫は、上位システムが受け持ちます（消耗品のスタンダード）。入れ物の所在は「消耗品の検索と手入力」の画面で見られます。', en: 'At this site, the host system manages the devices\' stocker settings and the station stock (consumables: Standard). Container locations are shown on the "Consumable search and manual entry" screen.' };

/** ブラウザーの置き場（使えないときは null）。 */
function browserStorage(): Storage | null {
  try {
    return window.localStorage;
  } catch {
    return null;
  }
}

/** ストッカーの設定の行を、送る形に直す。 */
const countsOf = (rows: readonly SavedRow[]) => rows.map((row) => ({ variety: row.variety, count: row.target, priority: row.priority }));

export interface ScreenContentProps {
  readonly screen: Exclude<ScreenKey, 'map'>;
  /** URL で指定した、画面の中で開くもの（ないときは null）。 */
  readonly target: Route['target'];
  readonly link: ServerLink;
  readonly server: ServerView;
  readonly data: ScreenData;
  readonly permissions: Permissions;
  /** サーバーとつながっていない（操作を送れない）。 */
  readonly offline: boolean;
  readonly navigate: (screen: ScreenKey, target?: string) => void;
  /** マップの編集に、保存していない変更があるかを知らせる。 */
  readonly onMapDirtyChange: (dirty: boolean) => void;
}

/**
 * マップのほかの画面の中身（マップは、画面の全体を使うので、App が別に出す）。
 * 届いた様子を画面へ渡し、画面の操作をサーバーへ送って、断られたら理由の文を返す（やり直さない。表示は、届いた様子で変える）。
 */
export function ScreenContent({ screen, target, link, server, data, permissions, offline, navigate, onMapDirtyChange }: ScreenContentProps) {
  const { hostLink, workWatch, layout, equipmentStatus, deviceInsides, stationInventories, records, transportList } = data;
  const transports = snapshotOf(server.transports);
  const containers = snapshotOf(server.containers);
  const configuration = snapshotOf(server.configuration);
  const consumables = snapshotOf(server.consumables);
  const fleet = snapshotOf(server.fleet);
  const works = snapshotOf(server.works);
  // ワークの、上位の役割の画面と操作を、上位に任せて出さないか（届くまでは null：わからない）
  const hostRole = workHostRole(hostLink);
  // 消耗品のスタンダード（消耗品の上位の役割を上位に任せ、入れ物の ID と種類と所在だけを持つ）か。届くまでは null：わからない
  const consumableStandard = consumableHostRole(hostLink);
  // 消耗品の構成で選べる受け渡しパネル（公開中のマップの受け渡しパネルと特殊消耗品受け渡しパネル）
  const transferPanels = useMemo(() => layout.panels.filter((p) => p.type === 'Transfer' || p.type === 'SpecialTransfer').map((p): string => p.id), [layout]);
  const operateAgvRegistrations = async (command: AgvRegistrationCommand, revision: string) => agvRegistrationNotice(await link.operateAgvRegistrations(command, revision));
  const operateConsumables = async (command: ConsumableCommand) => consumableNotice(command.kind, await link.operateConsumables(command));
  const operateConfiguration = async (command: ConfigurationCommand, revision: string) => configurationNotice(command, await link.operateConfiguration(command, revision));
  // これまでの動きは、開いている消耗品が変わったときに読み直すので、同じ関数を渡し続ける
  const loadHistory = useCallback((id: string, skip: number) => link.loadConsumableHistory(id, skip), [link]);
  const loadDiscarded = useCallback((id: string) => link.loadDiscardedConsumable(id), [link]);

  switch (screen) {
    case 'transports':
      return transports === null ? (
        <Loading what={say({ ja: '搬送の一覧', en: 'the transport list' })} />
      ) : (
        <DispatchPage
          transports={transportList}
          waiting={workWatch.waiting}
          permissions={permissions}
          offline={offline}
          onCancel={async (n) => cancelNotice(await link.cancelTransport(n))}
          onRetry={async (n) => interruptedNotice(await link.retryTransport(n))}
          onCancelInterrupted={async (n) => interruptedNotice(await link.cancelInterruptedTransport(n))}
          onCancelHeld={async (commandId) => heldCancelNotice(await link.cancelHeldRequest(commandId), commandId)}
          onRetryPermission={async (n) => permissionRetryNotice(await link.retryTransferPermission(n))}
        />
      );
    case 'devices':
      if (consumableStandard === true) {
        return <p className={emptyBox}>{say(CONSUMABLE_STANDARD_NOTE)}</p>;
      }
      return equipmentStatus === null ? (
        <Loading what={say({ ja: '装置とステーションの様子', en: 'devices and stations' })} />
      ) : (
        <DevicesPage
          devices={deviceInsides}
          selected={target}
          varieties={equipmentStatus.varieties}
          permissions={permissions}
          offline={offline}
          onSelect={(id) => navigate('devices', id)}
          stockerRevision={equipmentStatus.revisions.stocker}
          onSaveSetting={(id, rows, revision) =>
            operateConsumables({ kind: 'stockerSetting', device: id, counts: countsOf(rows), revision })
          }
          onSavePlaces={(id, rows, places, revision) =>
            operateConsumables({ kind: 'stockerSetting', device: id, counts: countsOf(rows), places, revision })
          }
          onResolvePlaceCheck={(id, place) => operateConsumables({ kind: 'resolvePlaceCheck', device: id, place })}
        />
      );
    case 'station':
      if (consumableStandard === true) {
        return <p className={emptyBox}>{say(CONSUMABLE_STANDARD_NOTE)}</p>;
      }
      return equipmentStatus === null ? (
        <Loading what={say({ ja: '装置とステーションの様子', en: 'devices and stations' })} />
      ) : (
        <StationPage
          stations={stationInventories}
          selected={target}
          varieties={equipmentStatus.varieties}
          permissions={permissions}
          offline={offline}
          onSelect={(id) => navigate('station', id)}
          onShip={(_, item) => operateConsumables({ kind: 'ship', consumable: item })}
          onCancelShipment={(_, item) => operateConsumables({ kind: 'cancelShipment', consumable: item })}
          onFix={(_, item, fix) =>
            fix.condition === null
              ? Promise.resolve(fixProblem(fix))
              : operateConsumables({ kind: 'correct', consumable: item, variety: fix.variety, condition: fix.condition })
          }
          onResetReplenishment={(variety) => operateConsumables({ kind: 'resetReplenishment', variety })}
        />
      );
    case 'consumables':
      // 今のモードが届くまでは、消耗品の記録を出すか、入れ物の一覧を出すかが決まらないので、出さない
      if (consumableStandard === null) {
        return <Loading what={say({ ja: '消耗品の記録', en: 'consumable records' })} />;
      }
      if (consumableStandard) {
        return containers === null || configuration === null ? (
          <Loading what={say({ ja: '入れ物の一覧', en: 'the container list' })} />
        ) : (
          <ContainersPage
            containers={containers.containers}
            stations={configuration.stations.map((s) => s.id)}
            devices={configuration.devices.map((d) => d.id)}
            permissions={permissions}
            offline={offline}
            onOperate={async (command) => containerNotice(await link.operateContainers(command))}
          />
        );
      }
      return consumables === null || equipmentStatus === null ? (
        <Loading what={say({ ja: '消耗品の記録', en: 'consumable records' })} />
      ) : (
        <ConsumablesPage
          key={target ?? ''}
          records={records}
          selected={target}
          stations={stationInventories.map((s) => s.id)}
          devices={deviceInsides}
          varieties={equipmentStatus.varieties}
          permissions={permissions}
          offline={offline}
          onOpen={(id) => navigate('consumables', id)}
          onNominate={(id, device) => operateConsumables({ kind: 'designate', consumable: id, device })}
          onCancelNomination={(id) => operateConsumables({ kind: 'cancelDesignation', consumable: id })}
          onRegister={(record) => operateConsumables({ kind: 'register', record })}
          onEdit={(record) => operateConsumables({ kind: 'edit', record })}
          onDelete={async (id) => {
            const notice = await operateConsumables({ kind: 'delete', consumable: id });
            if (notice === null) {
              navigate('consumables'); // 消したので、開いていた消耗品を閉じる
            }
            return notice;
          }}
          onLoadHistory={loadHistory}
          onLoadDiscarded={loadDiscarded}
          historyStorage={browserStorage()}
        />
      );
    case 'agvs':
      return fleet === null ? (
        <Loading what={say({ ja: 'AGV と AGV の種類の登録', en: 'AGV registration' })} />
      ) : (
        <FleetPage
          entries={fleet.entries}
          types={fleet.types}
          carriers={fleet.carriers}
          defaults={fleet.defaults}
          permissions={permissions}
          offline={offline}
          revisions={fleet.revisions}
          onAddAgv={(draft, revision) => operateAgvRegistrations({ kind: 'add', id: draft.id, type: draft.type, carrier: draft.carrier }, revision)}
          onChangeAgv={(id, change, revision) => operateAgvRegistrations({ kind: 'change', id, ...change }, revision)}
          onAlignAgv={(id, change, revision) =>
            operateAgvRegistrations({ kind: 'align', id, type: change.type === '' ? null : change.type, carrier: change.carrier === '' ? null : change.carrier }, revision)
          }
          onDeleteAgv={(id, revision) => operateAgvRegistrations({ kind: 'delete', id }, revision)}
          onSaveType={async (original, type, revision) => agvTypeNotice(await link.operateAgvTypes({ kind: original === null ? 'add' : 'edit', type }, revision))}
          onDeleteType={async (id, revision) => agvTypeNotice(await link.operateAgvTypes({ kind: 'delete', id }, revision))}
        />
      );
    case 'consumableConfig':
      // 今のモードが届くまでは、出すタブ（レシピを出すか）が決まらないので、出さない
      return configuration === null || hostRole === null ? (
        <Loading what={say({ ja: '消耗品の構成', en: 'the consumable configuration' })} />
      ) : (
        <ToolSettingsPage
          {...configuration}
          transferPanels={transferPanels}
          permissions={permissions}
          offline={offline}
          // サーバーがもう「上位に任せている」と送っていれば（モードの様子と入れ違いに届いた）、出さない側にそろえる
          workHostRole={hostRole || configuration.workDesignationSource === 'heldByHost'}
          consumableHostRole={consumableStandard === true}
          workStandard={hostLink.kind === 'known' && hostLink.work === 'standard'}
          onOperate={operateConfiguration}
        />
      );
    case 'works':
      // 今のモードが届くまでは、出す操作（上位の役割の操作を出すか）が決まらないので、出さない
      return works === null || hostRole === null ? (
        <Loading what={say({ ja: 'ワークの一覧', en: 'the workpiece list' })} />
      ) : (
        <WorksPage
          works={works.works}
          recipes={works.recipes}
          sizes={works.sizes}
          loaders={works.loaders}
          devices={works.devices}
          // 「指定する」を出すかは、サーバーが決めた扱いで決める（上位の代わりに指定できるあいだは、わけを添えて出す）
          screenDesignation={works.screenDesignation}
          workHostLinked={workHostLinked(hostLink)}
          pendingDesignations={works.pendingDesignations}
          // サーバーがもうワークの中身を送っていなければ（モードの様子と入れ違いに届いた）、出さない側にそろえる
          hostRole={hostRole || works.contentsHeldByHost}
          watch={workWatch}
          permissions={permissions}
          offline={offline}
          onOperate={async (command) => workNotice(await link.operateWorks(command), command.kind)}
        />
      );
    case 'users':
      return <UserDirectoryPage canManage={permissions.has('userAdmin')} offline={offline} />;
    case 'mapEdit':
      return <MapEditScreen link={link} server={server} data={data} permissions={permissions} offline={offline} onDirtyChange={onMapDirtyChange} />;
    default:
      throw new Error(`知らない画面です: ${JSON.stringify(screen satisfies never)}`);
  }
}
