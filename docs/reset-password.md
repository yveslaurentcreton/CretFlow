# Resetting the password

CretFlow sends no mail, so a forgotten password is replaced with a command
inside the container. While you are signed in, change your password with
**Change password** in the owner menu instead.

While CretFlow runs, in the directory with `compose.yaml`:

```sh
docker compose exec cretflow dotnet CretFlow.Api.dll reset-password
```

The command asks for the new password twice and does not show what you type:

```text
New password for alex@example.com (at least 12 characters):
Repeat the new password:
The password was changed and every session has ended. Sign in with the new password.
```

CretFlow also writes a warning about the reset to its log, which appears below
these lines. Every browser that was signed in is signed out at its next
request. Sign in with the new password.

The command changes nothing when the two entries differ, when the password is
shorter than 12 characters, or when no owner account exists yet; it says which.
When CretFlow is stopped, run the same command in a one-off container instead:

```sh
docker compose run --rm cretflow reset-password
```
