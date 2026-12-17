import type { ChangeEvent, ReactNode } from 'react';
import type { Connection } from '../../api/connections';
import { Icon } from '../../app/Icon';
import { Link } from '../../app/Link';
import { t, type MessageKey } from '../../messages/messages';
import { FieldError } from '../connections/parts';
import type { Errors, Field, FormValues } from './values';

type FormProps = {
  idPrefix: string;
  values: FormValues;
  onChange: (patch: Partial<FormValues>) => void;
  errors: Errors;
  connections: Connection[];
  // The flow being changed: its own connections stay choosable whatever their state, and "Used by" names other flows.
  flowId: string | null;
  withName: boolean;
  // The flow has mirrors (S-054): its connections and its calendar are shown, not offered, with the way to mirror
  // another calendar.
  fixed?: { calendarName: string; sourceConnectionId: string; targetConnectionId: string } | null;
};

export function fieldId(idPrefix: string, field: Field): string {
  return `${idPrefix}-${field}`;
}

// A field to move the focus to, scrolled clear of the sticky footer first: a field under the footer is inside the
// viewport, so the focus alone would leave it hidden.
export function fieldToFocus(idPrefix: string, field: Field): HTMLElement | null {
  const element = document.getElementById(fieldId(idPrefix, field));
  element?.scrollIntoView?.({ block: 'nearest' });
  return element;
}

