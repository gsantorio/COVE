# Sign-in and accounts

People can sign in to COVE in two ways, side by side:

- **An account with a password.** An administrator makes it in COVE.
- **An account at your identity provider** (Entra ID, AD FS, Okta, Keycloak, Google or another one with OpenID Connect). COVE makes its own record of the person at the first sign-in and never sees their password.

What someone may do is a **role in a site**, given to the account or to a group at the provider.

**Status.** Tested with one real provider: Keycloak 26.8.4, in a container on one host, with COVE installed from the offline package's files (`tests/install/idp/run.sh`). It was tested both as the provider in the settings file and as a provider set up while COVE runs. **Entra ID, AD FS, Okta and Google have not been tested.** Their steps below come from how those products are documented to work. The checks of tokens, groups, wrong secrets and forged answers are also tested against a stand-in provider.

The commands below are written for the offline package, in its installation folder. For a cluster, put `kubectl -n cove exec deploy/cove-api --` in place of `docker compose exec -T api`.

## 1. First launch: the root administrator

A new installation has no accounts. Whoever opens it sees a setup page, and nothing else answers.

1. On the server, run:

   ```bash
   docker compose exec -T api dotnet /app/api/Cove.Api.dll setup-code
   ```

   It prints a code. Only the newest code works, and only once. COVE keeps no copy, so run the command again if you lost it.
2. Open COVE. Enter the code, a username, your name, a password and a name for the first site.
3. You are signed in as the **root administrator**.

There is exactly one root administrator. It has every role in every site, including sites made later. It cannot be disabled or deleted. Do not use it for daily work: make an account for yourself, and switch on two-step for root.

With the sample data there is no setup page: the built-in accounts are there instead (see the end of this page).

**Root forgot the password, or lost the phone.** On the server, run:

```bash
docker compose exec -T api dotnet /app/api/Cove.Api.dll reset-root
```

It prints a temporary password, switches two-step off for root, ends every session of root and clears any wait. `reset-root --username NEW` changes the username as well. Whoever can run commands on the server can therefore become root. Restrict who may do that.

For scripts: both commands write only the code or the password to standard output. `setup-code` answers with exit code 3 when COVE is set up already.

## 2. Accounts with a password

Root, and the **instance administrators** that root names, make accounts and sites and give roles in the console. An instance administrator can do that for every site, so name few.

- A new account gets a **temporary password**. COVE shows it once. The person must choose their own at the first sign-in, within 7 days. COVE sends no e-mail: hand it over yourself.
- A password has 12 characters at least. There are no rules about symbols and no forced change.
- **Reset password** gives a new temporary password. A reset, a changed password, a disabled account and a two-step reset end all other sessions of that person at their next click.
- **Wrong passwords.** After five, the account waits 30 seconds, then twice as long each time, 15 minutes at most. An administrator can clear the wait.
  - Someone who signed in before **from the same browser** is not held up by other people's guesses, in the first step or the second.
  - A **temporary password works during a wait** too. So after a reset, or after `reset-root` for root, the person gets in from any browser, however much others go on guessing.
  - Without either of these, a stranger who knows the username and keeps guessing can hold up a sign-in from a new browser. That is also true for root. Reset the password then.
  - One address can try 60 times a minute, counted in each API process. With three replicas that is up to 180.
- COVE answers the same for a wrong password and for a username that does not exist.
- A session ends after 8 hours without use, and after 12 hours in any case. Signing out ends that one session on the server, so a copy of its cookie opens nothing any more. The person's other sessions stay.

You can switch sign-in with a password off once a provider works. Root can always sign in with its password. If another instance administrator signs in with a password, only root can switch it off, and nobody can close their own way in.

## 3. Two-step sign-in

Anyone with a password can switch it on under their profile. It works with any app that shows 6-digit codes, for example Authy, Google Authenticator or Microsoft Authenticator. COVE gives ten **recovery codes** at that moment. Each works once, for the day the phone is gone.

