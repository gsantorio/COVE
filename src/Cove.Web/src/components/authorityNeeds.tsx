import { CopyButton } from './howTo';

type For = {
  /** The names the certificate is for: those of the request, or those a request would start from. */
  names: readonly string[];
  /** The key type of the request, such as `RSA 3072`. Left out where there is no request yet. */
  keyType?: string;
};

const isRsa = (keyType?: string) => !!keyType?.startsWith('RSA');

/** What a certificate for COVE has to say. The guide `docs/operations/server-certificate.md` holds the same table. */
export function needs({ names, keyType }: For): [string, string][] {
  const asked = keyType
    ? `Each of these as a subject alternative name: ${names.join(', ')}.`
    : 'Every host name and IP address people use, as a subject alternative name.';
  return [
    ['Extended key usage', 'Server authentication (1.3.6.1.5.5.7.3.1).'],
    [
      'Key usage',
      isRsa(keyType)
        ? 'Digital signature and key encipherment.'
        : `Digital signature.${keyType ? '' : ' For an RSA key also key encipherment.'}`,
    ],
    ['Names', `${asked} Browsers do not look at the common name.`],
    [
      'Valid for',
      'As long as your policy allows. The limits of browsers (398 days, shorter since 2026) apply only to public authorities. Apple devices accept at most 825 days from any authority.',
    ],
    ['Signature', 'SHA-256 or better.'],
    [
      'Key',
      `The one in the request${keyType ? `, ${keyType}` : ''}. A new key made by the authority does not fit COVE.`,
    ],
    ['Sent back with it', 'The certificate of the issuing authority, and any other between it and your root. As PEM.'],
  ];
}

function Command({ text, copy }: { text: string; copy: string }) {
  return (
    <div className="space-y-1.5">
      <pre className="rounded-panel border border-line p-2 font-mono text-xs break-words whitespace-pre-wrap">
        {text}
      </pre>
      <CopyButton text={text}>{copy}</CopyButton>
    </div>
  );
}

const isAddress = (name: string) => name.includes(':') || /^[\d.]+$/.test(name);

/** The extension file for OpenSSL. */
export const extensionFile = ({ names, keyType }: For) =>
  [
    'basicConstraints = critical, CA:FALSE',
    `keyUsage = critical, digitalSignature${isRsa(keyType) ? ', keyEncipherment' : ''}`,
    'extendedKeyUsage = serverAuth',
    'subjectKeyIdentifier = hash',
    'authorityKeyIdentifier = keyid',
    `subjectAltName = ${names.map((name) => `${isAddress(name) ? 'IP' : 'DNS'}:${name}`).join(', ')}`,
  ].join('\n');

const SIGN =
  'openssl x509 -req -in cove.csr -CA ca.crt -CAkey ca.key -CAcreateserial -days 397 -sha256 -extfile cove.ext -out cove.crt';

const SUBMIT =
  'certreq -submit -attrib "CertificateTemplate:CoveWebServer" cove.csr cove.cer\ncertutil -ca.cert issuing-ca.cer';

/** The settings of the template, for the key type of the request, or for the usual one. */
function templateSteps(keyType?: string) {
  const rsa = isRsa(keyType);
  const algorithm = rsa
    ? 'algorithm RSA, minimum key size 3072.'
    : `algorithm ${keyType === 'ECDSA P-256' ? 'ECDSA_P256' : 'ECDSA_P384'}. A template for RSA refuses this request.`;
  return [
    'Duplicate the template “Web Server”.',
    'Compatibility: Windows Server 2008 or later, or the next settings are not offered.',
    'General: a name, for example CoveWebServer, and how long certificates are valid.',
    `Request Handling: purpose “${rsa ? 'Signature and encryption' : 'Signature'}”.`,
    `Cryptography: “Key Storage Provider”, ${algorithm}`,
    'Subject Name: “Supply in the request”. The names then come from the request.',
    `Extensions: application policy “Server Authentication”, key usage “Digital signature”${rsa ? ' and “Allow key exchange only with key encryption (key encipherment)”' : ''}.`,
    'Security: “Read” and “Enroll” for whoever sends the request, and for nobody else.',
    'In the console of the authority: New, Certificate Template to Issue, and choose it.',
  ];
}

/** For whoever runs the certificate authority: what it has to put into the certificate, and how for the usual ones. */
export function AuthorityNeeds(certificate: For) {
  const rows = needs(certificate);
  return (
    <div className="space-y-4">
      <table className="w-full text-left align-top">
        <caption className="sr-only">What the certificate has to say</caption>
        <tbody className="divide-y divide-line">
          {rows.map(([term, text]) => (
            <tr key={term} className="align-top">
              <th scope="row" className="w-28 py-1.5 pr-4 font-medium sm:w-40">
                {term}
              </th>
              <td className="py-1.5 [overflow-wrap:anywhere] text-muted">{text}</td>
            </tr>
          ))}
        </tbody>
      </table>
      <CopyButton text={rows.map(([term, text]) => `${term}: ${text}`).join('\n')}>Copy these needs</CopyButton>
      <details>
        <summary>Microsoft Active Directory Certificate Services</summary>
        <div className="space-y-3 pt-2">
          <p className="text-muted">
            Not tried here with a real Active Directory. The steps follow the product’s documentation.
          </p>
          <p>Once, in the Certificate Templates console:</p>
          <ol className="list-decimal space-y-1 pl-5 text-muted">
            {templateSteps(certificate.keyType).map((step) => (
              <li key={step}>{step}</li>
            ))}
          </ol>
          <p>Then, on a Windows machine of the domain:</p>
          <Command text={SUBMIT} copy="Copy the commands" />
          <p className="text-muted">
            Use the template’s name, not its display name. Put cove.cer into COVE, and issuing-ca.cer after it.
          </p>
        </div>
      </details>
      <details>
        <summary>OpenSSL</summary>
        <div className="space-y-3 pt-2">
          <p>Save this as cove.ext:</p>
          <Command text={extensionFile(certificate)} copy="Copy the file" />
          <p>Then sign. Your authority is in ca.crt and ca.key here.</p>
          <Command text={SIGN} copy="Copy the command" />
          <p className="text-muted">Put cove.crt into COVE, and ca.crt after it.</p>
        </div>
      </details>
      <details>
        <summary>Another one, such as step-ca, HashiCorp Vault or EJBCA</summary>
        <div className="space-y-3 pt-2">
          <p className="text-muted">Not tried here. Its own guide says how to do these:</p>
          <ul className="list-disc space-y-1 pl-5 text-muted">
            <li>Use a profile or role for servers, not one for users or clients.</li>
            <li>Let it take the names from the request, or enter each of them yourself.</li>
            <li>Let it accept the key type of the request.</li>
            <li>Let it sign the request as it is, and make no key of its own.</li>
            <li>Ask for PEM, with the chain.</li>
          </ul>
        </div>
      </details>
    </div>
  );
}
