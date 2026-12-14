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
| **Deleting: 25 events left** | Being deleted: its events are being removed from Google, and the flow goes once they are. |
| **Deletion stopped: 25 events left** | The removal stopped; the flow page offers **Retry** and **Keep the rest**. |

The list reads the states again every 5 seconds while a run is under way, and
every 30 seconds otherwise. The **Overview** shows the same cards below its
attention list (see [What needs your attention](#what-needs-your-attention)).
The state in the top bar shows what needs attention in two numbers: the open
attention items ("7 open items", the same number as the sidebar's count on
**Overview**), and the flows that need attention without an item about them
("2 flows need attention": paused, late, without a successful check or with a
stopped deletion). A flow with an item is counted once, through its item; a
flow paused because its connection must be signed in again is counted through
the connection's item. It also counts the healthy flows and the disabled ones.

## The flow page

The header has the state, the **Enabled** switch and **Run now**. Below it are
the facts (source, target, window, last re-baseline, version and counts) and
the settings, which **Save** stores as a new version.

- **Run now** starts a run at once. It is not available while a run is under
  way, or while the flow is disabled or paused. When four flows are running
  already, CretFlow says so; try again a minute later.
- A paused flow shows the reason and, where CretFlow can resolve it from
  here, the action: **Re-authorize** for a connection that must be signed in
  again; **Choose a calendar** and then **Try again** for a missing target
  calendar; **Remove them** and **Keep them** for removals held by the
  mass-deletion guard, with the same confirmation as on the Overview; and
  **Resume** after Google's usage limit or after settings that could not run.
- A flow paused because one of its connections must be signed in again
  resumes by itself within seconds of the re-authorization and continues
  where it stopped; nothing is mirrored twice. A flow whose saved settings
  cannot run (for example a step that no longer exists) pauses after one
  failed run with an attention item; correct the settings and choose
  **Resume**.
- Saving the detail level **Full** for a connection that has only
  `Calendars.ReadBasic` is refused; the flow keeps running with its current
  settings. **Re-authorize** opens the connection's re-authorization, which
  then asks for `Calendars.Read`.
- When the flow was changed elsewhere since you opened it, the save is
  refused; **Reload** shows the current settings.

## What needs your attention

The **Overview** starts with the conditions only you can resolve, one item
each: what happened, what CretFlow did about it, what you can do now, and when
it was first and last seen. The sidebar counts them on **Overview**. The list
is read again every 30 seconds.

| Item | What you can do |
| --- | --- |
| Removals held | Show the events, grouped by series. **Remove them** deletes them from Google at the flow's next run, which starts at once; **Keep them** leaves them on Google as events CretFlow no longer changes. Both ask first and name the events; removing also asks you to tick a box. When the held events changed while the dialog was open, it shows the new ones and asks again. While the flow is not paused for them (for example disabled), neither is offered. |
| Events could not be mirrored | Each with its date, the reason in words and the code. **Retry now** tries them again at the flow's next run. |
| Google usage limit reached | **Resume** once Google accepts changes again. |
| Deletion incomplete | **Retry** the removal, or **Keep the rest** (asks first). |
| Events left on Google | The daily check found more events tagged as this flow's mirrors without a link than the guard allows, and removed none. There is no button: delete the ones you do not need in Google Calendar, and the next check that finds no more than the limit removes the rest and closes the item. |
| Connection needs re-authorization | **Re-authorize** opens the connection's sign-in. |
| Client secret expires | **Update secret** opens the connection's secret. |

An item of a kind this version does not describe is shown with its subject,
its times and its code, and a link to its flow or connection. An item you
resolve here stays in its place, marked **Resolved**, with what the action
did. When an action is refused because the flow changed meanwhile, the item
says why and nothing changed.

## Delete a flow

**Delete** is in the menu beside **Run now** on the flow page. CretFlow asks
what happens to the events the flow put on Google; nothing is chosen for you,
and nothing is deleted until you choose and select **Delete**.

- **Remove its events from Google**: CretFlow deletes the events this flow
  created, and then the flow. It finds them only through the flow's own
  record of what it wrote, so your own events and other flows' events on the
  same calendar are never touched. The removal runs in the background at the
  pace Google allows; the flow shows **Removing events: 25 left** meanwhile.
- **Keep the events on Google as ordinary events**: the flow is deleted at
  once (an enabled flow is switched off first), and its events stay as they
  are. No flow changes or removes them afterwards.

Either way the flow's stop marker, if it shows on the calendar, is removed
first ([the stop marker](mirror.md#pauses-late-flows-and-the-stop-marker)).
A flow cannot be deleted while it runs; try again when the run has ended.
When the removal stops, for example because the Google connection must be
signed in again, the flow stays in **Deleting** with the number of events that
remain, and an attention item says so. **Retry** starts the removal again once
the cause is resolved; **Keep the rest** deletes the flow and leaves the
remaining events on Google. A deleted flow's runs stay in **Activity** until
their retention ends, and its Microsoft 365 connection is free for a new flow.
