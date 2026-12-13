import type { Connection, DefinitionProblem, Problem } from '../../api/connections';
import { actionType, triggerType, type DetailLevel, type FlowDefinition, type TemplateSettings } from '../../api/flows';
import { t, type MessageKey } from '../../messages/messages';

// The form of the template and of the flow page: what the owner types, as text until it is sent.
export type FormValues = {
  name: string;
  sourceConnectionId: string;
  targetConnectionId: string;
  daysBack: string;
  daysAhead: string;
  intervalMinutes: string;
  detailLevel: DetailLevel;
  unansweredMark: string;
  tentativeMark: string;
  declinedMark: string;
  mirrorDeclined: boolean;
  privateAppointments: 'mask' | 'skip';
  reminders: 'none' | 'calendarDefault';
  markerEnabled: boolean;
  markerDelayMinutes: string;
  guardMinimum: string;
  guardPercent: string;
};

export type Field = Exclude<keyof FormValues, 'mirrorDeclined' | 'markerEnabled'>;

export type Errors = Partial<Record<Field, string>>;

// Fields in reading order: the focus goes to the first one with a problem.
export const fieldOrder: Field[] = [
  'name',
  'sourceConnectionId',
  'targetConnectionId',
  'daysBack',
  'daysAhead',
  'intervalMinutes',
  'detailLevel',
  'unansweredMark',
  'tentativeMark',
  'declinedMark',
  'privateAppointments',
  'reminders',
  'markerDelayMinutes',
  'guardMinimum',
  'guardPercent',
];

// The setting's path in the template's settings, as the server names it.
const settingPaths: Record<string, Field> = {
  daysBack: 'daysBack',
  daysAhead: 'daysAhead',
  intervalMinutes: 'intervalMinutes',
  detailLevel: 'detailLevel',
  'marks.unanswered': 'unansweredMark',
  'marks.tentative': 'tentativeMark',
  'marks.declined': 'declinedMark',
  privateAppointments: 'privateAppointments',
  reminders: 'reminders',
  markerDelayMinutes: 'markerDelayMinutes',
  'guard.minimum': 'guardMinimum',
  'guard.percent': 'guardPercent',
};

// The ranges come from the node types' declared settings (GET /api/node-types), never from numbers copied here: a
// field whose range is not declared is checked only for its form, and the server's own words name the range.
export type Limit = { minimum: number; maximum: number };
export type Limits = Partial<Record<Field, Limit>>;

type Kind = 'days' | 'minutes' | 'events' | 'percent';
const numberFields: Partial<Record<Field, Kind>> = {
  daysBack: 'days',
  daysAhead: 'days',
  intervalMinutes: 'minutes',
  markerDelayMinutes: 'minutes',
  guardMinimum: 'events',
  guardPercent: 'percent',
};

const numberTexts: Record<Kind, { plain: MessageKey; range: MessageKey }> = {
  days: { plain: 'flows.form.error.days', range: 'flows.form.error.days.range' },
  minutes: { plain: 'flows.form.error.minutes', range: 'flows.form.error.minutes.range' },
  events: { plain: 'flows.form.error.events', range: 'flows.form.error.events.range' },
  percent: { plain: 'flows.form.error.percent', range: 'flows.form.error.percent.range' },
};

const markFields = ['unansweredMark', 'tentativeMark', 'declinedMark'] as const;

const fieldMessages: Partial<Record<Field, MessageKey>> = {
  sourceConnectionId: 'flows.form.error.source',
  targetConnectionId: 'flows.form.error.target',
  detailLevel: 'flows.form.error.choice',
  privateAppointments: 'flows.form.error.choice',
  reminders: 'flows.form.error.choice',
};

// The declared ranges of the form's fields: an integer's minimum and maximum, a text's length.
export function limitsOf(nodeTypes: { settingsSchema: unknown }[]): Limits {
  const limits: Limits = {};
  const visit = (schema: unknown, path: string) => {
    const properties = (schema as { properties?: Record<string, unknown> } | null)?.properties;
    if (properties === undefined || properties === null || typeof properties !== 'object') {
      return;
    }

    for (const [name, property] of Object.entries(properties)) {
      const setting = property as { type?: unknown; minimum?: unknown; maximum?: unknown; minLength?: unknown; maxLength?: unknown };
      const field = settingPaths[path + name];
      if (setting.type === 'object') {
        visit(setting, `${path}${name}.`);
      } else if (field !== undefined && setting.type === 'integer' && typeof setting.minimum === 'number' && typeof setting.maximum === 'number') {
        limits[field] = { minimum: setting.minimum, maximum: setting.maximum };
      } else if (field !== undefined && setting.type === 'string' && typeof setting.maxLength === 'number') {
        limits[field] = { minimum: typeof setting.minLength === 'number' ? setting.minLength : 1, maximum: setting.maxLength };
      }
    }
  };

  for (const type of nodeTypes) {
    visit(type.settingsSchema, '');
  }

  return limits;
}

