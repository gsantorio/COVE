import type { IconName } from './icons';

/**
 * One thing a person types when connecting an application. `ids` is a list of whole numbers, an `address` holds no
 * sign-in, and a `reference` is the name a credential was stored under.
 */
export type Field = {
  key: string;
  label: string;
  hint?: string;
  note?: string;
  kind?: 'text' | 'ids' | 'address' | 'reference';
};

/** One thing to do, with its command for each system it runs on. */
export type Step = string | { text: string; linux?: string; windows?: string };

/**
 * A helper file offered from the page. `file` is where the console build serves it. The API's file server knows no
 * type for a script, so scripts are served as text and `as` gives back their real name.
 */
export type Download = { file: string; as: string; text: string };

/**
 * How to connect, for the person doing it: who that is, what to have ready, what to do in order, and what COVE reads.
 * `proven` says how far this way has been tried: against real systems in a lab, or with sample files only.
 */
export type Guide = {
  who: string;
  needs: string[];
  steps: Step[];
  reads: string;
  proven: 'lab' | 'samples';
  /** Said in place of the usual sentence, where "a lab" or "samples only" would claim too much or too little. */
  provenNote?: string;
  downloads?: Download[];
  /** What its fold is called, where the reader must find what it may and may not do. */
  limits?: string;
};

/**
 * A way an application's information reaches COVE:
 * a diver COVE hands out, an address COVE collects from, or files the application's export sends in.
 * `offered: false` keeps the words for connections that exist and leaves the way out of what can be connected.
 */
export type Way = { id: string; title: string; text: string; guide: Guide; offered?: false } & (
  | { type: 'diver'; diver: string }
  | { type: 'pull'; adapterKind: string; everyMinutes: number; fields: Field[]; fixed?: Record<string, unknown> }
  | { type: 'files'; adapterKind: string }
);

export const GROUPS = {
  network: 'Networks and traffic',
  certificates: 'Certificates and keys',
  inventory: 'Inventory and ownership',
  software: 'Software and suppliers',
} as const;
export type Group = keyof typeof GROUPS;

export type Application = { id: string; name: string; brings: string; icon: IconName; group: Group; ways: Way[] };

const STORED =
  'Write the name only, never the password or key. The person who runs the COVE server stores the credential in a file of that name and tells you the name.';
const STORING =
  'The stored credential. The person who runs the COVE server stores it first: as a file named after it in .local/connection-keys with Docker Compose, or as a key of that name in the Secret connectors.existingSecret with Helm.';

const UPLOAD =
  'Open the connection on this page and choose the file. You see what it would add before anything is saved.';
const AGAIN = 'Upload a new export whenever it changes. Nothing fetches it automatically yet.';
const ACM_KEYS = 'RSA_1024,RSA_2048,RSA_3072,RSA_4096,EC_prime256v1,EC_secp384r1,EC_secp521r1';
const STAND_IN: Guide = {
  who: 'Anyone who wants to see how a diver is deployed.',
  needs: ['Any Linux host that can reach COVE.'],
  steps: ['Name the diver and the host.', 'Create the install command here and run it on that host.'],
  reads: 'Nothing on the host. It sends a recorded sample, so the result says nothing about your network.',
  proven: 'samples',
};
const certificateFiles = (id: string, who: string, where: Step[], needs: string[]): Way => ({
  id,
  type: 'files',
  adapterKind: 'x509.certificate-bundle',
  title: 'Send its certificates',
  text: 'Export the public certificates and upload them to see the key, signature and expiry of each one.',
  guide: {
    who,
    needs: [...needs, 'One file at a time, up to 16 MiB. One PEM file can hold many certificates.'],
    steps: [...where, 'Connect here and give the connection a name.', UPLOAD, AGAIN],
    reads:
      'Public certificate details only: names, issuer, dates, key and signature algorithm. A file that holds a private key is refused whole, and nothing from it is kept.',
    proven: 'samples',
  },
});

const keyList = (who: string, where: Step[], needs: string[]): Way => ({
  id: 'keys',
  type: 'files',
  adapterKind: 'cloud.key-list',
  title: 'Send its list of keys',
  text: 'Export what the service says about each key and upload it to see which keys are not quantum-safe.',
  guide: {
    who,
    needs: [...needs, 'One file at a time, up to 16 MiB.'],
    steps: [...where, 'Connect here and give the connection a name.', UPLOAD, AGAIN],
    reads:
      'Name or ID, type, size or curve, purpose, state, creation date, rotation and whether an HSM holds it. Never the key: a file that holds a private or secret key is refused whole.',
    proven: 'samples',
  },
});

/** The owner templates COVE reads (contracts/templates/facts), in the words of the person filling one in. */
export const TEMPLATES: [kind: string, text: string][] = [
  ['designation', 'How important a system is'],
  ['dataLifetime', 'How long data must stay secret'],
  ['vpnTunnel', 'VPN tunnels of any vendor, and how each agrees on its key'],
  ['storageProtection', 'How stored data and backups are encrypted, and where the keys are'],
  ['signingTrust', 'What signs sign-ins, software, firmware and updates'],
  ['supplierResponse', 'What a supplier answered'],
  ['productLifecycle', 'When a product’s support ends'],
  ['changePath', 'What it takes to change a product'],
  ['moduleValidation', 'Validated cryptographic modules'],
  ['softwareInstall', 'Software installed on a machine'],
  ['buildDependency', 'Libraries a product is built with'],
  ['segmentResponsibility', 'Who is responsible for each part of a service'],
  ['pilotResult', 'Results of a pilot'],
  ['roleAssignment', 'Who holds which role'],
  ['trainingRequirement', 'Training a role needs'],
  ['trainingAttendance', 'Training a person completed'],
];

const SCRIPT_CODE =
  'Fill in the file. You can leave out sourceId: it takes the code of the connection you send the file to.';

