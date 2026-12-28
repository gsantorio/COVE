import { describe, expect, it, vi } from 'vitest';
import type { Schemas as S } from './api/client';
import { createMock, MOCK_CSRF } from '../mock/handler';
import { NOW, SITES, TODAY } from '../mock/data';
import { CODE_SCAN_ID, EARLIER_SCAN_ID } from '../mock/code';

// One person, one machine, one count and one date read the same on every page of the sample. These tests ask the sample
// server as the pages do, so they hold however its files are arranged. When one fails after you add sample data, the new
// value disagrees with what another page already says: change the value, not the test.

const DAY = 'from=2026-12-01T00:00:00Z&to=2026-12-02T00:00:00Z';
const mock = createMock({ user: 'analyst.west', everyAnswer: true });
const ask = (path: string) =>
  mock.handle(
    new Request(`http://localhost/api/v1${path}`, { headers: { 'X-Cove-Site': 'west', 'X-CSRF-Token': MOCK_CSRF } }),
  );
const get = async <T>(path: string): Promise<T> => {
  const answer = await ask(path);
  expect(answer.status, path).toBe(200);
  return (await answer.json()) as T;
};
const items = async <T>(path: string) => (await get<{ items: T[] }>(path)).items;

/** Every value stated for one subject, by page. All pages that state it have to agree. */
function agree(said: [subject: string, page: string, value: string | null | undefined][]) {
  for (const [subject, own] of Map.groupBy(said, ([name]) => name))
    expect(new Set(own.map(([, , value]) => value ?? null)).size, `${subject}: ${JSON.stringify(own)}`).toBe(1);
}

const services = async () => {
  const listed = await items<S['ServiceSummary']>(`/services?${DAY}`);
  return Promise.all(listed.map(({ id }) => get<S['ServiceDetail']>(`/services/${id}?${DAY}`)));
};
const findings = async () => {
  const listed = await items<S['FindingSummary']>('/findings');
  return Promise.all(listed.map(({ publicId }) => get<S['FindingDetail']>(`/findings/${publicId}`)));
};
const factor = (summary: S['FindingSummary'], name: string) =>
  summary.priority.factors.find((row) => row.factor === name);

describe('the sample tells one story about a system', () => {
  it('has one operating system for a machine', async () => {
    const { endpoints } = await get<S['Capability']>(`/capability?${DAY}`);
    const assets = await items<S['Asset']>('/assets');
    const listed = endpoints.map(({ assetName }) => assetName);
    agree([
      ...endpoints.map((row): [string, string, string | null | undefined] => [row.assetName, 'Systems', row.operatingSystem]),
      ...endpoints.flatMap((row) =>
        (row.takes?.basis ?? [])
          .filter(({ where }) => where === 'operatingSystem')
          .map(({ found }): [string, string, string] => [row.assetName, 'What it takes', found]),
      ),
      ...assets
        .filter(({ name }) => listed.includes(name))
        .map((row): [string, string, string | null] => [row.name, 'Inventory', row.operatingSystem]),
    ]);
  });

  it('has one owner, one criticality and one impact', async () => {
    const { systems } = await get<S['Coverage']>(`/coverage?${DAY}`);
    const names = systems.map(({ name }) => name);
    const applications = await items<S['Application']>('/applications');
    const details = await services();
    const found = await findings();
    const designations = await items<S['Designation']>('/designations');
    agree([
      ...systems.map((row): [string, string, string | undefined] => [row.name, 'All systems', row.owner?.name]),
      ...applications.map((row): [string, string, string | undefined] => [row.name, 'Applications', row.owner?.name]),
      ...details.map((row): [string, string, string | undefined] => [row.name, 'Service', row.owner?.name]),
      ...found.map(({ summary }): [string, string, string | undefined] => [
        summary.systemName ?? '',
        'Finding',
        summary.owner?.name,
      ]),
    ]);
    agree([
      ...systems.map((row): [string, string, string | null] => [row.name, 'All systems', row.criticality]),
      ...applications.map((row): [string, string, string | null] => [row.name, 'Applications', row.criticality]),
      ...details
        .filter(({ name }) => names.includes(name))
        .map((row): [string, string, string | null | undefined] => [row.name, 'Service', row.businessImpact]),
    ]);
    agree([
      ...systems.map((row): [string, string, string | null | undefined] => [row.name, 'All systems', row.impact]),
      ...designations
        .filter(({ subjectKind }) => subjectKind === 'system')
        .map((row): [string, string, string | null] => [row.name, 'Designations', row.impact.value]),
    ]);
  });

  it('calls no stated secrecy date missing', async () => {
    const designations = (await items<S['Designation']>('/designations')).filter(
      ({ subjectKind, sensitivityEndDate }) => subjectKind === 'system' && sensitivityEndDate.value,
    );
    expect(designations.length).toBeGreaterThan(0);
    const applications = await items<S['Application']>('/applications');
    const exposures = await get<S['Exposures']>('/exposure');
    const found = await findings();
    for (const { name, sensitivityEndDate } of designations) {
      const date = sensitivityEndDate.value;
      expect(applications.find((row) => row.name === name)?.dataSensitivityEndDate, name).toBe(date);
      for (const row of exposures.items.filter(({ subjectName }) => subjectName === name))
        expect(row.protectUntil, name).toBe(date);
      for (const { summary } of found.filter((row) => row.summary.systemName === name))
        expect(factor(summary, 'longLivedSensitivity'), name).toMatchObject({ value: date, missing: false });
    }
    const spoken = new Set([
      ...designations.map(({ name }) => name),
      ...exposures.items.map(({ subjectName }) => subjectName),
    ]);
    const { systems } = await get<S['Coverage']>('/coverage');
    expect(exposures.summary.notStated).toBe(systems.filter(({ name }) => !spoken.has(name)).length);
  });
});