// The settings of the calendar mirror template, in the sections of the concept's node settings: connections, window
// and schedule, what a mirror shows, the Google calendar, and safety. The template form and the flow page share it.
export function FlowForm({ idPrefix, values, onChange, errors, connections, flowId, withName, fixed = null }: FormProps) {
  const id = (field: Field) => fieldId(idPrefix, field);
  const errorId = (field: Field) => `${id(field)}-error`;
  const described = (field: Field, hint?: string) => [errors[field] === undefined ? null : errorId(field), hint ?? null].filter((part) => part !== null).join(' ') || undefined;
  const text = (field: Field) => (event: ChangeEvent<HTMLInputElement>) => onChange({ [field]: event.target.value } as Partial<FormValues>);
  const microsoft = connections.filter((connection) => connection.provider === 'microsoft365');
  const google = connections.filter((connection) => connection.provider === 'google');

  return (
    <>
      <section className="flow-section" aria-labelledby={`${idPrefix}-connections`}>
        <h2 id={`${idPrefix}-connections`}>{t(withName ? 'flows.form.section.flow' : 'flows.form.section.connections')}</h2>
        {withName ? (
          <div className="field flow-name">
            <label htmlFor={id('name')}>{t('flows.form.name')}</label>
            <input
              id={id('name')}
              className={errors.name === undefined ? 'input' : 'input invalid'}
              value={values.name}
              autoComplete="off"
              aria-invalid={errors.name !== undefined}
              aria-describedby={described('name', `${id('name')}-hint`)}
              onChange={text('name')}
            />
            <FieldError id={errorId('name')} message={errors.name} />
            <span className="hint" id={`${id('name')}-hint`}>
              {t('flows.form.name.hint')}
            </span>
          </div>
        ) : null}
        {fixed !== null ? (
          <>
            <dl className="flow-connections flow-fixed" aria-describedby={`${idPrefix}-fixed`}>
              <FixedConnection provider="microsoft365" legend="flows.form.source" connections={connections} id={fixed.sourceConnectionId} />
              <FixedConnection provider="google" legend="flows.form.target" connections={connections} id={fixed.targetConnectionId} calendarName={fixed.calendarName} />
            </dl>
            <p className="hint flow-hint" id={`${idPrefix}-fixed`}>
              {t('flows.form.connections.fixed')}
            </p>
          </>
        ) : (
          <div className="flow-connections">
            <ConnectionChoice
              idPrefix={idPrefix}
              field="sourceConnectionId"
              legend="flows.form.source"
              provider="microsoft365"
              choices={microsoft}
              value={values.sourceConnectionId}
              flowId={flowId}
              error={errors.sourceConnectionId}
              onChange={(value) => onChange({ sourceConnectionId: value })}
            />
            <ConnectionChoice
              idPrefix={idPrefix}
              field="targetConnectionId"
              legend="flows.form.target"
              provider="google"
              choices={google}
              value={values.targetConnectionId}
              flowId={flowId}
              error={errors.targetConnectionId}
              onChange={(value) => onChange({ targetConnectionId: value })}
            />
          </div>
        )}
      </section>

      <section className="flow-section" aria-labelledby={`${idPrefix}-window`}>
        <h2 id={`${idPrefix}-window`}>{t('flows.form.section.window')}</h2>
        <div className="flow-grid three">
          <NumberField idPrefix={idPrefix} field="daysBack" labelKey="flows.form.daysBack" unit="flows.form.unit.days" values={values} errors={errors} onChange={onChange} />
          <NumberField idPrefix={idPrefix} field="daysAhead" labelKey="flows.form.daysAhead" unit="flows.form.unit.days" values={values} errors={errors} onChange={onChange} />
          <NumberField idPrefix={idPrefix} field="intervalMinutes" labelKey="flows.form.interval" unit="flows.form.unit.minutes" values={values} errors={errors} onChange={onChange} />
        </div>
        <p className="hint flow-hint">{t('flows.form.window.hint')}</p>
      </section>

      <section className="flow-section" aria-labelledby={`${idPrefix}-shape`}>
        <h2 id={`${idPrefix}-shape`}>{t('flows.form.section.shape')}</h2>
        <Choice
          idPrefix={idPrefix}
          field="detailLevel"
          legend="flows.form.detailLevel"
          value={values.detailLevel}
          error={errors.detailLevel}
          onChange={(value) => onChange({ detailLevel: value as FormValues['detailLevel'] })}
          options={[
            { value: 'titleTimeLocation', title: 'flows.form.detail.titleTimeLocation', detail: 'flows.form.detail.titleTimeLocation.hint' },
            { value: 'busyOnly', title: 'flows.form.detail.busyOnly', detail: 'flows.form.detail.busyOnly.hint' },
            { value: 'full', title: 'flows.form.detail.full', detail: 'flows.form.detail.full.hint' },
          ]}
          columns
        />
        <fieldset className="radio-group flow-marks">
          <legend className="field-label">{t('flows.form.marks')}</legend>
          <div className="flow-grid three">
            <MarkField idPrefix={idPrefix} field="unansweredMark" labelKey="flows.form.mark.unanswered" values={values} errors={errors} onChange={onChange} />
            <MarkField idPrefix={idPrefix} field="tentativeMark" labelKey="flows.form.mark.tentative" values={values} errors={errors} onChange={onChange} />
            <MarkField idPrefix={idPrefix} field="declinedMark" labelKey="flows.form.mark.declined" values={values} errors={errors} onChange={onChange} />
          </div>
          <p className="hint flow-hint">{t('flows.form.marks.hint')}</p>
        </fieldset>
        <label className="check flow-check">
          <input type="checkbox" checked={values.mirrorDeclined} onChange={(event) => onChange({ mirrorDeclined: event.target.checked })} />
          <span>
            {t('flows.form.mirrorDeclined')}
            <span className="hint">{t('flows.form.mirrorDeclined.hint', { mark: values.declinedMark })}</span>
          </span>
        </label>
        <Choice
          idPrefix={idPrefix}
          field="privateAppointments"
          legend="flows.form.private"
          value={values.privateAppointments}
          error={errors.privateAppointments}
          onChange={(value) => onChange({ privateAppointments: value as FormValues['privateAppointments'] })}
          options={[
            { value: 'mask', title: 'flows.form.private.mask', detail: 'flows.form.private.mask.hint' },
            { value: 'skip', title: 'flows.form.private.skip', detail: 'flows.form.private.skip.hint' },
          ]}
          columns
        />
      </section>

      <section className="flow-section" aria-labelledby={`${idPrefix}-google`}>
        <h2 id={`${idPrefix}-google`}>{t('flows.form.section.google')}</h2>
        <Choice
          idPrefix={idPrefix}
          field="reminders"
          legend="flows.form.reminders"
          value={values.reminders}
          error={errors.reminders}
          onChange={(value) => onChange({ reminders: value as FormValues['reminders'] })}
          options={[
            { value: 'none', title: 'flows.form.reminders.none', detail: 'flows.form.reminders.none.hint' },
            { value: 'calendarDefault', title: 'flows.form.reminders.calendarDefault', detail: 'flows.form.reminders.calendarDefault.hint' },
          ]}
          columns
        />
        <div className="flow-marker">
          <label className="check flow-check">
            <input type="checkbox" checked={values.markerEnabled} onChange={(event) => onChange({ markerEnabled: event.target.checked })} />
            <span>
              {t('flows.form.marker')}
              <span className="hint">{t('flows.form.marker.hint')}</span>
            </span>
          </label>
          <NumberField
            idPrefix={idPrefix}
            field="markerDelayMinutes"
            labelKey="flows.form.markerDelay"
            unit="flows.form.unit.minutes"
            values={values}
            errors={errors}
            onChange={onChange}
            disabled={!values.markerEnabled}
          />
        </div>
      </section>

      <section className="flow-section" aria-labelledby={`${idPrefix}-safety`}>
        <h2 id={`${idPrefix}-safety`}>{t('flows.form.section.safety')}</h2>
        <div className="flow-grid three">
          <NumberField idPrefix={idPrefix} field="guardPercent" labelKey="flows.form.guardPercent" unit="flows.form.unit.percent" values={values} errors={errors} onChange={onChange} />
          <NumberField idPrefix={idPrefix} field="guardMinimum" labelKey="flows.form.guardMinimum" unit="flows.form.unit.events" values={values} errors={errors} onChange={onChange} />
        </div>
        <p className="hint flow-hint">{t('flows.form.guard.hint')}</p>
      </section>
    </>
  );
}

