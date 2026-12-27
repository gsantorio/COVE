# Code hosts and pipelines

For the person who runs COVE. Besides an upload in the console, code for a [code review](code-review.md) can come in two ways: COVE fetches a repository from a code host, or a pipeline sends a zip with a key. Both are off until someone sets them up, separately for each site.

**What has been checked.** Both are tested against a stand-in code host. COVE has not been run against a real GitHub or GitLab. Use **Test** on the connection the first time, then review one small repository.

## 1. What COVE contacts, and when

COVE calls a code host only when a person asks for it: **Test** on the connection, or a review of a repository. It asks nothing on a schedule, and writes nothing to a code host.

| Code host | COVE calls |
|---|---|
| github.com | `https://api.github.com`, and `https://codeload.github.com` for the archive |
| GitHub Enterprise Server | The address you give, and `codeload.` in front of it if your server keeps its archives there |
| gitlab.com, or your own GitLab | The address you give |

- Only `https`. A redirect to any other host is refused.
- The token goes only to the API of the host it was given for, never to `codeload`.
- The archive is counted as it arrives and stops at `MaxUploadBytes` (50 MB). The whole fetch has two minutes.
- The zip is read in memory and dropped, as for an upload. Links and submodules in it are not followed.
- One person can fetch 20 times a minute. After that COVE answers 429 and asks nothing of the code host. The limit is counted in each API process.
- A firewall has to let the API server reach these hosts on port 443. In the Helm chart, add them to `networkPolicy.egress.connectors`.

## 2. Set up a code host

1. As a platform administrator, open Connections. Under **GitHub and GitLab**, choose **Connect GitHub or GitLab** and give a name, GitHub or GitLab, and the address of the server, for example `https://github.com`. Give the server's address, not the address of a repository. Use its name: COVE does not take an IPv6 address.
2. Paste an access token, or leave it out. **Without a token COVE can fetch public repositories only.**
3. Choose **Test**.

The token is encrypted with the server's key ring and never shown again, only its last four characters to a platform administrator. When you change the address, you give the token again. If two administrators change it at the same moment, one of them gets 409 `stale_version` and nothing of that change is saved. When you remove the code host, its token is deleted at once; reviews made from it stay. Older backups still hold the encrypted token, so also revoke it at the code host.

**Give the token as little as possible.** Everyone in the site who may upload code (analyst, service owner, integration operator) can have COVE fetch **every repository the token can read**, and COVE shows lines of that code to everyone who can read code reviews. Use the token of an account made for this, with only the repositories you want reviewed.

| Host | Token | Smallest right that is enough |
|---|---|---|
| GitHub | Fine-grained personal access token | Only the chosen repositories, with **Contents: Read-only** |
| GitHub | Personal access token (classic) | `repo` for private repositories. It also allows writing, because classic tokens have no read-only scope for private code. Prefer a fine-grained token |
| GitHub | None, or a classic token without any scope | Public repositories |
| GitLab | Project, group or personal access token | `read_api`. The scope `read_repository` is for Git and for single files; GitLab does not list the archive under it. A project or group token also needs a role that can see the code |

An organization on GitHub can ask for approval, or for single sign-on, before a token works. The code host may also limit how often an archive can be fetched.

### A code host with a certificate from your own authority

