# ADR 0004 — Accounts of its own, first launch and several sign-in providers

Date: 2026-12-25 · Status: accepted

## Context
COVE 0.2 had no accounts. Real use needed an identity provider in the settings file, set before the first start, and the first administrator came from a command. An installation without a provider had one built-in account without a password. The owner wanted a root administrator who is made at the first launch, accounts with a password for those who want them, several sign-in providers with roles that follow their groups, and a profile for each person.

## Decisions
1. **One root administrator, made in the browser with a code from the server.** The code proves that the person controls the server. Root has every role in every site and cannot be removed. Root names instance administrators, who manage accounts, sites, roles and providers.
2. **Two kinds of account, never joined.** A local account has a username and a password. An external one is the pair of provider and `sub`. An equal e-mail address proves nothing, so it joins nothing.
3. **Our own small password code, no ASP.NET Core Identity.** Identity brings its own tables, tokens and claims, which would stand beside COVE's roles for each site. COVE needs a hash (PBKDF2 from .NET), a wait and a stamp. TOTP is RFC 6238 on .NET's HMAC. No new package.
4. **A cookie names an account and its stamp, and every request compares them.** That costs one read for each request and makes "disable" and "reset" work at once, on every replica. The stamp is also the concurrency token of the account. A session that was signed out is kept in a short list until it would have ended.
5. **Providers are rows, read at each sign-in.** The framework registers OpenID Connect providers at start only. COVE makes the framework's own handler for each sign-in, with the settings of that provider, so all checks of the protocol stay the framework's. The provider in the settings file goes on beside them, unchanged.
6. **Groups are mapped for each provider, and roles are worked out at sign-in.** No SCIM: a change at the provider arrives with the next sign-in, after 12 hours at most.
7. **Tables about the installation are hidden from sites by the database.** Their policy lets a statement through only when no site is in scope. Work that needs a site and the installation runs in two scopes. A site gets people's names through a view.
8. **No e-mail.** Temporary passwords are shown once to the administrator. COVE would otherwise need a mail server, and many places where it runs have none.
9. **The built-in accounts exist only with the sample data.**

## Consequences
- The key ring now protects more than sessions. A backup without it loses two-step and the client secrets.
- Production no longer needs an identity provider in its settings.
- Everyone signs in once more after the update from 0.2.0.
- Whoever runs commands on the server can become root. This is the way back in, so it stays.
- SAML, SCIM, passkeys, sign-in as a program with an account of COVE's own, and being told by the provider that somebody left are not built.

## Checked by
`AccountTests`, `ProviderTests`, `SignInSafetyTests`, `InstanceDataTests`, `SecurityBoundaryTests` against a real PostgreSQL 18, `AccountSecretsTests`, and `tests/install/idp/run.sh` against a real Keycloak.