describe('the sample tells one story about what fell back', () => {
  it('agrees with Systems and with the newest connections', async () => {
    const { serverList, clientList } = await get<S['FellBack']>(`/fell-back?${DAY}`);
    const { endpoints } = await get<S['Capability']>(`/capability?${DAY}`);
    expect(serverList.length + clientList.length).toBeGreaterThan(1);
    for (const row of serverList) {
      const server = endpoints.find(({ endpointId }) => endpointId === row.endpointId);
      expect(server).toMatchObject({ hostname: row.hostname, port: row.port, status: 'negative', lastTestedAt: row.lastTestedAt });
    }
    const seen = await items<S['ObservationSummary']>(`/observations?${DAY}&limit=200`);
    for (const row of clientList) {
      const own = seen.filter(({ client }) => client.name === row.client);
      expect(own.map(({ protection }) => protection)).toEqual(own.map(() => 'notQuantumSafe'));
      expect(own.map(({ observedAt }) => observedAt)).toContain(row.lastClassicalAt);
      expect(own[0]?.client.release).toBe(row.releaseNow?.replace('|', ' '));
    }
  });
});

describe('the sample tells one story about a certificate', () => {
  const isSeen = ({ uses }: S['Certificate']) => uses.some(({ evidenceState }) => evidenceState !== 'declared');

  it('is used only at addresses in the list of servers', async () => {
    const { endpoints } = await get<S['Capability']>(`/capability?${DAY}`);
    const known = endpoints.map(({ hostname, port }) => `${hostname}:${port}`);
    for (const { subjectCommonName, uses } of await items<S['Certificate']>('/certificates'))
      for (const { hostname, port } of uses) expect(known, `${subjectCommonName}`).toContain(`${hostname}:${port}`);
  });

  it('has no use anywhere else when it was not seen in use', async () => {
    const certificates = await items<S['Certificate']>('/certificates');
    // Not issued only, and declared by an export: the sample holds one of each.
    expect(certificates.some(({ uses }) => uses.length === 0)).toBe(true);
    expect(certificates.some((row) => row.uses.length > 0 && !isSeen(row))).toBe(true);
    for (const row of certificates) {
      expect(row.observedUses, `${row.subjectCommonName}`).toBe(row.uses.length);
      expect(row.binding.startsWith('Seen in use'), `${row.subjectCommonName}: ${row.binding}`).toBe(isSeen(row));
    }
    const seen = certificates.filter(isSeen);
    for (const { id } of (await items<S['Cbom']>('/cboms')).filter(({ kind }) => kind === 'system')) {
      const { assets } = await get<S['CbomDetail']>(`/cboms/system/${id}`);
      for (const asset of assets.filter(({ assetType }) => assetType === 'certificate')) {
        const held = seen.find(({ subjectCommonName }) => subjectCommonName === asset.name);
        expect(held, `${asset.name} in a CBOM`).toBeDefined();
        expect(held?.uses.map(({ hostname, port }) => `${hostname}:${port}`)).toContain(asset.where);
        // A certificate is quantum-safe when its key and its issuer's signature both are.
        const parts = [held?.subjectKeyClassification, held?.signatureClassification];
        expect(asset.classification, asset.name).toBe(parts.includes('classical') ? 'classical' : 'postQuantum');
      }
    }
  });
});

