import { useState } from 'react';
import type { RunItem, RunItemAction, RunItemField } from '../../api/runs';
import { Icon, type IconName } from '../../app/Icon';
import { t, type MessageKey } from '../../messages/messages';
import { describeItem, failureNext, formatEventStart, formatInterval, responseText } from './describe';

// The items of a run, or of one appointment's history: the sentence, when the event is, what changed (before and
// after), why an item failed, and the way to the appointment's history.

export const itemsPerStep = 50;

const actionIcons: Record<RunItemAction, IconName> = {
  created: 'plus',
  updated: 'edit',
  removed: 'trash',
  retired: 'clock',
  recreated: 'refresh',
  skipped: 'x',
  failed: 'alert',
};

const actionNames: Record<RunItemAction, MessageKey> = {
  created: 'activity.action.created',
  updated: 'activity.action.updated',
  removed: 'activity.action.removed',
  retired: 'activity.action.retired',
  recreated: 'activity.action.recreated',
  skipped: 'activity.action.skipped',
  failed: 'activity.action.failed',
};

export function ActionIcon({ action }: { action: RunItemAction }) {
  return (
    <span className={`act-item-icon ${action}`} title={t(actionNames[action] ?? 'activity.action.updated')}>
      <Icon name={actionIcons[action] ?? 'edit'} size="xs" />
      <span className="sr-only">{t(actionNames[action] ?? 'activity.action.updated')}</span>
    </span>
  );
}

// When the event is: the time the item recorded, or the start it noted.
export function eventTime(item: RunItem, timeZone: string): string | null {
  const time = item.fields.find((field) => field.field === 'time');
  const recorded = time === undefined ? null : formatInterval(time.after, timeZone);
  if (recorded !== null) {
    return recorded;
  }

  return item.eventStart === null ? null : formatEventStart(item.eventStart, timeZone);
}

type ItemListProps = {
  items: RunItem[];
  timeZone: string;
  onHistory: (linkId: string, opener: HTMLElement) => void;
  label: string;
  id?: string;
};

// At most itemsPerStep items at first, then more on request, so a first mirroring of hundreds of events stays light.
export function ItemList({ items, timeZone, onHistory, label, id }: ItemListProps) {
  const [shown, setShown] = useState(itemsPerStep);
  const rest = items.length - shown;
  return (
    <>
      <ul className="act-items" aria-label={label} id={id}>
        {items.slice(0, shown).map((item) => (
          <ItemRow key={item.id} item={item} timeZone={timeZone} onHistory={onHistory} />
        ))}
      </ul>
      {rest > 0 ? (
        <button type="button" className="btn sm act-more-items" onClick={() => setShown(shown + itemsPerStep)}>
          {t('activity.items.more', { count: Math.min(rest, itemsPerStep), total: rest })}
        </button>
      ) : null}
    </>
  );
}

function ItemRow({ item, timeZone, onHistory }: { item: RunItem; timeZone: string; onHistory: (linkId: string, opener: HTMLElement) => void }) {
  const when = eventTime(item, timeZone);
  const linkId = item.linkId;
  return (
    <li className={`act-item ${item.action}`}>
      <ActionIcon action={item.action} />
      <div className="act-item-body">
        <p className="act-sentence">{describeItem(item, timeZone)}</p>
        {when === null ? null : <p className="act-item-sub">{when}</p>}
        {item.action === 'failed' ? <ItemError code={item.errorCode} /> : null}
        {item.action === 'updated' || item.action === 'recreated' ? <FieldChanges fields={item.fields} timeZone={timeZone} /> : null}
      </div>
      {linkId === null ? null : (
        <button type="button" className="btn ghost sm act-history-button" onClick={(event) => onHistory(linkId, event.currentTarget)}>
          <Icon name="clock" size="xs" />
          {t('activity.history.open')} <span className="sr-only">{t('activity.history.openOf', { subject: item.title ?? t('activity.subject.unknown') })}</span>
        </button>
      )}
    </li>
  );
}

// What happens next to a failed item; the code is a reference for a support question, after the words.
export function ItemError({ code }: { code: string | null }) {
  return (
    <div className="act-error">
      <p>{failureNext(code)}</p>
      {code === null ? null : (
        <p className="act-error-code">
          {t('activity.error.code')} <code>{code}</code>
        </p>
      )}
    </div>
  );
}

const fieldNames: Record<RunItemField['field'], MessageKey> = {
  time: 'activity.field.time',
  title: 'activity.field.title',
  location: 'activity.field.location',
  responseState: 'activity.field.responseState',
};

function fieldValue(field: RunItemField, value: string | null, timeZone: string): string | null {
  if (value === null) {
    return null;
  }

  switch (field.field) {
    case 'time':
      return formatInterval(value, timeZone) ?? value;
    case 'responseState':
      return responseText(value);
    default:
      return value;
  }
}

// The fields of an update as before and after. A field whose earlier value was not kept says so; a title or location
// without its value says that it was not kept, never that it is empty.
export function FieldChanges({ fields, timeZone }: { fields: RunItemField[]; timeZone: string }) {
  const shown = fields.filter((field) => !field.beforeKept || field.before !== field.after);
  if (shown.length === 0) {
    return null;
  }

  return (
    <dl className="act-fields">
      {shown.map((field) => {
        const after = fieldValue(field, field.after, timeZone);
        const before = fieldValue(field, field.before, timeZone);
        if (!field.beforeKept && after === null) {
          // Neither value is kept any more: the field only says that.
          return (
            <div className="act-field" key={field.field}>
              <dt>{t(fieldNames[field.field] ?? 'activity.field.title')}</dt>
              <dd>
                <span className="act-not-kept">{t('activity.field.notKept')}</span>
              </dd>
            </div>
          );
        }

        return (
          <div className="act-field" key={field.field}>
            <dt>{t(fieldNames[field.field] ?? 'activity.field.title')}</dt>
            <dd>
              {field.beforeKept ? (
                before === null ? (
                  <span className="act-before none">{t('activity.field.none')}</span>
                ) : (
                  <del className="act-before">
                    <span className="sr-only">{t('activity.field.before')}</span>
                    {before}
                  </del>
                )
              ) : (
                <span className="act-before none">{t('activity.field.beforeNotKept')}</span>
              )}
              <span className="act-after">
                <Icon name="arrow-right" size="xs" />
                <span className="sr-only">{t('activity.field.after')}</span>
                {after === null ? (
                  <span className="act-not-kept">{field.field === 'title' || field.field === 'location' ? t('activity.field.notKept') : t('activity.field.none')}</span>
                ) : (
                  <ins>{after}</ins>
                )}
              </span>
            </dd>
          </div>
        );
      })}
    </dl>
  );
}