/** The applications COVE can take evidence from, in the words of the person connecting them. */
export const APPLICATIONS: Application[] = [
  {
    id: 'network-scan',
    name: 'Network scan',
    brings: 'Finds the servers on your network and tests whether each is quantum-safe',
    icon: 'Globe',
    group: 'network',
    ways: [
      {
        id: 'diver',
        type: 'diver',
        diver: 'tls-scan',
        title: 'Deploy a scan diver',
        text: 'Name a network range. The diver finds TLS and SSH services in it, including mail, directory and database servers, and tests which key exchange each one accepts.',
        guide: {
          limits: 'What this scan does and does not do, and who agrees to it',
          who: 'The person who runs the Linux host, after the network team agrees to the scan.',
          needs: [
            'A Linux host inside the network you want checked, with curl, openssl, nc and the usual shell tools. The installer names any missing tool and stops.',
            'The range to scan, such as 192.168.50.0/24: private IPv4 addresses only, at most 1,024 of them (a /22). Use one diver for each larger part of the network. Outside its range the diver tests only the public names you list for it.',
            'For public sites: their host names, such as www.example.com. Your organization must own each one or have written permission to test it, and you state that for every name.',
            'For quantum-safe tests: OpenSSL 3.5 or newer on the host. An older version still finds TLS servers but reports them as not tested.',
          ],
          steps: [
            'Name the diver, the host it will run on and the range.',
            'Create the install command here and run it on that host. It needs no root access.',
            'The first scan starts at once and repeats every 6 hours.',
            'To leave fragile devices alone, put COVE_SCAN_EXCLUDE="address address" before sh in the command. Every later scan keeps the choice.',
            'To test a public site, open the diver here after it connects and list the host name under Public names. The next scan tests it, on port 443 only.',
          ],
          reads:
            'Which addresses answer TLS or SSH, the key exchange each accepts and which one the server prefers, the public certificates it sends, and the operating system an SSH server names. The diver asks mail, directory and database servers to switch to TLS first, as their own clients do. A server with TLS gets up to about 20 short connections per port. The diver never logs in, tries a password or sends data.',
          proven: 'lab',
        },
      },
    ],
  },
  {
    id: 'tls-test-tools',
    name: 'testssl.sh and sslyze',
    brings: 'Servers you tested yourself with one of these tools',
    icon: 'Globe',
    group: 'network',
    ways: [
      {
        id: 'files',
        type: 'files',
        adapterKind: 'tls.test-tools',
        title: 'Send the result file',
        text: 'For servers that a diver cannot reach, or that you test with one of these tools already. You run the tool and upload its JSON file.',
        guide: {
          who: 'Whoever may test the servers.',
          needs: [
            'testssl.sh 3.2.3 or newer, or sslyze 7 or newer. sslyze 6 does not test for quantum-safe groups, so its servers show as not tested.',
            'Permission to test each server.',
          ],
          steps: [
            {
              text: 'Test with testssl.sh. List more servers in a file, one on each line, and give it with --file in place of the name.',
              linux: 'testssl.sh --protocols --fs --server-defaults --jsonfile-pretty results.json www.example.test:443',
            },
            {
              text: 'Or test with sslyze.',
              linux: 'sslyze --json_out=results.json www.example.test:443',
              windows: 'sslyze.exe --json_out=results.json www.example.test:443',
            },
            'Do not give either tool a password. A file that holds one is refused.',
            'Connect here and give the connection a name.',
            UPLOAD,
            'Test and upload again after a change. The newer result counts.',
          ],
          reads:
            'The versions of TLS, the key exchange groups the server took or refused, and its public certificates. Other checks in the file are counted and not read.',
          proven: 'samples',
        },
      },
    ],
  },
  {
    id: 'cipherazzi',
    name: 'Cipherazzi',
    brings: 'The encryption your computers’ traffic really used',
    icon: 'Activity',
    group: 'network',
    ways: [
      {
        id: 'windows',
        type: 'diver',
        diver: 'cipherazzi-windows',
        title: 'Forward from a Windows computer',
        text: 'For a computer that already runs Cipherazzi. Run one command in PowerShell, and its connections arrive every 15 minutes.',
        guide: {
          who: 'An administrator of that Windows computer.',
          needs: [
            'Cipherazzi installed on the computer, with its publisher writing to the Windows event log.',
            'An administrator PowerShell window on that computer.',
          ],
          steps: [
            'Name the diver and the computer.',
            'Create the install command here and run it in the administrator PowerShell window.',
            'Within 15 minutes, the computer appears under Systems and its connections under Traffic.',
          ],
          reads:
            'The connection summaries Cipherazzi wrote to the event log: addresses, protocol, key exchange and program name. Never the content of any connection.',
          proven: 'lab',
        },
      },
      {
        id: 'diver',
        type: 'diver',
        diver: 'cipherazzi',
        title: 'Deploy a diver (stand-in for the demo)',
        text: 'Shows how deploying a diver works. It sends a recorded sample and observes nothing on the host.',
        guide: STAND_IN,
      },
      {
        id: 'database',
        type: 'pull',
        adapterKind: 'cipherazzi.relay-sqlserver',
        everyMinutes: 60,
        title: 'Read its central database',
        text: 'Give the address of the Cipherazzi relay database. New rows arrive every hour.',
        fixed: { encrypt: 'mandatory' },
        fields: [
          { key: 'server', label: 'Database server address', hint: 'relay-sql.example.test,1433', kind: 'address' },
          { key: 'database', label: 'Database name', hint: 'CipherazziRelay' },
          { key: 'userName', label: 'Read-only account', hint: 'cove_reader' },
          {
            key: 'passwordSecret',
            label: 'Stored password, by name',
            hint: 'relay-reader-password',
            note: STORED,
            kind: 'reference',
          },
        ],
        guide: {
          who: 'A database administrator for the account, and a platform administrator for this form.',
          needs: [
            'A Cipherazzi Relay that stores to SQL Server, reachable from COVE with encryption on.',
            'A database account that can only read. The connector guide cipherazzi-relay lists the exact permissions.',
            STORING,
          ],
          steps: [
            'Fill in the server, the database, the account and the name the password is stored under.',
            'Choose Connect and test. The result shows at once whether signing in and reading worked.',
            'New rows then arrive every hour.',
          ],
          reads:
            'Connection summaries from every computer that reports to the Relay. The connection only reads; it changes nothing there.',
          proven: 'samples',
        },
      },
      {
        id: 'files',
        type: 'files',
        adapterKind: 'cipherazzi.publisher-jsonl',
        title: 'Send its events as a file',
        text: 'Save the events Cipherazzi published and upload them.',
        guide: {
          who: 'An administrator of the Windows computer that runs Cipherazzi, or the person who runs your log server.',
          needs: [
            'Cipherazzi Publisher sending to the Windows event log or to a log server (syslog). It writes no file itself, so you save one from there.',
          ],
          steps: [
            {
              text: 'From the Windows event log: save the events as one file, one event per line.',
              windows:
                "Get-WinEvent -FilterHashtable @{LogName='Application'; ProviderName='Cipherazzi'} -Oldest | ForEach-Object { [string]$_.Properties[0].Value } | Where-Object { $_.StartsWith('{\"schema\":\"cipherazzi.event/1\"') } | Set-Content -Encoding UTF8 cipherazzi.jsonl",
            },
            'From a log server: save only the message body of the entries with the application name Cipherazzi. Each body is one JSON object; put one on each line.',
            'Connect here and give the connection a name.',
            UPLOAD,
            AGAIN,
          ],
          reads: 'The same connection summaries as the other Cipherazzi ways, from one file at a time.',
          proven: 'samples',
        },
      },
    ],
  },
  {
    id: 'zeek',
    name: 'Zeek or Corelight',
    brings: 'The encryption every connection used, from your own network sensor',
    icon: 'Network',
    group: 'network',
    ways: [
      {
        id: 'forwarder',
        type: 'diver',
        diver: 'zeek-forward',
        title: 'Forward from the sensor',
        text: 'Run one command on the sensor, and its TLS logs arrive every hour. Nobody uploads anything.',
        guide: {
          who: 'The person who runs the network sensor.',
          needs: [
            'A shell on the sensor, as a user who can read Zeek’s logs.',
            'The sensor must reach COVE over HTTPS. The diver only makes outgoing calls.',
            'curl, gzip and the usual shell tools. The installer names any missing tool and stops.',
          ],
          steps: [
            'Name the diver and the sensor it will run on.',
            'Create the install command here and run it on the sensor. It finds the logs in /opt/zeek/logs, /usr/local/zeek/logs, /nsm/zeek/logs or /var/log/zeek. If yours are elsewhere, put COVE_ZEEK_LOGS=/your/folder before sh in the command.',
            'The first run sends the last day. After that, every hour, it sends each finished log file once, so the data here is up to 2 hours behind the sensor.',
          ],
          reads:
            'The ssl and x509 logs only, as Zeek wrote them: addresses, server names, protocol version, cipher suite, key exchange group and public certificate details. No traffic content. It changes and deletes nothing on the sensor.',
          proven: 'samples',
          provenNote:
            'Tried on a real Zeek 9 sensor that watched test connections only. Not tried on a production sensor, on Corelight or on Security Onion.',
        },
      },
      {
        id: 'files',
        type: 'files',
        adapterKind: 'zeek.ssl-log',
        title: 'Send its ssl.log',
        text: 'Upload the sensor’s TLS log to see the key exchange each connection used.',
        guide: {
          who: 'The person who runs the network sensor.',
          needs: [
            'A Zeek sensor (Corelight and Security Onion run Zeek) that writes ssl.log, as tab-separated text or JSON.',
            'Zeek 3.2 or newer, so the log names the key exchange each connection chose.',
          ],
          steps: [
            'On the sensor, find the TLS log. The log of the current hour is usually /opt/zeek/logs/current/ssl.log. Finished hours are in a folder for each day, as ssl.*.log.gz. On Security Onion the folder is /nsm/zeek/logs.',
            {
              text: 'Uncompress a finished period into one file, because .gz files are refused. Keep the lines that start with #.',
              linux: 'zcat /opt/zeek/logs/2026-12-01/ssl.*.log.gz > ssl.log',
            },
            'Connect here and give the connection a name.',
            UPLOAD,
            'A file holds up to 100,000 connections; split a bigger one by time. Upload x509.log from the same period too, to add certificate details.',
            'Upload again for newer data. Connections already sent are skipped. Nothing fetches it automatically yet.',
          ],
          reads:
            'Addresses, ports, TLS version, cipher, key exchange group and server name for each connection. Zeek logs no content. The sensor cannot tell whether a handshake finished, so these connections count as seen, not as confirmed.',
          proven: 'samples',
          provenNote:
            'Tried with the logs a real Zeek 9 sensor wrote of test connections. Not tried with logs of a production sensor, of Corelight or of Security Onion.',
        },
      },
    ],
  },
  {
    id: 'openssh-log',
    name: 'OpenSSH server log',
    brings: 'Which SSH clients connect without quantum-safe key exchange',
    icon: 'KeyRound',
    group: 'network',
    ways: [
      {
        id: 'files',
        type: 'files',
        adapterKind: 'openssh.sshd-journal',
        title: 'Send its warnings',
        text: 'OpenSSH 10.6 and later logs each client that does not use quantum-safe key exchange. Upload those lines.',
        guide: {
          who: 'The person who runs the SSH server.',
          needs: [
            'An SSH server with OpenSSH 10.6 or later, on a system that keeps its log in the systemd journal.',
            'WarnWeakCrypto left on, as it is by default.',
          ],
          steps: [
            {
              text: 'On the server, write the warnings of a period to a file.',
              linux:
                "sudo journalctl -t sshd -t sshd-session -t sshd-auth -g 'not using a post-quantum' --since 2026-12-01 --until 2026-12-08 -o json --output-fields=MESSAGE,_HOSTNAME,SYSLOG_IDENTIFIER > sshd.jsonl",
            },
            'Connect here and give the connection a name.',
            UPLOAD,
            'Upload again for newer data. Lines already sent are skipped.',
          ],
          reads:
            'Time, server name, client address and port, and the key exchange. User names in the lines are not read. The log names no client that did use quantum-safe key exchange, so these lines count toward no share.',
          proven: 'samples',
        },
      },
    ],
  },
  {
    id: 'aws-cloudtrail',
    name: 'AWS CloudTrail',
    brings: 'Which of your programs call AWS without quantum-safe key exchange',
    icon: 'Cloud',
    group: 'network',
    ways: [
      {
        id: 'files',
        type: 'files',
        adapterKind: 'aws.cloudtrail',
        title: 'Send its log files',
        text: 'Export the logs of your trail and upload them. AWS writes there how each call to it agreed its key.',
        guide: {
          who: 'The person who runs your AWS accounts.',
          needs: [
            'A trail that delivers log files to an S3 bucket, and read access to that bucket.',
            'The AWS command line and jq.',
            'AWS names the key exchange for some of its services only, among them AWS KMS, Amazon S3 and AWS Payment Cryptography (read December 2026). For the others the result is unknown, unless the connection was too old to be quantum-safe.',
          ],
          steps: [
            {
              text: 'Copy the log files of one day. Use your own bucket, account number and region.',
              linux: 'aws s3 cp --recursive s3://BUCKET/AWSLogs/ACCOUNT/CloudTrail/REGION/2026/12/01/ ./cloudtrail/',
            },
            {
              text: 'Join them into one file, with only the fields that are read. Who made each call stays with you.',
              linux:
                "zcat cloudtrail/*.json.gz | jq -c '.Records[] | select(.tlsDetails) | {eventTime, eventSource, sourceIPAddress, userAgent, tlsDetails}' | jq -cs '{Records: .}' > cloudtrail.json",
            },
            'Connect here and give the connection a name.',
            UPLOAD,
            'A file holds up to 100,000 calls; split a bigger one by time. Upload again for newer data. Calls already sent are skipped.',
          ],
          reads:
            'Time, AWS service, client address, the first program and version the client names, TLS version, cipher and key exchange. Access keys, users, roles, account numbers, requests and answers are not read, even when the file holds them.',
          proven: 'samples',
        },
      },
    ],
  },
  {
    id: 'strongswan',
    name: 'strongSwan VPN gateway',
    brings: 'The key exchange of every IPsec tunnel in use, and how each is configured',
    icon: 'Network',
    group: 'network',
    ways: [
      {
        id: 'files',
        type: 'files',
        adapterKind: 'strongswan.swanctl',
        title: 'Send its tunnel lists',
        text: 'Run one command on the gateway and upload what it writes.',
        guide: {
          who: 'The person who runs the VPN gateway.',
          needs: [
            'A Linux gateway with strongSwan 5.7 or newer that is managed with swanctl.',
            'The right to run swanctl there, usually through sudo.',
            'The gateway in the inventory under its own host name. Without that, its tunnels are listed but tied to no system.',
          ],
          steps: [
            {
              text: 'On the gateway, write both lists into one file. The first line names the gateway and the time. Do not add --raw or --pretty.',
              linux:
                '{ echo "# cove.swanctl/1 gateway=$(hostname) taken=$(date -u +%Y-%m-%dT%H:%M:%SZ)"; sudo swanctl --list-sas; sudo swanctl --list-conns; } > vpn.txt',
            },
            'Connect here and give the connection a name.',
            UPLOAD,
            'Upload a new file at any time. The newest list of a gateway counts. A tunnel that is down when the list is made is not in it.',
          ],
          reads:
            'Tunnel names, gateway addresses, IKE version, key exchange, cipher, and whether a preshared key or a post-quantum preshared key is used. No key, no certificate, no user name and no address of a person’s device. A file that holds a key or a secret is refused whole. The settings list does not name the key exchange, so it shows as not known there.',
          proven: 'samples',
        },
      },
    ],
  },
  {
    id: 'tenable',
    name: 'Tenable',
    brings: 'Quantum-safe results from the vulnerability scans you already run',
    icon: 'ScanLine',
    group: 'network',
    ways: [
      {
        id: 'security-center',
        type: 'pull',
        adapterKind: 'tenable.security-center',
        everyMinutes: 360,
        title: 'Connect to Security Center',
        text: 'Give the address of Tenable Security Center. Scan results arrive every 6 hours.',
        fields: [
          { key: 'baseUrl', label: 'Security Center address', hint: 'https://sc.example.test', kind: 'address' },
          { key: 'repositoryIds', label: 'Repository numbers', hint: '1, 4', kind: 'ids' },
          {
            key: 'accessKeyRef',
            label: 'Stored access key, by name',
            hint: 'tenable-access',
            note: STORED,
            kind: 'reference',
          },
          { key: 'secretKeyRef', label: 'Stored secret key, by name', hint: 'tenable-secret', kind: 'reference' },
        ],
        guide: {
          who: 'A Tenable administrator for the keys, and a platform administrator for this form.',
          needs: [
            'Scans that run Tenable’s post-quantum plugins (277650, 277652 and 277653).',
            'An API key pair for a Security Center account that can read the repositories.',
            STORING,
            'The numbers of the repositories to read. Security Center lists them at /rest/repository, in the field id.',
          ],
          steps: [
            'Fill in the address, the repository numbers and the names the two keys are stored under.',
            'Choose Connect and test.',
            'New results then arrive every 6 hours.',
          ],
          reads:
            'Results of those plugins and a few TLS ones: host, port and what was offered. The connection never starts, changes or deletes a scan.',
          proven: 'samples',
        },
      },
      {
        id: 'diver',
        type: 'diver',
        diver: 'nessus',
        title: 'Deploy a diver (stand-in for the demo)',
        text: 'Shows how deploying a diver works. It sends a recorded sample and observes nothing on the host.',
        guide: STAND_IN,
      },
      {
        id: 'files',
        type: 'files',
        adapterKind: 'tenable.nessus-xml',
        title: 'Receive Nessus scan files',
        text: 'Upload scan exports (.nessus).',
        guide: {
          who: 'The person who runs your Nessus scans.',
          needs: ['A finished Nessus scan that ran the post-quantum plugins (277650, 277652 and 277653).'],
          steps: [
            'In Nessus, open the scan and choose Export, then Nessus. This saves a .nessus file.',
            'Connect here and give the connection a name.',
            UPLOAD,
            'Upload the next export after each scan.',
          ],
          reads:
            'Host, port and the result of those plugins. The scan policy inside the file can hold credentials; that part is never read.',
          proven: 'samples',
        },
      },
      {
        id: 'attachment',
        type: 'files',
        adapterKind: 'tenable.cipher-inventory-attachment',
        title: 'Cipher inventory attachments',
        // Only a synthetic layout is known. Until a real attachment has been read, the page does not offer this way.
        offered: false,
        text: 'Real attachments from Tenable cannot be read yet.',
        guide: {
          who: 'Nobody yet.',
          needs: [],
          steps: [],
          reads: 'Synthetic test files only. No real attachment has been read.',
          proven: 'samples',
        },
      },
    ],
  },
  {
    id: 'adcs',
    name: 'Microsoft AD CS',
    brings: 'Every certificate your own authority has issued',
    icon: 'KeyRound',
    group: 'certificates',
    ways: [
      {
        id: 'files',
        type: 'files',
        adapterKind: 'adcs.export',
        title: 'Receive certificate exports',
        text: 'Upload exports of issued certificates.',
        guide: {
          who: 'An administrator of the certificate authority. This works on Windows only.',
          needs: [
            'Read permission on the certificate authority.',
            'The export script from this page, saved on a Windows computer that can reach the authority. Read it before you run it.',
          ],
          downloads: [{ file: 'adcs-export.txt', as: 'adcs-export.ps1', text: 'Export script for AD CS' }],
          steps: [
            { text: 'Find the name of the authority, written as HOST\\CA name.', windows: 'certutil -dump' },
            {
              text: 'Allow the downloaded script and run it.',
              windows:
                "Unblock-File .\\adcs-export.ps1\n.\\adcs-export.ps1 -Config 'HOST\\CA name' -OutFile .\\ca.json",
            },
            'Connect here and give the connection a name.',
            UPLOAD,
            AGAIN,
          ],
          reads:
            'Details of issued and revoked certificates, but no request bodies, archived keys or private keys. The script has not been run against a real authority yet, so try it in a lab first.',
          proven: 'samples',
        },
      },
    ],
  },
  {
    id: 'sign-in-files',
    name: 'Sign-in and domain files',
    brings: 'What signs sign-ins and domain names',
    icon: 'KeyRound',
    group: 'certificates',
    ways: [
      {
        id: 'files',
        type: 'files',
        adapterKind: 'identity.public-files',
        title: 'Send the public files',
        text: 'Upload SAML metadata, an OpenID configuration, its key set, or the DNSSEC records of a domain.',
        guide: {
          who: 'Whoever runs your sign-in service or your DNS.',
          needs: [
            'SAML: the metadata address of the sign-in provider, or of a service.',
            'OpenID Connect: the address of the provider (its issuer).',
            'DNSSEC: the dig command, or a zone file from your DNS server.',
          ],
          steps: [
            {
              text: 'Save the SAML metadata.',
              linux: 'curl -o metadata.xml "https://login.example.test/metadata"',
              windows: 'curl.exe -o metadata.xml "https://login.example.test/metadata"',
            },
            {
              text: 'Or save the OpenID configuration, then the file at the address it gives as jwks_uri.',
              linux:
                'curl -o openid.json "https://login.example.test/.well-known/openid-configuration"\ncurl -o keys.json "ADDRESS IN jwks_uri"',
              windows:
                'curl.exe -o openid.json "https://login.example.test/.well-known/openid-configuration"\ncurl.exe -o keys.json "ADDRESS IN jwks_uri"',
            },
            {
              text: 'Or save the DNSSEC records of a domain.',
              linux:
                'dig +dnssec +noall +answer example.test DNSKEY > dnssec.txt\ndig +dnssec +noall +answer example.test DS >> dnssec.txt',
            },
            'Connect here and give the connection a name.',
            UPLOAD,
            'Upload the files again when a key changes. The newer file replaces the older one.',
          ],
          reads:
            'Public keys, certificates and the names of algorithms. A file that holds a private or shared key is refused whole. No address inside a file is opened.',
          proven: 'samples',
        },
      },
    ],
  },
  {
    id: 'aws-acm',
    name: 'AWS Certificate Manager',
    brings: 'The certificates on your AWS load balancers and services',
    icon: 'Cloud',
    group: 'certificates',
    ways: [
      certificateFiles(
        'files',
        'A cloud administrator.',
        [
          {
            text: 'Save the issued certificates of one region as one file. Without the list of key types, AWS returns only RSA certificates of up to 2048 bits.',
            linux: `for arn in $(aws acm list-certificates --region REGION --certificate-statuses ISSUED --includes keyTypes=${ACM_KEYS} --query 'CertificateSummaryList[].CertificateArn' --output text); do aws acm get-certificate --region REGION --certificate-arn "$arn" --query Certificate --output text; done > aws-REGION.pem`,
            windows: `(aws acm list-certificates --region REGION --certificate-statuses ISSUED --includes "keyTypes=${ACM_KEYS}" --query "CertificateSummaryList[].CertificateArn" --output text) -split "\\s+" | ForEach-Object { aws acm get-certificate --region REGION --certificate-arn $_ --query Certificate --output text } | Set-Content -Encoding ascii aws-REGION.pem`,
          },
          'Do this again for every region you use, and in every account.',
          'AWS leaves two kinds out of that list. If you use them, list again with --certificate-key-pair-origins ACME, and with --root-hierarchy-types N2_AMAZON_MANAGED N2_SFG2_AMAZON_MANAGED.',
        ],
        [
          'The AWS command line, signed in to an account that may run acm:ListCertificates and acm:GetCertificate.',
          'The list of regions and accounts you use. Certificate Manager keeps each region apart.',
        ],
      ),
    ],
  },
  {
    id: 'azure-key-vault',
    name: 'Azure Key Vault',
    brings: 'The certificates your Azure services use',
    icon: 'Cloud',
    group: 'certificates',
    ways: [
      certificateFiles(
        'files',
        'A cloud administrator.',
        [
          {
            text: 'Save the public part of every certificate in one vault, then join them into one file.',
            linux:
              'for name in $(az keyvault certificate list --vault-name VAULT --query "[].name" -o tsv); do az keyvault certificate download --vault-name VAULT --name "$name" --file "$name.pem" --encoding PEM; done\ncat ./*.pem > VAULT-all.crt',
            windows:
              'az keyvault certificate list --vault-name VAULT --query "[].name" -o tsv | ForEach-Object { az keyvault certificate download --vault-name VAULT --name $_ --file "$_.pem" --encoding PEM }\nGet-Content *.pem | Set-Content -Encoding ascii VAULT-all.crt',
          },
          'Work in a new empty folder, and do this again for every vault.',
        ],
        ['The Azure command line, signed in to an account that may list and get certificates in the vault.'],
      ),
    ],
  },
  {
    id: 'aws-kms',
    name: 'AWS Key Management Service',
    brings: 'The type, state and rotation of your AWS keys',
    icon: 'Cloud',
    group: 'certificates',
    ways: [
      keyList(
        'A cloud administrator.',
        [
          {
            text: 'Save what one region says about its keys as one file.',
            linux:
              '{ aws kms list-keys --region REGION --output json; for id in $(aws kms list-keys --region REGION --query \'Keys[].KeyId\' --output text); do aws kms describe-key --region REGION --key-id "$id" --output json; aws kms get-key-rotation-status --region REGION --key-id "$id" --output json 2>/dev/null; done; aws kms list-aliases --region REGION --output json; } > aws-keys-REGION.json',
            windows:
              '& { aws kms list-keys --region REGION --output json; (aws kms list-keys --region REGION --query "Keys[].KeyId" --output text) -split "\\s+" | ForEach-Object { aws kms describe-key --region REGION --key-id $_ --output json; aws kms get-key-rotation-status --region REGION --key-id $_ --output json 2>$null }; aws kms list-aliases --region REGION --output json } | Set-Content -Encoding utf8 aws-keys-REGION.json',
          },
          'Do this again for every region you use, and in every account.',
          'To tie a key to a system, write its ARN as keyReference in the owner template “How stored data and backups are encrypted, and where the keys are”.',
        ],
        [
          'The AWS command line, signed in to an account that may run kms:ListKeys, kms:DescribeKey, kms:GetKeyRotationStatus and kms:ListAliases.',
        ],
      ),
    ],
  },
  {
    id: 'azure-keys',
    name: 'Azure Key Vault keys',
    brings: 'The type and state of the keys in your vaults',
    icon: 'Cloud',
    group: 'certificates',
    ways: [
      keyList(
        'A cloud administrator.',
        [
          {
            text: 'Save what one vault says about its keys as one file. The list alone does not name their types, so each key is shown too.',
            linux:
              '{ az keyvault key list --vault-name VAULT --output json; for name in $(az keyvault key list --vault-name VAULT --query "[].name" -o tsv); do az keyvault key show --vault-name VAULT --name "$name" --output json; done; } > VAULT-keys.json',
            windows:
              '& { az keyvault key list --vault-name VAULT --output json; az keyvault key list --vault-name VAULT --query "[].name" -o tsv | ForEach-Object { az keyvault key show --vault-name VAULT --name $_ --output json } } | Set-Content -Encoding utf8 VAULT-keys.json',
          },
          'Do this again for every vault.',
          'To tie a key to a system, give it the tag cove-system with the name of the system.',
        ],
        ['The Azure command line, signed in to an account that may list and get keys in the vault.'],
      ),
    ],
  },
  {
    id: 'google-kms',
    name: 'Google Cloud KMS',
    brings: 'The type, state and rotation of your Google Cloud keys',
    icon: 'Cloud',
    group: 'certificates',
    ways: [
      keyList(
        'A cloud administrator.',
        [
          {
            text: 'Save the keys of every key ring in one location as one file.',
            linux:
              "for ring in $(gcloud kms keyrings list --location=LOCATION --format='value(name)'); do gcloud kms keys list --keyring=\"$ring\" --location=LOCATION --format=json; done > google-keys-LOCATION.json",
            windows:
              "gcloud kms keyrings list --location=LOCATION --format='value(name)' | ForEach-Object { gcloud kms keys list --keyring=$_ --location=LOCATION --format=json } | Set-Content -Encoding utf8 google-keys-LOCATION.json",
          },
          'Do this again for every location and project you use.',
          'To tie a key to a system, give it the label cove-system with the name of the system. Google allows only lowercase letters, digits, dashes, underscores and international characters there. For another name, use keyReference in the owner template “How stored data and backups are encrypted, and where the keys are”.',
        ],
        ['The gcloud command line, signed in to an account that may list key rings and keys.'],
      ),
    ],
  },
  {
    id: 'kubernetes',
    name: 'Kubernetes',
    brings: 'The certificates your clusters serve',
    icon: 'Boxes',
    group: 'certificates',
    ways: [
      certificateFiles(
        'files',
        'A cluster administrator.',
        [
          {
            text: 'Save the public half (tls.crt) of every TLS secret in the cluster as one file.',
            linux: `kubectl get secrets --all-namespaces --field-selector type=kubernetes.io/tls -o jsonpath='{range .items[*]}{.data.tls\\.crt}{"\\n"}{end}' | while read -r crt; do echo "$crt" | base64 -d; echo; done > cluster.pem`,
            windows: `(kubectl get secrets --all-namespaces --field-selector type=kubernetes.io/tls -o json | Out-String | ConvertFrom-Json).items | ForEach-Object { [Text.Encoding]::ASCII.GetString([Convert]::FromBase64String($_.data.'tls.crt')) } | Set-Content -Encoding ascii cluster.pem`,
          },
          'Do this again for each cluster. The commands never write tls.key to the file, and any file that holds a private key is refused.',
        ],
        [
          'kubectl, with permission to read secrets. That permission also reaches private keys, so use an account that already has it.',
        ],
      ),
    ],
  },
  {
    id: 'certificate-files',
    name: 'Certificate files',
    brings: 'Certificates from anywhere else, as files',
    icon: 'FileText',
    group: 'certificates',
    ways: [
      certificateFiles(
        'files',
        'The person who runs the server, appliance or certificate authority.',
        [
          'Export the certificates as PEM or DER (.pem, .crt, .cer or .der).',
          {
            text: 'For a server you can reach, this saves the certificates it presents.',
            linux: 'openssl s_client -connect HOST:443 -servername HOST -showcerts </dev/null > HOST.pem',
            windows: "'' | openssl s_client -connect HOST:443 -servername HOST -showcerts > HOST.pem",
          },
          {
            text: 'For the certificates installed on a Windows computer, this saves the public part of each.',
            windows:
              "Get-ChildItem Cert:\\LocalMachine\\My | ForEach-Object { '-----BEGIN CERTIFICATE-----'; [Convert]::ToBase64String($_.RawData, 'InsertLineBreaks'); '-----END CERTIFICATE-----' } | Set-Content -Encoding ascii computer.pem",
          },
        ],
        ['The public certificates only. Never export the private key with them.'],
      ),
      {
        id: 'forwarder',
        type: 'diver',
        diver: 'certificate-forward',
        title: 'Forward a folder of certificates',
        text: 'Run one command on the machine that holds the files, and new and changed certificates arrive once a day.',
        guide: {
          who: 'The person who runs the machine that holds the certificate files.',
          needs: [
            'A Linux machine with the certificates in one folder, as PEM or DER files, and a user who can read that folder.',
            'The machine must reach COVE over HTTPS. The diver only makes outgoing calls.',
            'curl, openssl and the usual shell tools. The installer names any missing tool and stops.',
          ],
          steps: [
            'Name the diver and the machine it will run on.',
            'Create the install command here. Put COVE_CERT_DIR=/your/folder before sh in the command, and run it on that machine.',
            'The first run sends every certificate in the folder and below it. After that it sends the new and changed ones once a day.',
          ],
          reads:
            'Public certificates only: names, issuer, dates, key and signature algorithm. From a file that also holds a private key, only the certificate leaves the machine. Files that are not certificates are skipped. It changes and deletes nothing.',
          proven: 'samples',
          provenNote:
            'Tried in a test with real certificate files, one of them sharing its file with a private key. Not tried on a production certificate store.',
        },
      },
    ],
  },
  {
    id: 'configuration-manager',
    name: 'Microsoft Configuration Manager',
    brings: 'Which software is installed on each machine',
    icon: 'Server',
    group: 'inventory',
    ways: [
      {
        id: 'files',
        type: 'files',
        adapterKind: 'sccm.inventory-export',
        title: 'Receive inventory exports',
        text: 'Upload software inventory exports.',
        guide: {
          who: 'A Configuration Manager administrator, with a database administrator if the two are separate. This works on Windows only.',
          needs: [
            'Read access to the site database, named CM_ and your site code: the views v_R_System, v_GS_OPERATING_SYSTEM, v_GS_INSTALLED_SOFTWARE and v_GS_WORKSTATION_STATUS.',
            'Hardware inventory settings that collect the class Installed Software.',
            'PowerShell with the SqlServer module.',
          ],
          downloads: [
            { file: 'sccm-inventory.txt', as: 'sccm-inventory.sql', text: 'Query for the site database' },
            {
              file: 'configuration-manager-layout.csv',
              as: 'configuration-manager-layout.csv',
              text: 'Example of the expected file',
            },
          ],
          steps: [
            'Open the query and set the time zone at its top. Compare its column names with your site; it has not been run against a real one.',
            {
              text: 'Run the query and save the result as CSV.',
              windows:
                'Invoke-Sqlcmd -ServerInstance SQLSERVER -Database CM_XYZ -InputFile .\\sccm-inventory.sql | Export-Csv -NoTypeInformation -Encoding UTF8 .\\inventory.csv',
            },
            'Connect here and give the connection a name.',
            'Open the connection and choose the file. Say when it was exported and tick Operating system and Installed software.',
            AGAIN,
          ],
          reads:
            'Product, version and publisher per computer, and its operating system. An installed product is never taken as proof that it runs. The column list has not been checked against a real site database yet.',
          proven: 'samples',
        },
      },
    ],
  },
  {
    id: 'osquery',
    name: 'osquery',
    brings: 'What each machine runs and the certificates on it',
    icon: 'Server',
    group: 'inventory',
    ways: [
      {
        id: 'files',
        type: 'files',
        adapterKind: 'osquery.results',
        title: 'Receive query results',
        text: 'Upload what osquery answers about a machine.',
        guide: {
          who: 'An administrator of the machines, or of the tool that runs osquery on them.',
          needs: ['osquery on each machine. It needs no service: the command osqueryi is enough.'],
          downloads: [
            { file: 'osquery-linux.txt', as: 'osquery-linux.sql', text: 'Queries for Linux' },
            { file: 'osquery-windows.txt', as: 'osquery-windows.sql', text: 'Queries for Windows' },
          ],
          steps: [
            {
              text: 'Run the queries on the machine and save the answer.',
              linux: 'osqueryi --json < osquery-linux.sql > server01.json',
              windows:
                'Get-Content -Raw .\\osquery-windows.sql | & "$env:ProgramFiles\\osquery\\osqueryi.exe" --json | Out-File -Encoding utf8 server01.json',
            },
            {
              text: 'With many machines, join the files into one.',
              linux: 'cat server*.json > machines.json',
            },
            'A results log of osqueryd works too, if hostIdentifier is the machine’s full name. Take snapshot queries of os_version, deb_packages, rpm_packages, programs and certificates.',
            'Connect here and give the connection a name.',
            UPLOAD,
            AGAIN,
          ],
          reads:
            'Machine names and addresses, the operating system, the versions of software that decides about key exchange, and certificates that are not authorities. Other rows, paths, user names and certificates in a user’s own store are left out. A file with a private key is refused whole.',
          proven: 'samples',
          provenNote: 'The Linux queries ran on one real machine. Those for Windows have been tried with sample files only.',
        },
      },
    ],
  },
  {
    id: 'defender',
    name: 'Microsoft Defender',
    brings: 'What each device runs and the certificates on it',
    icon: 'Server',
    group: 'inventory',
    ways: [
      {
        id: 'files',
        type: 'files',
        adapterKind: 'defender.vulnerability-export',
        title: 'Receive vulnerability management exports',
        text: 'Upload the software and certificates Defender lists.',
        guide: {
          who: 'A security administrator who may use advanced hunting in the Microsoft Defender portal.',
          needs: [
            'Defender Vulnerability Management. The certificates need its add-on or standalone plan, and come from Windows devices only.',
            'Excel, to save the result as CSV.',
          ],
          downloads: [
            { file: 'defender-software.txt', as: 'defender-software.kql', text: 'Query for software' },
            { file: 'defender-certificates.txt', as: 'defender-certificates.kql', text: 'Query for certificates' },
          ],
          steps: [
            'In the Defender portal, open Advanced hunting, paste one of the queries and run it. Compare its software names with your own list; it has not been run against a real tenant.',
            'Select Export. The result is an Excel workbook. Save it as “CSV UTF-8”, and check that long numbers were not shortened.',
            'The JSON of the APIs SoftwareInventoryByMachine and certificateAssessmentByMachine works too, one file for each page.',
            'Connect here and give the connection a name.',
            'Open the connection, choose the file and say when it was exported.',
            AGAIN,
          ],
          reads:
            'Device names, the operating system, the versions of software that decides about key exchange, and certificates that are not authorities. Paths, groups, other software and certificates in a user’s own store are left out. A file with a private key is refused whole.',
          proven: 'samples',
        },
      },
    ],
  },
  {
    id: 'cmdb',
    name: 'ServiceNow CMDB',
    brings: 'Who owns each system and how much it matters',
    icon: 'Database',
    group: 'inventory',
    ways: [
      {
        id: 'files',
        type: 'files',
        adapterKind: 'cmdb.snapshot',
        title: 'Receive snapshots',
        text: 'Upload snapshots of systems, services and owners.',
        guide: {
          who: 'A ServiceNow administrator, for the read-only account and the export.',
          needs: [
            'A read-only ServiceNow account that can see business applications, services, configuration items and their relationships.',
            'A computer with bash, curl and jq. On Windows, use the Windows Subsystem for Linux.',
          ],
          downloads: [
            { file: 'cmdb-export.txt', as: 'cmdb-export.sh', text: 'Export script for the ServiceNow Table API' },
            { file: 'cmdb-layout.json', as: 'cmdb-layout.json', text: 'Example of the expected file' },
          ],
          steps: [
            'Read the script. It reads cmdb_ci_business_app, cmdb_ci_service, cmdb_ci_computer, cmdb_ci_lb, cmdb_sam_sw_install and cmdb_rel_ci. Remove a table your instance does not have.',
            {
              text: 'Run it with your instance and the account. It asks for the password.',
              linux: 'bash cmdb-export.sh example.service-now.com cove_reader > cmdb.json',
            },
            'Connect here and give the connection a name.',
            UPLOAD,
            AGAIN,
          ],
          reads:
            'Names, owners, support groups, criticality, addresses and how systems depend on each other. Another CMDB works too, if its export uses the same layout. The script has not been run against a real ServiceNow yet.',
          proven: 'samples',
        },
      },
    ],
  },
  {
    id: 'cyclonedx',
    name: 'CycloneDX',
    brings: 'The encryption built into the software you buy or build',
    icon: 'Boxes',
    group: 'software',
    ways: [
      {
        id: 'files',
        type: 'files',
        adapterKind: 'cyclonedx.json',
        title: 'Receive bills of materials',
        text: 'Upload CycloneDX JSON documents.',
        guide: {
          who: 'The person who buys or builds the software.',
          needs: [
            'A bill of materials as CycloneDX JSON, version 1.6 or 1.7. Ask the supplier for one, or make one from your own build.',
            'A bill that lists cryptography (a CBOM) tells you the most. An ordinary software list still shows which libraries are inside.',
          ],
          steps: ['Connect here and give the connection a name.', UPLOAD, 'Upload again for each new release.'],
          reads:
            'Components, versions, suppliers and the algorithms each one declares. A listed library is something the product contains, never proof that it is used.',
          proven: 'samples',
        },
      },
    ],
  },
  {
    id: 'templates',
    name: 'COVE templates',
    brings: 'Spreadsheets for anything the others cannot see',
    icon: 'ListChecks',
    group: 'inventory',
    ways: [
      {
        id: 'facts',
        type: 'files',
        adapterKind: 'cove.facts',
        title: 'Owner statements',
        text: 'Upload filled-in owner and infrastructure templates.',
        guide: {
          who: 'The owner of the system, or anyone who knows the answer.',
          needs: ['The template for what you want to state, from the list on this page. Each has a filled-in example.'],
          downloads: TEMPLATES.flatMap(([kind, text]) => [
            { file: `templates/${kind}.csv`, as: `${kind}.csv`, text },
            { file: `templates/${kind}.example.csv`, as: `${kind}.example.csv`, text: `${text}, filled-in example` },
          ]),
          steps: [
            'Fill in the template. Keep its header row as it is, and leave a cell empty when you do not know. Save it as CSV (UTF-8).',
            'Connect here and give the connection a name.',
            UPLOAD,
          ],
          reads:
            'What an owner states: how long data must stay secret, who is responsible, what a supplier answered. It is shown as stated, not as observed.',
          proven: 'samples',
        },
      },
      {
        id: 'context',
        type: 'files',
        adapterKind: 'cove.context',
        title: 'Supplier and certificate context',
        text: 'Upload context files that explain suppliers and certificates.',
        guide: {
          who: 'The person who talks to suppliers, or who runs your certificates.',
          needs: ['A JSON file in the layout of the example on this page.'],
          downloads: [
            { file: 'context-layout.json', as: 'context-layout.json', text: 'Example of the expected file' },
          ],
          steps: [SCRIPT_CODE, 'Connect here and give the connection a name.', UPLOAD],
          reads: 'Supplier roadmaps and what is known about a certificate’s purpose.',
          proven: 'samples',
        },
      },
      {
        id: 'observations',
        type: 'files',
        adapterKind: 'cove.observations',
        title: 'Connections from your own tool',
        text: 'Upload traffic from a tool that has no connection of its own here, as a JSON file.',
        guide: {
          who: 'A person who can write a small script.',
          needs: [
            'A tool that can write its findings as JSON, in the layout of the example on this page.',
            'The name of each client computer, as your inventory has it. A record without it cannot be matched.',
          ],
          downloads: [
            {
              file: 'observations-layout.json',
              as: 'observations-layout.json',
              text: 'Example of the expected file',
            },
          ],
          steps: [SCRIPT_CODE, 'Connect here and give the connection a name.', UPLOAD],
          reads: 'Connections and what each one negotiated, as your tool reports them.',
          proven: 'samples',
        },
      },
    ],
  },
];

