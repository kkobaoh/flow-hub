import { lazy } from 'react';

// 地図（最初に開く画面）のほかの画面は、開いたときに読む（はじめに読む量を減らすため。docs/development.md「画面のバンドル」）。
// App のテストでは、このモジュールを、すぐ読み込む画面に差し替える。
export const FleetPage = lazy(() => import('../pages/FleetPage').then((m) => ({ default: m.FleetPage })));
export const ToolSettingsPage = lazy(() => import('../pages/ToolSettingsPage').then((m) => ({ default: m.ToolSettingsPage })));
export const ConsumablesPage = lazy(() => import('../pages/ConsumablesPage').then((m) => ({ default: m.ConsumablesPage })));
export const DevicesPage = lazy(() => import('../pages/DevicesPage').then((m) => ({ default: m.DevicesPage })));
export const MapEditPage = lazy(() => import('../pages/MapEditPage').then((m) => ({ default: m.MapEditPage })));
export const StationPage = lazy(() => import('../pages/StationPage').then((m) => ({ default: m.StationPage })));
export const DispatchPage = lazy(() => import('../pages/DispatchPage').then((m) => ({ default: m.DispatchPage })));
export const ContainersPage = lazy(() => import('../pages/ContainersPage').then((m) => ({ default: m.ContainersPage })));
export const WorksPage =lazy(() => import('../pages/WorksPage').then((m) => ({ default: m.WorksPage })));
export const UserDirectoryPage =lazy(() => import('../pages/UserDirectoryPage').then((m) => ({ default: m.UserDirectoryPage })));
