# The calendar mirror

This page describes, in the words of the screens, what a mirror shows of each
appointment, what CretFlow reads and writes, what it keeps, and where you see
what it did: also when it holds back removals, pauses, falls behind or is
deleted, and what it does with changes you make in Google.

## What a mirror shows

Each appointment in the Microsoft 365 calendar becomes one event in the Google
calendar. What the event shows depends on the flow's settings.

### Which appointments are mirrored

- A cancelled meeting is not mirrored, and an existing mirror is removed.
- A meeting you declined is not mirrored, unless the flow's "Mirror declined
  meetings" setting is on.
- A private or confidential appointment is mirrored masked (see below), or not
  at all when the flow's "Private appointments" setting is "skip".

### Title and marks

The title is the appointment's subject. An appointment without a subject is
titled "(no title)". A mark at the start of the title shows your answer:

| Your answer | Title |
| --- | --- |
| Not answered, when the organizer asked for an answer | `[?] Contoso review` |
| Tentative | `[~] Contoso review` |
| Declined (only when declined meetings are mirrored) | `[x] Contoso review` |
| Accepted, or you are the organizer | `Contoso review` |

Each mark can be changed in the flow's settings, for example to `(?)`.

### Detail levels

| Level | Title | Location | Description |
| --- | --- | --- | --- |
| Busy only | "Busy", with its mark | none | the "Open in Outlook" link only |
| Title, time and location (default) | the subject, with its mark | the location | the join link, the organizer, the number of attendees and the "Open in Outlook" link |
| Full | the subject, with its mark | the location | as above, followed by the appointment's text |

- "Full" needs the `Calendars.Read` permission on the Microsoft 365
  connection; the other levels need only `Calendars.ReadBasic`. A flow is not
  saved at "Full" until its connection is re-authorized for that permission
  ([Setting up Microsoft 365](microsoft365-setup.md)).
- When an online meeting has no location, its join link is the location.
- The number of attendees reads "4 attendees"; it is left out when the
  organizer has hidden the attendee list. Names and addresses of attendees are
  never copied.
- At "Full", a body written in HTML is turned into plain text: paragraphs and
  line breaks are kept, list items start with "- ", and a link shows its text
  followed by its address in brackets.
- A description longer than 8,000 characters is shortened and ends with the
  line "(shortened by CretFlow)".
- The "Open in Outlook" link (`https://outlook.office365.com/calendar/item/...`)
  opens the appointment in Outlook on the web. It is also the event's source
  link in Google Calendar.

### Private and confidential appointments

A private or confidential appointment is masked: its title is "Private
appointment" (with any mark), it has no location and no description, and the
event is private in Google Calendar. Its time and free or busy state are
mirrored. Personal appointments are mirrored like any other. At "Busy only"
the title is "Busy" here too.

### Times

- Times are copied as exact moments, so a mirror stays at the right time
  across daylight saving changes.
- An all-day event stays all-day, on the same days: from Monday to Wednesday
  in Outlook is from Monday to Wednesday in Google.

### Free or busy, reminders and invitations

- An appointment shown as free or as working elsewhere does not make you busy
  in Google; any other appointment does.
- A mirror carries no attendees, so Google never sends an invitation or an
  update to anyone.
- By default, a mirror has no reminder. With the flow's "Reminders" setting
  at "calendar default", a mirror has the reminders of the Google calendar. A
  change of the setting reaches a mirror the next time its appointment
  changes; mirrors of appointments that do not change keep what they had.

## What CretFlow reads

CretFlow reads the changes of the default calendar of the Microsoft 365
account:

- Only the default calendar: appointments in its other calendars are never
  read. An appointment moved to another folder of the mailbox keeps its mirror.
- Only the window, by default from 7 days back to 120 days ahead (each from
  midnight UTC). An appointment created beyond the window is mirrored once a
  re-baseline brings it inside.
- A recurring series is mirrored per occurrence: each occurrence and each
  changed occurrence becomes its own event, the series itself never. A
  cancelled or deleted occurrence, a series shortened with "this and
  following", and a deleted series remove their mirrors. An appointment made
  recurring loses its single mirror and gets one per occurrence.
- Before a mirror is removed, CretFlow reads the appointment once more: a
  meeting moved far ahead, outside the window, keeps its mirror at its new date.
  When that read fails, nothing is removed and the appointment is tried again
  later.
- Once a day, after a restart that missed it, after a change of the window,
  and when Microsoft 365 no longer knows where the last read ended, CretFlow
  reads the whole window again (a re-baseline). A mirrored appointment the
  re-baseline no longer finds is handled by where it lies: one that ended
  before the window is no longer followed and its mirror stays on Google as
  history; one inside the window is read once more and removed or moved as
  that read says; one beyond the window's far edge is left as it is.
