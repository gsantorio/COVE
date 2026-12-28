// Dev and test only. What was quantum-safe and is not now, in the made-up site West.
import type { components } from '../src/api/schema.d.ts';
import { PAYROLL, uuid } from './data.ts';

type S = components['schemas'];

const back = (end: string, days: number) => new Date(Date.parse(end) - days * 86_400_000).toISOString();

/** The HR portal lost the setting that What it takes asks for, and the batch machine runs the older Java it is listed with. */
export function fellBack(window: S['Window'], west: boolean, detail: boolean, serviceId: string | null): S['FellBack'] {
  const end = window.to && window.to < window.asOf ? window.to : window.asOf;
  const servers: S['FellBackServer'][] =
    west && !serviceId && end > '2026-12-01T20:00:00Z'
      ? [
          {
            ...{ endpointId: uuid(503), hostname: 'hr-portal.example.test', port: 443, systemName: 'HR Portal', now: 'notQuantumSafe' },
            ...{ lastQuantumSafeAt: '2026-10-27T04:12:30Z', offered: ['X25519MLKEM768'], since: '2026-11-03T04:12:30Z' },
            ...{ lastTestedAt: '2026-12-01T04:12:30Z', offers: ['X25519'] },
          },
        ]
      : [];
  const clients: S['FellBackClient'][] =
    west && (!serviceId || serviceId === PAYROLL.id) && end > '2026-12-01T18:20:31Z'
      ? [
          {
            ...{ serviceId: PAYROLL.id, serviceName: PAYROLL.name, hostname: 'payroll.example.test', port: 443, assetId: null },
            ...{ client: detail ? 'batch-pay-02' : null, address: null, program: detail ? 'java.exe' : null },
            ...{ firstQuantumSafeAt: '2026-11-16T15:00:00Z', lastQuantumSafeAt: '2026-11-19T15:00:00Z', quantumSafe: 4 },
            ...{ classicalSince: '2026-11-23T15:00:00Z', lastClassicalAt: '2026-12-01T15:00:00Z', classical: 9 },
            ...{ keyExchangeBefore: 'X25519MLKEM768', keyExchangeNow: 'X25519' },
            ...{ releaseBefore: 'OpenJDK|21.0.5', releaseNow: 'OpenJDK|17.0.9' },
          },
        ]
      : [];
  return {
    ...{ window, testsFrom: back(end, 365), connectionsFrom: back(end, 90) },
    ...{ servers: servers.length, serverList: servers, clients: clients.length, clientList: clients },
    ...{ mixed: 0, notTested: 0, notTestedList: [], detailHidden: !detail },
  };
}
