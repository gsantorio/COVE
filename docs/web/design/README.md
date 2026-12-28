# COVE design reference

**Orbit** replaces the Wave Fish. Its bands bring separate sources of evidence into one view, just as COVE brings inventory, certificate and traffic records together. The open center and orange fold give the small mark a clear direction of travel. A pending request can use that motion while the COVE lettering stays still.

Read this before you design or change a page. The first part, down to [The rules for figures](#the-rules-for-figures), describes the console as it is built. The last part, [The earlier proposal](#the-earlier-proposal), describes the pictures and the prototype in this directory. Where the two differ, the console follows the first part.

[Visual guide (PDF)](COVE-Style-Guide.pdf) · [Preview (HTML)](Templates/COVE-Preview.html) · [Logos and animated loaders](Brand/Orbit/README.md) · [Design review skill](../../../.agents/skills/cove-design/SKILL.md) · [Product contract](../../../COVE-Build.md)

## What the console uses now (2026-12-25)

The owner chose these on 2026-12-24. The values in use are in [index.css](../../../src/Cove.Web/src/index.css). The logo is [Orbit](Brand/Orbit/README.md); the templates, preview and PDF use it too.

| Role | Dark | Light |
|---|---|---|
| Page / card / control | `#111316` / `#1b1e22` / `#24282d` | `#f0f1f2` / `#ffffff` / `#ffffff` |
| Text / secondary / quiet | `#f3f3f1` / `#c6c9cc` / `#9ba0a6` | `#101418` / `#3b4249` / `#59616a` |
| Menu | `#13293e` | `#102338` |
| Quantum-safe | `#5fd6cf` | `#00686d` |
| Not quantum-safe | `#f7b52c` | marks `#c47a00`, text `#855100` |
| Act now | `#ff5a4f` | `#b3121a` |
| Not tested or not known | `#8d97a2` | marks `#7d8792`, text `#55606b` |

- **Color on the page means status and nothing else.** In the dark theme teal and amber are equally bright, so a shape, a height or an order must always tell them apart as well.
- **IBM Plex Sans** at 400 to read, 500 for labels that need a lift, and 600 for headings, buttons, names and key values. Nothing is heavier. All figures have one width. **IBM Plex Mono** 400 is for host names, addresses, hashes and code only. Both are [self-hosted and unmodified](../../dependencies.md).
- **Six text sizes**, in px at a 1440 window: 13 labels and notes, 15 body, 20 section headings and counts, 28 page titles, 36 the answer on Home, 56 the one lead figure of a page. Running text is held to `--cove-measure`, about 70 characters a line.
- **Three corners:** 6 px for what is pressed or typed in, 10 px for what holds something, 3 px for marks in charts. Only the COVE AI pill, its suggested questions and the round account button are fully round.
- **Motion** is for arrival, for bars growing from their baseline and for one cue on the next step. A panel that opens slides in from its edge. Nothing loops, except the Orbit mark while a request is open. Reduced motion turns all of it off.
- **Print** uses the light status colors, navy `#102338` ink and white surfaces.

### What is glass and what is solid

| Surface | Dark opacity | Light opacity | Why |
|---|---:|---:|---|
| Menu | 100% | 100% | Navy glass in both themes, with ivory text and an orange icon on the current page. Nothing moves behind it, so its glass is drawn and not blurred: light across the top, a 1 px rim, a shade from corner to corner and a soft shadow. |
| Top bar while the page moves beneath it, account menu, COVE AI pill | 84% | 80% | One layer (`.glass`) with a 14 px blur. The account menu and the pill also have a 1 px rim. A filled button can pass beneath it, so nothing fainter than secondary text is set on it. |
| Cards, tables, forms, side panel, COVE AI panel, print | 100% | 100% | Anything read line by line stays solid. |

The phone header stays on the page color. With the solid setting, reduced transparency or forced colors, glass is fully opaque. The solid setting and reduced transparency also turn the menu into a flat navy block. Nothing glows behind the page.

With forced colors, the marks in charts and statuses take the light or dark values that fit the reader's own page, not the theme chosen in COVE.

### The mark and the loader

[Orbit](Brand/Orbit/README.md) is the logo, the loader and COVE AI's icon. The parts are in [Brand.tsx](../../../src/Cove.Web/src/components/Brand.tsx).

| Part | Where it stands | Turns |
|---|---|---|
| `CoveLogo` | Menu, phone header, sign-in, About, and the top of a printed page. The PDF reports the server writes draw the same mark beside "COVE" in the header of every page ([PdfCanvas.cs](../../../src/Cove.Reporting/Writers/PdfCanvas.cs)) | Never |
| `CoveMark` | Beside the written status of a load or of an answer, in navy or ivory with the orange fold | With `loading` |
| `OrbitIcon` | COVE AI's icon in the menu, on the pill, in the panel head and in an empty conversation, and on a button. It has the color of the words beside it. | With `loading`: on the pill and on a button only |

The mark turns only while a request is open, beside words that say what is awaited. On the pill those words are its tooltip and its description, because the panel holds the status. The mark is still for reduced motion and in print. On the pill a small dot then stands beside the still mark. There is no second animation, no bar and no ring.

| What is awaited | Use | Mark |
|---|---|---|
| The one load a page or a side panel cannot be drawn without | `<Skeleton showOrbit>`, or `<QueryView showOrbit>` | Yes, in the first row, after 200 ms |
| A section or a table of a page that is already drawn | `Skeleton` or `QueryView` without it | No, gray bars only |
| A value in a table cell | "Loading…" | Never |
| A button that sends something and waits: save, scan, export, download, sign in | `ActionButton`. `Form`, `ConfirmButton` and `LoadMore` use it already. | Yes, beside "Saving…" |
| The same button in a table cell | `ActionButton` | Never: the stylesheet leaves the words alone |
| A delivery that is being checked | The status line of `ImportProgress` | Yes, beside the status. Counts stay as they are. |
| An answer from COVE AI | The waiting line, and the pill while the panel is closed | Yes |

`ActionButton` has one width for both texts, so nothing beside it moves. It keeps its name and the keyboard focus, does nothing when pressed again, and is announced once. Where several controls share one request, only the pressed one shows the mark and the others are disabled.

### The menu's pictures

Each menu entry has a picture a person already knows from other software, so the menu can be read without reading. They are decorative and always stand beside the word. The shapes are in [icons.tsx](../../../src/Cove.Web/src/components/icons.tsx) (Lucide, ISC).

| Entry | Picture | Entry | Picture |
|---|---|---|---|
| Home | a house | Inventory | a parcel |
| Systems | a server | Dependencies | linked boxes |
| Certificates | a seal with ribbons | Suppliers | a delivery truck |
| Traffic | two arrows, one each way | Code | angle brackets |
| Findings and work | a clipboard with a list | Unplaced traffic | a question mark |
| Rules | a pair of scales | Connections | a plug |
| Plan | a calendar | Compare sites | a globe |
| Reports | a page of text | People and roles | two people |
| COVE AI | the Orbit mark | Audit trail | a clock running back |
| Accounts | an identity card | Sign-in | an arrow through a door |
| Server certificate | a key | CBOMs | a page with a padlock |

Choose a new entry's picture the same way: the object a person would draw for the word, not a diagram of the feature.


### Where the menu stands

From 64rem up the menu is a round card that floats near the left edge of the window (1.25rem from it, 1.5rem from 80rem up), however wide the window is. The page takes everything from the menu to the right edge of the window: there is no greatest width, so a very wide monitor has no empty band on either side. Until 2026-12-28 the console sat in a frame of 132rem in the middle of the window, which moved the menu in from the left on a wide monitor; a first repair stood the menu flush at the edge as a column, and the owner asked for the floating card back. The button beside the logo folds the menu to its pictures (`--rail-w` goes from 16rem to 4.5rem). Folded, every entry keeps its name for a screen reader, the name shows beside the entry on hover and on keyboard focus, a line stands where a group's title was, and the logo is the mark alone. The choice suits a screen and not a person, so it stays in the browser (`cove.menu`) and is not sent to the account. The phone's drop-down menu always names its pages.

### The shared parts

Use these before you make a new one.

| Part | Where | Use it for |
|---|---|---|
| Buttons: `.btn`, `.btn-primary`, `.btn-quiet`, `.btn-danger` | [index.css](../../../src/Cove.Web/src/index.css) | Plain, the next step, tools around the work, taking something away. At most one bright button on a page or in a panel, and never one that removes. The confirm step of a removal, `.btn-danger-fill`, is the one red button. |
| `ActionButton` | [ui.tsx](../../../src/Cove.Web/src/components/ui.tsx) | A button that waits for its request. See [the mark and the loader](#the-mark-and-the-loader). |
| `NotInRole` | [ui.tsx](../../../src/Cove.Web/src/components/ui.tsx) | A page, or a part of one, that the role may not open. With `address` it names the page and who can open it. |
| `Badge`, `Notice`, `PageTitle`, `ErrorNotice` | [ui.tsx](../../../src/Cove.Web/src/components/ui.tsx) | A status is a mark and words. Only trouble gets a background. A tag, which is a fact and not a verdict, is an outline. |
| `Card`, `DayReader`, `Trend` | [charts.tsx](../../../src/Cove.Web/src/components/charts.tsx) | A part of a page under one rule, without a box, and charts read by day |
| `TrafficFigures` | [traffic.tsx](../../../src/Cove.Web/src/components/traffic.tsx) | How much of the traffic was quantum-safe. `compact` is the form on Home. |
| `SidePanel` | [SidePanel.tsx](../../../src/Cove.Web/src/components/SidePanel.tsx) | A record or a form over the page. It is modal, and focus goes back when it closes. |
| `PasswordField`, `NewPasswordFields`, `CodeField` | [forms.tsx](../../../src/Cove.Web/src/components/forms.tsx), [twoStep.tsx](../../../src/Cove.Web/src/components/twoStep.tsx) | A password for signing in, a new one typed twice, a code from an authenticator app. They carry the names that password managers and phones look for. `SecretField` is for keys. |
| `FormPanel`, `FormInPlace` | [openForm.tsx](../../../src/Cove.Web/src/components/openForm.tsx) | A form that few visits need |
| `openLayer`, `keepTabInside` | [modal.ts](../../../src/Cove.Web/src/lib/modal.ts) | Anything modal: the page beneath is inert and Tab stays inside |

## Accounts, sign-in and the profile

**Setup** ([Setup.tsx](../../../src/Cove.Web/src/pages/Setup.tsx)) is the whole console until COVE has a root administrator: one form, one bright button, no menu. A note says where the setup code comes from. Then it offers two-step sign-in once, with "Later" beside it.

**Sign in** ([SignIn.tsx](../../../src/Cove.Web/src/pages/SignIn.tsx)) shows only the ways in that are switched on: the password form, then one plain button for each provider. What follows a password (a code, an own password, setting up two-step) takes the place of the form as its own small step, and the keyboard goes with it. With password sign-in off, only root still has a password, so its form is folded away under "Root administrator".

**Profile** ([Profile.tsx](../../../src/Cove.Web/src/pages/Profile.tsx)) opens from the menu with the person's name and is the one place for each preference: theme, times, solid panels, the COVE AI button, and the site and page to open first. A choice applies at once. It is kept with the account; the browser keeps only the look, so the next page is drawn right before anyone has signed in. A sample account has no place on the server, so all its choices stay in the browser. The first person who signs in after an update from a console that kept these choices only in the browser takes the old theme, times and solid panels along into the account.

**Accounts** and **Sign-in** stand under More, in the Admin group, for the root administrator and instance administrators only. They belong to the whole installation and not to the site in the top bar. An instance administrator without a role in any site gets them, and the profile, under a plain row of links in place of the menu. People and roles still says who may do what in one site, and links to Accounts for who can change it. Sites are added and renamed in a side panel ([sites.tsx](../../../src/Cove.Web/src/components/sites.tsx)) that opens from Accounts and from Compare sites, so they need no menu entry.

**A role that comes through a group** is shown with the group's name and cannot be changed on the account. A form for roles starts from `own` and `ownEntitlements`, never from the combined values.

**Server certificate** ([ServerCertificate.tsx](../../../src/Cove.Web/src/pages/ServerCertificate.tsx)) stands beside them, for the same people. It is COVE's own certificate, not one that COVE found, so it shares neither its name nor its picture with Certificates. One sentence says first whether the certificate in use is in order. The bright button is the next step and moves with the state: make a request, then put the answer in, then use it. When all is in order there is none, and there is none that leads to a certificate COVE cannot use. A control that could do nothing is left out: “Put a signed certificate in” needs a request or a kept certificate, and where a proxy answers on HTTPS only the request and the trusted authorities stay. A request shows what the certificate authority needs, with its own names and key type filled in ([authorityNeeds.tsx](../../../src/Cove.Web/src/components/authorityNeeds.tsx)). A private key pasted or chosen in place of a certificate is refused in the browser and never sent. Home shows instance administrators one small line, above the answer, only while the certificate is self-signed or has less than 30 days left.

**A secret on the screen.** A temporary password, the key for the app and the recovery codes are shown once, where they were asked for, each with a copy button. Send anything secret with `useSecretRequest` ([mutations.ts](../../../src/Cove.Web/src/api/mutations.ts)) and not with a mutation, which would remember what it sent for minutes. Say beside it that it is not shown again.

**A change that can keep people out** says so in its confirm step, in a sentence that names who is affected, before the button that does it.

## Home

[Home.tsx](../../../src/Cove.Web/src/pages/Home.tsx) answers one question, names one thing to do, and lists what there is to fix. Every other figure has its own page.

**The answer.** A small line asks "Are we ready for quantum computers?". The headline under it is the page's only `h1`. It speaks of server addresses and follows one rule:

| What COVE knows | Headline |
|---|---|
| No server address yet | "No servers checked yet" |
| At least half of the tests are out of date | "Not known now: 6 of 10 tests are out of date" |
| Some addresses are not quantum-safe | "Not yet. 2 of 15 server addresses still need work." Those without a current test are in the count. |
| None is known to be unsafe, some have no current test | "Not known yet. 3 of 15 server addresses still need a test." |
| All are quantum-safe, some certificates are not | "Servers: yes. Certificates come next." |
| All are quantum-safe, and no certificate the role may see is known to be classical | "Servers: yes." |

One short paragraph then says why it matters, while something is left to do.

**Three counts, each with its picture and a link to its page.**

- *Servers:* the dial ([dial.tsx](../../../src/Cove.Web/src/components/dial.tsx)). Up to 40 addresses it draws one block for each. Above that, 100 ticks share the counts, and a state that exists always keeps one. A quantum-safe mark is the longest, and an address without a current test is the shortest and only outlined in the blocks.
- *Traffic:* one bar of every connection COVE could judge, those without encryption included.
- *Certificates:* a strip with one block for each certificate in use, or one bar in proportion above 40.

A count the role may not see says "Not in your role". One line follows with the link to All figures, the age of the last delivery and, for someone with several sites, the link to Compare sites.

**Biggest risk and Next step** stand at the right on a wide screen. The next step holds the page's one bright button. It is chosen in this order: a connection that stopped reporting, a certificate about to end, a server to upgrade, a certificate somebody asked to hear about early, a server to test, an open question about unplaced traffic.

**Connections is an administrator's page** (owner's decision, 2026-12-25). It stands under More, in the Admin group, and only platform administrators and integration operators open it. So the next step, and every sentence on another page that says what to connect, has two forms. Who may open Connections is sent there: "Scan srv-2.example.test:443" with the button "Go to Connections". Everyone else reads who can do it and gets no button and no link: "srv-2.example.test:443 needs a scan … An integration operator or platform administrator can start one." A connection that went quiet is a next step for those two roles only. An empty list says "Ask a platform administrator to connect ServiceNow CMDB or upload a COVE template." Use `Connect` and `FillInventory` in [access.tsx](../../../src/Cove.Web/src/components/access.tsx) for such a sentence, never a bare link to `/integrations`.

**To fix** has one row for each system and problem: the system, what is wrong, what to do and the owner. Addresses of one system with the same problem share a row ("on 3 addresses"). It keeps the order of the next step and shows eight rows at most. A firing certificate alert is a row here too.

**Since yesterday** ([changes.tsx](../../../src/Cove.Web/src/components/changes.tsx)) is one line of counts. Each name opens its list in the side panel, where the exact period is written.

**Two charts:** Server addresses over time, and Certificates by time left. **What does this mean?** is the page's only fold-out and comes last.

**First run.** With no server address the dial, the next step, the changes and the server chart give way to three steps: "Scan your network", "See what is not quantum-safe", "Fix it, then scan again". A platform administrator gets the bright button "Start a scan", which opens the network scan on Connections. Other roles read who can start it. Traffic and certificates still show when there are any.

**On a phone** (up to 710 px) the order is: headline, a small dial beside the three counts, the next step with a full-width button, why it matters, the traffic bar and certificate strip, Biggest risk, To fix, Since yesterday, the charts, the fold-out. The order in the document is the order on the screen, so Tab follows the eye.

## Count first

Below 100 things a share is a count: "13 of 15". From 100 it is a whole percent with its counts: "38% (789 of 2,083)". A percent never reads 100% while one is missing (">99%"), nor 0% while one is there ("<1%").

Use the two functions in [format.ts](../../../src/Cove.Web/src/lib/format.ts):

- `formatShareInFull(count, total)` where the share stands alone.
- `formatShare(count, total)` only where the counts stand right beside it.

All figures ([Overview.tsx](../../../src/Cove.Web/src/pages/Overview.tsx), at `/figures`) holds what Home leaves out: what connections used, what was confirmed, what servers can do and how much evidence COVE has, in one size. The split by TLS, SSH and certificates, with the methods found, is there too ([breakdown.tsx](../../../src/Cove.Web/src/components/breakdown.tsx)).

## Goals

A goal is what must be quantum-safe by a date. Goals are the first part of Plan, above the milestones, and have no menu entry.

- **Not a second way to judge a system.** A goal uses the figures of Systems, Findings and Certificates, worked out when the page is read. The count for the whole site is the one on Home.
- **Count first**, by the rules above, with one thin bar and the counts beside it. What COVE does not know has its own part and never counts as done.
- **Dates in words**: "12 days left", "Due today", "12 days over". Only a date that has passed is red. "Met on" has a day only where COVE's own daily record shows it. There is no forecast and no trend.
- **What is not in the count is said**: chosen systems that left the inventory, approved exclusions, and systems the rule does not cover. A chosen system without anything to count, such as a certificate nobody saw, counts as not known, so its goal is not met.
- **"See what is left"** opens Systems, Findings or Certificates limited to the rest, with a line there that says so and shows everything again. The server picks the rest, so a long list does not cut it, and the line says when the list holds fewer. A look at the past shows everything. A role without detail access sees the counts, and neither names nor the link.
- **Home** has one line under the next step, only for a goal that is past its date or due within 30 days, and only for the most pressing one.
- **Files:** "Download the plan" starts with the goals, and the executive report lists the five most pressing after its front page. Both use the count and the words of this page, and a reader without detail access gets "3 chosen systems" in place of names.

## Charts

Rules they share:

- Bars and areas start at zero.
- The result stands beside the picture in words or counts. A chart is never the only place that says it.
- Colors keep their status. Length, weight, outline, place or a label says the same without color.
- Name a line at its end when there is room, in place of a legend.
- What is missing is a gap, an outline or a sentence. No line is drawn across a day without a record, and what is left out is said.
- A chart read by day is one stop for the Tab key. The arrow keys move the day, and a screen reader hears it.
- Gray has two drawings. **Hatched** is counted, but the method was not read, on every traffic bar. **Outlined** is not tested, or nothing known.
- Bars that share one whole have equal heights and one order: quantum-safe, not quantum-safe, not encrypted, not known. They are 30 px for the traffic bar, 14 px for a figure or a table and 9 px in a list.

| Chart | Where it stands | How it reads |
|---|---|---|
| Server addresses over time ([serverTrend.tsx](../../../src/Cove.Web/src/components/serverTrend.tsx)) | Home | One step a day, over 30 days up to the end of the chosen window. A teal area is the quantum-safe servers and a thin gray line is all servers. Both are named at their right end ("5 servers", "3 safe"). A gap says "no record" or "not known". One sentence says what changed. |
| Certificates by time left ([certificateTimeline.tsx](../../../src/Cove.Web/src/components/certificateTimeline.tsx)) | Home, Certificates | Five stretches of time, and apart from them the ones that renew themselves. Red is only for expired and for 30 days or less, the same day from which a certificate stands under To fix. The rest is gray and never teal, because time left says nothing about quantum safety. Each stretch opens its part of the list. |
| When certificates end ([certificateYears.tsx](../../../src/Cove.Web/src/components/certificateYears.tsx)) | Certificates | A true axis of years with one dot for each certificate, or one column a year above 40 or when dots would stack too high. The threat date is an upright line with a light amber tint after it. A dot is amber only when the certificate ends after that date and is not quantum-safe. The sentence above says the result. Without a threat date there is no line and no amber, and whoever may set the date gets a link. Certificates that renew themselves are not drawn, and the page says so. |
| When it will be done ([milestoneTimeline.tsx](../../../src/Cove.Web/src/components/milestoneTimeline.tsx)) | Plan | A headline gives the answer ("2 of 6 will be late"). Each row has an upright line where the milestone is due, a dot where it can be done at the earliest, and a red bar between them with "23 days late" beside it. "Today" stands on the date axis. In a narrow space it is a list. |
| Compare sites ([Sites.tsx](../../../src/Cove.Web/src/pages/Sites.tsx)) | Compare sites | One row for each site, lowest share of quantum-safe servers first: servers, traffic and the age of the last report. A server without a current test is outlined, a connection whose method was not read is hatched. The bars have one width, so they can be compared. A site with nothing known goes last, outlined, with "Not known" and why. In a narrow space the name and the age stand over the two bars. |
| Where it is (`WhereItIs` in [Picture.tsx](../../../src/Cove.Web/src/pages/code/Picture.tsx)) | A code review | One bar for each kind of use, always in one order and on one scale. These bars do not share one whole, so what needs work comes first: at the left edge the lengths can be compared. Amber is not quantum-safe, dotted amber is weak today, hatched is not known, teal is quantum-safe, outlined gray is not at risk. Keys in the code are red. The counts stand in words beside each bar, in the order of its parts, so there is no legend. Each row is a button that limits the list below and leads to it; pressed again it shows everything. |
| Over time (`OverTime` in [Picture.tsx](../../../src/Cove.Web/src/pages/code/Picture.tsx)) | A code review | One place for each review of the project, up to 12, and not for each day. Amber is what is not quantum-safe, a thin red line is the keys in the code when there ever were any. Both are named at their right end. The review on the page has the large dot and the bold date. An open dot and a "+" are a review that COVE did not finish, whose count is a lower bound. |
| Traffic over time (`Trend` in [charts.tsx](../../../src/Cove.Web/src/components/charts.tsx)) | Traffic | The quantum-safe share for each of 30 days, always on the full scale from 0 to 100%. |

### The map of one service

[systemMap.tsx](../../../src/Cove.Web/src/components/systemMap.tsx) stands on Dependencies, "By service", above the tables, and the page of a service links to it. It answers "what does this depend on, and what of that needs work?". What is drawn is decided in [systemMap.ts](../../../src/Cove.Web/src/lib/systemMap.ts), which holds no layout.

| Kind of node | The fact behind it | Its state | Opens |
|---|---|---|---|
| The service | Its server addresses, and any others that Systems lists under the same name | That of its worst address, with the count. One address that is not known keeps the whole from being quantum-safe. | The page of the service. A line about the other addresses opens Systems. |
| Server address | Every address a path step leads to | The test that Systems lists, or "Not known" when it lists none. Of two tests of one address, the worst, and a line says that there are two. | Systems |
| Certificate | The one each address presented last | Its method. With 30 days or less it is "act now", and the days are the state. | Its row on Certificates |
| Software and suppliers | Inventory, supplier statements and change paths | Always "Not known if quantum-safe": a promise is a claim, and an inventory shows no use | Suppliers when that page has a statement, else the table below |
| How connections reach it | The path steps, with who is responsible | The connections seen in the time window | Those connections, or the table when none were seen |
| What its machines connect to | Connections made by the machines the path steps lead to | A system of this site: its tests, as on Systems, with the connections as a line; a connection that was not encrypted or not quantum-safe decides instead, with what Systems says as the line. Any other: those connections. | The map of that system, or the table below when COVE cannot place it |

- **A node** is a solid box with a name, a status mark with words, and one or two lines. The whole box is one link. Its edge repeats the state in color, and is dashed when the state is not known. A kind COVE has no fact for is not drawn.
- **Quantum-safe** as a bare word comes only from tests. A good state from traffic says what was counted: "24 of 24 connections quantum-safe".
- **Lines** are neutral and thin. What a line says is also in the words of a node ("On payroll.example.test:443").
- **Layout.** From 56rem of page width the service stands in the middle, what it stands on at its left and what it talks to at its right. Below that everything is one column under the service. Text is never scaled. Tab follows the eye in both. The same facts always give the same picture. Nothing moves.
- **The cut.** Above eight nodes of one kind, the worst eight are drawn and one more node says "and 14 more". In one column it is three. That node opens the page or table with the rest. For certificates it says that the list is for the whole site. The server sends the 50 busiest destinations and counts the others, so a note says that only those were compared. The counts above the map are of what is drawn, and the page says so when a list is cut.
- **The tables stay.** They are the alternative to the picture, and a sentence that describes the map to a screen reader says so. "What its machines connect to" got a table of its own for this. If a part cannot be loaded, the map is an error and not a smaller map.

The table of certificates names keys in plain words ("RSA, 3072-bit"). When the key and its issuer's signature differ, it says which of the two is not quantum-safe. Both helpers, `keyName` and `partsApart`, are in [certificates.ts](../../../src/Cove.Web/src/lib/certificates.ts).

## COVE AI

**The pill** ([aiPill.tsx](../../../src/Cove.Web/src/components/aiPill.tsx)) stands at the bottom right of every page. It is glass, has no color of its own and never changes place.

- At the top of a page it shows the Orbit mark and "COVE AI". After 80 px of scrolling down it is a circle with the mark alone. Scrolling back up, pointing at it or reaching it by keyboard brings the name back. Its accessible name is always "COVE AI".
- On a phone, in a window narrower than 40rem (640 px), it is the mark alone from the top of the page. The name stays for a screen reader and as a tooltip.
- While an answer is on its way and the panel is closed, the mark turns. Where motion is reduced the mark is still and a small dot stands beside it, in the color of the mark. Nothing marks the pill once the answer has arrived.
- **Ctrl+J**, or Cmd+J on a Mac, opens and closes the panel.
- The pill and the shortcut are absent where COVE AI is not switched on for the site, for a role that may not ask, on COVE AI's own page, and under a side panel. The pill is also absent on paper, and for a person who switched it off in their profile.
- The page keeps room below its last line, so that line can be scrolled clear of the pill.

**The panel** ([chat.tsx](../../../src/Cove.Web/src/components/chat.tsx)) is solid at every size and takes the pill's place.

| Window width | Form |
|---|---|
| From 80rem (1280 px) | A 25rem column at the right edge, full height. The page makes room and stays in use. The top bar ends where the column starts. |
| Between 40rem and 80rem | A panel that floats over the page. The page stays in use, and the panel stays open until Escape, Ctrl+J or its Close button. |
| Up to 40rem (640 px) | The whole screen, and modal: the page is inert and Tab stays inside. |

- In a window 480 px high or less the whole panel scrolls, so the message box can be reached.
- The head has the Orbit mark, the name, and three icon buttons: New chat, Full page, Close.
- When an answer arrives, its question moves to the top, so the two are read together. "Jump to latest" goes to the end.
- The foot is one line: "Can be wrong. Check against the pages. What is sent". "What is sent" opens the side panel. It names what leaves COVE, the provider and model, and the site and dates that the figures cover.
- Over the page, Tab passes over the controls that the floating panel hides, so the focus is always in sight. Every other control stays reachable, a wide row that starts beside the panel included. `skipCovered` in [modal.ts](../../../src/Cove.Web/src/lib/modal.ts) does this.
- Escape closes the panel from inside it and from the page, unless something else that is open needs the key first.

The full page is at `/chat` and keeps one centered column.

**A ticket draft** ([ticketDraft.tsx](../../../src/Cove.Web/src/components/ticketDraft.tsx)) opens from the plain button "Draft a ticket" under Next action on a finding. It uses the side panel, not the conversation. The Orbit mark turns in the first row while the draft is written, then the title and the text stand in two fields. Copy is the panel's bright button, and "Draft again" is plain. Where COVE AI is not set up or is switched off, the panel shows the notice of COVE AI's own page (`AiOff` in [aiOff.tsx](../../../src/Cove.Web/src/components/aiOff.tsx)).

## Names and words

Four pages were renamed on 2026-12-24. Their addresses did not change, and neither did the API, permission names or names in code.

| Page | Address | Name before |
|---|---|---|
| Rules | `/readiness` | Readiness |
| Unplaced traffic | `/matching` | Matching review |
| Suppliers | `/boms` | BOMs and suppliers |
| Compare sites | `/sites` | Sites compared |

**One vocabulary.** Use the word the reader already met on Home and Systems.

| Say | Not |
|---|---|
| quantum-safe, not quantum-safe | classical selection, hybrid selected. The method may follow once, in small text |
| not tested, not known, with the reason | a blank or a zero |
| system, or machine for one computer | asset |
| server address | endpoint |
| connection | observation, flow |
| connection to COVE, on the Connections page | source |
| key exchange | key establishment |
| GitHub, GitLab, or GitHub and GitLab | code host, the API's word for them |
| project, for what a code review is of | name of the review |
| pipeline key | upload key |

The glossary ([glossary.tsx](../../../src/Cove.Web/src/components/glossary.tsx)) explains the terms. It is a closed fold-out at the foot of About, with a search field inside, and `/about#glossary` opens it; "Words used here" was a page of its own until the owner asked for this on 2026-12-25. Change an entry together with the label it explains. The menu's names and icons are in [Shell.tsx](../../../src/Cove.Web/src/components/Shell.tsx), and no two entries share an icon.

**A page the role may not open** says "Not included in your role", then names the page and who can open it: "Your role cannot open the plan. Executive viewers, analysts and four other roles can." Only then it says that an instance administrator can change roles, and an administrator is not told that. The text comes from the permission map in [areas.ts](../../../src/Cove.Web/src/lib/areas.ts) and [access.ts](../../../src/Cove.Web/src/lib/access.ts).

**First words.** An empty page says what is missing and what to do about it. A page whose name is not enough opens with a sentence that says what it is for.

| Where | What it says |
|---|---|
| Sign-in | "See which systems are ready for quantum computers, and what to fix first." |
| Findings, no active rule | "No rules are active, so nothing is checked against a deadline." Then two links: "See what is not quantum-safe", and "Set a rule" for a data steward or platform administrator, "See the rules" for everyone else |
| Systems, nothing scanned | "No servers checked yet". Then "Set up a network scan under Connections, and they appear here." with the link, for who may open Connections; "Ask a platform administrator to set up a network scan, and they appear here." for everyone else |
| CBOMs, none at all | "No CBOMs yet", then one line for each source the role may read: who uploads a supplier's file, who reviews code, who scans servers |
| Code, no reviews | "Upload a zip of the source code, or review a repository from GitHub or GitLab." Who may not upload reads who can |
| Unplaced traffic | "The system this traffic belongs to is not known. Choose it here." |

## Before the console

Setting COVE up and signing in sit in one panel in the middle of the page: `FrontPanel` in [FrontPanel.tsx](../../../src/Cove.Web/src/components/FrontPanel.tsx). The panel is the menu's navy glass (`.rail`), the same in both themes, so the first thing a person sees is the surface they will navigate by. `.front` in [index.css](../../../src/Cove.Web/src/index.css) sets every color a form uses for navy; use it wherever a form sits on the menu's surface. In the panel a field and the button that sends the form are as wide as the panel. The logo and the full name are centered above; the one line that says what COVE is for shows on the first view only. Nothing is folded away: the sample accounts are a list, one line each, with the full-access account as the one bright button above them.

## Lists and forms

- **Dates in a table are short:** "Dec 24 22:15:41", with the year only when it is not this one. The heading names the clock once: "When (UTC)", or "When (local time)" for a reader who chose that. Use `formatWhen` for the cell and `whenHeading` for the heading, both in [format.ts](../../../src/Cove.Web/src/lib/format.ts). An open record, the opened row on Systems and the Audit trail keep the full form of `formatUtc`.
- **A row on Systems** says "Quantum-safe" both for a server that accepted a test connection and for one that only offered the method. Which of the two it was is a sentence in the opened row.
- **The list of connections on Traffic** ([ObservationExplorer.tsx](../../../src/Cove.Web/src/components/ObservationExplorer.tsx)) becomes one block for each connection below 56rem of page width: destination and status, then computer and program, then the time and who reported it, then the method. The whole block opens the record. The line above the list names the clock. To a screen reader it stays a table.
- **A code review** ([Review.tsx](../../../src/Cove.Web/src/pages/code/Review.tsx)) reads top to bottom as keys to replace now, answer, what to do next, where it is, what to fix, the rest. The owner asked on 2026-12-26 for words that say the problem and the action, and for a picture.
  - *The answer:* "13 of 20 uses of cryptography are not quantum-safe". The total is key exchange, public-key encryption, signatures and TLS settings, unknown ones included. Symmetric encryption and hashes are never in the total, because a quantum computer does not break them. That holds too for a hash or a symmetric cipher whose name COVE cannot read, such as one in a variable. When only a hash or cipher that is weak today needs work, it is the headline. When COVE could read none of the files, the headline says so, and the list says "Not checked" instead of 0.
  - *What to do next* is one line under it, worked out from the counts (`nextStep` in [words.tsx](../../../src/Cove.Web/src/pages/code/words.tsx)): keys first, then what to fix, then what COVE cannot judge, then the libraries. "Replace the 2 keys first. Then fix 14 places (13 not quantum-safe, 1 weak today) and check 4 that could not be judged." Places to fix are those not quantum-safe and those weak today; where both are there the line says how they add up, because the headline counts only the first. With nothing to fix it says "in the files that were read", because a review can miss uses.
  - *Where it is and Over time* ([Picture.tsx](../../../src/Cove.Web/src/pages/code/Picture.tsx)) are described under [Charts](#charts). They took the place of the one bar under the headline and of the sentences about counts beside it. With one review there is no chart over time and the first takes the room.
  - *What was read* is one folded line with its counts, "214 files, 1,386 skipped". It holds the files by language, the files skipped by reason, and that COVE can miss uses. It stands open when nothing could be read. Why a review is not complete stands in its own amber notice and is not repeated here.
  - *No all-clear while a library does the work.* With nothing to fix in the code and a library that signs, exchanges keys or does sign-in, the answer is "No quantum risk found in this code" and the next line ends in "but 3 libraries need a look". The libraries then stand directly under it, above the folds. Otherwise their own section says how many. Only a library that signs, exchanges keys or does sign-in is in that number. It "needs a look", in gray: COVE knows what it is for and not what it does here. For the same reason one that "Offers quantum-safe" gets a neutral tag and not the teal mark. On other pages the answer and the libraries are one headline, which loses its period inside a sentence.
  - *One finding* ([Findings.tsx](../../../src/Cove.Web/src/pages/code/Findings.tsx)) is one block and not a row of columns: the problem in words with the verdict after it, then "Fix:" with what to do and the number of the standard small behind it, then the file and line with the line of code. The sentences come from the server, so the CSV and a pipeline say the same. Do not write one in the console. Where nothing is wrong there is no sentence: only what it is, and where. The verdict stands at the end of the sentence and not at the far edge, so the two are read together at any width.
  - *What to fix* has the filters under its heading, then the total. The section stays while a filter leaves it empty, so the keyboard stays on the filter. The keys come first as a group of their own, then one group for each folder with its count. A weak hash or cipher stands here too, as "Weak today" in amber. What is not quantum-safe keeps that verdict when it is also weak. Then quantum-safe. "Not at risk from a quantum computer" is one line that loads its rows when it opens; a filter that finds rows there opens it. Up to 10 findings there are no filters, until a row of the picture sets one.
  - *A key in the code* is a red notice above the answer, because it is wrong today whatever the answer is, and "Act now" in its row. "Show them" leads to the rows, and clears the filters that could hide them. Where the line held a key, a sentence says that it was not kept.
  - *Links to a code host* open in a new tab and are the only links that leave COVE. "New" is a tag, not a status. "Open as cryptography list (CBOM)" stands beside the downloads and needs no right to take files out. "Download CBOM" gives the file of that page: a review has one CBOM, not two that count differently.
  - *What is gone and the earlier reviews* are folded. An older review says that there is a newer one. When the two were not read the same way, one sentence over the chart says that the comparison is not exact. A review that a pipeline sent is "Sent by a pipeline": the name of its key is not a person. "Review again" goes the way the review came: "Review a repository" for one that COVE fetched, if its code host is still there, and else the upload. Both are filled in, without the old commit.
- **The list of code reviews** ([Code.tsx](../../../src/Cove.Web/src/pages/Code.tsx)) has one row for each project, its newest review. "Not quantum-safe" is a share: "13 of 20", out of the same total as the headline. Under Libraries, "3 need a look" counts as the review does. "Not read" in gray is a review from before COVE read them, and a dash means none. "Upload source code" is the bright button only while there is none. An integration operator, who may upload and may not read findings, gets the upload and its counts only. A platform administrator reads and deletes every review and has no upload.
- **CBOMs** ([pages/cboms](../../../src/Cove.Web/src/pages/cboms)) is the one place for every cryptography list: from a supplier, from a code review, or made by COVE for a system. The address is `/cboms`, under More, Records. The word is "cryptography list (CBOM)" at first mention on a page, then "CBOM".
  - *The list* says in words where each one came from, and links its system. A row names the keys in the code, and then the first of: not quantum-safe, weak today, not known. Everything else is on its page. The time window belongs to the lists that COVE made, and one line under the table says so. Two ticked rows can be compared, whatever they are.
  - *One CBOM* gives the answer ("7 of 22 cryptographic assets are not quantum-safe"), one bar by verdict and, for a system, one thin bar for each origin, whose length compares them. Weak today has the amber of what needs work, striped (`.fill-weak`). A key in the code is red and named first: in the badge of the list, the headline and the table. The server counts it apart, so it is never "Not at risk". Then comes what is not quantum-safe, weak today and not known. The table is the same for the three kinds. First and last seen are left out where no row has them.
  - *How it is known* is the state of the evidence as it is, with where it came from and a link to the review or the bill. The same algorithm seen and declared is two rows, and a note under the table says why.
  - *What is left out* for a role, a list that was cut and a review that was cut short each have a sentence of their own above the table.
  - *A comparison* goes From one list To the other, the older one first. "Added" and "Gone" name both sides in a sentence. "Swap sides" turns it around. A system is compared with itself on an earlier date, counted back from the end of the chosen window. Each side has a window of the same length, and the page names both. When a side is empty, one sentence says that everything counts as added or gone. Of a very long difference it shows the first 2,000 and says "at least".
- **A file to upload** can be dropped on a dashed area or chosen with the button in it ([Upload.tsx](../../../src/Cove.Web/src/pages/code/Upload.tsx)). What the console can fill in from the file it does, and what a person typed stays. What few uploads need is folded under one line of the form.
- **One sentence about what is kept** (`KEPT` in [codeHosts.tsx](../../../src/Cove.Web/src/components/codeHosts.tsx)) stands in the same words in the upload, the repository form and the section on Connections.
- **Fields side by side** where one has a line under it stand in a `FieldRow` ([forms.tsx](../../../src/Cove.Web/src/components/forms.tsx)), so their heads line up.
- **Rows that belong together** get a heading inside the one table (`group` of `DataTable`), not a table each, so the columns stay in line. A column of sentences is `wide`: it takes the whole width where rows are stacked.
- **GitHub and GitLab** ([codeHosts.tsx](../../../src/Cove.Web/src/components/codeHosts.tsx)) have a section of their own on Connections, below the applications: they bring in nothing by themselves, so they have no delivery state. Each row says the address and whether a token is set. "No token" is a fact and not a fault, so it has no color. The kind fills in the address and the name, and what a person typed stays. "Save and test" does both, because whether it works is the next question. The token is sent with `useSecretRequest`, and afterwards the page says only that one is set, with its last four characters for an administrator. An integration operator can look and test.
- **Review a repository and Pipeline keys** ([FromRepository.tsx](../../../src/Cove.Web/src/pages/code/FromRepository.tsx), [UploadKeys.tsx](../../../src/Cove.Web/src/pages/code/UploadKeys.tsx)) are plain buttons beside the upload on Code, each only for a role that may use it. A repository may be typed as the host names it or pasted as its address. Its result is the notice an upload shows, which ends in the bright button "Open the review". A refusal by the host is amber and says what to check, and who can add a token where there is none. A new key takes the place of its form, with "Copy the key" as the bright button, and is gone when the panel closes. The lines for a pipeline never hold the key: they name the secret `$COVE_KEY`, and are complete for that key. They stand under a new key, and folded under each key in the list. Revoked keys are folded under their count. The choice of a system is the same field on every form of Code ([SystemField.tsx](../../../src/Cove.Web/src/pages/code/SystemField.tsx)). It asks for names only, so a role that may not open the systems has it too.
- **No table starts with a column out of view.** `DataTable` in [data.tsx](../../../src/Cove.Web/src/components/data.tsx) measures itself. Sentences and headings wrap first. Where the columns still do not fit side by side, each row becomes a block: its name on top, every other value under its column's heading. Give `lead` to the column that names the row if that is not the first one, and `tight` only to dates and short codes. To a screen reader and on paper it stays a table. The one table that may scroll is "What each role can do" on People, a grid of marks with a column for each role.
- **A form that few visits need** is a plain button that opens it in the side panel: `FormPanel`. If the record is already open in the side panel, the form takes the place of its button: `FormInPlace`.

**Under a finger**, or in a window up to 710 px wide, every link and control that stands by itself is at least 44 px tall to press. In [index.css](../../../src/Cove.Web/src/index.css) this covers a link with the class `min-h-[24px]`, a link alone in a table cell or in a notice, and all buttons, fields and tabs. A link inside a sentence keeps its line. On Systems the squares are 44 px tall to press up to 60 systems. Above that they stay small, because every system is also a full row in the list beneath.

**Text at 200 percent** on a phone never makes a page scroll sideways. When there is too little room, the words of the dial stand below it and the names of the lines below the server chart.

**The menu's list of pages** slides under a dark edge at its foot while more pages lie below. The names themselves never fade, so each one stays readable.

**Fold-outs.** Text that every reader needs is shown and never folded. What still folds is one of these:

- A record that opens in place: a system on Systems.
- An explanation. A new one is the only one on its page and comes last, as "What does this mean?" on Home, "Where these figures come from" on All figures and "How these figures are counted" on Compare sites. Short notes still stand under their figures: "How coverage is counted" and "How server addresses are counted" in Inventory, "Where these connections come from" on a service, and "What is left out" on Traffic.
- The rest of a long list, or reference detail: the less busy destinations on Traffic, "Technical details" of a connection, and "Not covered yet" on Connections.
- "More" in the menu. It opens by itself on one of its pages.

## The rules for figures

Keep scope and collection time near each figure. Label unknowns and expose their source. A capability scan cannot establish what a client used. The Payroll example keeps four measures apart, and so must every page.

| Measure | Synthetic December 1 baseline |
|---|---|
| Systems with complete evidence | 5 of 9 eligible systems. One approved exclusion. |
| Endpoint capability | 2 of 4 eligible endpoints offered hybrid. One untested. |
| Observed selection | 6 of 10 connections selected hybrid. Three classical and one unknown. |
| Confirmed completion | 5 of 7 confirmed connections used hybrid. Three connections lack confirmation. |

Keep server authentication and the unobserved backend separate. Three matching classical selections support one scoped finding. A service owner should be able to reach a record from a metric in two selections.

## Check a change

Use [`$cove-design`](../../../.agents/skills/cove-design/SKILL.md) before planning a view and again at review.

Review the real interface in both themes at 1440, 1280 and 390 px, plus narrow and zoomed edge cases. The console has to work from 320 to 3840 px wide; [layout.mjs](../../../tests/e2e/layout.mjs) measures ten window sizes in that range. Inspect empty, stale, partial, denied and failed states. Show what was tested and what remains unverified. Follow [AGENTS.md](../../../AGENTS.md) for repository checks.

## The earlier proposal

The files below show the proposal from before 2026-12-24, with fictional Payroll data. They were not regenerated: the templates, the preview, the PDF guide, the tokens and `System/cove.css`. Use them for the identity, the report layout and the thinking behind the figures. Do not take colors, type, corners, page names or layout for the console from them. The [older screenshots](../screenshots) in the repository show earlier stages of the console as well.

[Visual guide (PDF)](COVE-Style-Guide.pdf) · [Preview (HTML)](Templates/COVE-Preview.html)

![Proposed COVE overview in navy with labeled key exchange counts, coverage and a prioritized work list. All values are synthetic.](Templates/COVE-Overview-Dark.png)

### Review the prototype

1. Open [COVE-Preview.html](Templates/COVE-Preview.html) in a browser from your local checkout. The interactive example embeds its fonts, artwork and sample data. Its **Style guide** link opens the neighboring PDF. No server or account is needed.
2. Choose **Classical** on December 1. The filtered list contains three connections. Open **PAY-A07** to see the selected group, process, source, timestamps and completion state. Close with Escape. The list should retain its filter.
3. Return to **Overview**. Compare December 2 with December 3 to see the change and the regression. Check **Sources**, search the action list and export a filtered CSV.
4. Try **Dark**, **Light** and **Solid panels**. At phone widths, open **Menu** first. Use a keyboard and check that focus is visible on every action.

| Review task | Example to inspect |
|---|---|
| Compare density and hierarchy | [Desktop, dark](Templates/COVE-Overview-Dark.svg) · [Desktop, light](Templates/COVE-Overview-Light.svg) |
| Keep the decision and evidence legible on small screens | [Phone](Templates/COVE-Mobile.svg) · [Evidence drawer](Templates/COVE-Evidence.svg) |
| Prepare a report for a service owner | [Editable US Letter template](Templates/COVE-Report.svg) · [Print proof](Templates/COVE-Report.pdf) |
| Apply the identity | [Full-name splash](Templates/COVE-Splash.svg) · [Cover](Templates/COVE-Cover.svg) · [Depth contours](Brand/Artwork/Depths.svg) |

### Its tokens and fonts

- [Color, type and spacing tokens](System/cove.tokens.json) map to [CSS properties](System/cove.css). The console imports a copy of that file and then replaces its colors, typeface and corners in [index.css](../../../src/Cove.Web/src/index.css). It keeps the 160 ms transitions and the 3 px focus outline.
- The proposal loads [DM Sans and DM Mono](System/fonts.css). The console does not. The SVG logos use outlined lettering and need no font.
- The [preview styles](System/dashboard.css) include global resets for the isolated example. The HTML is a portable snapshot. Keep its embedded copies in sync if updating the template. Preserve [font and icon notices](Licenses/).
