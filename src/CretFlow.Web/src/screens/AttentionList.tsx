import { useEffect, useState } from 'react';
import { getOpenAttentionItems, type AttentionItem } from '../api/attention';
import { Link } from '../app/Link';
import { t, type MessageKey } from '../messages/messages';

const kindTitles: Record<string, MessageKey> = {
  'connection.reauthorizationRequired': 'attention.kind.reauthorizationRequired',
  'connection.secretExpiresSoon': 'attention.kind.secretExpiresSoon',
  'flow.targetCalendarMissing': 'attention.kind.targetCalendarMissing',
  'flow.definitionNotRunnable': 'attention.kind.definitionNotRunnable',
};

const reasons: Record<string, MessageKey> = {
  grantRejected: 'attention.reason.grantRejected',
  scopeMissing: 'attention.reason.scopeMissing',
  clientRejected: 'attention.reason.clientRejected',
  policyBlocked: 'attention.reason.policyBlocked',
  keysMissing: 'attention.reason.keysMissing',
  secretExpiresSoon: 'attention.reason.secretExpiresSoon',
  secretExpired: 'attention.reason.secretExpired',
  targetCalendarMissing: 'attention.reason.targetCalendarMissing',
  definitionNotRunnable: 'attention.reason.definitionNotRunnable',
};

const dateTime = new Intl.DateTimeFormat(undefined, { dateStyle: 'medium', timeStyle: 'short' });

// The open attention items, as a plain list; nothing at all when there are none or they cannot be read.
export function AttentionList() {
  const [items, setItems] = useState<AttentionItem[]>([]);

  useEffect(() => {
    let current = true;
    getOpenAttentionItems().then(
      (open) => current && setItems(open),
      () => current && setItems([]),
    );
    return () => {
      current = false;
    };
  }, []);

  if (items.length === 0) {
    return null;
  }

  return (
    <section className="attention" aria-labelledby="attention-title">
      <div className="section-head">
        <h2 id="attention-title">{t('attention.title')}</h2>
        <span className="muted">{t('attention.count', { count: items.length })}</span>
      </div>
      <ul className="attention-list">
        {items.map((item) => (
          <AttentionRow key={item.id} item={item} />
        ))}
      </ul>
    </section>
  );
}

function AttentionRow({ item }: { item: AttentionItem }) {
  const reason = item.details.reason === null ? undefined : reasons[item.details.reason];
  const kind = kindTitles[item.kind];
  const subject = item.subject.label ?? t('attention.subject.unknown');
  return (
    <li className="card attention-item">
      <div className="attention-head">
        {item.subject.kind === 'connection' ? (
          <Link className="attention-subject" href={`/connections/${item.subject.id}`}>
            {subject}
          </Link>
        ) : (
          <span className="attention-subject">{subject}</span>
        )}
        <span className="attention-kind">{kind === undefined ? item.kind : t(kind)}</span>
      </div>
      <p className="attention-what">
        {reason === undefined ? item.details.reason : t(reason, { date: item.details.secretExpiresOn ?? '' })}
        {item.details.testingHint ? ` ${t('attention.testingHint')}` : null}
      </p>
      {item.explanation === null ? null : <p className="attention-explanation">{item.explanation.text}</p>}
      <dl className="attention-facts">
        {item.details.providerCode === null ? null : (
          <>
            <dt>{t('attention.providerCode')}</dt>
            <dd>
              <code>{item.details.providerCode}</code>
            </dd>
          </>
        )}
        <dt>{t('attention.firstSeen')}</dt>
        <dd>
          <time dateTime={item.firstSeenAt}>{dateTime.format(new Date(item.firstSeenAt))}</time>
        </dd>
        <dt>{t('attention.lastSeen')}</dt>
        <dd>
          <time dateTime={item.lastSeenAt}>{dateTime.format(new Date(item.lastSeenAt))}</time>
        </dd>
      </dl>
    </li>
  );
}
