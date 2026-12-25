import { say, currentLanguage, type LocalizedText, type Language } from '../../shared/i18n/language';
import { useEffect, useRef, useState } from 'react';
import type { RunIndicator } from '../../features/system/systemStatus';
import { screens, pagePermission, type ScreenKey } from '../screens';
import type { SnapshotKind } from '../realtime/link';
import { StaleNotice } from './StaleNotice';
import { hostLinkModeText, hostLinkWorkText, showsHostLink, stoppedByText, workHostLinked, type HostLinkIndicator } from '../../features/system/hostLink';

export interface SignedInUser {
  readonly visible?: import('../../features/auth/permissions').Permissions;
  readonly name: string;
  /** ロールの名前。 */
  readonly role: string;
}

export interface AppHeaderProps {
  /** 運転状態。サーバーから届くまでは、わからない。 */
  readonly run: RunIndicator;
  readonly user: SignedInUser;
  /** 今いる画面。 */
  readonly current: ScreenKey;
  /** メニューの一番下に出す、マップの版。 */
  readonly mapVersion: string;
  readonly onNavigate: (screen: ScreenKey) => void;
  readonly onChangePassword: () => void;
  readonly onLogout: () => void;
  /** 画面の言語を選ぶ。 */
  readonly onChooseLanguage: (language: Language) => void;
  /** 形が正しくなくて使えず、最新ではない様子の種類（帯のすぐ下に知らせる）。 */
  readonly unreadable?: readonly SnapshotKind[];
  /** 上位システムとの連携（今のモードと、上位との通信の様子）。サーバーから届くまでは、わからない。 */
  readonly hostLink?: HostLinkIndicator;
}

const HOST_LINK_UNKNOWN: HostLinkIndicator = { kind: 'unknown' };

/** 上位との通信が切れているあいだ、帯のすぐ下に出す知らせ（docs/domain/host-link.md「上位と連携するときの画面」）。 */
const HOST_DISCONNECTED =
  { ja: '上位システムとの通信が切れています。受けた搬送は最後まで運び、報告はためておいて、つながったら送ります。つながるまで、上位システムからの新しい搬送の頼みは届きません。', en: 'The host system is disconnected. Accepted transports will be carried out to the end, and reports are stored and sent after reconnecting. No new transport requests arrive from the host system until then.' };

/**
 * 上位とつなぐインテグレーテッドで、上位との通信が切れているあいだに出す知らせ（搬送の頼みは受けないモードなので、ワークの指定と報告のことを言う。
 * docs/domain/host-link.md「インテグレーテッドで上位と通信する（1台の装置として）」）。
 */
const CELL_HOST_DISCONNECTED =
  { ja: '上位システムとの通信が切れています。指定の済んだワークは最後まで加工して運び、報告はためておいて、つながったら送ります。入庫の指定を上位システムがする現場では、つながるまで、画面で指定できます。', en: 'The host system is disconnected. Workpieces that already have a designation will be processed and transported to the end, and reports are stored and sent after reconnecting. Where the host system makes receiving designations, they can be made on the screen until then.' };

/** 帯に出す運転状態の言葉。 */
const runLabels: Record<RunIndicator, LocalizedText> = { running: { ja: '運転中', en: 'Running' }, stopped: { ja: '停止中', en: 'Stopped' }, unknown: { ja: '運転状態を確かめています', en: 'Checking the run status' } };

const menuItem =
  'flex min-h-11 w-full items-center rounded-md px-3 text-left text-[15px] text-graphite hover:bg-ground focus-visible:outline-3 focus-visible:outline-focus';
const smallButton =
  'min-h-11 rounded-lg border border-control-border bg-white px-2.5 text-[13px] font-bold text-graphite focus-visible:outline-3 focus-visible:outline-offset-2 focus-visible:outline-focus';

const LANGUAGES = [['ja', '日本語'], ['en', 'English']] as const satisfies readonly (readonly [Language, string])[];