const OTHER: Application = {
  id: 'other',
  name: 'Other connections',
  brings: 'Evidence',
  icon: 'Cable',
  group: 'inventory',
  ways: [],
};

/**
 * Several applications can hand in the same kind of file (certificates from AWS and from Azure). A connection made
 * on this page starts its code with the application it was made for, which settles which one it belongs to.
 */
const way = (adapterKind: string, code = '') => {
  const all = APPLICATIONS.flatMap((app) => app.ways.map((entry) => ({ app, entry }))).filter(
    ({ entry }) => entry.type !== 'diver' && entry.adapterKind === adapterKind,
  );
  return all.find(({ app }) => code.startsWith(`${app.id}_`)) ?? all[0];
};

/** The application a connection belongs to. A kind this console does not know is kept under "Other connections". */
export const applicationOf = (adapterKind: string, code?: string): Application => way(adapterKind, code)?.app ?? OTHER;

/** File kinds a person can upload from this page: those of the ways it offers. */
export const uploadable = (adapterKind: string) =>
  APPLICATIONS.some((app) =>
    app.ways.some((entry) => entry.type === 'files' && entry.offered !== false && entry.adapterKind === adapterKind),
  );

const PROVEN = { lab: 'Tried in a lab', samples: 'Tested with sample files only' };
/** How far one connection's way has been tried. Undefined for a kind this console does not know. */
export const provenOf = (adapterKind: string, code?: string) => {
  const guide = way(adapterKind, code)?.entry.guide;
  return guide && (guide.provenNote ?? PROVEN[guide.proven]);
};
/** How far an application's ways have been tried. The stand-ins of the demo prove nothing and are left out. */
export function provenText(app: Application): string | undefined {
  const levels = new Set(
    app.ways.filter((entry) => entry.offered !== false && entry.guide !== STAND_IN).map(({ guide }) => guide.proven),
  );
  if (levels.size > 1) return 'One way tried in a lab, the others with sample files only';
  const [only] = levels;
  return only && PROVEN[only];
}

