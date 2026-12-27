# COVE AI

For the person who runs COVE. COVE AI lets people ask questions about a site in their own words. A language model that you choose writes the answers. It is off until a platform administrator sets it up, separately for each site.

**What has been checked.** COVE AI is tested against a stand-in provider. Against a real one it was tried once, in the lab on 2026-12-24, with Claude Haiku 5.5: the test and two questions were answered. The first time you set up a provider, use **Test the saved settings** and ask a question whose answer you know.

## Set it up

1. In the console, open Connections (under More, in the Admin group) as a platform administrator and choose **Set up COVE AI**. The form opens in a panel at the side. Nobody else sees the button, and the server refuses anyone else.
2. Choose the provider, then fill in the address and the model.
3. Paste the key into **API key**, if the provider needs one. For Claude, make the key in the Anthropic Console.
4. Choose what the provider is told: counts only, or counts and names.
5. Save, then test. The test sends one fixed sentence and nothing about your site.

| Provider | Address | Key |
|---|---|---|
| Open WebUI | `http://host:3000/api` | Yes. Make one in Open WebUI |
| LiteLLM | `http://host:4000` or `http://host:4000/v1` | Usually. Use a virtual key that allows only the model you chose |
| Ollama | `http://host:11434/v1` | No |
| Other OpenAI-compatible server (vLLM, LM Studio and others) | `http://host:8000/v1`, the address before `/chat/completions` | Depends on the server |
| Claude (Anthropic) | `https://api.anthropic.com` | Yes. Make one in the Anthropic Console |

The address is the one the COVE API server can reach. In a container, `localhost` means the container itself.

Prefer `https`. With `http`, the question, the figures and the key can be read by others on that network. Claude accepts `https` only.

**Model.** Type the name as the provider knows it. For Claude the form suggests `claude-opus-5-6`. Claude Opus 5.6 needs 30-day data retention on the Anthropic account; without it, Anthropic refuses the request. COVE asks Claude for adaptive thinking, so use Claude 4.6 or later. Claude can decline some questions about breaking cryptography. With Claude Opus 5 and later, Claude Sonnet 5.5 and 5.6, and Claude Fable, Anthropic then tries the question on another model. Other models, Claude Haiku 5.5 among them, have no such second try, and COVE says that the model declined. Until 2026-12-24 COVE asked every Claude model for that second try, which Claude Haiku 5.5 refuses, so every question to it failed with "The provider did not accept the request".

**Room for the question.** With each question COVE sends its instructions with a short guide to the product (about 8,000 characters), the figures (at most 20,000) and the latest part of the chat. By estimate that is 10,000 tokens or more. A model on your own server can be set to read less than that, and then cuts off the start without saying so. Give it a context of 16,000 tokens or more; with Ollama that is `OLLAMA_CONTEXT_LENGTH` on the server.

## The key

Only a platform administrator can set, change or remove the key. There are two ways to give it.

**Paste it in the form.** COVE encrypts the key and keeps it for that site. After you save, the field is empty again and says only that a key is saved and how it ends (the last four characters, for a key of 20 characters or more). Nobody can read the key back: not you, not another administrator, not the API, not the audit trail.

- To change it, paste the new key and save. To keep it, leave the field empty.
- After you change the address, paste the key again. COVE does not send a saved key to a new address.
- Open the console over `https` when you paste a key. Over plain `http` the key can be read on the network on its way to COVE.
- The key is encrypted with the server's key ring, the one that keeps people signed in (`Cove__Identity__SessionKeyRingPath`; the `cove-keys` volume with Docker Compose). Back that up with the database. If the ring is lost, COVE AI says that it can no longer read the saved key, and you paste it again.
- If the key ring is kept in the database (`Cove__Identity__SessionKeyRing=Database`), a copy of the database holds both the key and what opens it. Use a key file instead, or keep the ring in a directory.

**Or name a key file on the server**, under **Use a key file on the server instead**. Then the key is never typed into a browser, and COVE stores only the file's name.

- The API reads keys from the folder set in `Cove__Secrets__DirectoryPath`, the same one that sources use.
- With Docker Compose (demo and lab) that folder is `.local/connection-keys` in the repository folder, which Git ignores. Put the key in a file whose name starts with `assistant-`, for example `printf '%s' 'KEY' > .local/connection-keys/assistant-openwebui && chmod 644 .local/connection-keys/assistant-openwebui`, then name `assistant-openwebui` in the form. The container reads it as another user, so the file has to be readable by others; keep the folder itself on a disk only administrators reach.
- The file name is the name you give in the form. It must start with `assistant-`, for example `assistant-key`. This keeps COVE AI from using a source's credential.
- With Helm, add an entry with that name to the Secret in `connectors.existingSecret`.

