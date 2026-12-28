// "Where do we use X?", as GET /where answers. Worked out from what the other pages of the sample hold, so that a number
// here is the number behind its link.
import type { components } from '../src/api/schema.d.ts';
import { can } from '../src/lib/access.ts';
import type { G2Context } from './g2.ts';
import { best, certificateMatch, matchOf, subjectOf, usedAs } from './match.ts';

type S = components['schemas'];
type Key = S['WhereGroupKey'];
type Item = S['WhereItem'];
type Hit = Partial<Item> & { name: string; match: ReturnType<typeof matchOf>; told?: boolean };
type Ask = (context: G2Context) => Promise<Response | undefined>;

const KEYS: Key[] = ['servers', 'traffic', 'certificates', 'code', 'products', 'keys', 'tunnels', 'identity', 'software'];
const WHAT: Record<Key, string> = {
  servers: 'a server test',
  traffic: 'a connection',
  certificates: 'certificates',
  code: 'code reviews',
  products: 'bills of materials and suppliers',
  keys: 'stored data, signing and keys',
  tunnels: 'a VPN tunnel',
  identity: 'sign-in and domain signatures',
  software: 'installed software',
};
const NO_SOURCE: Record<Key, string> = {
  servers: 'No server was tested in this site.',
  traffic: 'No connection was seen in this time window.',
  certificates: 'No certificate is on record in this site.',
  code: 'No source code was reviewed in this site.',
  products: 'No bill of materials with cryptography and no supplier statement is on record in this site.',
  keys: 'Nobody stated how stored data is protected, and no key list was uploaded.',
  tunnels: 'No VPN tunnel was brought in.',
  identity: 'No sign-in or domain file was uploaded.',
  software: 'No list of installed software is on record in this site.',
};
const UNABLE: Record<S['WhereUsed']['subject']['kind'], Key[]> = {
  algorithm: ['software'],
  protocol: ['software', 'certificates', 'keys', 'identity'],
  name: ['servers', 'traffic', 'tunnels', 'keys', 'identity'],
};

