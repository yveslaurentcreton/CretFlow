import { Fragment, type ReactNode } from 'react';
import type { AttentionItem } from '../../api/attention';
import type { IconName } from '../../app/Icon';
import { Link } from '../../app/Link';
import { formatDate } from '../../messages/format';
import { t, type MessageKey } from '../../messages/messages';
import type { Later } from './actions';

// What each kind of attention item says: what happened and what CretFlow did (body), and what the owner can do now
// (next). A kind this screen does not know is shown in a general form, never hidden: what it concerns and since when,
// with a link to its flow or connection.

export type Tone = 'danger' | 'warn' | 'neutral';

export type Described = {
  tone: Tone;
  icon: IconName;
  title: ReactNode;
  body: string[];
  next: string | null;
  // A reference for the owner, such as a provider's code; never the main text.
  code: string | null;
  known: boolean;
};

export const flowKinds = {
  removalsHeld: 'flow.removalsHeld',
  itemFailed: 'flow.itemFailed',
  googleUsageLimit: 'flow.googleUsageLimit',
  deletionIncomplete: 'flow.deletionIncomplete',
  late: 'flow.late',
  targetCalendarMissing: 'flow.targetCalendarMissing',
  definitionNotRunnable: 'flow.definitionNotRunnable',
  orphansKept: 'flow.orphansKept',
} as const;

// The kinds whose cause the owner corrects on the flow's page, so the list links to it beside the item's action.
export const correctedOnTheFlow: ReadonlySet<string> = new Set<string>([flowKinds.targetCalendarMissing, flowKinds.definitionNotRunnable]);

const reasons: Record<string, MessageKey> = {
  grantRejected: 'attention.reason.grantRejected',
  scopeMissing: 'attention.reason.scopeMissing',
  clientRejected: 'attention.reason.clientRejected',
  policyBlocked: 'attention.reason.policyBlocked',
  keysMissing: 'attention.reason.keysMissing',
  secretExpiresSoon: 'attention.reason.secretExpiresSoon',
  secretExpired: 'attention.reason.secretExpired',
};

// A text with {placeholders} filled by elements, such as the subject's link in a title.
export function withNodes(text: string, nodes: Record<string, ReactNode>): ReactNode {
  return text.split(/(\{\w+\})/).map((part, index) => {
    const name = /^\{(\w+)\}$/.exec(part)?.[1];
    return <Fragment key={index}>{name !== undefined && name in nodes ? nodes[name] : part}</Fragment>;
  });
}

export function subjectHref(item: AttentionItem): string | null {
  switch (item.subject.kind) {
    case 'flow':
      return `/flows/${item.subject.id}`;
    case 'connection':
      return `/connections/${item.subject.id}`;
    default:
      return null;
  }
}

function subjectName(item: AttentionItem): string {
  if (item.subject.label !== null) {
    return item.subject.label;
  }

  return t(item.subject.kind === 'flow' ? 'attention.subject.flowGone' : 'attention.subject.unknown');
}

// The subject's name, a link to its page while it exists.
function Subject({ item }: { item: AttentionItem }) {
  const href = subjectHref(item);
  if (item.subject.label === null || href === null) {
    return <span className="attention-subject">{subjectName(item)}</span>;
  }

  return (
    <Link className="attention-subject" href={href}>
      {item.subject.label}
    </Link>
  );
}

function title(item: AttentionItem, key: MessageKey, values: Record<string, string | number> = {}): ReactNode {
  return withNodes(t(key, values), { subject: <Subject item={item} /> });
}

