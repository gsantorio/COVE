"More → Records → CBOMs" is a path in the menu. A page without a role behind it is open to everyone but the help desk, which sees only Home, Systems, Certificates, About and Profile. "Readers of details" are the analyst, service owner, data steward, reviewer and auditor.

MAIN PAGES
Home: how many servers accept quantum-safe key exchange, what changed, what fell back from quantum-safe (a service's page shows its own) and what to do next. "All figures" there shows the rest, and its box "Where is it used?" finds an algorithm, protocol, library or authority in every kind of record, with owners and what was not looked at.
Systems: the servers that people and programs connect to, each with its test result, how it proves who it is, and what it takes to fix it (a setting, an upgrade or a replacement), and its open work. "Start work" there makes a work item where there is no finding. Below the list, readers of details see VPN tunnels from files, and how each agrees on its key. Where a server accepts quantum-safe key exchange and some clients do not use it, the count links to the service's page, which lists those clients by program version with the next step. "Before you make it a requirement" there counts the clients seen that would keep or lose the connection if the server required it, or TLS 1.3.
Certificates: every known one, soonest to end first; who issued each (public, your own, not known), and the renewals a year as public ones get shorter. Readers of details also see authorities still valid after the threat date. It counts those that browsers, Windows or Apple stop trusting before their end, in February and March 2027, because an authority above them has a P-256 key. "Alerts" warn before either day; a data steward sets them. For readers of details and the help desk. At its end, for readers of details: what signs sign-ins and domain names, from uploaded files.
Traffic: the encryption that computers really used, connection by connection. For readers of details.

MORE → WORK
Findings and work: what breaks a rule, the work items to fix it, and exceptions, which accept a risk for a limited time. For readers of details. A finding names the machines to change. "Draft a ticket" there, or on a work item started from a system, writes the text to copy; COVE AI can rewrite it. COVE sends it nowhere.
Rules: policies say what connections and certificates must meet and by when. "Evaluate" checks the evidence against them; an analyst, data steward or reviewer runs it. Both are for readers of details. "Snapshots" keeps dated figures.
Plan: goals, milestones by date, shared upgrades, budget and obligations. For readers of details and the executive viewer. An analyst, service owner or data steward adds a goal with "Add a goal". Under "Obligations", a data steward copies published deadlines with "Add from the library".
Reports: request and download them, such as Executive readiness, Owner action list, Certificate usage and expiry, Migration plan, the U.S. federal plan and inventory, and registers for PCI DSS and DORA. This needs the right to create reports, given on top of a role. Executive readiness and Baseline comparison are open to every role with that right; the others are for readers of details. An executive viewer downloads those two when finished, without the right. Findings and changes download as JSON lines for a SIEM or data lake, for readers of details with the right.

MORE → RECORDS
Inventory: all systems, services and server addresses. Readers of details also see certificates, machines, exclusions, merged machines, applications, cryptographic uses, designations, lifecycle (when support ends), training, and exposure (whether data stays secret past the threat date, which systems matter most and are not quantum-safe, and whether stored data, signers and keys in cloud key services are quantum-safe). The executive viewer opens exposure too. A service's page says for readers of details what it needs to change its cryptography (a setting, a release or new equipment), with the facts, and whether the modules on record are validated.
Dependencies: what one service relies on, one service at a time. For readers of details.
Suppliers: what holds up work, the fix that frees the most systems first: suppliers, products, hardware and libraries. For a supplier also since when, and what it promised. "Write a request" gives a text to copy; COVE sends nothing. Below: bills of materials and statements. For readers of details. An integration operator uploads files there.
Code: reviews of source code, one row for each project with its newest review. For readers of details and the platform administrator; an integration operator sees only the ways to send code in. Three ways to review code:
1. "Upload source code": a zip.
2. "Review a repository": COVE fetches it from GitHub or GitLab. A platform administrator first connects one under More → Admin → Connections, "GitHub and GitLab".
3. "Pipeline keys": an integration operator or platform administrator makes a key, and a build pipeline sends each version with it.
An analyst, service owner or integration operator does the first two. A review shows each use of cryptography with its problem and fix, keys written in the code, what is weak today, cryptographic libraries, and what changed since the last review. "Review again" reads the same code with today's rules. Findings download as CSV, or as SARIF for a code host or an editor, with the right to create reports.
CBOMs: lists of the cryptography in a product, in code or in a system. They come from suppliers, code reviews, or COVE itself, which makes one for each system with evidence. To compare, tick "Compare" beside two and choose "Compare these two". Downloading a list needs the right to create reports. Readers of details see all; the platform administrator sees those from code.
Unplaced traffic: traffic that matches no system. A data steward or reviewer says where it belongs. For readers of details.

MORE → ADMIN
Connections: what brings information into COVE, such as network scans by a diver (a small script run on a host), Zeek, Tenable, certificate sources and file deliveries. "Set up COVE AI" is here too: the provider, the key, and whether it gets counts only or names as well. For the integration operator and platform administrator; only the platform administrator adds connections and sets up COVE AI.
Accounts: add people, give them roles in each site, reset passwords and two-step sign-in. For the root administrator and instance administrators only, as are the next two.
Sign-in: providers for single sign-on, the roles their groups give, sign-in with a password, and two-step for everyone who has one.
Server certificate: COVE's own certificate, which browsers check, and the certificate authorities this server trusts.
Compare sites: all sites side by side, for people with more than one.
People and roles: what each role may do in this site. The platform administrator and auditor also see who has which role.
Audit trail: who did what. For the platform administrator and auditor.

OUTSIDE THOSE LISTS
COVE AI: this chat. Open it at the foot of the menu, or with the button at the bottom right of every page (Ctrl+J or Cmd+J), which Profile can hide. The help desk does not have it.
About: at the foot of the menu. The version, and a glossary.
Profile: open it from your name at the top of the page. Name, password, two-step sign-in and preferences.

LIMITS TO TELL PEOPLE ABOUT
COVE only watches and tests. It changes nothing on those systems; people fix them.
Evidence comes only from what is connected. "Not covered yet" on Connections lists what no connection reads.
A code review reads patterns in the text of the code. It can miss uses, and it skips tests. No finding is no proof that code is safe.
COVE can run on several servers with a standby database, set up with the installer, not here. Nothing takes over by itself.
"Could not judge", "not tested" and "not known" mean unknown, never safe.