type ChoiceOption = { value: string; title: MessageKey; detail: MessageKey };

function Choice(props: {
  idPrefix: string;
  field: Field;
  legend: MessageKey;
  value: string;
  error: string | undefined;
  options: ChoiceOption[];
  onChange: (value: string) => void;
  columns?: boolean;
}) {
  const { idPrefix, field, legend, value, error, options, onChange, columns = false } = props;
  const errorId = `${fieldId(idPrefix, field)}-error`;
  return (
    <fieldset className="field radio-group flow-choice" aria-describedby={error === undefined ? undefined : errorId}>
      <legend className="field-label">{t(legend)}</legend>
      <div className={columns ? `choice columns${options.length === 3 ? ' three' : ''}` : 'choice'}>
        {options.map((option, index) => (
          <label key={option.value}>
            <input
              type="radio"
              name={fieldId(idPrefix, field)}
              id={index === 0 ? fieldId(idPrefix, field) : undefined}
              value={option.value}
              checked={value === option.value}
              onChange={() => onChange(option.value)}
            />
            <b>{t(option.title)}</b>
            <small>{t(option.detail)}</small>
          </label>
        ))}
      </div>
      <FieldError id={errorId} message={error} />
    </fieldset>
  );
}

function NumberField(props: {
  idPrefix: string;
  field: Field;
  labelKey: MessageKey;
  unit: MessageKey;
  values: FormValues;
  errors: Errors;
  onChange: (patch: Partial<FormValues>) => void;
  disabled?: boolean;
}) {
  const { idPrefix, field, labelKey, unit, values, errors, onChange, disabled = false } = props;
  const id = fieldId(idPrefix, field);
  const error = disabled ? undefined : errors[field];
  return (
    <div className="field">
      <label htmlFor={id}>{t(labelKey)}</label>
      <div className="input-group">
        <input
          id={id}
          className={error === undefined ? 'input num' : 'input num invalid'}
          inputMode="numeric"
          autoComplete="off"
          value={values[field]}
          disabled={disabled}
          aria-invalid={error !== undefined}
          aria-describedby={[error === undefined ? null : `${id}-error`, `${id}-unit`].filter((part) => part !== null).join(' ')}
          onChange={(event) => onChange({ [field]: event.target.value } as Partial<FormValues>)}
        />
        <span className="suffix" id={`${id}-unit`}>
          {t(unit)}
        </span>
      </div>
      <FieldError id={`${id}-error`} message={error} />
    </div>
  );
}

function MarkField(props: { idPrefix: string; field: Field; labelKey: MessageKey; values: FormValues; errors: Errors; onChange: (patch: Partial<FormValues>) => void }) {
  const { idPrefix, field, labelKey, values, errors, onChange } = props;
  const id = fieldId(idPrefix, field);
  const error = errors[field];
  return (
    <div className="field">
      <label htmlFor={id}>{t(labelKey)}</label>
      <input
        id={id}
        className={error === undefined ? 'input mono' : 'input mono invalid'}
        value={values[field]}
        autoComplete="off"
        spellCheck={false}
        aria-invalid={error !== undefined}
        aria-describedby={error === undefined ? undefined : `${id}-error`}
        onChange={(event) => onChange({ [field]: event.target.value } as Partial<FormValues>)}
      />
      <FieldError id={`${id}-error`} message={error} />
    </div>
  );
}