An administrator can require two-step for every account with a password. Whoever has not set it up is asked to at the next sign-in. An administrator can reset two-step for someone who lost both phone and codes.

Two-step for people from a provider is the provider's matter. COVE does not ask them for a code.

## 4. Sign-in providers

Root and instance administrators add providers in the console. A provider works at once, without a restart and on every replica. For each one you give an issuer address, a client ID and a client secret, and the console shows the **redirect address** to register there. It is `https://<console host>/auth/callback/<code>`, where the code is the short name you choose.

**Test** reads the provider's settings, checks its certificate and its keys, and tries the client secret. It cannot check the redirect address or the groups. Sign in once with a normal account to be sure.

COVE uses the authorization code flow with PKCE. It reads these claims from the ID token, and from the provider's userinfo answer as well. For the provider in the settings file, the groups must be in the **ID token**:

| Claim | Used for |
|---|---|
| `sub` | Who the person is. Required. An e-mail address never decides who someone is |
| `name` | The name on the screen. You can choose another claim |
| `email` | Shown in the profile. You can choose another claim |
| `groups` | The groups that give roles. You can choose another claim, or none |

**Microsoft Entra ID** (not tested)
- Issuer: `https://login.microsoftonline.com/<tenant ID>/v2.0`.
- Register an application for your organization only, platform *Web*, with the redirect address. Make a client secret and note the day it runs out.
- Under *Token configuration*, add a groups claim to the ID token. The values are group **object IDs**, not names. Use those in the group mapping.
- For someone in more than 200 groups Entra leaves the claim out, and COVE sees no groups. Choose *Groups assigned to the application*.

**AD FS** (not tested; needs AD FS 2016 or later)
- Issuer: `https://<AD FS host>/adfs`.
- Add an application group *Server application accessing a web API*, with the redirect address and a shared secret. Give the web API the same identifier as the client.
- Send the claims `name`, `email` and `groups` with issuance transform rules, and allow the scopes `openid`, `profile`, `email` and `allatclaims`.

**Okta** (not tested)
- Issuer: `https://<your organization>.okta.com`.
- Add an app integration *OIDC, Web Application* with the redirect address. Add a groups claim filter named `groups`, and assign the people who may use COVE.

**Keycloak** (tested with 26.8.4; the test makes these settings from a realm file, not in the admin console)
- Issuer: `https://<Keycloak host>/realms/<realm>`.
- Make an *OpenID Connect* client with *Client authentication* on and only *Standard flow*. Set the redirect address, port included if it is not 443. Require PKCE with method `S256`.
- Add a mapper *Group Membership*: claim name `groups`, *Add to ID token* on, *Full group path* **off**. With the full path on, the value is `/cove-admins`, and that is then what you must map.

**Google** (not tested)
- Issuer: `https://accounts.google.com`.
- Make an OAuth client ID for a web application, with the consent screen set to *Internal*. Otherwise anyone with a Google account gets an account in COVE, though without a role.
- Google sends no groups. Give each person their roles here after their first sign-in.

- **Allowed domain.** Enter your organization's domain, for example `example.test`. COVE then lets in only people for whom Google confirms that domain (the claim `hd`), and makes no account for anyone else. COVE cannot see what the consent screen is set to, so set both.

**Another provider** needs OpenID Connect with a discovery document, and a setting that writes the groups into a claim. SAML is not supported.

COVE itself must reach the provider, not only the browser, and the name must resolve inside the container. **If the provider's certificate comes from your own certificate authority**, COVE must trust that authority: add it in the console under **Admin → Server certificate** ([server-certificate.md](server-certificate.md)). Files in `trusted-ca/` work too and need `docker compose restart api`.

**The client secret** is stored encrypted and never shown again. If you change the issuer address, enter the secret again. The issuer cannot change once people have signed in through the provider: add a second provider instead.

