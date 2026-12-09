import type { Owner } from '../api/session';
import { t } from '../messages/messages';
import { Icon } from './Icon';
import { Link } from './Link';
import { OwnerMenu } from './OwnerMenu';
import { useTheme } from './theme';

export function TopBar({ title, owner, onSignedOut }: { title: string; owner: Owner; onSignedOut: () => void }) {
  const { theme, choose } = useTheme();
  const nextTheme = theme === 'dark' ? 'light' : 'dark';

  return (
    <header className="topbar">
      <nav className="crumbs" aria-label={t('topbar.breadcrumb')}>
        <strong>{title}</strong>
      </nav>
      <span className="spacer" />
      <Link className="health" href="/" title={t('topbar.health')}>
        <span className="row">
          <span className="dot neutral" />
          {t('topbar.health.noFlows')}
        </span>
      </Link>
      <button
        type="button"
        className="btn ghost icon"
        aria-label={t(nextTheme === 'light' ? 'topbar.theme.toLight' : 'topbar.theme.toDark')}
        title={t(nextTheme === 'light' ? 'topbar.theme.toLight' : 'topbar.theme.toDark')}
        onClick={() => choose(nextTheme)}
      >
        <Icon name={theme === 'dark' ? 'sun' : 'moon'} />
      </button>
      <OwnerMenu owner={owner} onSignedOut={onSignedOut} />
    </header>
  );
}
