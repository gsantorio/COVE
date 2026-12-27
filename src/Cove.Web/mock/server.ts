// Local mock API: `npm run mock`, then `npm run dev`. Never part of the build.
import { createServer } from 'node:http';
import { createMock, MOCK_CSRF } from './handler.ts';
import type { OwnCertificate } from './serverCertificate.ts';

const port = Number(process.env.MOCK_PORT ?? 8080);
// MOCK_USER picks the sample person, for example admin.both. Left out, it is the analyst.
// MOCK_DEMO=false is an installation with accounts of its own (see accounts.ts); MOCK_SETUP=required is its first launch.
// MOCK_CERTIFICATE is the state of COVE's own certificate: selfSigned, fine, expiring and so on (see serverCertificate.ts).
const setup = process.env.MOCK_SETUP;
const mock = createMock({
  demo: process.env.MOCK_DEMO !== 'false' && !setup,
  user: process.env.MOCK_USER,
  certificate: process.env.MOCK_CERTIFICATE as OwnCertificate | undefined,
  everyAnswer: true,
  setup: setup === 'required' || setup === 'offered' ? setup : undefined,
});

createServer((incoming, outgoing) => {
  void (async () => {
    const chunks: Buffer[] = [];
    for await (const chunk of incoming) chunks.push(chunk as Buffer);
    const headers = new Headers();
    for (const [name, value] of Object.entries(incoming.headers))
      if (typeof value === 'string') headers.set(name, value);
    const response = await mock.handle(
      new Request(`http://localhost:${port}${incoming.url}`, {
        method: incoming.method ?? 'GET',
        headers,
        ...(chunks.length ? { body: Buffer.concat(chunks) } : {}),
      }),
    );
    outgoing.writeHead(response.status, {
      ...Object.fromEntries(response.headers),
      'Set-Cookie': `cove.csrf=${MOCK_CSRF}; Path=/; SameSite=Strict`,
    });
    outgoing.end(Buffer.from(await response.arrayBuffer()));
  })().catch((error: unknown) => {
    console.error(error);
    outgoing.writeHead(500).end();
  });
}).listen(port, '127.0.0.1', () => {
  console.log(`COVE mock API (synthetic data) on http://localhost:${port}`);
});