COVE looks the file up when you save, so store it first. After you change the address, give the name again. Give a key or a file name, not both.

## Network

The API makes the call, not the browser and not a worker. Allow the API to reach the provider. With Helm, that is `networkPolicy.egress.connectors`. An answer can take up to 120 seconds, so a proxy in front of COVE must allow that long. COVE does not follow redirects: set the final address.

## What is sent

With each question:

- the question and the latest part of the chat, as typed;
- COVE's fixed instructions with a short guide to the product: every page, where it is and who may use it. It is the same for every site and holds nothing of yours;
- totals for that site, each part only when the person asking may open the page it comes from;
- only if you chose **Counts and names**, and only when the person asking may see details: names, in the last column.

| Part | Sent for a person who may see | Totals | Added with **Counts and names** |
|---|---|---|---|
| Servers and systems | All figures | Servers by test result, now and up to 30 days ago; systems watched; services that need action; what changed in the last day | Names of servers, systems and services, with their results |
| Traffic | Single connections and machines | Outgoing and incoming connections; open questions in Unplaced traffic | Names of destinations |
| Certificates | Single connections and machines; alerts: certificates | By time left; how many alerts are set and how many certificates they are about now | Certificate subjects, with the days left |
| Code reviews | Code reviews | Projects, and over the newest review of each: uses that are not quantum-safe, weak today, not judged and quantum-safe, keys written in the code, the same by kind of use, libraries that need a look, projects not read in full | **Project names**, with system, date and counts; the most common algorithms |
| CBOMs | Single connections and machines, or code reviews for those from code | How many from suppliers, from code and of systems | Names of systems, and of suppliers and their products with the version, with counts |
| Suppliers, lifecycle, exposure | Single connections and machines | Bills and statements by kind, promised dates that have passed, product versions by end of support, systems by whether their data stays secret past the threat date | Nothing |
| Findings and rules | Findings | Open findings, work items, exceptions by status, policies | Finding numbers with the name of the service, result and date |
| Plan | The plan | Milestones, goals with their date and progress, the threat date, obligations, shared upgrades by status | Milestone keys with the name of the service; names of the systems a goal was set for |
| Connections and divers | Connections | How many, by status | Nothing |

It also says in general words which of these parts the person's role does not include, so that an answer does not call them empty. An executive viewer sees totals only, so the provider gets totals only, whatever you chose. A platform administrator reads code reviews and no other single record, so for them the provider gets counts about code and no project names.

The figures are cut to 20,000 characters. Every total is kept; the lists of names are shortened from their end, and the answer says how many names were left out.

**Never added, whatever you chose:**

- names of people, their accounts and e-mail addresses, and who uploaded, asked for or decided something;
- titles, goal names, notes, reasons and descriptions that people typed. The names above are sent: a code project's name was typed by a person, taken from the name of the zip file, or is the last part of a repository's address, and a supplier's bill names its own product, version and supplier. Do not put a person's name in any of them: COVE cannot tell a plain name such as `jane.doe` from a product;
- from a code review: lines of code, names and paths of files, the address and branch of a repository, names of libraries, and any algorithm name that COVE's own list does not have. A code project, product, version or supplier whose name holds a `/`, `\`, `@` or `:` looks like an address, a path, a branch or an account, so its counts are sent without the name. The same rule holds for every other name in the figures: servers, systems, services, destinations, certificates and milestones. The port of a server is sent as a number of its own. Every name is cut to 100 characters;
- names of connections and divers, evidence records and raw imports;
- keys, tokens and pipeline keys, how people sign in, and the audit trail;
- anything from another site.

A person can still type such things into a question.

Up to version 0.5.0 the figures held only servers, systems, connections, certificates, sources and divers, open findings and milestones. **If you chose Counts and names before you update, the new names go to the provider from the first question after it.** Choose **Counts only** first if you do not want that.

## Ticket drafts

On a finding, **Draft a ticket** asks COVE AI for the text of a ticket about it. The person corrects the title and the text, copies them, and sends them where tickets are kept. COVE creates, sends and keeps no ticket. Closing the panel throws the draft away, and it is not part of the chat. The button shows for everyone who may read findings and ask COVE AI, on every finding that is not yet verified and closed.

**What is sent.** Facts of that one finding: what is checked and what is wrong, the counts, the dates, the rule's accepted methods and its deadline, the next action COVE shows, the priority factors, and how far the work is. Nothing about another finding, and nothing that people typed, such as titles, notes and reasons.

