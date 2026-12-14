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
every 30 seconds otherwise. The **Overview** shows the same cards, and the
state in the top bar counts the flows that need attention (paused, late,
without a successful check, or with a stopped deletion), the healthy ones and the disabled ones.

## The flow page

The header has the state, the **Enabled** switch and **Run now**. Below it are
the facts (source, target, window, last re-baseline, version and counts) and
the settings, which **Save** stores as a new version. The page reads only its
own flow, again every 5 seconds while a run is under way and every 30 seconds
otherwise.

- **Name** renames the flow with the next **Save**, with the same rule as
  when it was created (1 to 60 characters). The name is not part of the
  settings: a rename alone keeps the version. The flows list, the overview and
  the connections' **Used by** show the new name; runs keep the name they ran
  under.
- Once a flow has put events on Google, its Microsoft 365 connection, its
  Google connection and its target calendar stay as they are, and the page
  shows them as text. To mirror another calendar, delete the flow and create a
  new one: a flow moved to another calendar would leave its events behind in
  the old one, where it could no longer remove them. This holds whether the
  flow is enabled, paused or disabled; a flow that has written nothing yet can
  still be changed.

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
- An attention item of a flow can always be answered, whatever the flow's
  state: "Remove them" and "Keep them" for held removals, **Retry** for
  abandoned items and **Resume** for the Google usage limit also work on a
  disabled flow, which stays disabled and applies the decision when you
  enable it again. Deleting a flow with **Remove its events from Google**
  closes its items, since there is nothing left to decide.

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
  are. No flow changes or removes them afterwards. A new flow for the same
  calendar later makes new copies beside them, and the kept events no longer
  follow changes.

A flow cannot be deleted while it runs; try again when the run has ended.
When the removal stops, for example because the Google connection must be
signed in again, the flow stays in **Deleting** with the number of events that
remain, and an attention item says so. **Retry** starts the removal again once
the cause is resolved; **Keep the rest** deletes the flow and leaves the
remaining events on Google. A deleted flow's runs stay in **Activity** until
their retention ends, and its Microsoft 365 connection is free for a new flow.
