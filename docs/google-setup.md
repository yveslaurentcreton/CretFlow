# Setting up Google

CretFlow writes to a Google calendar through an OAuth client that you create
yourself, in a Google Cloud project of your own. This page walks through that
project and client in the Google Cloud console, and through the wizard in
CretFlow up to the calendar CretFlow writes to.

The texts in **bold** are the labels you see on the screen. The wizard in
CretFlow shows the same values as this page, filled in for your instance:
where they differ, the wizard is right. Google changes its console from time
to time; where this page names a console label, it is the label Google's help
pages give today.

## Before you start

You need:

- the Google account whose calendar should receive the events, for example
  `alex.example@example.com`. Use that account everywhere on this page: to
  create the project, and to sign in from CretFlow;
- CretFlow running with its public URL chosen
  ([Choosing the public URL](public-url.md)), and signed in as the owner;
- a few minutes in the [Google Cloud console](https://console.cloud.google.com).

Two choices shape the setup. Both are made in the wizard, and the wizard shows
what each needs:

- **The redirect**, which follows from CretFlow's public URL
  (`CRETFLOW_PUBLIC_URL`). Google accepts a redirect to CretFlow only on an
  HTTPS host under a public top-level domain, or on `localhost`; otherwise
  CretFlow uses a `localhost` redirect and you paste an address back
  ([Redirect URI](#redirect-uri)).
- **The calendar access**: CretFlow creates its own calendar (the default), or
  writes to a calendar you already own ([Calendar access](#calendar-access)).
  It cannot be changed later without adding the connection again.

The project must never stay in the publishing status **Testing**: Google ends
its authorizations seven days after you sign in, and CretFlow would lose the
connection every week ([Consent screen](#consent-screen)).

You can do the steps below in the console first and then run the wizard, or
open the wizard first: its step **App details** shows the redirect URI and the
scopes for your instance, with a **Copy** button. The wizard is under
**Connections** > **Add connection** > **Google Calendar** > **Continue**.

## Project

The OAuth client lives in a Google Cloud project. Create the project with the
Google account whose calendar CretFlow should write to. There are two ways;
the first is the simplest.

**Personal mode, project and client in one step.** Google's Personal mode
admits only the account that created the project, and needs no verification,
no test users and no publishing:

1. Sign in to the Google Cloud console with your account and open the
   [Personal mode onboarding page](https://console.cloud.google.com/auth/overview/personal).
2. Under **Select or create a Personal mode project**, select **Create a new
   project**. When your account has no Personal mode project yet, Google
   creates one for you, named `personal-mode-app`.
3. Under **Select an Application type**, choose **Web application**, and enter
   the redirect URI under **Authorized redirect URIs** ([Redirect URI](#redirect-uri)).
4. Leave **Use this client for an AI-powered agent** unticked.
5. Accept the terms of service and select **Continue**.
6. The dialog **OAuth client created** shows the **Client ID** and the
   **Client secret**. Copy both now ([Client](#client) says why).

The consent screen of such a project has the user type **Personal**, and
Google's own guides skip the consent screen setup after this quick setup,
scopes included. The onboarding also enables Google Workspace APIs by itself;
when it says "Some requested APIs could not be auto-enabled", or when you are
not sure, enable the Google Calendar API as described below.

**A project of the usual kind.** When Personal mode is not offered to your
account, or you prefer to set the project up step by step:

1. In the Google Cloud console, go to **Menu** > **IAM & Admin** > **Create a
   Project**.
2. Enter a **Project Name** you will recognize, for example `CretFlow`, and
   select **Create**. Then set up the [Consent screen](#consent-screen) and
   the [Client](#client).

**Enable the Google Calendar API** in the project, in either case:

1. Go to **Menu** > **APIs & Services** > **Library**. The Google Calendar API
   is listed under **Google Workspace**.
2. Select **Google Calendar API** and then **Enable**.

Without it, Google refuses CretFlow's calendar requests even after a
successful sign-in.

## Consent screen

The consent screen is what Google shows when you sign in from CretFlow. Its
settings decide who may sign in and how long an authorization lasts. The
console calls this part **Google Auth platform**, with the pages **Branding**,
**Audience**, **Data Access** and **Clients**. The wizard puts the rule first,
in its banner **Consent screen first.**: "User type Personal, or External with
publishing status In production. Never “Testing”: its authorizations end after
7 days."

**User type Personal.** A project made through the Personal mode onboarding
page has it. Google then admits only the account that created the project: no
verification, no limit on users, no seven-day expiry and no screen about an
unverified app. Google calls it a one-time choice: a Personal project cannot
become External or Internal later, and an External project cannot become
Personal. Another account than the creator's is refused with
`client_user_mismatch`.

**User type External, In production.** For a project of the usual kind:

1. Go to **Menu** > **Google Auth platform** > **Branding**. When the page
   says **Google Auth platform not configured yet**, select **Get Started**.
2. Under **App Information**, enter an **App name**, for example `CretFlow`,
   and your address as **User support email**. Select **Next**.
3. Under **Audience**, select **External**. Select **Next**. (When the list
   also offers **Personal**, you may choose it instead; it is the user type
   above, and step 6 is then not needed.)
4. Under **Contact Information**, enter your address. Select **Next**.
5. Under **Finish**, agree to the Google API Services User Data Policy, then
   select **Continue** and **Create**.
6. Go to **Audience** and select **Publish app**. The publishing status
   becomes **In production**.

Do not add test users and do not leave the project in **Testing**: Google ends
every authorization of a Testing project seven days after the sign-in, and
CretFlow then shows **Re-authorization required** every week
([Troubleshooting](#troubleshooting)). An External project that is In
production, asks for sensitive scopes and is not verified by Google makes
Google show a warning that it has not verified the app, before the consent
screen. Expect it for CretFlow's Calendar scopes, although Google's pages do
not say how they are classified. That is expected for an app only you use: continue past it. Google limits such an
app to 100 new users in total, which one owner never reaches. This page does
not quote that screen's labels, because Google's help pages do not.

Do not choose **Internal**. It admits only accounts of a Google Workspace
organization, and refuses any other with `org_internal`.

**Scopes.** For a project with the user type External, add the scopes of your
calendar access on the **Data Access** page: select **Add or Remove Scopes**,
tick each scope of the table below, select **Update**, and then **Save** on
the **Data Access** page. The list shows only the scopes of the APIs enabled
in the project, so enable the Google Calendar API first
([Project](#project)); a scope that is still missing can be pasted, as its
full address, under **Manually add scopes** and added with **Add to Table**.
The wizard lists the same scopes under **Scopes on the consent screen**, with
"also openid and email" beside the heading:

| Calendar access | Scopes |
| --- | --- |
| **Let CretFlow create its own calendar** (the default) | `https://www.googleapis.com/auth/calendar.app.created`, `openid`, `email` |
| **Use a calendar I already own** | `https://www.googleapis.com/auth/calendar.events.owned`, `https://www.googleapis.com/auth/calendar.calendarlist.readonly`, `openid`, `email` |

[Calendar access](#calendar-access) says what each scope allows.

## Client

The OAuth client is what CretFlow presents to Google. CretFlow needs a client
of the type **Web application**, which always has a client secret. With
Personal mode you created it already ([Project](#project)); otherwise:

1. Go to **Menu** > **Google Auth platform** > **Clients** and select
   **Create Client**.
2. Set **Application type** to **Web application**. The wizard shows this as
   **Application type**: "Web application".
3. Enter a **Name**, for example `CretFlow`. Only the console shows it.
4. Leave **Authorized JavaScript origins** empty. Under **Authorized redirect
   URIs**, select **Add URI** and enter the redirect URI from the wizard
   ([Redirect URI](#redirect-uri)).
5. Leave **Use this client for an AI-powered agent** unticked; it cannot be
   changed after the client exists.
6. Select **Create**.
7. The dialog **OAuth client created** shows the **Client ID** and the
   **Client secret**. Copy both now: Google shows the full secret only once,
   when the client is created, and afterwards only its last four characters.

The client ID ends in `.apps.googleusercontent.com`, for example
`000000000000-example.apps.googleusercontent.com`. CretFlow refuses any other
value: "The client id of a Google OAuth client ends in
.apps.googleusercontent.com, as the client's page in the Google Cloud console
shows it."

The wizard names the place as "Google Cloud console → APIs and services →
Credentials → OAuth client". Google's help pages now lead there through
**Google Auth platform** > **Clients**; both reach the same client.

### Replace the secret

When the secret is lost or leaked, give the client a new one without signing
in again:

1. In the console, open the client under **Google Auth platform** >
   **Clients** and select **Add Secret**. The new secret is shown once; copy
   it. A client holds at most two secrets.
2. In CretFlow, under **Connections**, select **Update secret** in the menu of
   the connection.
3. Enter the value under **New client secret** and select **Save secret**.
   CretFlow replaces the stored secret at once. A Google client has no expiry
   date to enter.
4. Back in the console, select **Disable** beside the old secret, and delete
   it once CretFlow works with the new one.

When Google already refuses the old secret, the connection shows
**Re-authorization required** with the reason **App registration refused**,
and the attention list asks for a new secret. **Update secret** is still the
way out: after you save a new secret, CretFlow tries the connection once,
right away, and it is connected again when Google accepts it.

Google deletes an OAuth client that had no token requests and no changes for
six months, and mails the project's owner 30 days before. A deleted client
can be restored within 30 days in the console. CretFlow renews its access
regularly while a flow uses the connection, which counts as use.

## Redirect URI

The redirect URI is the address Google sends your browser back to after you
sign in. CretFlow shows it in the wizard, under **Configure your Google OAuth
client**, as **Authorized redirect URI**. Copy it from there; it follows from
your public URL:

| Your public URL | Redirect in the wizard | Register under **Authorized redirect URIs** | After the sign-in |
| --- | --- | --- | --- |
| HTTPS on a public domain, such as `https://cretflow.example.com` | **To CretFlow at its public URL** | `https://cretflow.example.com/oauth/callback` | you return to CretFlow automatically |
| `http://localhost:8080` (CretFlow only on this machine) | **To CretFlow at its public URL** | `http://localhost:8080/oauth/callback` | you return to CretFlow automatically |
| anything else, such as `https://cretflow.home.arpa` | **Localhost** | `http://localhost/cretflow/oauth/callback` | you paste the address back |

A public URL with a path keeps it: for `https://apps.example.com/cretflow` the
redirect URI is `https://apps.example.com/cretflow/oauth/callback`. A name that
resolves only inside your own network is enough, as long as it is under a
public top-level domain: Google never connects to CretFlow, it only sends your
browser back to it.

Google refuses a redirect URI that is `http` on any host but `localhost`, a
raw IP address, or a host whose top-level domain is not on the
[public suffix list](https://publicsuffix.org), such as `.lan`, `.local` or
`.internal`. CretFlow checks this before you sign in, against its own list of
top-level domains, and refuses names under `.arpa`, such as `.home.arpa`, as
well. CretFlow treats only the name `localhost` as local: use
`http://localhost:8080`, not `http://127.0.0.1:8080`. When the public
redirect is refused, the wizard offers only the localhost redirect,
preselected, and says why for your URL. For example:

- `http://cretflow.example.com`: "Google accepts an http redirect URI only for
  localhost, and CretFlow's public URL cretflow.example.com is not https."
- `https://192.0.2.1`: "Google does not accept an IP address such as 192.0.2.1
  in a redirect URI."
- `https://cretflow.home.arpa`: "Google accepts a redirect URI only on a host
  under a public top-level domain, and cretflow.home.arpa is not one."

**The localhost redirect.** When the public URL works, the wizard keeps the
localhost redirect under **No such host name for CretFlow?**, with the choice
**Redirect**: **To CretFlow at its public URL** or **Localhost**. With the
localhost redirect, Google sends your browser to an address on `localhost`:

- when CretFlow runs at `http://localhost:8080`, that address is
  `http://localhost:8080/cretflow/oauth/callback`, which is CretFlow, and you
  return to it automatically;
- anywhere else it is `http://localhost/cretflow/oauth/callback`, without a
  port. The address does not load; you copy it from the address bar into
  CretFlow ([Connect in CretFlow](#connect-in-cretflow)).

Google compares the redirect URI exactly, including the port. Register the
address the wizard shows, character for character. Google says a change to
the client's redirect URIs may take from 5 minutes to a few hours to take
effect. When you change `CRETFLOW_PUBLIC_URL` later, the public redirect URI
changes with it: add the new address to the client, or the sign-in fails with
`redirect_uri_mismatch`.

## Calendar access

The calendar access decides which calendars CretFlow can reach in your
account. The wizard asks for it under **Calendar access** and shows the scopes
beside each choice:

- **Let CretFlow create its own calendar**, preselected: the scope
  `calendar.app.created` only, "the narrowest permission". CretFlow creates a
  calendar with the name you give and writes the mirrored events there. It can
  see and change only the calendars it created itself, and nothing else in
  your account. It cannot write to a calendar you created by hand.
- **Use a calendar I already own**: the scopes `calendar.events.owned` and
  `calendar.calendarlist.readonly`. CretFlow lists the calendars your account
  owns and writes to the one you pick. Calendars that are only shared with
  your account are not listed: CretFlow writes only to calendars the account
  owns.

What each scope allows, as the wizard says it:

| Scope | What it allows CretFlow |
| --- | --- |
| `calendar.app.created` | Create calendars and manage only those CretFlow created. |
| `calendar.events.owned` | Create, change and delete events on calendars you own. |
| `calendar.calendarlist.readonly` | List your calendars to pick the target. |
| `openid` | Sign the user in. |
| `email` | Show which account is connected. |

A dedicated calendar keeps client meetings apart from your own. With the
second choice, the wizard marks your main calendar as "Primary calendar · not
recommended as a mirror target".

**Keep every box ticked.** Google's consent screen may let you untick each
permission. CretFlow needs every one it asks for: with one unticked, it does
not complete the connection, names the missing scope under **Permission not
granted**, and says "Try again and leave every box ticked on the consent
screen."

The calendar access stays as it is once the connection exists. A
re-authorization keeps it ("The calendar access stays as it is. To change it,
remove the connection and add it again."), because the target calendar of one
access cannot be reached with the other.

**Removing the access.** **Remove** in CretFlow deletes the stored tokens and
the client secret; the OAuth client and the calendars at Google stay as they
are. When you also remove CretFlow's access in your Google account, Google
ends every scope of the project at once. Whether a calendar that CretFlow
created stays visible and usable in Google Calendar after that is **not yet
verified**: Google's documentation does not say. Until it is, assume you may
have to delete or keep such a calendar by hand in Google Calendar.

## Connect in CretFlow

With the project and the client done:

1. In CretFlow, open **Connections** and select **Add connection**.
2. In step **Provider**, choose **Google Calendar** ("Your own Google account.
   Used as a target: write to a calendar.") and select **Continue**.
3. In step **App details**, the banner **Consent screen first.** comes first.
   Enter:
   - **Connection name**: a name you will recognize in flows and activity,
     for example `Personal Google`;
   - **Client ID** and **Client secret** from the dialog **OAuth client
     created**;
   - **Calendar access**: the choice of [Calendar access](#calendar-access).

   The panel **Configure your Google OAuth client** shows the **Application
   type**, the **Authorized redirect URI** with **Copy**, and the **Scopes on
   the consent screen** for the access you chose. Check that the client has
   that redirect URI and those scopes.
4. Select **Continue**. CretFlow stores the connection, which shows **Pending**
   in the list until the first sign-in succeeds.
5. In step **Sign in**, select **Sign in with Google**. A new tab opens
   Google's sign-in page. Sign in with the account whose calendar receives the
   events (with Personal mode, the account that created the project) and
   approve every permission.
6. Finish the sign-in:
   - with the public redirect, or the localhost redirect while CretFlow runs
     at `http://localhost`: you return to CretFlow automatically;
   - with the localhost redirect elsewhere: the tab lands on an address such
     as `http://localhost/cretflow/oauth/callback?code=…&state=…` that does
     not load. Copy the whole address from the address bar, paste it under
     **Paste the address you were redirected to** and select **Complete**. Do
     it right away: the sign-in code in it expires quickly. CretFlow uses it
     once and does not keep it.
7. Step **Calendar** chooses the target calendar:
   - **Let CretFlow create its own calendar**: enter the **Name of the new
     calendar** (**Clients** is filled in; `Contoso` or `Fabrikam` work as
     well) and select **Create**. CretFlow creates the calendar in your
     account and makes it the target in the same step; the step then says
     "CretFlow writes mirrored events to the calendar Clients." There is
     nothing more to confirm. When CretFlow already created calendars in this
     account, for example for an earlier connection, the step lists them under **Calendars CretFlow created** instead:
     pick one and select **Use this calendar**, or select **Create another
     calendar** to name a new one.
   - **Use a calendar I already own**: under **Calendars you own**, pick one
     and select **Use this calendar**.
   - **Skip for now** leaves the connection without a target. Its row then
     says "no target calendar yet" and offers **Choose calendar**.
8. Select **Done**. The list shows the connection as **Connected**.

If Google refuses the sign-in, the wizard shows **Google refused the sign-in**
with Google's code, what it means and what to do, a link to the part of this
page that helps, and **Copy details**, which copies the code, the explanation,
the action and the permissions in one line. [Troubleshooting](#troubleshooting)
lists every code.

### The target calendar later

**Choose calendar** in the menu of a Google connection opens the same step in
a dialog:

- with **Use a calendar I already own**, it lists the calendars your account
  owns; pick one and select **Use this calendar**;
- with **Let CretFlow create its own calendar**, it lists the calendars
  CretFlow created; pick one and select **Use this calendar**, or select
  **Create another calendar**: "The new calendar replaces the current target."

A deleted calendar stays in that list until CretFlow notices that it is gone.
A new target applies to flows created afterwards; a flow keeps the calendar it
was created with.

## Re-authorization

A connection can stop working although nothing changed in CretFlow. Google
then refuses CretFlow's token requests, and CretFlow sets the connection
aside: it shows **Re-authorization required** with a reason, and the attention
list shows it. CretFlow does not retry a refused authorization by itself.
Common causes:

- the project is still in **Testing**: Google ends the authorization seven
  days after the sign-in ([Consent screen](#consent-screen));
- you removed CretFlow's access in your Google account;
- the connection was not used for six months, for example because no flow
  used it or CretFlow was stopped;
- the same account authorized the same client more than 100 times; Google
  then drops the oldest authorization;
- you limited the access in time on Google's consent screen, and that time
  ended. The row then shows "Access granted until" with the date, as long as
  the connection is connected;
- a Google Workspace administrator restricted the Calendar scopes.

To re-authorize:

1. In **Connections**, select **Re-authorize** on the connection.
2. The wizard opens as **Re-authorize connection** at **App details**, with
   the stored values filled in. Changes take effect only when the sign-in
   succeeds. Leave **Client secret** empty to keep the stored secret ("The
   stored secret is kept when you leave the field empty; CretFlow never shows
   it."). The calendar access cannot be changed.
3. Select **Continue**, then **Sign in with Google**, and sign in as before.
4. A connection that already has a target calendar keeps it: the wizard ends
   on Done, naming that calendar. Change it later with **Choose calendar**.

Sign in with the same account as before. CretFlow suggests it to Google, but
you can still choose another; CretFlow then refuses the sign-in with "You
signed in with another account than the one this connection uses." and keeps
the stored values as they were. To write to another account's calendar, add a
new connection.

The reasons CretFlow shows:

| Reason | What to do |
| --- | --- |
| **Grant rejected** | Re-authorize. When it happens about seven days after the sign-in, the project is probably in Testing: publish it first ([Consent screen](#consent-screen)). |
| **Permission missing** | Re-authorize and leave every box ticked on the consent screen. |
| **App registration refused** | Update the secret ([Replace the secret](#replace-the-secret)), or re-authorize with corrected app details. |
| **Blocked by a policy** | Ask the Google Workspace administrator to allow the client. |
| **Stored keys unreadable** | Start CretFlow with the key ring that belongs to its database ([Started without the right key ring](backup-and-restore.md#started-without-the-right-key-ring)), or re-authorize. |

## Troubleshooting

When Google refuses, CretFlow shows Google's error value, an explanation and
what to do, the same texts as in this table, and links to the section that
helps.

| Code | What it means | What to do | See |
| --- | --- | --- | --- |
| `access_denied` | The permissions were not granted: the consent was declined on Google's page. | Sign in again and allow every permission CretFlow lists. | [Calendar access](#calendar-access) |
| `admin_policy_enforced` | An administrator of the Google Workspace account restricts the permissions CretFlow asks for. | Ask the Workspace administrator to allow this OAuth client and its calendar permissions, then sign in again. | [Troubleshooting](#troubleshooting) |
| `org_internal` | The OAuth client belongs to a project whose consent screen has the user type Internal, which admits only accounts of that organization. | Sign in with an account of the project's organization, or use a project with the user type Personal, or External and published. | [Consent screen](#consent-screen) |
| `invalid_client`, `deleted_client` | Google does not accept the OAuth client: its client id or client secret is wrong, or the client was deleted. | Check the client id and the client secret on the client's page in the Google Cloud console, and enter them again. | [Client](#client) |
| `invalid_grant` at a sign-in | Google refused the sign-in code: it expired or was already used. | Sign in again. | [Troubleshooting](#troubleshooting) |
| `invalid_grant` later, when CretFlow renews its access | Google refused the authorization: it expired or was revoked. When this happens about seven days after signing in, the Google project is probably in Testing, whose authorizations end after seven days. | Sign in again. Give the project the user type Personal, or External with the publishing status In production, so the authorization lasts. | [Consent screen](#consent-screen) |
| `redirect_uri_mismatch` | The redirect URI CretFlow sent is not registered in the OAuth client. | Register exactly the redirect URI CretFlow shows, with its port, under Authorized redirect URIs of the client. | [Redirect URI](#redirect-uri) |
| `client_user_mismatch` | The project has the user type Personal, which admits only the Google account that created it, and another account signed in. | Sign in with the account that created the project, or create the project with the account whose calendar CretFlow should use. | [Consent screen](#consent-screen) |
| `disallowed_useragent` | Google refuses to sign in from an embedded browser. | Open CretFlow in a regular browser and sign in from there. | [Troubleshooting](#troubleshooting) |

CretFlow shows any other code as it is, with what Google said ("Google said:
…") and a link to this section, and does not guess what it means.

### Errors on Google's own page

Some errors stop the sign-in on Google's page, so your browser never returns
to CretFlow and the wizard keeps waiting. Google then shows the error value on
its page; the table above explains it as well:

- `redirect_uri_mismatch`: the client does not have the redirect URI the
  wizard shows. Add it under **Authorized redirect URIs**, exactly as shown,
  and open Google's page again with the button of the step **Sign in** (it
  reads **Waiting for sign-in…** while CretFlow waits for your return). Google
  may need a few minutes before it accepts the new address. A sign-in is
  valid for 10 minutes; after that, select **Start the sign-in again** in the
  step, or **Sign in** on the connection's row.
- `client_user_mismatch`: the project has the user type Personal and you
  signed in with another account than the one that created it. Sign in with
  the creator's account, or create the project with the account whose
  calendar CretFlow should use.
- `org_internal`: the project's user type is Internal. Use a project with the
  user type Personal, or External and In production.

### Every seven days

A connection that needs re-authorization about seven days after each sign-in
belongs to a project in **Testing**. The attention list says so: "This
happened about seven days after signing in, which suggests the Google project
is in Testing." Open **Audience** in the console and select **Publish app**,
or move to a Personal project, then re-authorize the connection.

### Messages from CretFlow itself

Some refusals come from CretFlow, not from Google:

| Message | What to do |
| --- | --- |
| "You signed in with another account than the one this connection uses." | Sign in again with the account of this connection. |
| "Another connection already uses this account through this app registration." | Use the existing connection. |
| "The sign-in did not grant every permission CretFlow needs. Missing: …" | Sign in again and leave every box ticked on the consent screen. |
| "The provider answered for an account this connection cannot use: …" | Check the client ID: Google answered for another client. Then sign in again. |
| "The provider issued no refresh token, so CretFlow could not keep the connection." | Check the client and sign in again. |
| "This sign-in is no longer valid. Start it again." | Select **Start the sign-in again**. A sign-in started in the wizard is valid for 10 minutes and can be used once. |
| "This CretFlow instance is not active." | Another CretFlow instance works on the same data directory ([One instance per data directory](installation.md#one-instance-per-data-directory)). |

### Messages of the calendar step

The step **Calendar** and the dialog **Choose calendar** show what went wrong
with Google's calendar requests. CretFlow never sends a calendar request again
by itself:

| Message | What to do |
| --- | --- |
| "Google cannot be reached right now. Try again in a moment." | Select **Try again**. |
| "Google refused CretFlow's access to the calendars. Try again; if this persists, re-authorize the connection." | Select **Try again**; if it comes back, re-authorize. |
| "The connection must be re-authorized." | Select **Re-authorize** ([Re-authorization](#re-authorization)). |
| "The connection is not connected yet. Authorize it first." | Select **Sign in**. |
| "Google did not answer in a usable way, but it may have created the calendar all the same. Look in Google Calendar before you try again." | Select **Open Google Calendar** and look for the calendar. When it is not there, tick **I looked, the calendar is not there**; only then does **Create** work again. |
| "Google created the calendar, but CretFlow could not store it. Find it in Google Calendar before you try again." | Delete that calendar in Google Calendar, tick **I deleted that calendar in Google Calendar**, and create it again. |
| "Google created the calendar, but the connection changed while CretFlow stored it. Delete the calendar in Google Calendar and try again." | The same. |
| "The connection changed while this request ran. Reload it and try again." | Select **Try again**; the list is read again. |
