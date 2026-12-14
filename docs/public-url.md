# Choosing the public URL

`CRETFLOW_PUBLIC_URL` is the address at which your browser reaches CretFlow,
for example `http://localhost:8080` or `https://cretflow.example.com`. CretFlow
uses it for links it builds and as the base of the address Microsoft and
Google send your browser back to after you sign in there:
`<public URL>/oauth/callback`, or a `localhost` address when the public URL
does not allow it ([below](#what-google-and-microsoft-accept)). The wizard
for a new connection shows the redirect URI to register, and the
**Connections** page shows the public URL below its list.

The value must be an absolute `http` or `https` URL without a query or a
fragment. A path is allowed when CretFlow is served below one, for example
`https://apps.example.com/cretflow`.

## On this machine only

The compose example publishes CretFlow on `127.0.0.1:8080` and sets
`CRETFLOW_PUBLIC_URL` to `http://localhost:8080`. Use this when you open
CretFlow only in a browser on the same machine. Nothing else is needed.

## From other machines, with HTTPS

To open CretFlow from other machines, give it a host name and serve it over
HTTPS through a reverse proxy, such as Caddy, nginx or Traefik, that you
already run:

1. Choose a host name in a domain you control, for example
   `cretflow.example.com`, and point it at the reverse proxy. The name may
   resolve only inside your own network.
2. Let the reverse proxy terminate HTTPS and forward the requests to
   CretFlow's port, with the headers `X-Forwarded-For` and
   `X-Forwarded-Proto`. Caddy and Traefik add them by themselves; nginx does
   not. For nginx on the same machine as CretFlow, a server block looks like
   this (the certificate paths are examples):

   ```nginx
   server {
       listen 443 ssl;
       server_name cretflow.example.com;
       ssl_certificate     /etc/ssl/cretflow.example.com/fullchain.pem;
       ssl_certificate_key /etc/ssl/cretflow.example.com/privkey.pem;

       location / {
           proxy_pass http://127.0.0.1:8080;
           proxy_set_header Host $host;
           proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
           proxy_set_header X-Forwarded-Proto $scheme;
       }
   }
   ```

   The proxy needs a certificate for the host name that your browsers trust.
   When the name resolves only inside your network, a certificate authority
   such as Let's Encrypt cannot reach the proxy to check it over HTTP. Use
   its DNS challenge instead, which needs a DNS provider for your domain that
   your proxy or certificate tool can update, or a certificate from a
   certificate authority of your own that every device that opens CretFlow
   trusts. A certificate from a public certificate authority makes the host
   name public in the certificate transparency logs, but not its address.
3. Set `CRETFLOW_PUBLIC_URL` to `https://cretflow.example.com`.
4. Set `CRETFLOW_TRUSTED_PROXIES` to the address or network of the reverse
   proxy, so CretFlow trusts the `X-Forwarded-For` and `X-Forwarded-Proto`
   headers it adds. This is required behind a reverse proxy or a tunnel.
   Without it, CretFlow sees every request as coming from the proxy, and the
   sign-in rate limit and lockout count all clients together, so one client
   can keep you from signing in. CretFlow then logs, once per start, a
   warning that names `CRETFLOW_TRUSTED_PROXIES`. In Docker, the address
   CretFlow sees is the proxy's address on the Docker network, for example
   the network of the compose project; `docker network inspect` shows it.
   A container can get another address when it is created again, so you may
   list the network's subnet instead.

   When the proxy runs on the same machine but outside Docker, as in the
   nginx example, CretFlow does not see `127.0.0.1`: it sees the gateway of
   the compose project's network. This command shows the network's subnet
   and gateway:

   ```sh
   docker network inspect cretflow_default --format '{{range .IPAM.Config}}{{.Subnet}} {{.Gateway}}{{end}}'
   ```

   It prints the subnet and then the gateway. Set
   `CRETFLOW_TRUSTED_PROXIES` to the second value, the gateway. After
   `docker compose down` the network is created again and can get another
   subnet, so run the command again after each `down` and check the value.

When the public URL starts with `https`, CretFlow marks its cookies `Secure`,
so the browser sends them only over HTTPS.

Keep the published port on `127.0.0.1` when the reverse proxy runs on the
same machine. When it runs elsewhere, publish the port only on an address
that the reverse proxy reaches, not on the internet.

## What Google and Microsoft accept

After you sign in at Google or Microsoft, the provider sends your browser back
to a redirect URI. Which one CretFlow uses follows from the public URL, and the
wizard shows it with a **Copy** button:

| Redirect | Register at the provider | Used when | After the sign-in |
| --- | --- | --- | --- |
| Google, public | `<public URL>/oauth/callback`, for example `https://cretflow.example.com/oauth/callback` | the public URL is `https` and its host is under a public top-level domain, or its host is `localhost` | you return to CretFlow automatically |
| Google, localhost | `http://localhost/cretflow/oauth/callback`; when the public URL is `http://localhost:8080`, `http://localhost:8080/cretflow/oauth/callback` | always offered; the only choice when Google would refuse the public one | paste-back; automatic when CretFlow runs at `http://localhost` |
| Microsoft 365, Web | `<public URL>/oauth/callback` | the public URL is `https`, or its host is `localhost` | you return to CretFlow automatically |
| Microsoft 365, Mobile and desktop | `http://localhost/cretflow/oauth/callback` | always | paste-back; automatic when CretFlow runs at `http://localhost` |

- **Google** accepts a redirect URI only when it is HTTPS on a host whose
  top-level domain is on the [public suffix list](https://publicsuffix.org),
  such as `.com` or `.org`, or when it is `localhost`. It refuses an IP
  address and private top-level domains such as `.lan`, `.local` and
  `.internal`; CretFlow also refuses names under `.arpa`, such as
  `.home.arpa`. A name such as `cretflow.example.com` that resolves only
  inside your network is enough: Google never connects to CretFlow, it only
  sends your browser back to it. Google compares the redirect URI exactly, so
  the localhost redirect carries CretFlow's port when CretFlow runs at
  `localhost`, and none otherwise
  ([Setting up Google](google-setup.md#redirect-uri)).
- **Microsoft 365** accepts an `http` redirect URI only for `localhost`, and
  ignores the port of a `localhost` redirect
  ([Setting up Microsoft 365](microsoft365-setup.md#shapes)).

"Paste-back" means: after signing in, the browser lands on a `localhost`
address that does not load, and you copy that address from the address bar
into the wizard. With a public URL such as `https://cretflow.home.arpa`,
Google completes this way; with `http://cretflow.example.com`, both providers
do.
