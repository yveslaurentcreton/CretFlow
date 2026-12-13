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

// The ranges the node types declare (S-027); the server checks them again.
type NumberRule = { minimum: number; maximum: number; message: MessageKey };
const numberRules: Partial<Record<Field, NumberRule>> = {
  daysBack: { minimum: 0, maximum: 90, message: 'flows.form.error.daysBack' },
  daysAhead: { minimum: 1, maximum: 365, message: 'flows.form.error.daysAhead' },
  intervalMinutes: { minimum: 1, maximum: 1440, message: 'flows.form.error.intervalMinutes' },
  markerDelayMinutes: { minimum: 5, maximum: 1440, message: 'flows.form.error.markerDelayMinutes' },
  guardMinimum: { minimum: 1, maximum: 10000, message: 'flows.form.error.guardMinimum' },
  guardPercent: { minimum: 1, maximum: 100, message: 'flows.form.error.guardPercent' },
};

const fieldMessages: Partial<Record<Field, MessageKey>> = {
  name: 'flows.form.error.name',
  sourceConnectionId: 'flows.form.error.source',
  targetConnectionId: 'flows.form.error.target',
  unansweredMark: 'flows.form.error.mark',
  tentativeMark: 'flows.form.error.mark',
  declinedMark: 'flows.form.error.mark',
  detailLevel: 'flows.form.error.choice',
  privateAppointments: 'flows.form.error.choice',
  reminders: 'flows.form.error.choice',
};

export const nameMaximumLength = 60;
export const markMaximumLength = 8;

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

// The form's own checks, before anything is sent.
export function checkValues(values: FormValues, withName: boolean): Errors {
  const errors: Errors = {};
  if (withName && (values.name.trim() === '' || values.name.trim().length > nameMaximumLength)) {
    errors.name = t('flows.form.error.name');
  }

  if (values.sourceConnectionId === '') {
    errors.sourceConnectionId = t('flows.form.error.source');
  }

  if (values.targetConnectionId === '') {
    errors.targetConnectionId = t('flows.form.error.target');
  }

  for (const [field, rule] of Object.entries(numberRules) as [Field, NumberRule][]) {
    if (field === 'markerDelayMinutes' && !values.markerEnabled) {
      continue;
    }

    const text = values[field].trim();
    const value = Number(text);
    if (!/^\d+$/.test(text) || value < rule.minimum || value > rule.maximum) {
      errors[field] = t(rule.message);
    }
  }

  for (const field of ['unansweredMark', 'tentativeMark', 'declinedMark'] as const) {
    const mark = values[field];
    if (mark.trim() === '' || mark.length > markMaximumLength) {
      errors[field] = t('flows.form.error.mark');
    }
  }

  return errors;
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

// A refusal's problems, each at its field in the form's own words, and the rest as the server wrote them.
export function errorsOfProblem(problem: Problem, definition?: FlowDefinition): { errors: Errors; other: string[] } {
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
      errors[field] = fieldMessage(field, issue.message);
    }
  }

  return { errors, other };
}

function fieldMessage(field: Field, serverMessage: string): string {
  const rule = numberRules[field];
  if (rule !== undefined) {
    return t(rule.message);
  }

  const key = fieldMessages[field];
  return key === undefined ? serverMessage : t(key);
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