**Stand-ins.** With **Counts only**, every name is replaced by a stand-in before anything leaves COVE: `[SYSTEM-1]`, `[SERVICE-1]`, `[PATH-1]`, `[CLIENTS-1]`, `[ADDRESS-1]`, `[SOFTWARE-1]`, `[CERTIFICATE-1]`. The server puts the real names back into the text that returns, so the person reads a complete ticket. With **Counts and names** those names are sent as they are, except one that holds a `/`, `\`, `@` or `:` or is longer than 100 characters: it keeps its stand-in. A server address with its port holds a `:`, so it is always a stand-in. The owner's name, the rule's key and the finding's number are always stand-ins. The names of cryptographic methods are sent as the source reported them. If the model writes a stand-in that COVE never gave, the draft says "not known" there.

**What is recorded.** The audit trail gets "Asked COVE AI to draft a ticket" with the person, the finding, the provider, the model and whether names were shared. It never gets the text.

A draft counts as one of the 10 questions a minute. It can be wrong, like any answer: the panel asks the person to check it.

## What people see

- **COVE AI** is at the foot of the menu. It was called the AI helper, and for a few hours Chat, until 2026-12-24. Its page is still at `/chat`, the older address `/assistant` still opens it, and the API keeps the name assistant.
- **A pill at the bottom right of every page**, marked with the COVE symbol and "COVE AI", opens the same conversation beside the page, so a question can be asked about what is on screen. While someone scrolls down, the pill shrinks to the symbol alone. Scrolling up, pointing at it or reaching it by keyboard brings the name back. On a phone the pill is always the symbol alone. If the panel is closed while an answer is on its way, the symbol on the pill turns until it arrives. For someone who asked their device for less motion, a small dot beside the symbol says the same.
- **Ctrl+J**, or Cmd+J on a Mac, opens and closes the panel wherever the pill is available.
- In a window 1280 pixels wide or more the panel is a column at the right edge, and the page makes room for it. In a smaller window it floats over the page and stays open until it is closed; the Tab key passes over what it hides. In both the page stays in use. On a phone the panel fills the screen.
- The three buttons at the top of the panel are **New chat**, **Full page**, which moves the conversation to its own page, and **Close**. Close or Escape puts the pill back. Escape works from the page too.
- The pill shows only where it is of use: not when COVE AI is not set up or is switched off for the site, not for the help desk role, not on COVE AI's own page, and not in print. It never asks anyone to set COVE AI up.
- On its own page the conversation is one column in the middle. In the panel and on the page your question stands at the right and the answer at the left. When an answer arrives, its question moves to the top, so the two are read together.
- COVE AI knows the pages of COVE, so people can also ask where something is or how to do it, such as how to review source code. It answers from the product guide and says the path in the menu.
- A new chat offers three examples. After an answer, up to three questions to ask next appear under it. The model writes them in the same answer, so they cost no second request. Choosing an example or a question only fills the message box.
- Enter sends, Shift+Enter starts a new line, and the Up arrow brings back earlier questions. **Stop** ends the wait; the provider may still charge for a request it had started.
- An answer can use headings, lists, bold, code and small tables. Links and images are never shown as such: they stay text.
- When there is no answer, the reason is shown where the answer would be, with **Try again**.
- **What is sent**, under the message box, tells each person what leaves COVE for their role. It also names the provider, the model, and the site and dates that the figures cover.

## What is kept

COVE keeps no question and no answer. The chat stays in the person's browser tab, so it is still there after they look at another page. It ends when they choose **New chat**, reload the page or sign out. The audit trail records who asked and when, the provider, the model and the number of messages. The provider may keep what it receives, under its own terms.

## Limits

- 10 questions a minute for each person, and tests and ticket drafts count too. Each API replica counts on its own.
- There is no daily limit or budget in COVE. Set one at the provider.
- An answer can be wrong. COVE says so under the message box: "Can be wrong. Check against the pages."

## Turn it off

- **For a while:** clear **People in this site can ask it questions** and save. The settings stay.
- **For good:** choose **Remove**. COVE deletes the saved key with the settings. Then revoke the key at the provider, and delete the key's file if you used one.

## When it does not answer

| Message | What to do |
|---|---|
| The provider refused the key. | Paste the key again, or check the content of the key's file. Check that the key is still valid at the provider |
| The provider asks for a key, and none is set. | Paste a key and save |
| COVE can no longer read the saved key. | The server's key ring was replaced. Paste the key again |
| The provider does not know the model ... | Type the name exactly as the provider lists it |
| The provider has no chat service at this address, or does not know the model ... | Compare the address with the table above |
| The provider could not be reached at its address. | Check the address from the API server, and the egress rules |
| The provider did not answer in time. | Try a smaller model or a faster server |