/** どの画面にも出す上の帯。左に名前と運転状態、右にユーザーとメニュー。名前を押すと、マップの画面へ移る。 */
export function AppHeader({ run, user, current, mapVersion, onNavigate, onChangePassword, onLogout, onChooseLanguage, unreadable = [], hostLink = HOST_LINK_UNKNOWN }: AppHeaderProps) {
  const [open, setOpen] = useState(false);
  const allowed = screens.filter(s => !user.visible || user.visible.has(pagePermission[s.key]));
  const menuRef = useRef<HTMLDivElement>(null);
  const stopped = stoppedByText(hostLink, run);

  useEffect(() => {
    if (!open) {
      return undefined;
    }
    const closeOutside = (e: MouseEvent) => {
      if (menuRef.current && !e.composedPath().includes(menuRef.current)) {
        setOpen(false);
      }
    };
    document.addEventListener('click', closeOutside);
    return () => document.removeEventListener('click', closeOutside);
  }, [open]);

  const choose = (screen: ScreenKey) => {
    setOpen(false);
    onNavigate(screen);
  };
  const act = (fn: () => void) => () => {
    setOpen(false);
    fn();
  };
  const entry = (key: ScreenKey, title: string) => (
    <button
      key={key}
      type="button"
      data-screen={key}
      aria-current={key === current ? 'page' : undefined}
      onClick={() => choose(key)}
      className={`${menuItem}${key === current ? ' bg-ground font-bold' : ''}`}
    >
      {title}
    </button>
  );

  return (
    <>
    <header className="relative z-15 flex flex-wrap items-center gap-x-5 gap-y-3 bg-graphite px-3 py-2 text-white sm:px-5 sm:py-2.5">
      <button
        type="button"
        data-home=""
        aria-label={say({ ja: 'FlowHub（マップの画面へ）', en: 'FlowHub (go to the map screen)' })}
        disabled={!!user.visible && !user.visible.has(pagePermission.map)}
        onClick={() => choose('map')}
        className="-mx-1 rounded-md px-1 font-number text-2xl leading-none font-bold text-white focus-visible:outline-3 focus-visible:outline-offset-2 focus-visible:outline-focus"
      >
        FlowHub
      </button>
      {/* 狭い画面では、名前・運転状態・メニューを1行目に収め、ほかは2行目に出す。文の長さが変わっても、メニューのボタンが動かないようにするため（動くと、押したときに空振りする） */}
      <div className="flex max-sm:min-w-0 max-sm:flex-1">
        <div
          role="status"
          className={`flex items-center gap-2 rounded-full px-3 py-1.5 text-sm font-bold ${run === 'running' ? 'bg-running text-white' : 'bg-paper text-graphite'}`}
        >
          {run !== 'unknown' && <span aria-hidden="true" className={`size-2.5 rounded-full ${run === 'running' ? 'bg-running-dot' : 'bg-stopped-dot'}`} />}
          {say(runLabels[run])}
        </div>
      </div>
      {/* だれが運転を止めたか（上位とつなぐインテグレーテッドで、停止中のときだけ） */}
      {stopped !== null && (
        <span data-stopped-by="" className="max-sm:order-1 text-[13px] font-bold text-white">
          {stopped}
        </span>
      )}
      {/* 今のモード（ワークと消耗品それぞれ）。どちらも、上位とつながないインテグレーテッドのときは、何も出さない */}
      {hostLink.kind === 'known' && showsHostLink(hostLink) && (
        <div data-host-link="" aria-label={say({ ja: '上位システムとの連携', en: 'Host system link' })} role="group" className="flex max-sm:order-1 flex-wrap items-center gap-1.5 text-[13px] font-bold">
          {(
            [
              [say({ ja: 'ワーク', en: 'Workpieces' }), hostLinkWorkText(hostLink), hostLink.workLinked || hostLink.workCellLinked],
              [say({ ja: '消耗品', en: 'Consumables' }), hostLinkModeText(hostLink.consumable), hostLink.consumableLinked],
            ] as const
          ).map(([what, text, withHost]) => (
            <span key={what} className={`rounded-full border px-2.5 py-1 ${withHost ? 'border-white text-white' : 'border-header-border text-header-muted'}`}>
              {what}：{text}
            </span>
          ))}
        </div>
      )}
      <div className="flex-1 max-sm:hidden" />
      <span className="hidden text-sm text-header-muted sm:inline">
        {user.name}（{user.role}）
      </span>
      <div ref={menuRef} className="relative">
        <button
          type="button"
          aria-label={say({ ja: 'メニュー', en: 'Menu' })}
          aria-expanded={open}
          aria-controls="main-menu"
          onClick={() => setOpen((v) => !v)}
          className="flex min-h-11 items-center gap-2 rounded-lg border border-header-border px-3 text-sm font-bold text-white focus-visible:outline-3 focus-visible:outline-offset-2 focus-visible:outline-focus"
        >
          <svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" aria-hidden="true">
            <path d="M4 7h16" />
            <path d="M4 12h16" />
            <path d="M4 17h16" />
          </svg>
          <span className="hidden sm:inline">{say({ ja: 'メニュー', en: 'Menu' })}</span>
        </button>
        {open && (
          <nav
            id="main-menu"
            aria-label={say({ ja: '画面', en: 'Screens' })}
            onKeyDown={(e) => {
              if (e.key === 'Escape') {
                setOpen(false);
              }
            }}
            className="fixed inset-x-3 top-16 z-40 flex flex-col rounded-[10px] bg-paper p-2 text-graphite shadow-[0_8px_24px_rgba(35,38,43,0.25)] sm:absolute sm:inset-x-auto sm:top-[calc(100%+8px)] sm:right-0 sm:w-[300px]"
          >
            <div className="mb-1 flex flex-wrap items-center justify-between gap-2 border-b border-line px-3 pt-2 pb-3">
              <div className="flex flex-col leading-snug">
                <span className="text-[15px] font-bold">{user.name}</span>
                <span className="text-[13px] text-ink-muted">{user.role}</span>
              </div>
              <div className="flex gap-1.5">
                <button type="button" onClick={act(onChangePassword)} className={smallButton}>
                  {say({ ja: 'パスワードを変える', en: 'Change password' })}
                </button>
                <button type="button" onClick={act(onLogout)} className={smallButton}>
                  {say({ ja: 'ログアウト', en: 'Log out' })}
                </button>
              </div>
              {/* 読めない言語になっていても選べるように、言語の名前は、それぞれの言語で出す */}
              <div role="group" aria-label={say({ ja: '画面の言語', en: 'Language' })} className="flex w-full gap-1.5">
                {LANGUAGES.map(([language, name]) => (
                  <button
                    key={language}
                    type="button"
                    lang={language}
                    aria-pressed={currentLanguage() === language}
                    onClick={act(() => onChooseLanguage(language))}
                    className={`${smallButton} flex-1 aria-pressed:border-graphite aria-pressed:bg-graphite aria-pressed:text-white`}
                  >
                    {name}
                  </button>
                ))}
              </div>
            </div>
            {allowed.filter((s) => !s.setting).map((s) => entry(s.key, say(s.title)))}
            {allowed.some(s => s.setting) && <div className="mx-3 mt-2 mb-1 border-t border-line pt-2 text-[13px] font-bold text-ink-muted">{say({ ja: '設定', en: 'Settings' })}</div>}
            {allowed.filter((s) => s.setting).map((s) => entry(s.key, say(s.title)))}
            {(!user.visible || user.visible.has(pagePermission.map)) && <div className="mx-3 mt-2 mb-1 border-t border-line pt-2 text-[13px] text-ink-muted">{mapVersion}</div>}
          </nav>
        )}
      </div>
    </header>
    {hostLink.kind === 'known' && hostLink.connection === 'disconnected' && (
      <p role="alert" data-host-disconnected="" className="m-0 bg-estop px-3 py-2 text-center text-sm font-bold text-balance text-white sm:px-24">
        {say(workHostLinked(hostLink) ? CELL_HOST_DISCONNECTED : HOST_DISCONNECTED)}
      </p>
    )}
    <StaleNotice kinds={unreadable} />
    </>
  );
}