Every address of a provider must start with `https`, also the ones it publishes itself. COVE sends nothing to any other. A provider that does not answer is asked again after half a minute at the earliest.

**Removing a provider** deletes the accounts that came through it, with their roles and its group mappings. Its code cannot be used again. To stop it for a while, switch it off. Either ends the sessions of its people at their next click, and a sign-in that is under way at that moment is refused. If another instance administrator signs in through the provider, only root can remove it, switch it off, or change its issuer, client ID, secret, scopes or allowed domain.

**Keeping one person out.** Disable their account and leave it there. COVE refuses to delete a disabled account from a provider: the person could sign in again and would get a new account, with the roles of their groups. Better still, disable them at the provider as well.

## 5. Roles

Give a role to an account, or map a **group of one provider** to a role in a site. COVE works the group roles out again at every sign-in: someone who left the group loses the role when they next sign in. Between sign-ins COVE keeps the groups it saw last, 12 hours at most.

A group must be written in the mapping exactly as the provider sends it, letter case included. Only for the provider in the settings file does letter case not matter, as in earlier versions.

**Report schedules** run with the rights of the person who made them. They stop when that account is disabled or deleted, when it loses the role, and when the person was no longer in the group at their last sign-in. COVE does not hear that someone left a group until they sign in again. So for someone who leaves, disable or delete the account.

Roles that you give to an account by hand stay until you take them away. The two are kept apart: changing an account's own roles never touches or copies what a group gives.

A group named `admins` at one provider has nothing to do with `admins` at another. An account from a provider is never joined to an account with a password, even with the same name or e-mail address.

| Role | For |
|---|---|
| `platformAdministrator` | Runs COVE: adds, changes and removes connections and divers, sets up COVE AI, sees who has access. Reads and deletes code reviews, kept lines of code included. Does not see single machines or findings |
| `integrationOperator` | Uploads files, and tests, runs and pauses connections |
| `analyst` | Examines evidence and findings |
| `serviceOwner` | Plans and does the work on their services |
| `dataSteward` | Answers matching questions, writes policies |
| `reviewer` | Checks and approves |
| `auditor` | Reads everything but Connections, including the audit trail |
| `executiveViewer` | Reads figures and the plan, and downloads finished Executive readiness and Baseline comparison reports |
| `helpDesk` | Reads Home, Systems, Certificates and About with its glossary, nothing else |

Three extras are given on top of a role: opening source records, creating and downloading reports, and approving what someone else asked for. The exact rights are in the console under **People and roles**.

A change of roles works at the person's next click. Someone who was refused loads the page again.

**On the server, with `grant`.** The command from earlier versions still works, also before there is a root administrator:

```bash
docker compose exec -T api dotnet /app/api/Cove.Api.dll grant \
  --site hq --site-name "Head office" --group "GROUP-VALUE" --role platformAdministrator --name "COVE administrators"
```

- `--site` is a short code. `--site-name` creates the site if it does not exist; leave it out later.
- `--group` is one value of the groups claim, exactly as your provider sends it. `--user ID` in its place is for one person: the ID is the `sub` claim, and the message that refuses the person shows it.
- `--provider CODE` names a provider from the console. Without it, the provider in the settings file is meant.
- `--evidence`, `--export` and `--approval` are the three extras. `--remove` takes the role away.

It can be run again safely. Every change is in the site's audit trail, but the trail cannot say who typed the command.

**Signing out** ends this session in COVE, not the one at your identity provider. Until that one ends too, whoever presses the provider's button in the same browser may get in without a password. On a shared computer, sign out at the provider as well.

## 6. What Production needs

