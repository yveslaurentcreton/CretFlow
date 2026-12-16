# Setting up Microsoft 365

CretFlow reads a Microsoft 365 calendar through an app registration that you
create yourself, in the tenant of the account whose calendar it reads. This
page walks through that registration in the Microsoft Entra admin center and
through the wizard in CretFlow. It also says what to ask the tenant's
administrator when the tenant does not let you do it yourself.

The texts in **bold** are the labels you see on the screen. The wizard in
CretFlow shows the same values as this page, filled in for your instance:
where they differ, the wizard is right.

## Before you start

You need:

- an account in the tenant, for example `alex@contoso.example.com` in
  Contoso's tenant. Sign in with that account everywhere on this page;
- CretFlow running with its public URL chosen
  ([Choosing the public URL](public-url.md)), and signed in as the owner;
- a few minutes in the [Microsoft Entra admin center](https://entra.microsoft.com).

Choose the shape of the registration first. It depends on CretFlow's public
URL (`CRETFLOW_PUBLIC_URL`):

| Your public URL | Shape | In the wizard |
| --- | --- | --- |
| HTTPS, such as `https://cretflow.example.com` | Web, with a client secret | **Web platform with a client secret** |
| `http://localhost:8080` (CretFlow only on this machine) | either; Web needs a secret, Mobile and desktop does not | **Mobile and desktop platform, no secret** (preselected) or **Web platform with a client secret** |
| `http` on another host, such as `http://cretflow.home.arpa` | Mobile and desktop, without a secret | **Mobile and desktop platform, no secret** |

[Shapes](#shapes) explains the difference. Two things are never used:

- the **Single-page application** platform. Its refresh tokens end after 24
  hours, so CretFlow would lose the connection every day;
- the device code flow. Many tenants block it, and CretFlow does not offer it.

You can do the steps below in the admin center first and then run the wizard,
or open the wizard first: its step **App details** shows the redirect URI and
the permissions for your instance, with a **Copy** button. The wizard is under
**Connections** > **Add connection** > **Microsoft 365** > **Continue**.

## Registration

1. Sign in to the [Microsoft Entra admin center](https://entra.microsoft.com)
   with your account in the tenant.
2. If your account sees more than one tenant, use the **Settings** icon in the
   top menu to switch to the tenant that your account belongs to.
3. Browse to **Entra ID** > **App registrations** and select **New
   registration**.
4. Enter a **Name** you will recognize, for example `CretFlow`. People in the
   tenant who look at the app see this name; you can change it later.
5. Under **Supported account types**, select **Single tenant only** (the
   option that names the tenant). CretFlow signs in only against this one
   tenant, and refuses an account of another tenant.
6. Select **Register**. If the page also offers a redirect URI, leave it
   empty; you add it in [Redirect URI](#redirect-uri).
7. The app's **Overview** page opens. Note two values from it; both are GUIDs:
   - **Directory (tenant) ID**, for example
     `00000000-0000-0000-0000-000000000001`;
   - **Application (client) ID**, for example
     `00000000-0000-0000-0000-000000000101`.

CretFlow accepts the tenant only as a GUID. A domain name such as
`contoso.example.com`, or `common`, `organizations` or `consumers`, is
refused.

If **New registration** is missing or refused, the tenant does not let users
register apps. Ask an administrator of the tenant to create the
registration for you
([What to ask the tenant's administrator](#what-to-ask-the-tenants-administrator)).

## Shapes

An app registration has a platform, and the platform decides how CretFlow
proves it is your app. CretFlow supports two shapes:

- **Web**, platform **Web**, with a client secret. Microsoft sends your
  browser back to CretFlow's public URL, and CretFlow sends the secret when it
  asks for tokens. This needs a public URL that starts with `https`, or
  `http://localhost`: Microsoft accepts an `http` redirect URI only for
  `localhost`. In the CretFlow list this shape shows as **Web, secret**.
- **Mobile and desktop**, platform **Mobile and desktop applications**,
  without a secret. Microsoft sends your browser to a `localhost` address.
  When CretFlow itself runs at `http://localhost`, that address is CretFlow
  and you return to it automatically. Anywhere else the address does not load,
  and you copy it from the browser's address bar into CretFlow. This works
  with any public URL. In the CretFlow list this shape shows as **Desktop, no
  secret**.

When CretFlow has an HTTPS host name, use Web: the sign-in finishes by
itself. A Web registration has a secret that expires; CretFlow warns you 30
days before ([Secret](#secret)). When CretFlow runs at `http://localhost`,
Mobile and desktop finishes by itself as well, without a secret to renew: the
wizard preselects it there, and Web is one click away.

The wizard offers only the shapes that work with your public URL. A shape that
does not shows "Not available:" with the reason, for example: "Microsoft
accepts an http redirect URI only for localhost. Give CretFlow an https public
URL, or choose Mobile and desktop."

A Web registration needs a secret, and a Mobile and desktop registration must
not have one. If the shape in CretFlow and the platform of the registration do
not match, Microsoft refuses the sign-in (`AADSTS700025` or `AADSTS7000218`,
see [Troubleshooting](#troubleshooting)).

## Redirect URI

The redirect URI is the address Microsoft sends your browser back to after you
sign in. CretFlow shows it in the wizard, under **Configure your Entra ID
app**, as **Redirect URI (platform: …)**. Copy it from there; it follows from
your public URL:

| Shape | Platform | Redirect URI |
| --- | --- | --- |
| Web | **Web** | `<public URL>/oauth/callback`, for example `https://cretflow.example.com/oauth/callback` |
| Mobile and desktop | **Mobile and desktop applications** | `http://localhost/cretflow/oauth/callback`, always |

A public URL with a path keeps it: for `https://apps.example.com/cretflow` the
Web redirect URI is `https://apps.example.com/cretflow/oauth/callback`.

To add it:

1. In the Entra admin center, under **App registrations**, select your app.
   The wizard shows this path as "Entra admin center → App registrations →
   your app → Authentication".
2. Under **Manage**, select **Authentication**.
3. On the **Redirect URI configuration** tab, select **Add Redirect URI**.
4. In **Select a platform to add redirect URI**, select the tile:
   - for Web: **Web**, and enter the redirect URI in **Redirect URI**. Leave
     **Front-channel logout URL** empty.
   - for Mobile and desktop: **Mobile and desktop applications**. Leave the
     suggested redirect URIs unselected and enter
     `http://localhost/cretflow/oauth/callback` under **Custom redirect URIs**.
5. Select **Configure**.

Microsoft compares the redirect URI exactly, including upper and lower case.
Register it under one platform only: do not add the same address under a
second platform, and never under **Single-page application**.

Microsoft ignores the port of a `localhost` redirect URI. That is why the
registered address has no port: when CretFlow runs at
`http://localhost:8080`, Microsoft sends your browser to
`http://localhost:8080/cretflow/oauth/callback`, and it still matches.

When you change `CRETFLOW_PUBLIC_URL` later, the Web redirect URI changes with
it. Add the new address to the registration, or the sign-in fails with
`AADSTS50011`.

## Permissions

CretFlow uses delegated permissions only: it acts as the signed-in user, and
can never see more than that account can. It reads the account's default
calendar. It asks for no application permission, which would read the
calendars of everyone in the tenant.

1. In your app, select **API permissions** > **Add a permission** >
   **Microsoft Graph** > **Delegated permissions**.
2. Under **Select permissions**, search for and select each permission of the
   table below.
3. Select **Add permissions**.

The wizard lists the same permissions under **API permissions (Microsoft
Graph, delegated)**, each marked **Required**:

| Permission | What it allows CretFlow |
| --- | --- |
| `Calendars.ReadBasic` | Read events without the meeting body. The default. |
| `offline_access` | Stay signed in (refresh token). |
| `openid` | Sign the user in. |
| `profile` | Show which account is connected. |

`Calendars.Read` also reads the meeting body. As the wizard says,
Calendars.Read takes the place of Calendars.ReadBasic only when a flow on the
connection uses the detail level “Full”. Add it only then.

A flow switched to the detail level “Full” on a connection that holds only
Calendars.ReadBasic is not saved: the connection must first be re-authorized
for Calendars.Read, after you add that permission to the app registration.
Until that sign-in succeeds, the flow keeps running with its previous
settings, and a sign-in that does not grant Calendars.Read changes nothing.
After it, the connection asks for Calendars.Read in place of
Calendars.ReadBasic.
A connection goes back to Calendars.ReadBasic only when no flow on it uses
the detail level “Full” any more.

A new registration may already list `User.Read`. CretFlow does not ask for it;
you can leave it or remove it.

By Microsoft's own classification, none of these permissions requires an
administrator's consent: you consent to them yourself on Microsoft's consent
screen at the first sign-in. A tenant can still require an administrator, for
example when users may not consent to apps at all. The sign-in then fails with
`AADSTS65001`, `AADSTS90094` or `AADSTS90095`, and
[What to ask the tenant's administrator](#what-to-ask-the-tenants-administrator)
says what to ask for. You do not need **Grant admin consent**; only an
administrator can use it.

## Secret

A Web registration needs a client secret; a Mobile and desktop registration
has none, so skip this section for it.

1. In your app, select **Certificates & secrets** > **Client secrets** >
   **New client secret**. (The wizard calls this "Certificates and secrets".)
2. Enter a description, for example `CretFlow`.
3. Under **Expires**, choose how long the secret lasts. Microsoft allows at
   most 24 months and recommends less than 12.
4. Select **Add**.
5. Copy the **Value** of the new secret right away. Microsoft never shows it
   again once you leave the page. The **Secret ID** beside it is not the
   secret.
6. Note the date under **Expires**.

In the wizard's step **App details**, enter the value under **Client secret**
and the date under **Secret expires on**. The date is optional, but with it
CretFlow warns you: from 30 days before that date the connection shows
**Secret expires soon** with the days left, and the attention list shows
"Contoso: client secret expires on" with the date. After the date it shows
**Secret expired**. Without a date the connection shows **Secret expiry
unknown**.

CretFlow stores the secret encrypted and never shows it again; the wizard and
the list say only whether one is set.

### Replace the secret

Replace the secret before it expires, without signing in again:

1. In the app registration, create a new secret as above. The old one keeps
   working until its own expiry date.
2. In CretFlow, under **Connections**, select **Update secret** on the
   connection (in its row, or in its menu).
3. Enter the value under **New client secret** and its expiry date, and
   select **Save secret**. CretFlow replaces the stored secret at once.
4. Back in the app registration, delete the old secret.

When the old secret has already expired, Microsoft refuses CretFlow's token
requests, and the connection shows **Re-authorization required** with the
reason **App registration refused**. **Update secret** is still the way out:
after you save a new secret, CretFlow tries the connection once, right away,
and it is connected again when Microsoft accepts it.

## Connect in CretFlow

With the registration done:

1. In CretFlow, open **Connections** and select **Add connection**.
2. In step **Provider**, choose **Microsoft 365** and select **Continue**.
3. In step **App details**, enter:
   - **Connection name**: a name you will recognize in flows and activity,
     for example `Contoso`;
   - **Directory (tenant) ID** and **Application (client) ID** from the app's
     **Overview** page;
   - **Registration shape**: the shape you registered;
   - for Web: **Client secret** and, optionally, **Secret expires on**.
4. Select **Continue**. CretFlow stores the connection, which shows
   **Pending** in the list until the first sign-in succeeds.
5. In step **Sign in**, select **Sign in with Microsoft**. A new tab opens
   Microsoft's sign-in page. Sign in with the account whose calendar CretFlow
   should read, and accept the permissions on the consent screen.
6. Finish the sign-in:
   - Web, or Mobile and desktop with CretFlow at `http://localhost`: you
     return to CretFlow automatically.
   - Mobile and desktop elsewhere: the tab lands on an address such as
     `http://localhost/cretflow/oauth/callback?code=…&state=…` that does not
     load. Copy the whole address from the address bar, paste it under
     **Paste the address you were redirected to** and select **Complete**. Do
     it right away: the sign-in code in it expires after about a minute.
     CretFlow uses it once and does not keep it.
7. Step **Done** says the connection is connected, with the account and the
   tenant. The list shows it as **Connected**.

If Microsoft refuses the sign-in, the wizard shows **Microsoft refused the
sign-in** with the code, what it means and what to do, and a link to the part
of this page that helps. [Troubleshooting](#troubleshooting) lists every code.

## What to ask the tenant's administrator

Many tenants let a user do all of the above. Some do not. Then an
administrator of the tenant has to do part of it, and the wizard's
**What to ask the tenant's administrator** lists the same four requests as
below:

- **An app registration created by an admin**, where users may not register
  apps. They create it as described under [Registration](#registration),
  [Redirect URI](#redirect-uri), [Permissions](#permissions) and, for Web,
  [Secret](#secret). They pass you the tenant ID, the client ID and, for the
  Web shape, a secret, with its expiry date.
- **Admin consent** for `Calendars.ReadBasic`, `offline_access`, `openid` and
  `profile`, where users may not consent to apps. An administrator grants it
  with **Grant admin consent** under the app's **API permissions**.
- **A Conditional Access exclusion** for this app, where sign-in from an
  unmanaged device is blocked: an exclusion for the app, or a named location
  for the networks that your browser and CretFlow connect from. You sign in
  through your own browser, often on a device the tenant does not manage, and
  CretFlow renews its access from the machine it runs on.
- **A user assignment** for your account, where the app requires one. Such an
  app also needs admin consent.

Send the redirect URI and the permissions from the wizard with your request.
After a refused sign-in, the wizard's **Copy for the administrator** button
copies the code, its explanation, what to do and the permissions in one line.

You can send this message as it is. Replace the redirect URI with the one the
wizard shows and remove the requests you do not need:

```text
Hello,

I would like to connect my calendar in your Microsoft 365 tenant to CretFlow,
a self-hosted tool that I run myself to keep my calendars in step. It needs an
app registration in your tenant, and the tenant's settings do not let me
complete it myself. Could you help with the following?

- Create an app registration for me: single tenant only, platform
  <Web or Mobile and desktop applications>, redirect URI
  <the redirect URI CretFlow shows>, with the delegated Microsoft Graph
  permissions Calendars.ReadBasic, offline_access, openid and profile. Please
  send me the directory (tenant) ID, the application (client) ID and, for the
  Web platform, a client secret with its expiry date.
- Grant admin consent for these four delegated permissions.
- Allow the sign-in of this app from my device, if a Conditional Access
  policy blocks sign-in from unmanaged devices.
- Assign my account to the app, if the app requires user assignment.

Why this is safe to allow:

- Delegated permissions only: the app acts as me, signed in, and can never
  see more than my own account can. It asks for no application permission.
- Read-only: Calendars.ReadBasic reads events of my calendar without their
  body. The app reads only my own default calendar. It sends no mail and
  writes nothing in your tenant.
- Single tenant: the registration works only in your tenant.
- By Microsoft's classification, none of these permissions requires an
  administrator's consent; they need one here only because of the tenant's
  settings.
- The tokens are stored encrypted on my own server. You can end the access
  at any time by deleting the app registration or revoking its consent.

Thank you.
```

Some tenants will refuse. CretFlow cannot work around that: it uses no other
way to sign in and no shared app registration.

## Re-authorization

A connection can stop working although nothing changed in CretFlow. Microsoft
then refuses CretFlow's token requests, and CretFlow sets the connection
aside: it shows **Re-authorization required** with a reason, and the
attention list shows it. CretFlow does not retry a refused authorization by
itself. Common causes:

- you or an administrator revoked your sessions;
- an administrator reset your password;
- the connection was not used for 90 days, for example because no flow used
  it or CretFlow was stopped. Microsoft's refresh tokens last 90 days, and
  every use renews them;
- a sign-in frequency policy of the tenant asks you to sign in again after a
  while;
- the tenant now requires multifactor authentication for this sign-in.

To re-authorize:

1. In **Connections**, select **Re-authorize** on the connection.
2. The wizard opens as **Re-authorize connection**. The stored values are
   filled in. Changes take effect only when the sign-in succeeds. For Web,
   leave **Client secret** empty to keep the stored secret; when the wizard
   says "Required: enter the secret again.", enter it.
3. Select **Continue**, then **Sign in with Microsoft**, and sign in as
   before.

Sign in with the same account as before. CretFlow suggests it to Microsoft,
but you can still choose another; CretFlow then refuses the sign-in with "You
signed in with another account than the one this connection uses." and keeps
the stored values as they were. To read another account's calendar, add a
new connection.

The reasons CretFlow shows:

| Reason | What to do |
| --- | --- |
| **Grant rejected** | Re-authorize. |
| **Permission missing** | Re-authorize and accept every permission on the consent screen. |
| **App registration refused** | Update the secret ([Replace the secret](#replace-the-secret)), or re-authorize with corrected app details. |
| **Blocked by a policy** | Ask an administrator of the tenant ([What to ask the tenant's administrator](#what-to-ask-the-tenants-administrator)). |
| **Stored keys unreadable** | Start CretFlow with the key ring that belongs to its database ([Started without the right key ring](backup-and-restore.md#started-without-the-right-key-ring)), or re-authorize. |

## Troubleshooting

When Microsoft refuses, CretFlow shows Microsoft's code, an explanation and
what to do, the same texts as in this table, and links to the section that
helps. The code is an `AADSTS` number, or an OAuth error value such as
`access_denied` when Microsoft sent no number.

| Code | What it means | What to do | See |
| --- | --- | --- | --- |
| `AADSTS700016` | The app registration was not found in this tenant. | Check the directory (tenant) id and the application (client) id against the app registration's overview. | [Registration](#registration) |
| `AADSTS50011` | The redirect URI that CretFlow sent does not match one registered for the app. | Copy the redirect URI from CretFlow again and add it to the app registration, under the platform CretFlow shows. | [Redirect URI](#redirect-uri) |
| `AADSTS700025` | The app registration is a public client, but CretFlow sent a client secret. | Choose "Mobile and desktop" in CretFlow, or register the Web platform for the app. | [Shapes](#shapes) |
| `AADSTS7000218` | The app registration needs a client secret, but CretFlow sent none. | Choose "Web" in CretFlow and enter a client secret, or register the "Mobile and desktop" platform for the app. | [Shapes](#shapes) |
| `AADSTS7000215`, `AADSTS7000222` | The client secret is wrong or has expired. | Create a new client secret in the app registration and replace it in CretFlow. | [Secret](#secret) |
| `AADSTS65001`, `AADSTS90094`, `AADSTS90095` | An administrator of the tenant must approve the permissions CretFlow asks for. | Ask an administrator of the tenant to grant consent for the app registration, then sign in again. | [What to ask the tenant's administrator](#what-to-ask-the-tenants-administrator) |
| `AADSTS65004`, `access_denied` | The permissions were not accepted at the sign-in. | Sign in again and accept the permissions CretFlow asks for. | [Permissions](#permissions) |
| `AADSTS53003`, `AADSTS53000`, `AADSTS53001` | A Conditional Access policy of the tenant blocked the sign-in, for example from a device the tenant does not manage. | Ask an administrator of the tenant which policy applies and whether CretFlow can be allowed. | [What to ask the tenant's administrator](#what-to-ask-the-tenants-administrator) |
| `AADSTS50020` | The account you signed in with is not in this tenant. | Sign in with your account in this tenant. | [Registration](#registration) |
| `AADSTS50105` | The tenant requires users to be assigned to the app before they can sign in. | Ask an administrator of the tenant to assign your account to the app registration. | [What to ask the tenant's administrator](#what-to-ask-the-tenants-administrator) |
| `AADSTS54005`; `invalid_grant` at a sign-in | The sign-in code expired or was already used. Codes last about a minute. | Sign in again. | |
| `AADSTS700082`, `AADSTS50173`, `AADSTS70043`; `invalid_grant` later, when CretFlow renews its access | The authorization expired or was revoked, for example after a period without use, a password reset or a sign-in frequency policy. | Re-authorize the connection. | [Re-authorization](#re-authorization) |
| `AADSTS50076`, `AADSTS50079` | The tenant requires multifactor authentication for this sign-in. | Re-authorize the connection and complete the multifactor authentication. | [Re-authorization](#re-authorization) |

### A code that is not in the table

CretFlow shows any other code as it is, with what Microsoft said ("Microsoft
said: …") and a link to this section, and does not guess what it means.
Microsoft keeps a description of every `AADSTS` code at
[https://login.microsoftonline.com/error](https://login.microsoftonline.com/error):
search there for the number without `AADSTS`, or add it to the address, as in
`https://login.microsoftonline.com/error?code=50058`. Microsoft changes these
codes and their texts from time to time, so that page is the current
reference.

### Messages from CretFlow itself

Some refusals come from CretFlow, not from Microsoft:

| Message | What to do |
| --- | --- |
| "You signed in with another account than the one this connection uses." | Sign in again with the account of this connection. |
| "The provider answered for an account this connection cannot use: …" | Sign in with an account of the tenant you entered. |
| "Another connection already uses this account through this app registration." | Use the existing connection. |
| "The sign-in did not grant every permission CretFlow needs. Missing: …" | Sign in again and grant every permission on the consent screen. |
| "The provider issued no refresh token, so CretFlow could not keep the connection." | Check the app registration and sign in again. |
| "This sign-in is no longer valid. Start it again." | Select **Start the sign-in again**. A sign-in started in the wizard is valid for 10 minutes and can be used once. |
| "This CretFlow instance is not active." | Another CretFlow instance works on the same data directory ([One instance per data directory](installation.md#one-instance-per-data-directory)). |
