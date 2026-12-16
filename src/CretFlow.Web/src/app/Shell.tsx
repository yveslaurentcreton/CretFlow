import { useEffect, useRef } from 'react';
import type { Owner } from '../api/session';
import { t, type MessageKey } from '../messages/messages';
import { Account } from '../screens/Account';
import { Activity } from '../screens/activity/Activity';
import { Connections } from '../screens/connections/Connections';
import { Flows } from '../screens/flows/Flows';
import { Overview } from '../screens/Overview';
import { NotFound } from '../screens/NotFound';
import { Settings } from '../screens/Settings';
import { Sidebar } from './Sidebar';
import { TopBar } from './TopBar';
import { screenFor, usePathname, type Screen } from './router';

const titles: Record<Screen, MessageKey> = {
  overview: 'nav.overview',
  flows: 'nav.flows',
  connections: 'nav.connections',
  activity: 'nav.activity',
  settings: 'nav.settings',
  account: 'account.title',
  'not-found': 'screen.notFound.title',
};

// onSessionEnded: the owner signed out, or the server no longer knows the session.
export function Shell({ owner, onSessionEnded }: { owner: Owner; onSessionEnded: () => void }) {
  const screen = screenFor(usePathname());
  const title = t(titles[screen]);
  const content = useRef<HTMLElement>(null);

  useEffect(() => {
    document.title = t('app.title', { page: title });
    if (content.current !== null) {
      content.current.scrollTop = 0;
    }
  }, [title]);

  return (
    <div className="app">
      <Sidebar current={screen} />
      <div className="main">
        <TopBar title={title} owner={owner} onSignedOut={onSessionEnded} />
        <main className="content" ref={content}>
          <ScreenContent screen={screen} owner={owner} onSessionEnded={onSessionEnded} />
        </main>
      </div>
    </div>
  );
}

function ScreenContent({ screen, owner, onSessionEnded }: { screen: Screen; owner: Owner; onSessionEnded: () => void }) {
  switch (screen) {
    case 'overview':
      return <Overview onSessionEnded={onSessionEnded} />;
    case 'flows':
      return <Flows onSessionEnded={onSessionEnded} />;
    case 'connections':
      return <Connections onSessionEnded={onSessionEnded} />;
    case 'activity':
      return <Activity onSessionEnded={onSessionEnded} />;
    case 'settings':
      return <Settings onSessionEnded={onSessionEnded} />;
    case 'account':
      return <Account owner={owner} onSessionEnded={onSessionEnded} />;
    case 'not-found':
      return <NotFound />;
  }
}