describe('the sample tells one story about traffic and software', () => {
  it('counts the connections to a service the same on Traffic, Services and Dependencies', async () => {
    const traffic = await get<S['TrafficGroups']>(`/traffic-groups?${DAY}`);
    const observed = await get<S['ObservationPage']>(`/observations?${DAY}&limit=500`);
    const sum = (counts: S['TrafficCounts']) => Object.values(counts).reduce((total, count) => total + count, 0);
    const total = sum(traffic.own) + sum(traffic.outside) + sum(traffic.unmatched);
    expect(total).toBe(observed.items.length);
    expect(traffic.destinations.reduce((all, { connections }) => all + connections, 0)).toBe(total);
    const listed = await items<S['ServiceSummary']>(`/services?${DAY}`);
    for (const { id, name, keySelection } of listed)
      expect(traffic.destinations.find(({ serviceId }) => serviceId === id)?.connections ?? 0, name).toBe(keySelection.total);

    const assets = await items<S['Asset']>('/assets');
    let drawn = 0;
    for (const { id, name } of listed) {
      const machines = assets.filter(({ systemName }) => systemName === name).map((row) => row.name);
      const { destinations } = await get<S['TrafficGroups']>(`/traffic-groups?${DAY}&fromServiceId=${id}`);
      for (const to of destinations) {
        drawn += 1;
        const own = observed.items.filter(
          ({ client, server, serviceId }) =>
            machines.includes(client.name ?? '') && (to.serviceId ? serviceId === to.serviceId : server.name === to.name),
        );
        expect(to.connections, `${name} to ${to.name}`).toBe(own.length);
        expect(traffic.destinations.find((row) => row.name === to.name || row.serviceId === to.serviceId)?.connections).toBeGreaterThanOrEqual(own.length);
      }
    }
    expect(drawn).toBeGreaterThan(0);
  });

  it('counts the same connections where they came in', async () => {
    const { items: observed } = await get<S['ObservationPage']>('/observations?limit=500');
    const [run] = (await items<S['ImportRun']>('/imports')).filter(({ source }) => source.code === 'cipherazzi');
    expect(run?.counts.accepted).toBe(observed.length);
    const open = await items<S['MatchCandidate']>('/matches');
    expect(open.length).toBe(observed.filter(({ matchStatus }) => matchStatus !== 'matched').length);
  });

  it('lists on its machine every piece of software named as installed there', async () => {
    const assets = await items<S['Asset']>('/assets');
    const on = (device: string) => assets.find(({ name }) => name === device)?.software.join('\n') ?? '';
    const installed = await items<S['InstalledSoftware']>('/installed-software');
    expect(installed.length).toBeGreaterThan(0);
    for (const { device, product, release } of installed) expect(on(device), device).toContain(`${product} ${release}`);
    for (const { id } of await services())
      for (const row of await items<S['ServiceConstraint']>(`/services/${id}/constraints`))
        for (const device of row.devices) expect(on(device), device).toContain(`${row.product} ${row.release}`);
    for (const { deployedOn, rootName, rootVersion } of await items<S['BomSummary']>('/boms'))
      if (deployedOn) expect(on(deployedOn), deployedOn).toContain(`${rootName} ${rootVersion}`);
    for (const { product, release, deployedOn } of await items<S['SupplierStatement']>('/suppliers'))
      expect(deployedOn, product).toBe(installed.filter((row) => row.product === product && row.release === release).length);
  });

  it('names no release as known to work that a supplier says is not there yet', async () => {
    const promised = await items<S['SupplierStatement']>('/suppliers');
    const connections = await items<S['ObservationSummary']>('/observations?limit=500');
    const waits = promised.map(({ product, release }) => `${product} ${release}`.replaceAll(' ', '').toLowerCase());
    const good = (await findings()).flatMap(({ nextAction }) => nextAction?.knownGoodVersions ?? []);
    const safe = connections.filter(({ protection }) => protection === 'quantumSafe').map(({ client }) => client.release ?? '');
    for (const release of [...good, ...safe]) expect(waits).not.toContain(release.replaceAll(' ', '').toLowerCase());
  });
});

