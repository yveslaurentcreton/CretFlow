# Connections

A connection is CretFlow's authorized link to one of your accounts at a
provider. It holds the details of an app registration that you create
yourself, and the authorization you give when you sign in there. CretFlow
uses delegated access only: it acts as the signed-in account and can see no
more than that account can.

CretFlow stores the refresh token and the client secret of a connection
encrypted, with the key ring in `/keys`
([Backup and restore](backup-and-restore.md)). It never shows them again.

## The two providers

- **Microsoft 365**: a work or school account in a Microsoft 365 tenant, for
  example `alex@contoso.example.com`. CretFlow reads its default calendar, as
  the source of a mirror. You need an app registration in that tenant;
  [Setting up Microsoft 365](microsoft365-setup.md) walks through it, and
  says what to ask the tenant's administrator when the tenant does not let
  you do it yourself.
- **Google Calendar**: your own Google account, for example
  `alex.example@example.com`, the target that CretFlow writes a calendar to.
  You need an OAuth client of type "Web application" in a Google Cloud project
  of your own; [Setting up Google](google-setup.md) walks through it.

## Add a connection

Open **Connections** and select **Add connection**. The wizard asks for the
provider, then for the details of your app registration, and shows next to
them exactly what to configure at the provider: the redirect URI, the
platform and the permissions. Then you sign in at the provider in a new tab.
The guide of the provider describes every step.

The redirect URI follows from CretFlow's public URL
([Choosing the public URL](public-url.md)). Neither Microsoft nor Google has
to reach CretFlow: the redirect returns in your own browser.

A Google connection ends with one more step, **Calendar**, which chooses the
calendar CretFlow writes to. [The target calendar](#the-target-calendar)
describes it.

## States

The list shows each connection with its account and its state. The state says
what to do:

| State | What it means | What to do |
| --- | --- | --- |
| **Pending** | Waiting for the first sign-in. | Select **Sign in**. |
| **Connected** | CretFlow can use the connection. The line below says when it last renewed its access or when you signed in. | Nothing. |
| **Re-authorization required** | The provider refused the authorization, or CretFlow cannot read the stored values. The reason is shown below the state. CretFlow stops using the connection until you act. | Select **Re-authorize** and sign in again; see below for each reason. |
| **Secret expires soon** | A Microsoft 365 client secret expires within 30 days; the days left are shown. | Create a new secret and select **Update secret**. |
| **Secret expired** | A Microsoft 365 client secret is past its expiry date. | Create a new secret and select **Update secret**. |

A Microsoft 365 connection with a client secret but without its expiry date
shows **Secret expiry unknown**. Enter the date with **Update secret** to be
warned in time. A secret that expires soon or has expired also shows a banner
above the list and an item in the attention list.

The reasons of **Re-authorization required**:

| Reason | What to do |
| --- | --- |
| **Grant rejected** | Re-authorize. The authorization expired or was revoked, for example after a password reset or a long time without use. |
| **Permission missing** | Re-authorize and accept every permission on the consent screen. |
| **App registration refused** (Microsoft 365) or **OAuth client refused** (Google) | Update the secret, or re-authorize with corrected app details. |
| **Blocked by a policy** | A policy of the organization blocks the app. An administrator has to allow it. |
| **Stored keys unreadable** | Start CretFlow with the key ring that belongs to its database ([Started without the right key ring](backup-and-restore.md#started-without-the-right-key-ring)), or re-authorize. |

Re-authorize with the same account as before; CretFlow refuses another
account and keeps the connection as it was. For Microsoft 365,
[Re-authorization](microsoft365-setup.md#re-authorization) and
[Troubleshooting](microsoft365-setup.md#troubleshooting) explain the causes
and every error code; for Google,
[Re-authorization](google-setup.md#re-authorization) and
[Troubleshooting](google-setup.md#troubleshooting). A Google connection that
needs re-authorization about seven days after each sign-in belongs to a
Google project in Testing; the attention list then says so.

## Google connections

A Google row shows, below its name, "Google Calendar", the calendar access
(`calendar.app.created` or `calendar.events.owned`) and the target calendar,
for example "target CretFlow". The account column shows the Google account and
"Google account". A connected row without a target says "no target calendar
yet" and has **Choose calendar** as its button. When Google limited the
access in time, the state column also shows "Access granted until" with the
date.

A Google connection has the same states as a Microsoft 365 connection, except
the secret expiry: a Google client secret has no expiry date in CretFlow.
Its menu holds **Sign in** while it is pending and **Re-authorize**
otherwise, **Update secret**, **Choose calendar**, **Rename** and **Remove**.

The calendar access, chosen in the wizard, stays as it is: a re-authorization
keeps it, and changing it means removing the connection and adding it again
([Calendar access](google-setup.md#calendar-access)).

### The target calendar

The wizard's step **Calendar** chooses the calendar CretFlow writes mirrored
events to:

- with **Let CretFlow create its own calendar**, you enter the **Name of the
  new calendar** (**CretFlow** by default) and select **Create**. CretFlow
  creates the calendar in your Google account and makes it the target at
  once;
- with **Use a calendar I already own**, you pick one under **Calendars you
  own** and select **Use this calendar**. Calendars only shared with the
  account are not listed.

**Skip for now** leaves the connection without a target; **Choose calendar**
on its row opens the same step later, and also changes the target of a
connection that has one. That target is what a new flow writes to: a flow
keeps the calendar it was created with. A re-authorization keeps the target
calendar.

## Rename and remove

The menu of a connection holds **Rename** and **Remove**.

- **Rename** changes only the name that flows and activity show.
- **Remove** deletes the stored tokens and the client secret of the
  connection. The app registration or OAuth client at the provider stays as
  it is, and so do the calendars at Google; delete them there when you no
  longer need them. A connection that a flow uses cannot be removed: the
  list shows the flows that use it, and you remove those first.

## One instance at a time

Only one CretFlow instance works on a data directory. A second container on
the same volumes does not work on connections: the screen shows "This
CretFlow instance is not active." Stop the second container
([One instance per data directory](installation.md#one-instance-per-data-directory)).