// The form's words for a field, with its declared range when there is one.
function formMessage(field: Field, limits: Limits): string | undefined {
  const limit = limits[field];
  const kind = numberFields[field];
  if (kind !== undefined) {
    return limit === undefined ? t(numberTexts[kind].plain) : t(numberTexts[kind].range, limit);
  }

  if ((markFields as readonly Field[]).includes(field)) {
    return limit === undefined ? t('flows.form.error.mark') : t('flows.form.error.mark.range', limit);
  }

  const key = fieldMessages[field];
  return key === undefined ? undefined : t(key);
}

export function valuesOf(settings: TemplateSettings, name = '', sourceConnectionId = '', targetConnectionId = ''): FormValues {
  return {
    name,
    sourceConnectionId,
    targetConnectionId,
    daysBack: String(settings.daysBack),
    daysAhead: String(settings.daysAhead),
    intervalMinutes: String(settings.intervalMinutes),
    detailLevel: settings.detailLevel,
    unansweredMark: settings.marks.unanswered,
    tentativeMark: settings.marks.tentative,
    declinedMark: settings.marks.declined,
    mirrorDeclined: settings.mirrorDeclined,
    privateAppointments: settings.privateAppointments,
    reminders: settings.reminders,
    markerEnabled: settings.markerEnabled,
    markerDelayMinutes: String(settings.markerDelayMinutes),
    guardMinimum: String(settings.guard.minimum),
    guardPercent: String(settings.guard.percent),
  };
}

// Only for values that passed checkValues.
export function settingsOf(values: FormValues): TemplateSettings {
  return {
    daysBack: Number(values.daysBack),
    daysAhead: Number(values.daysAhead),
    intervalMinutes: Number(values.intervalMinutes),
    detailLevel: values.detailLevel,
    marks: { unanswered: values.unansweredMark, tentative: values.tentativeMark, declined: values.declinedMark },
    mirrorDeclined: values.mirrorDeclined,
    privateAppointments: values.privateAppointments,
    reminders: values.reminders,
    markerEnabled: values.markerEnabled,
    markerDelayMinutes: Number(values.markerDelayMinutes),
    guard: { minimum: Number(values.guardMinimum), percent: Number(values.guardPercent) },
  };
}

// The form's own checks, before anything is sent: a name, the connections, whole numbers and one-line marks, each
// inside its declared range where one is known.
export function checkValues(values: FormValues, withName: boolean, limits: Limits): Errors {
  const errors: Errors = {};
  if (withName && values.name.trim() === '') {
    errors.name = t('flows.form.error.name');
  }

  if (values.sourceConnectionId === '') {
    errors.sourceConnectionId = t('flows.form.error.source');
  }

  if (values.targetConnectionId === '') {
    errors.targetConnectionId = t('flows.form.error.target');
  }

  for (const field of Object.keys(numberFields) as Field[]) {
    if (field === 'markerDelayMinutes' && !values.markerEnabled) {
      continue;
    }

    const text = String(values[field]).trim();
    const limit = limits[field];
    const value = Number(text);
    if (!/^\d+$/.test(text) || (limit !== undefined && (value < limit.minimum || value > limit.maximum))) {
      errors[field] = formMessage(field, limits);
    }
  }

  for (const field of markFields) {
    const mark = values[field];
    const limit = limits[field];
    const length = [...mark].length;
    if (mark.trim() === '' || [...mark].some(isControl) || (limit !== undefined && (length < limit.minimum || length > limit.maximum))) {
      errors[field] = formMessage(field, limits);
    }
  }

  return errors;
}

// The control characters and the line and paragraph separators, which a one-line mark cannot hold.
function isControl(character: string): boolean {
  const code = character.codePointAt(0) ?? 0;
  return code < 0x20 || (code >= 0x7f && code <= 0x9f) || code === 0x2028 || code === 0x2029;
}