describe('the sample tells one story about code', () => {
  it.each([CODE_SCAN_ID, EARLIER_SCAN_ID])('has the places and counts of review %s in its CBOM', async (id) => {
    const { summary } = await get<S['CodeScanDetail']>(`/code-scans/${id}`);
    const found = await items<S['CodeFinding']>(`/code-scans/${id}/findings?limit=500`);
    const cbom = await get<S['CbomDetail']>(`/cboms/code/${id}`);
    expect(found).toHaveLength(summary.counts.total);
    const keys = cbom.assets.filter(({ assetType }) => assetType === 'key');
    expect(keys.reduce((all, { places }) => all + places, 0)).toBe(summary.counts.keys);
    const places = found.map(({ path, line }) => `${path}:${line}`);
    for (const { name, where } of cbom.assets) expect(places, name).toContain(where);
    for (const { path, line, function: use, algorithm } of found)
      expect(
        cbom.assets.some((row) => row.function === use || row.assetType === 'protocol'),
        `${path}:${line} ${algorithm}`,
      ).toBe(true);
    // A line that names two versions is in two assets, so the places add up to at least the findings.
    expect(cbom.assets.reduce((all, row) => all + row.places, 0)).toBeGreaterThanOrEqual(found.length);
    expect(cbom.summary.asOf).toBe(summary.uploadedAt);
  });

  it('puts each place that needs work in the SARIF file', async () => {
    const found = await items<S['CodeFinding']>(`/code-scans/${CODE_SCAN_ID}/findings?limit=500`);
    const file = await get<{ runs: [{ results: { locations: [{ physicalLocation: { artifactLocation: { uri: string }; region: { startLine: number } } }] }[] }] }>(
      `/code-scans/${CODE_SCAN_ID}/export?format=sarif`,
    );
    const wanted = found.filter(
      ({ classification, weakness }) => classification === null || classification === 'classical' || classification === 'unknown' || weakness,
    );
    const at = file.runs[0].results.map(({ locations: [{ physicalLocation }] }) => `${physicalLocation.artifactLocation.uri}:${physicalLocation.region.startLine}`);
    expect(at.sort()).toEqual(wanted.map(({ path, line }) => `${path}:${line}`).sort());
    expect(at.length).toBeGreaterThan(0);
  });
});

describe('the sample has one today', () => {
  const DATED = ['/goals', '/suppliers/waiting', '/milestones', '/findings', '/work-items', '/certificates', '/exposure', '/cboms'];

  it('gives the same answers whatever the clock of the computer says', async () => {
    const read = () =>
      Promise.all(DATED.map(async (path) => (await createMock({ user: 'analyst.west', everyAnswer: true }).handle(new Request(`http://localhost/api/v1${path}`, { headers: { 'X-Cove-Site': 'west' } }))).text()));
    const now = await read();
    vi.setSystemTime('2031-05-06T07:08:09Z');
    expect(await read()).toEqual(now);
  });

  it('counts days from the demo day', async () => {
    const days = (to: string) => Math.round((Date.parse(to) - Date.parse(TODAY)) / 86_400_000);
    for (const { name, targetDate, daysLeft } of await items<S['Goal']>('/goals')) expect(daysLeft, name).toBe(days(targetDate));
    expect((await get<S['SuppliersWaiting']>('/suppliers/waiting')).asOf).toBe(TODAY);
    for (const { subjectCommonName, notAfter, daysToExpiry } of await items<S['Certificate']>('/certificates'))
      expect(Math.abs((daysToExpiry ?? 0) - days((notAfter ?? '').slice(0, 10))), `${subjectCommonName}`).toBeLessThanOrEqual(1);
    for (const { summary } of await findings()) {
      const slack = factor(summary, 'deadlineSlack')?.value;
      expect(slack, summary.publicId).toBe(`${days(summary.deadline ?? '')} days`);
      expect(summary.overdue).toBe(days(summary.deadline ?? '') < 0);
    }
    // Nothing on record happened after it.
    for (const { flows } of SITES) for (const { observedAt } of flows) expect(Date.parse(observedAt ?? '')).toBeLessThan(Date.parse(NOW));
  });

  it('writes no count of days left that another date contradicts', async () => {
    for (const { publicId, dueDate, dateWarnings } of await items<S['WorkItem']>('/work-items'))
      for (const text of dateWarnings) {
        const [, left] = /^Only (\d+) days? (?:is|are) left/.exec(text) ?? [];
        if (left && dueDate) expect(Number(left), publicId).toBe(Math.round((Date.parse(dueDate) - Date.parse(TODAY)) / 86_400_000));
      }
  });
});