// A connection the flow keeps (S-054): its name and what it reads or writes, as text.
function FixedConnection(props: { provider: 'microsoft365' | 'google'; legend: MessageKey; connections: Connection[]; id: string; calendarName?: string }) {
  const { provider, legend, connections, id, calendarName } = props;
  const connection = connections.find((candidate) => candidate.id === id);
  const detail = calendarName === undefined ? (connection?.accountName ?? '') : t('flows.form.connection.calendar', { calendar: calendarName });
  return (
    <div className="field flow-fixed-connection">
      <dt className="field-label">
        <span className="prov">
          <Icon name={provider === 'google' ? 'google' : 'ms'} />
        </span>
        {t(legend)}
      </dt>
      <dd>
        <b className="flow-choice-label">{connection?.label ?? t('flows.route.unknown')}</b>
        {detail === '' ? null : <small>{detail}</small>}
      </dd>
    </div>
  );
}

// Why a connection cannot be chosen, or null. The flow's own connection stays choosable: the flow already uses it.
export function unavailableReason(connection: Connection, flowId: string | null, current: boolean): string | null {
  if (current) {
    return null;
  }

  if (connection.state === 'reauthorizationRequired') {
    return t('flows.form.connection.needsReauthorization');
  }

  if (connection.state === 'pending') {
    return t('flows.form.connection.pending');
  }

  if (connection.provider === 'microsoft365') {
    const user = connection.usedBy.find((flow) => flow.id !== flowId);
    if (user !== undefined) {
      return t('flows.form.connection.usedBy', { flow: user.name });
    }
  } else if (connection.targetCalendarName === null) {
    return t('flows.form.connection.noCalendar');
  }

  return null;
}

function ConnectionChoice(props: {
  idPrefix: string;
  field: 'sourceConnectionId' | 'targetConnectionId';
  legend: MessageKey;
  provider: 'microsoft365' | 'google';
  choices: Connection[];
  value: string;
  flowId: string | null;
  error: string | undefined;
  onChange: (value: string) => void;
}) {
  const { idPrefix, field, legend, provider, choices, value, flowId, error, onChange } = props;
  const errorId = `${fieldId(idPrefix, field)}-error`;
  const firstChoosable = choices.find((connection) => connection.id === value) ?? choices.find((connection) => unavailableReason(connection, flowId, false) === null);
  let empty: ReactNode = null;
  if (choices.length === 0) {
    empty = (
      <p className="flow-empty-choice">
        {t(provider === 'google' ? 'flows.form.target.none' : 'flows.form.source.none')} <Link href="/connections">{t('flows.form.connections.link')}</Link>
      </p>
    );
  }

  // When none can be chosen and one waits for its sign-in (its wizard was closed before it), that is what to do next.
  const signInPending = firstChoosable === undefined ? choices.find((connection) => connection.state === 'pending') : undefined;

  return (
    <fieldset className="field radio-group flow-choice" aria-describedby={error === undefined ? undefined : errorId}>
      <legend className="field-label">
        <span className="prov">
          <Icon name={provider === 'google' ? 'google' : 'ms'} />
        </span>
        {t(legend)}
      </legend>
      {empty ?? (
        <div className="choice">
          {choices.map((connection) => {
            const current = connection.id === value;
            const reason = unavailableReason(connection, flowId, current);
            const detail =
              provider === 'google'
                ? connection.targetCalendarName === null
                  ? (connection.accountName ?? '')
                  : t('flows.form.connection.calendar', { calendar: connection.targetCalendarName })
                : (connection.accountName ?? '');
            return (
              <label key={connection.id} className={reason === null ? undefined : 'disabled'}>
                <input
                  type="radio"
                  name={fieldId(idPrefix, field)}
                  id={connection === firstChoosable ? fieldId(idPrefix, field) : undefined}
                  value={connection.id}
                  checked={current}
                  disabled={reason !== null}
                  onChange={() => onChange(connection.id)}
                />
                <b className="flow-choice-label">{connection.label}</b>
                <small>
                  {reason === null ? detail : <span className="flow-choice-reason">{reason}</span>}
                  {reason !== null && detail !== '' ? <span className="flow-choice-detail">{detail}</span> : null}
                </small>
              </label>
            );
          })}
        </div>
      )}
      {signInPending === undefined ? null : (
        <p className="flow-empty-choice flow-choice-hint">
          {t('flows.form.connection.signInPending', { connection: signInPending.label })} <Link href={`/connections/${signInPending.id}`}>{t('flows.form.connection.signInLink')}</Link>
        </p>
      )}
      <FieldError id={errorId} message={error} />
    </fieldset>
  );
}