- Before a run applies anything, CretFlow counts the mirrors it would remove,
  and holds them all when they are too many ([The guard against mass
  removals](#the-guard-against-mass-removals)).
- When Microsoft 365 asks CretFlow to slow down, it waits, at most 5 minutes in
  one run, and continues at the next run where it stopped.

## What CretFlow writes to Google

- Each mirror has an event id of its own, derived from the flow and the
  appointment, and two private tags that mark it as this flow's mirror of this
  appointment. CretFlow changes and removes only events it tagged itself, so
  your own events in the same calendar are never touched.
- Every write sends the whole event, never an attendee, and tells Google to
  notify no one.
- The description is plain text. Google shows HTML in a description, so `&`,
  `<` and `>` are sent escaped: a body or an organizer name that looks like a
  link or a tag shows as text, never as a link.
- What happens to a mirror you change or delete in Google is in [Changes you
  make in Google](#changes-you-make-in-google).
- An appointment whose mirror was removed and that comes back (declined and
  then accepted, or made private under "skip" and back) gets its new mirror at
  once under the next id, never one of the ids of its earlier mirrors.
- When a run stopped halfway, the next run finishes the work without a
  duplicate: a mirror Google already holds is found by its id and updated.
- CretFlow sends at most 5 writes a second to one calendar. When Google asks it
  to slow down, it waits (from 1 second, doubling up to 64 seconds, or as long
  as Google asks), at most 5 minutes in one run, and continues at the next run.
  When Google's daily usage limit is reached, or the target calendar is gone,
  or the Google connection needs re-authorization, the flow pauses.
  A flow paused for the usage limit makes no request to Google until you
  resume it; it then runs at once.

## Changes you make in Google

Google Calendar lets you change and delete the mirrors like any event, but the
Microsoft 365 calendar stays the source: CretFlow puts back what the
appointment says.

A mirror you changed in Google is overwritten with the appointment's data the
next time the appointment changes. A mirror you deleted in Google is written
again as a new event (with a new id) the next time the appointment changes.

After every re-baseline, about once a day, CretFlow also checks the
calendar: it lists the flow's own events in the window, every page before it
changes anything, and compares them with what it wrote. A mirror you changed
in Google is overwritten ("overwritten after it was edited in Google" in
Activity), and one you deleted is written again as a new event ("recreated
after it was deleted in Google"), even when the appointment did not change.
An event tagged as this flow's mirror that CretFlow no longer follows is
removed ("Orphan removed from Google"), unless there are more of them, with
the run's other removals, than the flow's guard allows: then all of them
stay, the run says so in Activity, and Needs your attention shows how many
were left. Delete the ones you do not need in Google Calendar; once no more
than the limit are left, the next check removes the rest and the item
closes. An event whose id Google gave it (a copy you made in Google
Calendar) is never taken for one of CretFlow's own, whatever it carries.
Your own events, other flows' mirrors and the stop marker are never
touched, and a list Google could not give in full changes nothing. The check
takes an event as unchanged while its version tag (`etag`) is the one Google
answered to CretFlow's last write.

To keep the mirrors on Google as events that CretFlow no longer manages,
delete the flow with **Keep** ([Deleting a flow](#deleting-a-flow)).

## The guard against mass removals

A calendar that loses many appointments at once is more often a mistake (a
wrong account, a moved calendar, a sync that went wrong) than a real change.
Before a run applies anything, CretFlow counts the mirrors it would remove.
When that is more than the flow's guard allows, by default the larger of 20
events and 25 percent of the mirrored events in the window, the run applies
nothing, not even its other changes, and the flow pauses with one attention
item that lists the appointments by series with their dates. You choose with
the item's buttons on **Needs your attention**, or on the flow page:

- **Remove them** (`POST /api/flows/{id}/held-removals/remove`): the next run,
  which starts at once, removes those mirrors. It still removes only what a
  read of Microsoft 365 confirms is gone, and pauses again when it brings more
  removals than the guard allows beside the ones you approved.
- **Keep them** (`.../held-removals/keep`): those mirrors stay on Google as
  events CretFlow no longer changes, and the flow runs on at once.

Until you choose, the flow stays paused and its mirrors stay as they were.

Your choice covers exactly the events you were shown. The request names them
(`{ "linkIds": [...] }`, the `linkId` the attention list gives with each held
event), and CretFlow compares them with the events held when it takes the
request. When a run has held others in the meantime, nothing is changed, the
answer is `409` with the reason `heldRemovalsChanged`, and the dialog shows
the events as they are now, to check again.

A choice is never applied while a run of the flow is under way, since that
run may be writing the very events you decide on. Such a request changes
nothing and is answered `409` with the reason `runInProgress`; the dialog says
so and keeps what it shows, so you confirm again once the run has ended. This
happens only for a flow that runs while it waits for your choice, such as one
you disabled and enabled again: a flow paused for its held removals has no
runs.

## Pauses, late flows and the stop marker

A flow pauses when it cannot go on without you: the guard held removals, the
Google usage limit was reached, a connection must be signed in again, the
target calendar is gone, or its settings cannot run. Each pause has its
attention item, which says what to do; a pause for a connection ends by
itself once you have signed in again. A paused flow keeps its place in the
calendar, its mirrors and the appointments still to try again.

A flow is **late** when it has had no successful run for three of its
intervals, counted from its last successful run, or from when you last
enabled it if that is later: a flow whose runs have failed since you enabled
it is late too. The flows list says so at once. When it stays late for an
hour more, it also gets an attention item, "no successful run for over an
hour"; that item has no action and closes by itself after the next successful
run, or when you disable the flow. A flow that has just become due (after a
resume, for example) gets one interval for its run to start before the item
is raised; a flow that stays due without a run gets the item too.

You look at your Google calendar more often than at CretFlow, so a flow that
has stopped mirroring says so there too. When a flow has been paused for the
guard, for the usage limit, for its Microsoft 365 connection or for settings
that cannot run, or late, for
longer than its marker delay (30 minutes by default), CretFlow puts one
all-day event on today in the flow's Google calendar, titled
`[!] CretFlow: Contoso mirror stopped` with the flow's name. Its description
says since when mirroring stopped and why, in plain words, and links to the
flow in CretFlow. It is written like a mirror: no attendees, so Google sends
it to no one; no reminder, whatever the flow's reminder setting; shown as
free, so it does not make you busy; and tagged as this flow's marker.

- There is at most one marker for a flow. While the flow stays stopped, the
  marker moves to the new day at midnight in the calendar's time zone, and its
  text follows a new name or reason.
- It goes away when the flow mirrors again, when you disable the flow or
  switch its marker off, and when you delete the flow.
- If you delete it in Google Calendar while the flow is still stopped,
  CretFlow puts it back within a minute.
- It is not a mirror: it is not counted among the flow's events, and the
  guard and the daily check of the calendar leave it alone.
- When writing it fails, CretFlow tries again a minute later; that failure
  raises no attention item of its own.
- When the Google connection itself must be signed in again, or the calendar
  is gone, CretFlow cannot write there, so no marker is written and no request
  is made; the attention item in CretFlow is then the only sign. A marker
  written before stays until the connection is signed in again, and then goes
  or stays as the flow's state says.

Switch the marker off, or change its delay (5 to 1,440 minutes), in the
flow's settings under **Google calendar**.

## When a connection or the calendar is gone

Before every run CretFlow gets access for both connections. When either one
must be signed in again, the flow pauses ("Paused: connection needs
re-authorization") without a request to Microsoft 365 or Google, and the
connection's attention item is the only one, however many flows use it.
While it waits, CretFlow sends no token request for that connection and
runs none of its flows; the flows keep their position in the calendar, their
mirrors and the appointments still to try again. Within seconds of the
re-authorization the flows run again and continue where they stopped,
without a second mirror of any event. When the provider only fails to answer
for a while, the run fails, nothing pauses, and the next run tries again.

When the target calendar is deleted in Google, the flow pauses with one
attention item that names the calendar and the Google connection, and writes
nowhere else. Restore the calendar in Google and resume: resuming closes the item and
tries again; a run that still misses the calendar pauses the flow again and
opens the same item again, with the time it was first seen. Choosing another
calendar on the Google connection does not change the calendar of an existing
flow; to mirror into another calendar, delete the flow and create a new one.

A Microsoft 365 or Google answer that keeps refusing access although the
connection holds a valid sign-in (a repeated `401` or a `403`) fails each
run without pausing: the activity shows each failed run, and the flow shows
as late after three intervals. Each such run
costs one or two requests to the provider and, for a repeated `401`, one
token request, and it is kept in the activity like any other run. Check in
Microsoft 365 or Google that the signed-in account can still read the
calendar (for the source) or write to it (for the target), then
re-authorize the connection on **Connections**. Disable the flow if the
access stays refused for a while; it then makes no requests at all.

When both connections of a flow must be signed in again, the flow names the
Microsoft 365 connection first. Once that one is signed in again, the flow
names the Google connection until it is signed in again too.

A flow that you disable while it is paused for a missing calendar, a
definition that cannot run or the usage limit keeps its attention item, and
you can still answer it: resuming closes the item and leaves the flow
disabled, and the next run after you enable it tries again.

## Deleting a flow

**Delete** on the flow page asks first what happens to the flow's events on
Google ([Delete a flow](flows.md#delete-a-flow)). **Remove** deletes every
event the flow wrote, found through its own record of what it wrote, and then
the flow; **Keep** deletes the flow at once and leaves its events as ordinary
events that nothing changes any more. The stop marker is removed too: by
**Keep** before the flow is deleted, by **Remove** after the events and before
the flow. When Google does not accept that removal just then, **Keep** deletes
nothing and asks you to try again in a minute, and **Remove** stops with the
flow's attention item like a removal of its events. When Google only asks
CretFlow to slow down, **Remove** waits and goes on by itself, as it does for
the events. A flow whose Google
connection must be signed in again cannot remove its marker; deleted with
**Keep** (or **Keep the rest**), the flow is deleted and the marker stays on
the calendar: the dialog says so, and you delete that event in Google
Calendar yourself.

## When an appointment fails

An appointment that could not be read or written is tried again at a later
run, read again from Microsoft 365 so that a change made in the meantime is
the one written: at the first run after 1 minute, then after 2, 4, 8, 16, 32
and 60 minutes. An appointment deleted in the meantime removes its mirror.
After the eighth failure CretFlow stops trying and lists the appointment's date and
error code under the flow's attention item; trying again starts the count
from the beginning, at once. At most 50 appointments are tried again in one
run.

## What CretFlow connects to

CretFlow sends requests only to these hosts, so you can restrict outbound
traffic to them ([Outbound connections](outbound-hosts.md)):

| Host | For |
| --- | --- |
| `login.microsoftonline.com` | Microsoft 365 sign-in and tokens |
| `graph.microsoft.com` | reading the Microsoft 365 calendar |
| `oauth2.googleapis.com` | Google tokens |
| `accounts.google.com` | Google sign-in, reached by your browser only |
| `www.googleapis.com` | writing the Google calendar |
| the OTLP endpoint, when you configure one | logs, traces and metrics |

## What CretFlow keeps

A mirror is written only when what it shows, or your answer to the
appointment, changes. A change that the mirror does not show, such as a
category or another attendee's answer, writes nothing. The activity history
may keep an appointment's subject and location, never its description,
attendees, organizer or join link; at "Busy only" it keeps neither subject nor
location. Subjects and locations stay in the history for the title retention,
30 days; the setting allows 0 (never kept) to 365 days, but this version has
no screen to change it. After that a daily job removes them, and the rest of
the entry, such as a changed time or answer, stays. Runs and their entries are
deleted after 180 days.

What the daily job removes is gone from the database file and its `-wal` file,
not only from the tables: CretFlow overwrites deleted data. A
[backup](backup-and-restore.md) still holds what the database held when the
backup was taken. A backup taken after the job holds nothing that the job
removed. A backup taken before it keeps the subjects and locations it held
until that backup is removed: a daily backup after seven days; a backup made
with **Back up now** once you have made seven newer ones that way, which may
be never; a backup from before a schema upgrade, or a copy you made elsewhere,
only when you remove it.

## Seeing what CretFlow did

**Activity** in the sidebar lists every run of every flow, newest first and
grouped by day, in your browser's time zone. Each run shows when it started,
its flow, why it ran ("Scheduled", "Run now", "Re-baseline", "Re-baseline:
delta state rejected" when Microsoft 365 no longer knew where the last read
ended, "Retry"), how it ended and what it changed, such as "2 created, 1
updated, 1 failed". Checks that changed nothing are folded: until a run that
did something, each flow's quiet hours become one line, for example "90 quiet
checks between 07:00 and 09:58". A run that changed, skipped or failed
anything is never folded.

- **Show items** opens a run's items under it, each as a sentence: "Weekly
  sync created", "Weekly sync moved from 10:00 to 11:00", "Weekly sync renamed
  to Weekly sync and demo", "Weekly sync: response accepted, unanswered mark
  removed", "Weekly sync removed", "Weekly sync retired: left the window",
  "Weekly sync recreated after it was deleted in Google". An update also lists
  each changed field as before and after. An item without a title, because
  the flow is at "Busy only" or the title retention has passed, reads "An
  event", for example "An event moved from 10:00 to 11:00".
- A **failed** item says what went wrong in plain words, for example "Weekly
  sync failed: Google Calendar asked CretFlow to slow down", and gives its code,
  such as `google.403.rateLimitExceeded`, for a question about it. CretFlow
  tries it again in later runs. A run that could not read the calendar at all
  says so and why, and changed nothing. A paused run says what paused it and
  where to resolve it.
- **History** on an item opens that appointment's history: whether it is
  mirrored, retired or removed, and every change CretFlow recorded for it
  across runs, newest first, each with a link to its run.
- The filters show one flow, or only what failed. **Older runs** loads the
  next part of the list. The flow page links to its flow's activity.
- **Search by title** finds the appointments whose title the history still
  keeps, within the title retention.

A title or location that is no longer kept is shown as "not kept", never as
empty; a change whose earlier value is no longer kept says "earlier value not
kept". Titles and locations appear on this screen only: they are not put in
the page's address or stored in your browser.
