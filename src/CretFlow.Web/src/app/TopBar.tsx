import type { AttentionItem } from '../api/attention';
import type { FlowSummary } from '../api/flows';
import type { Owner } from '../api/session';
import { t } from '../messages/messages';
import { attentionSummary } from '../screens/attention/summary';
import { useAttentionItems } from '../screens/attention/useAttentionItems';
import { useFlowList } from '../screens/flows/FlowList';
import { stateBadge } from '../screens/flows/parts';
import { Icon } from './Icon';
import { Link } from './Link';
import { OwnerMenu } from './OwnerMenu';
import { useTheme } from './theme';

export function TopBar({ title, owner, onSignedOut }: { title: string; owner: Owner; onSignedOut: () => void }) {
  const { theme, choose } = useTheme();
  const nextTheme = theme === 'dark' ? 'light' : 'dark';
  const { list } = useFlowList(onSignedOut);
  const { state: attention } = useAttentionItems();

  return (
    <header className="topbar">
      <nav className="crumbs" aria-label={t('topbar.breadcrumb')}>
        <strong>{title}</strong>
      </nav>
      <span className="spacer" />
      {list.kind === 'loaded' ? <Health flows={list.flows} items={attention.kind === 'loaded' ? attention.items : []} /> : null}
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

type Part = { key: string; tone: 'warn' | 'ok' | 'neutral'; text: string };

// The overall state, only as far as the flows list and the open attention items support it: how many things need
// attention (every open item, and each flow that is paused, late or never checked successfully without an item about
// it; see attentionSummary), how many flows are healthy and how many disabled. Nothing is said while the flows list
// cannot be read; without the items, the flows alone are counted.
function Health({ flows, items }: { flows: FlowSummary[]; items: AttentionItem[] }) {
  const { count: attention, covered } = attentionSummary(items, flows);
  const healthy = flows.filter((flow) => flow.state === 'active' && !flow.running && stateBadge(flow).tone === 'ok' && !covered.has(flow.id)).length;
  const disabled = flows.filter((flow) => flow.state === 'disabled').length;
  const parts: Part[] = [];
  if (flows.length === 0) {
    if (attention > 0) {
      parts.push({ key: 'attention', tone: 'warn', text: t(attention === 1 ? 'topbar.health.attention' : 'topbar.health.attention.many', { count: attention }) });
    }

    parts.push({ key: 'none', tone: 'neutral', text: t('topbar.health.noFlows') });
  } else {
    if (attention > 0) {
      parts.push({ key: 'attention', tone: 'warn', text: t(attention === 1 ? 'topbar.health.attention' : 'topbar.health.attention.many', { count: attention }) });
    }

    if (healthy > 0) {
      parts.push({ key: 'healthy', tone: 'ok', text: t('topbar.health.healthy', { count: healthy }) });
    }

    if (disabled > 0) {
      parts.push({ key: 'disabled', tone: 'neutral', text: t('topbar.health.disabled', { count: disabled }) });
    }

    if (parts.length === 0) {
      parts.push({ key: 'count', tone: 'neutral', text: t('topbar.health.count', { count: flows.length }) });
    }
  }

  return (
    <Link className="health" href={flows.length === 0 || items.length > 0 ? '/' : '/flows'} title={t('topbar.health')}>
      {parts.map((part, index) => (
        <span className="row health-part" key={part.key}>
          {index > 0 ? <span className="sep" aria-hidden="true" /> : null}
          <span className={`dot ${part.tone}`} />
          {part.text}
        </span>
      ))}
    </Link>
  );
}
