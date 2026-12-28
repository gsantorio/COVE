import type { Schemas } from '../api/client';
import { keyName } from '../lib/certificates';
import { endText, expiring, expiryTone, isSsh, proofText, sshLists, standalone, stateOf } from '../lib/systems';
import { Address } from './address';

/** The color of a close end, as on the badge of the same server. */
const ENDS = { bad: 'text-bad', warn: 'text-warn' } as const;

/** Whether `Identity` has something to say to a role: not of a certificate it may not see. */
export const showsIdentity = (endpoint: Schemas['EndpointCapability'], seesCertificates: boolean) =>
  isSsh(endpoint) || seesCertificates || Boolean(proofText(endpoint));

/**
 * How one server proves who it is, in the same words on Systems and on the page of a service. Hidden, absent and not
 * applicable are three different answers.
 */
export function Identity({
  endpoint,
  certificate,
  seesCertificates,
}: {
  endpoint: Schemas['EndpointCapability'];
  certificate: Schemas['Certificate'] | undefined;
  seesCertificates: boolean;
}) {
  const proof = proofText(endpoint);
  if (isSsh(endpoint)) {
    const { hostKeys } = sshLists(endpoint);
    if (!proof) return 'SSH uses its own keys, not a web certificate';
    return `${proof}${hostKeys.length > 0 ? `: ${hostKeys.join(', ')}` : ''}`;
  }
  if (!seesCertificates) return proof ?? 'Not in your role';
  // The test read how the server proves itself, and the certificate is on no list: the verdict stands without it.
  if (!certificate && proof)
    return (
      <>
        {proof}
        {endpoint.authentication?.keyAlgorithm &&
          `: ${keyName({
            subjectKeyAlgorithm: endpoint.authentication.keyAlgorithm,
            subjectKeyBits: endpoint.authentication.keyBits ?? null,
            subjectKeyClassification: 'unknown',
          })}`}
        {endpoint.authentication?.signature && `, signs with ${endpoint.authentication.signature}`}
        <span className="block">No certificate on record.</span>
      </>
    );
  if (!certificate)
    return stateOf(endpoint) === 'untested' ? 'No certificate on record.' : 'The scan did not read a certificate.';
  return (
    <>
      <Address text={certificate.subjectCommonName ?? 'No name'} />, issued by {certificate.issuerCommonName ?? 'unknown'}
      {certificate.daysToExpiry != null && (
        <span
          className={`block ${expiring(certificate) ? `font-semibold ${ENDS[expiryTone(certificate.daysToExpiry)]}` : ''}`}
        >
          {standalone(endText(certificate))}
        </span>
      )}
      {proof && (
        <span className="block">
          {proof}: {keyName(certificate)}
          {endpoint.authentication?.signature && `, signs with ${endpoint.authentication.signature}`}
        </span>
      )}
    </>
  );
}