// The form field a problem's path names: "settings.daysAhead" from create, "definition.nodes[0].settings.daysAhead"
// and "definition.settings.guard.minimum" from a save, "daysAhead" from the defaults; a node's connection by the node's
// type in the definition that was sent.
export function fieldOfPath(path: string, definition?: FlowDefinition): Field | undefined {
  if (path === 'name' || path === 'sourceConnectionId' || path === 'targetConnectionId') {
    return path;
  }

  const connection = /nodes\[(\d+)\]\.connectionId$/.exec(path);
  if (connection !== null && definition !== undefined) {
    const type = definition.nodes[Number(connection[1])]?.type;
    return type === triggerType ? 'sourceConnectionId' : type === actionType ? 'targetConnectionId' : undefined;
  }

  const setting = /(?:^|\.)settings\.(.+)$/.exec(path)?.[1] ?? path;
  return settingPaths[setting];
}

// A refusal's problems, each at its field in the form's own words when the form knows the field's range, else in the
// server's words; problems of other fields as the server wrote them.
export function errorsOfProblem(problem: Problem, limits: Limits, definition?: FlowDefinition): { errors: Errors; other: string[] } {
  const errors: Errors = {};
  const other: string[] = [];
  const issues: DefinitionProblem[] =
    problem.problems.length > 0
      ? problem.problems
      : Object.entries(problem.errors).flatMap(([field, messages]) => messages.map((message) => ({ field, code: '', message, nodeId: null })));

  for (const issue of issues) {
    const field = fieldOfPath(issue.field, definition);
    if (field === undefined) {
      if (issue.message !== '' && !other.includes(issue.message)) {
        other.push(issue.message);
      }
    } else if (errors[field] === undefined) {
      errors[field] = fieldMessage(field, issue.message, limits);
    }
  }

  return { errors, other };
}

function fieldMessage(field: Field, serverMessage: string, limits: Limits): string {
  const known = limits[field] !== undefined || fieldMessages[field] !== undefined;
  if (!known && serverMessage !== '') {
    return serverMessage;
  }

  return formMessage(field, limits) ?? (serverMessage === '' ? t('flows.form.error.name') : serverMessage);
}

// The template's settings in a flow's definition: every node's settings by name, and the flow's own (the guard). The
// action's calendar is not a setting of the form: it follows the target connection.
export function settingsOfDefinition(definition: FlowDefinition): TemplateSettings {
  const merged: Record<string, unknown> = {};
  for (const node of definition.nodes) {
    Object.assign(merged, node.settings);
  }

  Object.assign(merged, definition.settings);
  return merged as unknown as TemplateSettings;
}

export function connectionOfNode(definition: FlowDefinition, type: string): string {
  return definition.nodes.find((node) => node.type === type)?.connectionId ?? '';
}

// The definition with the form's settings and connections: each setting goes to the node that has it, the guard to
// the flow's own settings; the action's calendar is copied from a new target connection.
export function definitionWith(definition: FlowDefinition, values: FormValues, connections: Connection[]): FlowDefinition {
  const settings = settingsOf(values) as unknown as Record<string, unknown>;
  const nodes = definition.nodes.map((node) => {
    const next: Record<string, unknown> = { ...node.settings };
    for (const name of Object.keys(next)) {
      if (name in settings) {
        next[name] = settings[name];
      }
    }

    let connectionId = node.connectionId;
    if (node.type === triggerType) {
      connectionId = values.sourceConnectionId;
    } else if (node.type === actionType) {
      if (values.targetConnectionId !== node.connectionId) {
        const target = connections.find((connection) => connection.id === values.targetConnectionId);
        next.calendarId = target?.targetCalendarId ?? next.calendarId;
        next.calendarName = target?.targetCalendarName ?? next.calendarName;
      }

      connectionId = values.targetConnectionId;
    }

    return { ...node, connectionId, settings: next };
  });

  const flowSettings: Record<string, unknown> = { ...definition.settings };
  for (const name of Object.keys(flowSettings)) {
    if (name in settings) {
      flowSettings[name] = settings[name];
    }
  }

  return { ...definition, nodes, settings: flowSettings };
}

export function sameValues(left: FormValues, right: FormValues): boolean {
  return (Object.keys(left) as (keyof FormValues)[]).every((key) => left[key] === right[key]);
}
