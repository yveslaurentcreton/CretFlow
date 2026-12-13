# Flows

A flow mirrors the default calendar of one Microsoft 365 connection to a
calendar of a Google connection. Flows are created from the calendar mirror
template. What a mirror shows of each appointment is described in
[The calendar mirror](mirror.md); the connections themselves in
[Connections](connections.md).

## Create a flow

Select **New flow** on the **Flows** page. The form starts from the flow
defaults:

- **Name**: shown in the flows list, in Activity and in the marker event.
  CretFlow suggests "source → target calendar" until you type a name.
- **Microsoft 365 connection**: the calendar to mirror. A connection feeds one
  flow only, so a connection that another flow reads cannot be chosen ("Used
  by …"); neither can one that needs re-authorization or is not connected yet.
- **Google connection**: the target. Its target calendar is shown; a Google
  connection without a target calendar cannot be chosen until you choose one
  on the **Connections** page.
- **Window and schedule**: days back (0 to 90), days ahead (1 to 365) and how
  often CretFlow checks for changes (1 to 1,440 minutes).
- **What a mirror shows**: the detail level, the three title marks (1 to 8
  characters each), declined meetings and private appointments. **Full**
  needs the `Calendars.Read` permission on the Microsoft 365 connection.
- **Google calendar**: reminders, and the marker event that says when the flow
  stopped mirroring, with its delay (5 to 1,440 minutes).
- **Safety**: the mass-deletion guard (1 to 10,000 events, 1 to 100 percent).
  A run that would remove more mirrored events than both the number and the
  percentage of the mirrored events in the window applies nothing, pauses the
  flow and asks you first.

**Create flow** creates the flow disabled and opens its page.

## The flows list

Each flow shows its state, the source and target, when it last checked and
last changed something, how many events it mirrors in its window and how many
of them are unanswered invitations. The states:

| State | Meaning |
| --- | --- |
| **Healthy** | Enabled, and its checks succeed. |
| **Not checked yet** | Enabled, but it has not run yet. |
| **No successful check yet** | Enabled and it ran, but no check has succeeded so far. |
| **Late** | Enabled, but its last successful check is older than three intervals. |
| **Running (12 of 40)** | A run is under way: items written of the items to write. |
| **Paused** | Enabled, but stopped; the badge names the reason. |
| **Disabled** | Switched off. It keeps its mirrors and continues where it stopped when you enable it again. |
| **Deleting** | Being deleted. |

The list reads the states again every 5 seconds while a run is under way, and
every 30 seconds otherwise. The **Overview** shows the same cards, and the
state in the top bar counts the flows that need attention (paused, late, or
without a successful check), the healthy ones and the disabled ones.

## The flow page

The header has the state, the **Enabled** switch and **Run now**. Below it are
the facts (source, target, window, last re-baseline, version and counts) and
the settings, which **Save** stores as a new version.

- **Run now** starts a run at once. It is not available while a run is under
  way, or while the flow is disabled or paused. When four flows are running
  already, CretFlow says so; try again a minute later.
- A paused flow shows the reason and, where CretFlow can resolve it from
  here, the action: **Re-authorize** for a connection that must be signed in
  again, or **Choose a calendar** for a missing target calendar. Removals held
  by the mass-deletion guard and the Google usage limit have no action on this
  page yet; the API already answers "Remove them" and "Keep them" for held
  removals (see [What CretFlow reads](mirror.md#what-cretflow-reads)).
- Saving the detail level **Full** for a connection that has only
  `Calendars.ReadBasic` is refused; the flow keeps running with its current
  settings. **Re-authorize** opens the connection's re-authorization, which
  then asks for `Calendars.Read`.
- When the flow was changed elsewhere since you opened it, the save is
  refused; **Reload** shows the current settings.