export function createWhere(ask: Ask) {
  /** Undefined means the route belongs to someone else. */
  return async (context: G2Context): Promise<Response | undefined> => {
    const { user, segments, params, window, flows, json, fail } = context;
    if (segments[0] !== 'where') return undefined;
    if (!can(user, 'aggregates.read')) return fail(403, 'forbidden', 'Forbidden.');
    const asked = params.get('algorithm')?.trim() ?? '';
    if (asked.length < 2 || asked.length > 100) return fail(422, 'invalid_question', 'Name what to look for.');
    const subject = subjectOf(asked);

    /** What another page answers to somebody who sees everything. The permission is judged here. */
    const read = async <T>(route: string, query = ''): Promise<T> => {
      const answer = await ask({
        ...context,
        request: new Request('http://mock/', { method: 'GET' }),
        user: { ...user, roles: ['analyst'] },
        segments: route.split('/'),
        params: new URLSearchParams(query),
      });
      return (await answer?.json()) as T;
    };
    const list = async <T>(route: string, query?: string) => (await read<{ items: T[] }>(route, query)).items;
    const systems = new Map((await read<S['Coverage']>('coverage')).systems.map(({ name, owner }) => [name, owner?.name ?? null]));
    const on = (name: string | null | undefined) => (name ? [{ name, owner: systems.get(name) ?? null }] : []);

    /** Every record of a group, with whether it is a hit. No record at all means nothing was looked at. */
    const records: Record<Key, () => Promise<Hit[]>> = {
      servers: async () =>
        (await read<S['Capability']>('capability')).endpoints
          .filter(({ status }) => status !== 'untested')
          .flatMap((row): Hit[] => {
            const uses = [
              ...[...row.offeredGroups, ...(row.classical?.accepted ?? [])].map((name) => ({ as: 'Key exchange', name })),
              ...[row.authentication?.signature ?? [], ...row.evidence.flatMap(({ hostKeys }) => hostKeys ?? [])].flat().map((name) => ({ as: 'Signature', name })),
              ...row.evidence.flatMap(({ ciphers }) => ciphers ?? []).map((name) => ({ as: 'Encryption', name })),
              ...row.evidence.flatMap(({ macs }) => macs ?? []).map((name) => ({ as: 'Hash', name })),
            ];
            const found = best(asked, uses);
            // A test that never offered it says nothing about it. A handshake always shows the signature.
            const tried = [...row.offeredGroups, ...(row.classical?.accepted ?? []), ...(row.classical?.refused ?? [])];
            const reports = { keyExchange: '', signature: 'Signature', encryption: 'Encryption', hash: 'Hash' }[usedAs(subject.name)];
            const told = found.match !== 'no' || tried.some((name) => matchOf(asked, name) !== 'no') || (subject.kind === 'algorithm' && uses.some(({ as }) => as === reports));
            return [
              {
                ...{ name: `${row.hostname}:${row.port}`, ...found, told },
                ...{ evidenceState: 'offered', lastSeen: row.lastTestedAt ?? null, systems: on(row.systemName) },
              },
            ];
          }),
      traffic: () => {
        const protocol = subject.kind === 'protocol';
        const judged = flows.map((flow) => {
          const used = protocol ? `${flow.protocol} ${flow.version}` : flow.selectedGroup;
          const plain = flow.protection === 'none' || flow.protection === 'notEncrypted';
          return { flow, match: matchOf(asked, used), told: plain || (protocol ? Boolean(flow.version) : usedAs(subject.name) === 'keyExchange' && Boolean(flow.selectedGroup)) };
        });
        return Promise.resolve(
          [...Map.groupBy(judged, ({ flow, match, told }) => `${flow.matched.serviceName}|${match}|${told}`).values()].flatMap((own): Hit[] => {
            const [first] = own;
            if (!first) return [];
            const system = first.flow.matched.serviceName;
            return [
              {
                ...{ name: system ?? 'Not linked to a system', count: own.length, match: first.match, told: first.told },
                uses: protocol ? [subject.name] : [...new Set(own.map(({ flow }) => `Key exchange ${flow.selectedGroup}`))],
                ...{ evidenceState: 'observed', lastSeen: own.map(({ flow }) => flow.observedAt).sort().at(-1) ?? null },
                systems: on(system),
              },
            ];
          }),
        );
      },
      certificates: async () => {
        const { endpoints } = await read<S['Capability']>('capability');
        return (await list<S['Certificate']>('certificates')).map((row): Hit => {
          const hosts = row.uses.map(({ hostname }) => hostname);
          const names = new Set(endpoints.filter(({ hostname }) => hosts.includes(hostname)).map(({ systemName }) => systemName));
          return {
            ...{ id: row.id, name: row.subjectCommonName ?? 'Certificate', match: certificateMatch(asked, row) },
            detail: `Issued by ${row.issuerCommonName ?? 'an authority that is not recorded'}`,
            uses: [`Key ${row.subjectKeyAlgorithm}${row.subjectKeyBits ? `, ${row.subjectKeyBits} bits` : ''}`, `Signed with ${row.signatureAlgorithm}`],
            ...{ evidenceState: row.evidenceState, lastSeen: row.uses[0]?.observedAt ?? null, systems: [...names].flatMap(on) },
          };
        });
      },
      code: async () => {
        const hits = await Promise.all(
          (await list<S['CodeScan']>('code-scans')).map(async (scan): Promise<Hit[]> => {
            const base = { id: scan.id, name: scan.name, evidenceState: 'declared' as const, lastSeen: scan.uploadedAt, systems: on(scan.system?.name) };
            if (subject.kind === 'name') {
              const { libraries } = await read<S['CodeScanDetail'] & { libraries?: S['CodeLibrary'][] }>(`code-scans/${scan.id}`);
              const own = (Array.isArray(libraries) ? libraries : []).filter(({ name }) => matchOf(asked, name) === 'named');
              return [{ ...base, match: own.length > 0 ? 'named' : 'no', count: own.length, uses: own.map(({ name }) => name), detail: own[0]?.declaredIn ?? null }];
            }
            const findings = await list<S['CodeFinding']>(`code-scans/${scan.id}/findings`, 'limit=1000');
            return (['named', 'notStated', 'no'] as const).flatMap((match): Hit[] => {
              const own = findings.filter((row) => matchOf(asked, row.algorithm, row.keyBits) === match);
              const files = [...new Set(own.map(({ path }) => path))];
              if (own.length === 0) return [];
              return [{ ...base, match, count: own.length, uses: [...new Set(own.map(({ algorithm }) => algorithm ?? ''))], detail: files[0] + (files.length > 1 ? ` and ${files.length - 1} more` : '') }];
            });
          }),
        );
        return hits.flat();
      },
      products: async () => {
        const declared = (await list<S['CryptoUse']>('crypto-uses')).filter(({ subjectKind }) => subjectKind === 'bom');
        const said = await list<S['SupplierStatement']>('suppliers');
        return [
          ...declared.map((row): Hit => ({
            ...{ name: row.subject, detail: `Bill of materials from ${row.provider}`, uses: [row.algorithm], evidenceState: 'declared', systems: on('Payroll') },
            match: matchOf(asked, subject.kind === 'name' ? `${row.subject} ${row.provider}` : row.algorithm),
          })),
          ...said.map((row): Hit => ({
            ...{ name: [row.product, row.release].filter(Boolean).join(' '), detail: `Statement of ${row.supplier}`, uses: row.capability ? [row.capability] : [] },
            ...{ evidenceState: row.evidenceState, lastSeen: row.statedAt },
            match: matchOf(asked, subject.kind === 'name' ? `${row.product} ${row.supplier}` : row.capability) === 'named' ? 'named' : 'no',
          })),
        ];
      },
      keys: async () =>
        (await read<S['StoredProtection']>('stored-protection')).items.map((row): Hit => {
          const judged = row.parts.map(({ stated }) => ({ stated: stated ?? '', match: matchOf(asked, stated) }));
          const match = (['named', 'notStated'] as const).find((one) => judged.some((part) => part.match === one)) ?? 'no';
          return {
            ...{ name: row.name ?? 'Not named', match, evidenceState: row.evidenceState },
            detail: { storage: 'Stored data', signing: 'Signing', key: 'Key' }[row.kind],
            uses: judged.filter((part) => part.match === match).map(({ stated }) => stated),
            systems: row.places.filter(({ systemId }) => systemId).flatMap(({ name }) => on(name)),
          };
        }),
      tunnels: async () =>
        (await list<S['Tunnel']>('tunnels')).map((row): Hit => {
          const named = (as: string, ...stated: (string | null)[]) => stated.flatMap((name) => (name ? [{ as, name }] : []));
          const found =
            subject.kind === 'protocol'
              ? { match: matchOf(asked, `IKEv${row.ikeVersion}`), uses: [subject.name] }
              : best(asked, [
                  ...named('Key exchange', ...row.keyExchange, ...row.additionalKeyExchanges),
                  ...named('Signature', row.authentication),
                  ...named('Encryption', row.encryption),
                  ...named('Hash', row.integrity),
                ]);
          return { name: row.name, detail: row.subject, ...found, evidenceState: row.evidenceState, lastSeen: row.observedAt, systems: on(row.systemName) };
        }),
      identity: async () =>
        (await list<S['IdentitySource']>('identity-signatures')).map((row): Hit => {
          const uses = row.uses.map(({ name }) => name).filter((name) => matchOf(asked, name) === 'named');
          return { name: row.name, uses, count: uses.length, match: uses.length > 0 ? 'named' : 'no', evidenceState: row.evidenceState, lastSeen: row.savedAt, systems: on(row.system?.name) };
        }),
      software: async () => {
        const assets = new Map((await list<S['Asset']>('assets')).map((row) => [row.id, row.systemName]));
        const all = await list<S['InstalledSoftware']>('installed-software');
        return [...Map.groupBy(all, (row) => `${row.product} ${row.release}|${row.evidenceState}`).values()].flatMap((own): Hit[] => {
          const [first] = own;
          if (!first) return [];
          const names = new Set(own.map(({ assetId }) => assets.get(assetId ?? '')));
          return [
            {
              ...{ name: [first.product, first.release].filter(Boolean).join(' '), match: matchOf(asked, first.product), count: own.length },
              ...{ evidenceState: first.evidenceState, systems: [...names].flatMap(on) },
            },
          ];
        });
      },
    };

    const most = params.get('group') || segments[1] === 'export' ? 500 : 5;
    const only = params.get('group');
    if (only && !KEYS.includes(only as Key)) return fail(422, 'invalid_group', 'This group is not known.');
    const groups: S['WhereGroup'][] = [];
    for (const key of KEYS.filter((one) => !only || one === only)) {
      const allowed = can(user, key === 'certificates' ? 'certificates.read' : key === 'code' ? 'code.read' : key === 'keys' ? 'plan.read' : 'detail.read');
      const empty = (status: S['WhereGroup']['status'], reason: string) =>
        groups.push({
          ...{ key, status, reason, count: 0, notStated: 0, states: [], places: 0, systems: 0, owners: [], notPlaced: 0 },
          ...{ items: [], cut: false, namesHidden: false },
        });
      if (UNABLE[subject.kind].includes(key)) {
        empty('cannotTell', key === 'software' ? 'A list of installed software does not say which algorithms or protocols a program uses.' : `Records of ${WHAT[key]} do not name ${subject.kind === 'name' ? 'a library or an authority' : 'a protocol version'}.`);
        continue;
      }
      if (!allowed) {
        empty('noPermission', `Your role does not show ${WHAT[key]}.`);
        continue;
      }
      const all = await records[key]();
      if (all.length === 0) {
        empty('noSource', NO_SOURCE[key]);
        continue;
      }
      const many = (of: Hit[]) => of.reduce((total, { count }) => total + (count ?? 1), 0);
      const untold = many(all.filter(({ told }) => told === false));
      const reports = subject.kind === 'protocol' ? 'protocol version' : { keyExchange: 'key exchange', signature: 'signature', encryption: 'encryption', hash: 'hash' }[usedAs(subject.name)];
      const [none, others] =
        key === 'servers'
          ? [`No server test tried ${subject.name}.`, `server addresses with a test were not tested for ${subject.name}.`]
          : [`No connection in this time window reports its ${reports}.`, `connections do not report their ${reports}.`];
      const gap = untold === 0 ? null : untold === many(all) ? none : `${untold} of ${many(all)} ${others}`;
      if (gap && all.every(({ match }) => match === 'no')) {
        empty('cannotTell', gap);
        continue;
      }
      for (const hit of all) delete hit.told;
      const items = all
        .filter(({ match }) => match !== 'no')
        .map(({ match, ...hit }): Item => ({
          ...{ id: null, detail: null, uses: [], count: 1, evidenceState: 'declared', lastSeen: null, systems: [] },
          ...hit,
          stated: match === 'named',
        }))
        .sort((a, b) => Number(b.stated) - Number(a.stated) || b.count - a.count || a.name.localeCompare(b.name));
      const sum = (stated: boolean, of = items) => of.filter((item) => item.stated === stated).reduce((total, { count }) => total + count, 0);
      const behind = new Map(items.flatMap((item) => item.systems).map(({ name, owner }) => [name, owner]));
      const hidden = key === 'keys' && !can(user, 'detail.read');
      groups.push({
        ...{ key, status: 'looked', reason: gap, count: sum(true), notStated: sum(false), places: items.length, systems: behind.size },
        states: [...Map.groupBy(items, (item) => item.evidenceState)].map(([evidenceState, of]) => ({ evidenceState, count: sum(true, of), notStated: sum(false, of) })),
        owners: hidden ? [] : [...new Set([...behind.values()].filter((owner) => owner !== null))].sort(),
        notPlaced: items.filter((item) => item.systems.length === 0).length,
        ...{ items: hidden ? [] : items.slice(0, most), cut: false, namesHidden: hidden },
      });
    }
    if (segments[1] !== 'export') return json({ asked, subject, window, groups } satisfies S['WhereUsed']);
    if (!user.export) return fail(403, 'forbidden', 'Forbidden');
    const rows = groups.flatMap((group) =>
      group.status === 'looked'
        ? group.items.map((item) => [subject.name, group.key, item.stated ? 'used' : 'notStatedWhichOne', item.name, item.systems.map(({ owner }) => owner).join('; ')])
        : [[subject.name, group.key, 'notLookedAt', '', group.reason]],
    );
    return new Response([['subject', 'record', 'answer', 'place', 'owners'], ...rows].map((row) => row.join(',')).join('\n'), {
      headers: { 'Content-Type': 'text/csv; charset=utf-8' },
    });
  };
}
