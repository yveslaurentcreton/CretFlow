import { useEffect, useState } from 'react';
import { attentionChangedEvent, getOpenAttentionItems } from '../api/attention';
import { getPublicUrl } from '../api/settings';
import { t, type MessageKey } from '../messages/messages';
import { Icon, Logo, type IconName } from './Icon';
import { Link } from './Link';
import { pathFor, type Screen } from './router';

type NavItem = { screen: Exclude<Screen, 'not-found'>; icon: IconName; label: MessageKey };

const mainItems: NavItem[] = [
  { screen: 'overview', icon: 'overview', label: 'nav.overview' },
  { screen: 'flows', icon: 'flows', label: 'nav.flows' },
  { screen: 'connections', icon: 'connections', label: 'nav.connections' },
  { screen: 'activity', icon: 'activity', label: 'nav.activity' },
];

const instanceItems: NavItem[] = [{ screen: 'settings', icon: 'settings', label: 'nav.settings' }];

export function Sidebar({ current }: { current: Screen }) {
  const attentionCount = useAttentionCount();
  const navLink = (item: NavItem) => (
    <Link key={item.screen} href={pathFor(item.screen)} aria-current={item.screen === sectionOf(current) ? 'page' : undefined}>
      <Icon name={item.icon} />
      <span>{t(item.label)}</span>
      {item.screen === 'connections' && attentionCount > 0 ? (
        <span className="nav-count" aria-label={t('nav.attentionCount', { count: attentionCount })}>
          {attentionCount}
        </span>
      ) : null}
    </Link>
  );

  return (
    <aside className="sidebar">
      <Link className="brand" href="/" aria-label={t('nav.home')}>
        <Logo />
        <b>{t('app.name')}</b>
      </Link>
      <nav className="nav" aria-label={t('nav.main')}>
        {mainItems.map(navLink)}
        <div className="nav-label">{t('nav.instance')}</div>
        {instanceItems.map(navLink)}
      </nav>
      <SidebarFoot />
    </aside>
  );
}

// The open attention items, all of which are about connections for now; read when the shell opens and again when a
// screen announces a change that may have raised or resolved one.
function useAttentionCount(): number {
  const [count, setCount] = useState(0);

  useEffect(() => {
    let current = true;
    const read = () =>
      getOpenAttentionItems().then(
        (items) => current && setCount(items.length),
        () => current && setCount(0),
      );
    void read();
    window.addEventListener(attentionChangedEvent, read);
    return () => {
      current = false;
      window.removeEventListener(attentionChangedEvent, read);
    };
  }, []);

  return count;
}

function SidebarFoot() {
  const [host, setHost] = useState<string>();

  useEffect(() => {
    let current = true;
    getPublicUrl().then(
      (publicUrl) => current && setHost(new URL(publicUrl.publicUrl).host),
      () => current && setHost(undefined),
    );
    return () => {
      current = false;
    };
  }, []);

  if (host === undefined) {
    return null;
  }

  return (
    <div className="sidebar-foot">
      <div className="foot-url">{host}</div>
    </div>
  );
}

// The account page belongs to Settings.
function sectionOf(screen: Screen): Screen {
  return screen === 'account' ? 'settings' : screen;
}
