import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import { App } from './app/App';
import { SetupPage } from './pages/SetupPage';
import { UserLoginPage } from './pages/UserLoginPage';
import { IdentityContext } from './features/auth/identity';
import { loadServices, MOCK_SERVICES } from './app/services/loadServices';
import type { AppServices } from './app/services/appServices';
import './styles/global.css';

const root = document.getElementById('root');
if (!root) {
  throw new Error('index.html に #root がありません。');
}

const appRoot = createRoot(root);

/**
 * 画面を開く。外とやり取りする部品（本物かモック）は loadServices が組み立て、ここで画面へ注入する。
 * モックのときは、ログインの画面を通らず、管理者としてログインしたことにする。
 */
function currentPage(services: AppServices) {
  switch (MOCK_SERVICES ? '/' : window.location.pathname) {
    case '/setup': return <SetupPage />;
    case '/login': return <UserLoginPage changeOwn={new URLSearchParams(window.location.search).has('change-password')} />;
    default:
      window.addEventListener('pageshow', event => {
        if (event.persisted) window.location.reload();
      });
      services.session.watchExpired(() => {
        appRoot.unmount();
        window.location.replace('/login');
      });
      return <App link={services.link} />;
  }
}

void loadServices().then((services) => {
  appRoot.render(
    <StrictMode>
      <IdentityContext.Provider value={{ identity: services.identity, session: services.session }}>
        {currentPage(services)}
      </IdentityContext.Provider>
    </StrictMode>,
  );
});