describe('where something is used, against the pages it speaks for', () => {
  const where = async (asked: string) => {
    const { groups } = await get<S['WhereUsed']>(`/where?algorithm=${encodeURIComponent(asked)}&${DAY}`);
    return (key: S['WhereGroupKey']) => groups.find((group) => group.key === key);
  };
  const names = (group: S['WhereGroup'] | undefined) => group?.items.map(({ name }) => name) ?? [];

  it('finds P-256 on the servers, the tunnels and the authority that name it', async () => {
    const of = await where('P-256');
    const { endpoints } = await get<S['Capability']>(`/capability?${DAY}`);
    const accept = endpoints.filter(({ classical }) => classical?.accepted.includes('secp256r1')).map(({ hostname, port }) => `${hostname}:${port}`);
    expect(accept).toContain('payroll.example.test:443');
    expect(names(of('servers'))).toEqual(accept);
    const tunnels = (await items<S['Tunnel']>('/tunnels')).filter(({ keyExchange }) => keyExchange.includes('group19')).map(({ name }) => name);
    expect(tunnels).toEqual(['Branch office east']);
    expect(of('tunnels')?.items.filter(({ stated }) => stated).map(({ name }) => name)).toEqual(tunnels);
    // The page Certificates names this authority. Its size is on record and its curve is not, so it is not counted as certain.
    const listed = await items<S['Certificate']>('/certificates');
    const basis = listed.find(({ chainDistrust }) => chainDistrust?.answer === 'affected')?.chainDistrust?.basis ?? '';
    const authorities = names(of('certificates')).filter((name) => basis.startsWith(name));
    expect(authorities).toHaveLength(1);
    expect(listed.map(({ subjectCommonName }) => subjectCommonName)).toContain(authorities[0]);
  });

  it('finds TLS 1.2 in the connections that used it', async () => {
    const seen = (await items<S['ObservationSummary']>(`/observations?${DAY}&limit=200`)).filter(({ version }) => version === '1.2');
    expect(seen.length).toBeGreaterThan(0);
    expect((await where('TLS 1.2'))('traffic')?.count).toBe(seen.length);
  });

  it('finds OpenSSL where Systems and the list of software have it', async () => {
    const { endpoints } = await get<S['Capability']>(`/capability?${DAY}`);
    const runs = endpoints.flatMap(({ systemName, takes }) =>
      (takes?.basis ?? []).filter(({ product, where: at }) => product === 'OpenSSL' && at === 'installed').map(({ found }) => ({ found, systemName })),
    );
    expect(runs.length).toBeGreaterThan(0);
    const software = (await where('OpenSSL'))('software');
    expect(new Set(software?.items.map(({ name, systems }) => `${name} on ${systems[0]?.name}`))).toEqual(new Set(runs.map(({ found, systemName }) => `${found} on ${systemName}`)));
    expect((await items<S['Lifecycle']>('/lifecycle')).map(({ product, release }) => `${product} ${release}`)).toContain(names(software)[0]);
  });

  it('gives a system the owner it has on Systems', async () => {
    const { systems } = await get<S['Coverage']>(`/coverage?${DAY}`);
    const of = await where('RSA');
    const said = (['servers', 'certificates', 'code', 'tunnels'] as const).flatMap((key) => (of(key)?.items ?? []).flatMap((item) => item.systems));
    expect(said.map(({ name }) => name)).toContain('Service Desk');
    agree([
      ...said.map((row): [string, string, string | null | undefined] => [row.name, 'Where it is used', row.owner]),
      ...systems.filter(({ name }) => said.some((row) => row.name === name)).map((row): [string, string, string | null | undefined] => [row.name, 'Systems', row.owner?.name]),
    ]);
  });

  it('counts the same sources on All figures and on Connections', async () => {
    const { freshness } = await get<S['Readiness']>(`/readiness?${DAY}`);
    const admin = createMock({ user: 'admin.both', everyAnswer: true });
    const answer = await admin.handle(new Request('http://localhost/api/v1/connectors', { headers: { 'X-Cove-Site': 'west' } }));
    const listed = ((await answer.json()) as { items: S['Connector'][] }).items;
    expect(freshness.sources.map(({ code }) => code).sort()).toEqual(listed.map(({ code }) => code).sort());
  });
});