COVE checks the certificate, and this cannot be switched off. An instance administrator adds your authority once, for everything COVE calls: see [certificate authorities this server trusts](server-certificate.md#7-certificate-authorities-this-server-trusts).

### When a fetch fails

COVE never repeats what the host said, because it cannot know what is in it. It says one of these:

| Code | Meaning |
|---|---|
| `code_host_refused` | The token is wrong, has ended or may not read this repository; or there is no such repository, branch, tag or commit. Hosts give the same answer for "not there" and "not for you" |
| `code_host_unreachable` | No connection, no answer in time, a certificate COVE does not trust, or a fault of the host |
| `code_host_redirect_refused` | The host sent COVE to another address. Check the address of the connection |
| `payload_too_large` | The archive is larger than `MaxUploadBytes` |

The audit trail records every review with the person, the code host and the repository, and every change and test of a code host. The token is never in it. A fetch that failed is recorded too, with the person, the code host, the repository and the code above, or the reason COVE could not read the archive. A request that COVE refused before it called the host is not.

## 3. A key for a pipeline

An integration operator or a platform administrator makes a key on the Code page under **Pipeline keys**, for one project: the name of its reviews, and if you like the system and the address of the repository. **The key is shown once.** Put it in the secret store of your build system. COVE keeps only a digest and cannot show it again.

A key can do one thing: add reviews to its own project in its own site. It reads nothing except the counts of the review it has just sent, and what changed since the review before it when the same key sent that one too. A review says that a pipeline sent it, and the audit trail names the key. The list shows when a key was last used. **Revoke** a key when it may be known to someone else, and make a new one; it stops working at once, also for an upload that is still under way.

Send a zip:

```sh
git archive --format=zip -o source.zip HEAD
curl --fail-with-body -sS https://cove.example.test/pipeline/code-scans \
  -H "Authorization: Bearer $COVE_KEY" \
  -F file=@source.zip -F ref="$(git rev-parse HEAD)" > review.json
```

`ref` is the commit that the links to the code use. Leave it out when the key has no repository address: COVE answers 422 `invalid_repository` otherwise.

If COVE's certificate comes from your own authority, the runner may not trust it, and `curl` stops with error 60. Put the certificate of the authority (PEM, not its key) on the runner, and name it: `curl --cacert company-ca.pem …`. **Never use `-k`**: the key would then go to whoever answers.

The answer, with status 201:

```json
{
  "id": "…", "name": "Payroll", "url": "/code/…",
  "filesRead": 172, "filesSkipped": 65,
  "counts": { "classical": 2, "hybrid": 0, "postQuantum": 1, "symmetric": 1, "hash": 6, "unknown": 0, "keys": 0, "weak": 1, "total": 10 },
  "libraries": { "publicKey": 1, "postQuantum": 0, "notAtRisk": 1 },
  "cutReason": null,
  "change": { "new": 1, "gone": 0, "notQuantumSafe": 1, "inexact": false }
}
```

`url` is the page of the review, below the address of COVE. `classical` is what is not quantum-safe, and `keys` are keys written in the code. `weak` is what is weak today, such as MD5; it is among `hash` and `symmetric`, and not added to `total`. `cutReason` is not null when COVE could not read everything. `change` is against the review just before it in the same project. It is null when there is none, and when a person or another key sent that one. `inexact` is true when the two were not read the same way: one is not complete, or COVE was updated in between.

**COVE does not fail your build.** Your pipeline does, on a rule of its own. This one stops when a key is written in the code, or when there is more that is not quantum-safe than last time. A `change` that is null passes, so use a project name that only this key sends to:

```sh
jq -e '.counts.keys == 0 and (.change.notQuantumSafe // 0) <= 0' review.json
```

A whole job, as text to adapt (GitHub Actions; the key is the secret `COVE_KEY`):

```yaml
jobs:
  cove:
    runs-on: ubuntu-latest
    permissions: { contents: read }
    steps:
      - uses: actions/checkout@v4
      - name: Send the code to COVE
        env:
          COVE_KEY: ${{ secrets.COVE_KEY }}
        run: |
          git archive --format=zip -o source.zip HEAD
          curl --fail-with-body -sS https://cove.example.test/pipeline/code-scans \
            -H "Authorization: Bearer $COVE_KEY" \
            -F file=@source.zip -F ref="$(git rev-parse HEAD)" > review.json
          jq -e '.counts.keys == 0 and (.change.notQuantumSafe // 0) <= 0' review.json
```

Do not run it for pull requests from forks: they must not get the key.

| Answer | Meaning |
|---|---|
| 401 | The key is missing, wrong or revoked, before or during the upload. The answer does not say which |
| 413 | The zip is larger than `MaxUploadBytes` |
| 422 | The file is not a zip COVE can read, or `ref` is not usable. `code` says which |
| 429 | This key is sending another upload, COVE is busy, or the key sent 30 uploads within an hour. Wait as long as `Retry-After` says. Refused uploads count too. With several API processes, each counts for itself |

A proxy in front of COVE has to pass `/pipeline/` on, with the same limits on size and time as for [uploads](code-review.md#limits). If your build system is outside your network, publish only this path.

## 4. Show the findings in a code host

Download the review as [SARIF](code-review.md#the-sarif-file), and a pipeline can upload it to a code host that shows SARIF, such as GitHub code scanning. **COVE itself sends nothing to a code host.** Whoever can read the alerts there then sees which files and lines are weak.

**A pipeline cannot fetch this file yet.** Its key only adds reviews and reads their counts, and never the findings. So a person downloads the file on the page of the review, under **Download SARIF**, and puts it where the job can read it, for example on a branch of its own. This job uploads it (GitHub Actions; text to adapt):

```yaml
on:
  workflow_dispatch:
jobs:
  findings:
    runs-on: ubuntu-latest
    permissions: { contents: read, security-events: write }
    steps:
      - uses: actions/checkout@v4
      - uses: github/codeql-action/upload-sarif@v4
        with:
          sarif_file: cove.sarif
          ref: refs/heads/main
          sha: ${{ vars.REVIEWED_COMMIT }}
```

`sha` is the commit that was reviewed, in full. With another one, findings stand on the wrong lines. GitHub takes at most 25,000 results and 10 MB compressed, and shows the first 5,000 results. For a private repository, code scanning needs a license of GitHub.

## 5. Send the list of another tool

COVE does not scan container images or folders on a disk. If you have a tool that does and that writes CycloneDX 1.6 or 1.7, send its CBOM to COVE. It then stands on the CBOMs page beside the others, marked as sent by a supplier, and each asset is `declared`: the tool says so, and COVE has not seen it in use.

1. Run the tool on the image or the folder and have it write CycloneDX JSON.
2. Name what was scanned. Scanners often leave this out, and COVE then shows a serial number instead of a name:

   ```sh
   jq '.metadata.component //= {type: "container", "bom-ref": "scanned", name: "payroll-image", version: "7.4.0"}' scan.cdx.json > payroll-image.cdx.json
   ```

3. Upload the file on the Connections page, to a connection of the kind CycloneDX. For a script, see [sending files without a person](../connectors/sending-files-by-script.md), which also says why a pipeline cannot do this in a real installation yet: the key above takes only code.

COVE keeps the algorithms, certificates, protocols and keys, how they refer to each other, and the file and line where the tool found them. It drops the value of a public key, and refuses an asset that carries any other key. [What COVE keeps of a CycloneDX file](../connectors/cyclonedx.md#kept-fields).
