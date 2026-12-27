import { describe, expect, it } from 'vitest';
import type { Schemas } from '../api/client';
import { euRisk } from './euRisk';

const TODAY = '2026-12-02';
const server = (changes: object = {}) =>
  ({
    ...{ systemName: 'Payroll', serviceName: null, status: 'negative', protocol: 'TLS' },
    ...changes,
  }) as unknown as Schemas['EndpointCapability'];
const row = (changes: Partial<Schemas['Exposure']> = {}) =>
  ({
    ...{ subjectKind: 'system', subjectName: 'Payroll', exposedPath: 'internal network', missingInputs: [] },
    ...{ protectUntil: '2041-12-31', replacementLeadDays: 365 },
    ...changes,
  }) as unknown as Schemas['Exposure'];
const level = (changes: Partial<Schemas['Exposure']>, servers = [server()]) => euRisk(row(changes), servers, TODAY).level;

const [SHORT, LONG] = ['2036-12-01', '2036-12-02'];
const [TWO, EIGHT] = [730, 2922];

describe('the EU roadmap risk level (figure 2.7 of the PQC Migration Handbook, weakness 2)', () => {
  it.each([
    ['none', SHORT, TWO, 'low'],
    ['none', SHORT, EIGHT, 'low'],
    ['none', SHORT, EIGHT + 1, 'medium'],
    ['wan', SHORT, TWO, 'medium'],
    ['wan', SHORT, TWO + 1, 'medium'],
    ['wan', SHORT, EIGHT, 'medium'],
    ['wan', SHORT, EIGHT + 1, 'high'],
    ['wan', LONG, TWO, 'high'],
    ['wan', LONG, EIGHT, 'high'],
    ['wan', LONG, EIGHT + 1, 'high'],
  ])('path %s, secret until %s, %i days to fix: %s', (exposedPath, protectUntil, replacementLeadDays, expected) => {
    expect(level({ exposedPath, protectUntil, replacementLeadDays })).toBe(expected);
  });

  it('needs no end of secrecy when the data cannot be recorded', () => {
    expect(level({ exposedPath: 'none', protectUntil: null })).toBe('low');
  });

  it('gives no level and names what is missing', () => {
    const missing = (changes: Partial<Schemas['Exposure']>, servers = [server()]) => {
      const risk = euRisk(row(changes), servers, TODAY);
      expect(risk.level).toBeUndefined();
      return risk.missing;
    };
    expect(missing({ protectUntil: null })).toEqual(['how long the data must stay secret']);
    expect(missing({ replacementLeadDays: null })).toEqual(['how long the fix takes']);
    expect(missing({ exposedPath: null, missingInputs: ['exposedPath'] })).toEqual(['where the data can be recorded']);
    expect(missing({}, [])).toEqual(['a current test of its servers']);
    expect(missing({}, [server({ status: 'conflicting' })])).toEqual(['a current test of its servers']);
    expect(missing({}, [server({ systemName: 'Other' })])).toEqual(['a current test of its servers']);
    expect(missing({}, [server({ status: 'untested' })])).toEqual(['a current test of its servers']);
  });

  it('never concludes that a server with quantum-safe key exchange is free of weak algorithms', () => {
    const safe = server({ status: 'offered', standard: 'nist' });
    const risk = euRisk(row(), [safe], TODAY);
    expect(risk.level).toBeUndefined();
    expect(risk.missing).toEqual(['whether its certificates and ciphers are quantum-safe']);
    // Its certificate is known to be classical, and the weakest algorithm counts.
    expect(level({}, [server({ status: 'offered', standard: 'nist', authentication: { state: 'notQuantumSafe' } })])).toBe('high');
  });

  it('judges with a path that is stated and hidden for the role', () => {
    expect(level({ exposedPath: null })).toBe('high');
  });

  it('names what connections used before the certificate', () => {
    const safe = server({ status: 'offered', standard: 'nist', authentication: { state: 'notQuantumSafe' } });
    const used = { name: 'Payroll', systemName: 'Payroll', quantumSafe: 6, notQuantumSafe: 3, unreadable: 1 };
    const first = (traffic: object[]) => euRisk(row(), [safe], TODAY, traffic as Schemas['TrafficGroup'][]).inputs[0];
    expect(first([used])).toBe('3 of 10 connections not quantum-safe');
    expect(first([{ ...used, systemName: 'Other' }])).toMatch(/^Certificate not quantum-safe, by the roadmap/);
    expect(first([{ ...used, notQuantumSafe: 0 }])).toMatch(/^Certificate not quantum-safe/);
  });
});