// later: the flow does not run for the item's own reason (disabled, or paused for another), so an answer is applied
// when it runs again; the next step says so instead of promising that the flow resumes.
export function describeItem(item: AttentionItem, later: Later = null): Described {
  const count = item.details.count ?? null;
  switch (item.kind) {
    case flowKinds.removalsHeld: {
      const shown = count ?? 0;
      const threshold = item.details.threshold ?? null;
      return {
        tone: 'warn',
        icon: 'shield',
        title: title(item, 'attention.flow.removalsHeld.title', { count: shown }),
        body: [threshold === null ? t('attention.flow.removalsHeld.bodyNoLimit', { count: shown }) : t('attention.flow.removalsHeld.body', { count: shown, threshold })],
        next: later === null ? t('attention.flow.removalsHeld.next') : t('attention.flow.removalsHeld.nextLater'),
        code: null,
        known: true,
      };
    }
    case flowKinds.itemFailed: {
      const one = (count ?? item.failedItems?.length ?? 1) === 1;
      return {
        tone: 'danger',
        icon: 'alert',
        title: one ? title(item, 'attention.flow.itemFailed.titleOne') : title(item, 'attention.flow.itemFailed.title', { count: count ?? item.failedItems?.length ?? 0 }),
        body: [t(one ? 'attention.flow.itemFailed.bodyOne' : 'attention.flow.itemFailed.body')],
        next: t(one ? 'attention.flow.itemFailed.nextOne' : 'attention.flow.itemFailed.next'),
        code: null,
        known: true,
      };
    }
    case flowKinds.googleUsageLimit:
      return {
        tone: 'warn',
        icon: 'clock',
        title: title(item, 'attention.flow.googleUsageLimit.title'),
        body: [t('attention.flow.googleUsageLimit.body')],
        next: later === null ? t('attention.flow.googleUsageLimit.next') : t('attention.flow.googleUsageLimit.nextLater'),
        code: item.details.providerCode,
        known: true,
      };
    case flowKinds.targetCalendarMissing: {
      const calendar = item.targetCalendar ?? null;
      const named = calendar !== null && calendar.name !== null && calendar.connectionLabel !== null;
      return {
        tone: 'warn',
        icon: 'calendar',
        title: title(item, 'attention.flow.targetCalendarMissing.title'),
        body: [
          named
            ? t('attention.flow.targetCalendarMissing.body', { calendar: calendar.name ?? '', connection: calendar.connectionLabel ?? '' })
            : t('attention.flow.targetCalendarMissing.bodyUnnamed'),
        ],
        next: t('attention.flow.targetCalendarMissing.next'),
        code: null,
        known: true,
      };
    }
    case flowKinds.definitionNotRunnable:
      return {
        tone: 'warn',
        icon: 'alert',
        title: title(item, 'attention.flow.definitionNotRunnable.title'),
        body: [t('attention.flow.definitionNotRunnable.body')],
        next: t('attention.flow.definitionNotRunnable.next'),
        code: null,
        known: true,
      };
    case flowKinds.deletionIncomplete:
      return {
        tone: 'warn',
        icon: 'trash',
        title: title(item, 'attention.flow.deletionIncomplete.title'),
        body: [
          count === 0
            ? t('attention.flow.deletionIncomplete.bodyMarker')
            : count === 1
              ? t('attention.flow.deletionIncomplete.bodyOne')
              : t('attention.flow.deletionIncomplete.body', { count: count ?? 0 }),
        ],
        next: t(count === 0 ? 'attention.flow.deletionIncomplete.nextMarker' : 'attention.flow.deletionIncomplete.next'),
        code: item.details.reason,
        known: true,
      };
    case flowKinds.late:
      return {
        tone: 'danger',
        icon: 'clock',
        title: title(item, 'attention.flow.late.title'),
        body: [t('attention.flow.late.body')],
        next: t('attention.flow.late.next'),
        code: null,
        known: true,
      };
    case flowKinds.orphansKept:
      // No action (S-048): the next daily check that no longer finds too many resolves it.
      return {
        tone: 'warn',
        icon: 'shield',
        title: title(item, 'attention.flow.orphansKept.title', { count: count ?? 0 }),
        body: [t('attention.flow.orphansKept.body', { count: count ?? 0, threshold: item.details.threshold ?? 0 })],
        next: t('attention.flow.orphansKept.next'),
        code: null,
        known: true,
      };
    case 'connection.reauthorizationRequired':
      return {
        tone: 'danger',
        icon: 'key',
        title: title(item, 'attention.connection.reauthorizationRequired.title'),
        body: [reasonText(item), t('attention.connection.reauthorizationRequired.did'), item.explanation?.text ?? ''].filter((text) => text !== ''),
        next: null,
        code: item.details.providerCode,
        known: true,
      };
    case 'connection.secretExpiresSoon': {
      const date = item.details.secretExpiresOn === null ? '' : formatDate(item.details.secretExpiresOn);
      const expired = item.details.reason === 'secretExpired';
      return {
        tone: expired ? 'danger' : 'warn',
        icon: 'key',
        title: title(item, expired ? 'attention.connection.secretExpired.title' : 'attention.connection.secretExpiresSoon.title', { date }),
        body: [reasonText(item)].filter((text) => text !== ''),
        next: null,
        code: null,
        known: true,
      };
    }
    default:
      return {
        tone: 'neutral',
        icon: 'info',
        title: title(item, 'attention.unknown.title'),
        body: [t('attention.unknown.body')],
        next: t(item.subject.kind === 'connection' ? 'attention.unknown.nextConnection' : 'attention.unknown.nextFlow'),
        code: item.kind,
        known: false,
      };
  }
}

// The reason in words, with the Testing hint where it applies; a reason this screen does not know is shown as its code.
function reasonText(item: AttentionItem): string {
  const reason = item.details.reason;
  if (reason === null) {
    return '';
  }

  const key = reasons[reason];
  const date = item.details.secretExpiresOn === null ? '' : formatDate(item.details.secretExpiresOn);
  const text = key === undefined ? reason : t(key, { date });
  return item.details.testingHint ? `${text} ${t('attention.testingHint')}` : text;
}
