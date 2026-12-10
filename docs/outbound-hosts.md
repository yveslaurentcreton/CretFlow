# Outbound connections

CretFlow needs no inbound connection from the internet. It answers only the
browser of its owner, on the port that [the compose example](installation.md)
publishes.

CretFlow makes outbound connections only to the hosts below, so you can
restrict outbound traffic to them. Its token requests go only to
`login.microsoftonline.com` and `oauth2.googleapis.com`, over HTTPS, and it
sends your browser to sign in only at `login.microsoftonline.com` and
`accounts.google.com`, over HTTPS. When you set
`OTEL_EXPORTER_OTLP_ENDPOINT`, it also sends logs, traces and metrics to that
address ([configuration](configuration.md)). It sends no usage statistics and
no crash reports.

| Host | For |
| --- | --- |
| `login.microsoftonline.com` | Microsoft 365 sign-in and tokens |
| `graph.microsoft.com` | Microsoft 365 calendars |
| `oauth2.googleapis.com` | Google tokens |
| `accounts.google.com` | Google sign-in, reached by your browser only |
| `www.googleapis.com` | Google calendars |
| the OTLP endpoint you configure | logs, traces and metrics |
