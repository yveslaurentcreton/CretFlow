import { useEffect, useRef } from 'react';
import type { Owner } from '../api/session';
import { t, type MessageKey } from '../messages/messages';
import { Overview } from '../screens/Overview';
import { NotFound } from '../screens/NotFound';
import { NothingYet } from '../screens/NothingYet';
import { Sidebar } from './Sidebar';
import { TopBar } from './TopBar';
import { screenFor, usePathname, type Screen } from './router';

const titles: Record<Screen, MessageKey> = {
  overview: 'nav.overview',
  flows: 'nav.flows',
  connections: 'nav.connections',
  activity: 'nav.activity',
  settings: 'nav.settings',
  'not-found': 'screen.notFound.title',
};

export function Shell({ owner }: { owner: Owner }) {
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
        <TopBar title={title} owner={owner} />
        <main className="content" ref={content}>
          <ScreenContent screen={screen} />
        </main>
      </div>
    </div>
  );
}

function ScreenContent({ screen }: { screen: Screen }) {
  switch (screen) {
    case 'overview':
      return <Overview />;
    case 'flows':
      return <NothingYet title={t('nav.flows')} intro={t('screen.flows.intro')} />;
    case 'connections':
      return <NothingYet title={t('nav.connections')} intro={t('screen.connections.intro')} />;
    case 'activity':
      return <NothingYet title={t('nav.activity')} intro={t('screen.activity.intro')} />;
    case 'settings':
      return <NothingYet title={t('nav.settings')} intro={t('screen.settings.intro')} />;
    case 'not-found':
      return <NotFound />;
  }
}