/**
 * How far everything on the page was tried, said once instead of on every row. Which connections ran against a real
 * network and which only ever read sample files is a fact a reader must not have to open eleven panels to learn.
 */
export function provenSummary(apps: readonly Application[]): string | undefined {
  const tried = apps.flatMap((app) => {
    const text = provenText(app);
    return !text || text === PROVEN.samples ? [] : [text === PROVEN.lab ? app.name : `${app.name} (one of its ways)`];
  });
  if (!apps.some((app) => provenText(app))) return undefined;
  return tried.length === 0
    ? 'Every connection here is tested with sample files only.'
    : `Tried in a lab: ${tried.join(', ')}. Everything else is tested with sample files only.`;
}

/** The guide as plain text, for a ticket or a mail to the person who does the work. */
export function guideText(title: string, guide: Guide): string {
  const commands = (step: Exclude<Step, string>) =>
    [
      ['Linux or macOS', step.linux],
      ['Windows PowerShell', step.windows],
    ].flatMap(([system, command]) => (command ? [`   ${system}:`, `   ${command.replaceAll('\n', '\n   ')}`] : []));
  return [
    title,
    '',
    `Who does this: ${guide.who}`,
    '',
    'Have ready:',
    ...guide.needs.map((need) => `- ${need}`),
    ...(guide.downloads?.length
      ? [
          '',
          'Files:',
          ...guide.downloads.map(({ as, text, file }) => `- ${as} (${text}): ${location.origin}/files/${file}`),
        ]
      : []),
    '',
    'Steps:',
    ...guide.steps.flatMap((step, index) =>
      typeof step === 'string' ? [`${index + 1}. ${step}`] : [`${index + 1}. ${step.text}`, ...commands(step)],
    ),
    '',
    `What COVE reads: ${guide.reads}`,
  ].join('\n');
}
export const applicationOfDiver = (kind: string): Application =>
  APPLICATIONS.find((app) => app.ways.some((entry) => entry.type === 'diver' && entry.diver === kind)) ?? OTHER;