| Setting | Helm value | Meaning |
|---|---|---|
| `Cove__Identity__SessionKeyRing` | `identity.keyRing` | `Database` or `Path`: where the key ring is kept. Required |
| `Cove__Identity__SessionKeyRingPath` | | The folder, with `Path` |
| `Cove__Identity__Authority` | `identity.authority` | Optional: the issuer of one provider set here instead of in the console, `https` |
| `Cove__Identity__ClientId` | `identity.clientId` | Its client. Required with an issuer |
| `Cove__Identity__ClientSecretFile` | `identity.existingSecret` | File with its secret; leave out for a public client |
| `Cove__Identity__Audience` | `identity.audience` | Audience of tokens that programs send to the API. Required with an issuer |
| `Cove__Identity__PlainHttpOnThisMachine` | | `true` only when COVE answers on `http://127.0.0.1` and nowhere else. Off by default |

- **HTTPS.** Outside that last case the session cookie travels over HTTPS only, so sign-in does not work over plain HTTP. COVE cannot see from inside a container who can reach it: never set the last one where another machine can. Behind a proxy that ends TLS, forwarded headers must be trusted (`api.trustForwardedHeaders`), or the redirect addresses will be wrong.
- **The key ring** signs the sessions and encrypts two-step secrets and client secrets. With `Database` it is the table `ProtectionKeys` and comes along in a database backup. With `Path` it is a folder that needs a backup of its own, from the same time. **A restore without its key ring** loses three things: everyone signs in again; client secrets must be entered again; codes from the authenticator app are refused until an administrator resets two-step, or `reset-root` does for root. **Recovery codes still work**, because COVE keeps only their hashes.
- **No sample data**, no built-in accounts and no demo token key. COVE does not start with any of them.
- **The provider in the settings file** keeps working as in 0.2.0, with the redirect address `https://<console host>/auth/callback` and the claim `groups`. The console shows it but cannot change it. Programs that call the API with a token need it. For Keycloak: a client with *Service account roles*, and an *Audience* mapper with the word you gave as audience.

**Coming from 0.2.0.** Sites, records and roles stay, and the provider in the settings file goes on working. Everyone signs in once more. The console offers to make a root administrator, with a code from `setup-code`. In an installation that used the built-in "Full access" account without sample data, the setup page appears and that account is gone.

## The built-in accounts

The accounts to enter with a click exist only together with the sample data, and only in the environments `Demo` and `Development`. They have no password: whoever reaches the address is an administrator. Accounts, providers and the setup page are switched off there. If a database with sample data is used without it, those accounts and their sessions open nothing.

## When it does not work

| What the person sees | Cause |
|---|---|
| "That is not the setup code" | Someone ran `setup-code` again, or the code was used. Make a new one |
| "The username or the password is not right" | Either of them, or the account is disabled. COVE does not say which |
| "This temporary password has expired" | It is older than 7 days. Reset it |
| "That code is not right" | The code was used already, or the clock of the phone or the server is wrong |
| "neither your account (…) nor a group you are in has a role" | No role matches. Compare the groups the provider sends with the group mappings |
| A role by group does not work, a role given to the account does | The provider does not send the groups, or they are IDs and you mapped a name. For the provider in the settings file they must be in the ID token |
| "Not included in your role" on one page | The role lacks that page. The message names the roles that can open it |
| "COVE cannot reach your organization's sign-in service" | The name, the port or the network, seen from inside the COVE container |
| "COVE does not trust the certificate of your organization's sign-in service" | Its certificate authority is not known to COVE (step 4), or the certificate is out of date or for another name |
| "COVE and your organization's sign-in service are not set up to work together" | The issuer address, client ID, client secret or redirect address is wrong, or the clocks differ |
| The sign-in page opens again with `signin=domain` in the address | The provider has an allowed domain in COVE, and this person's account there belongs to another one or to none |
| "The sign-in was refused, or it took too long" | The provider did not let the person in, or the page was open for more than 15 minutes |
| The provider says the redirect address is wrong | The registered address differs, or the proxy does not send `X-Forwarded-Proto: https` |

For the sign-in messages about a provider, COVE's log has a line that starts with "Sign-in at" and says what to check: `docker compose logs api`. `/health/sign-in` answers 503 while a provider that is switched on cannot be used; COVE itself still counts as ready.