/** How a source arrives, as its application names it; the adapter code when unknown. */
export const wayName = (adapterKind: string, code?: string) => way(adapterKind, code)?.entry.title ?? adapterKind;

/**
 * A short code for a new connection: the application, the name in lower case and four random characters, so two
 * never collide.
 */
export function sourceCode(name: string, application: string) {
  const slug = name
    .toLowerCase()
    .replace(/[^a-z0-9]+/g, '-')
    .replace(/^-+|-+$/g, '')
    .slice(0, 32);
  const tail = Array.from(crypto.getRandomValues(new Uint8Array(2)), (byte) => byte.toString(16).padStart(2, '0'));
  return `${application}_${slug || 'connection'}-${tail.join('')}`;
}

/**
 * What no connection covers yet, said plainly, with the smallest way to bring it in today. Every way named here was
 * checked against what the owner templates and file adapters accept.
 */
export const NOT_COVERED: { group: string; items: { name: string; gap: string; today?: string }[] }[] = [
  {
    group: 'Links between places and people',
    items: [
      {
        name: 'VPN gateways other than strongSwan, SSL VPN and SD-WAN',
        gap: 'Their own lists cannot be read, and no connection tests VPN gateways. Attackers can record VPN traffic today and open it later, so look at these first.',
        today:
          'COVE templates, “VPN tunnels of any vendor, and how each agrees on its key”: one row for each tunnel, with its key exchange. An unrecognized name shows as not known. Never send the output of a debug command: it can hold session keys.',
      },
      {
        name: 'WireGuard',
        gap: 'No connection reports WireGuard tunnels. Their key exchange is not quantum-safe by itself.',
        today: 'COVE templates, Connections from your own tool: one record for each tunnel, with the group X25519.',
      },
      {
        name: 'Wi-Fi and 802.1X sign-in',
        gap: 'No connection reads Wi-Fi or RADIUS settings.',
        today: 'Certificate files: upload the public certificate of the RADIUS server.',
      },
    ],
  },
  {
    group: 'Servers and devices',
    items: [
      {
        name: 'Clients of other clouds and other SSH servers',
        gap: 'Without a sensor, only AWS CloudTrail and OpenSSH logs name the clients that hold back. CloudTrail gives the key exchange of some AWS services only, such as KMS and S3. OpenSSH names clients from release 10.6 on, and only those that are not quantum-safe.',
        today: 'Cipherazzi on the client computers, or Zeek where a sensor sees their TLS traffic.',
      },
      {
        name: 'TLS profiles of load balancers and firewalls',
        gap: 'The network scan tests what a device offers at its front. It does not see the device’s settings, or the link from the device to the servers behind it.',
        today:
          'Scan the range of the servers behind it as well. Certificate files: upload the certificates installed on the device.',
      },
      {
        name: 'Remote Desktop and SQL Server',
        gap: 'Both start TLS in their own way, which the network scan does not speak. It names the open port on the machine and claims nothing about it.',
        today: 'Certificate files: upload the public certificate each one presents.',
      },
      {
        name: 'Several sites behind one address',
        gap: 'The network scan asks for the one name the network gives an address. Other sites that share the address behind a load balancer are not tested.',
        today: 'Zeek, where a sensor sees that traffic: it records the name each client asked for.',
      },
      {
        name: 'IPv6, and public servers on other ports',
        gap: 'The network scan takes private IPv4 ranges, and public host names on port 443 only. A public mail server, a public address without a name and anything on IPv6 are not tested.',
        today:
          'Network scan, Public names, for each public site on port 443. Zeek, where a sensor sees the other traffic, or Certificate files for the certificates of those servers.',
      },
      {
        name: 'DNSSEC',
        gap: 'Nothing looks up how your domain names are signed.',
        today: 'Sign-in and domain files: upload the DNSKEY and DS records of each domain.',
      },
    ],
  },
  {
    group: 'Data, keys and identity',
    items: [
      {
        name: 'Databases',
        gap: 'No connection reads database settings. The network scan tests the TLS that PostgreSQL and MySQL offer to clients, but nothing about the stored data.',
        today:
          'Owner template “How stored data and backups are encrypted, and where the keys are” for the stored data and its keys. Certificate files for the certificate another database presents.',
      },
      {
        name: 'Kerberos and sign-in tokens',
        gap: 'No connection shows how Kerberos tickets are encrypted, or what signed a given token.',
        today:
          'Sign-in and domain files: upload what your sign-in service publishes. Owner template “What signs sign-ins, software, firmware and updates” with the purpose identity for the rest.',
      },
      {
        name: 'Code and firmware signing',
        gap: 'No connection checks signatures on software or firmware.',
        today:
          'Owner template “What signs sign-ins, software, firmware and updates” with the purpose software, firmware or update. A CycloneDX file can list the algorithms a product declares.',
      },
      {
        name: 'Keys in hardware security modules and other key services',
        gap: 'Key lists of AWS, Azure and Google Cloud can be uploaded. No connection reads a hardware security module or another key service.',
        today:
          'Owner template “How stored data and backups are encrypted, and where the keys are”: the name of the key, the module that holds it and the algorithm. Never the key.',
      },
    ],
  },
];
