import { useNavigate } from 'react-router';
import { useScopedLink } from '../lib/scope';

/** What people ask for most. Any other name works too. */
const EXAMPLES = [
  ...['P-256', 'P-384', 'X25519', 'RSA', 'RSA-2048', 'ECDSA', 'SHA-1', '3DES', 'AES-128', 'ML-KEM-768'],
  ...['X25519MLKEM768', 'TLS 1.0', 'TLS 1.2', 'IKEv1', 'OpenSSL'],
];

/** One box for "where do we use this?". It opens the page with the answer. */
export function WhereField({ value = '', text = 'Where is it used?' }: { value?: string; text?: string }) {
  const navigate = useNavigate();
  const scoped = useScopedLink();
  return (
    <form
      key={value}
      role="search"
      aria-label="Where is it used?"
      className="flex max-w-full flex-wrap items-end gap-3 print:hidden"
      onSubmit={(event) => {
        event.preventDefault();
        const text = String(new FormData(event.currentTarget).get('subject')).trim();
        if (text) void navigate(scoped('/where', { algorithm: text }));
      }}
    >
      <label className="max-w-full">
        <span className="field-label">{text}</span>
        <input
          className="field w-88 max-w-full"
          type="search"
          name="subject"
          list="where-examples"
          defaultValue={value}
          placeholder="Algorithm, protocol, library or authority"
          minLength={2}
          maxLength={100}
          required
        />
      </label>
      <datalist id="where-examples">
        {EXAMPLES.map((name) => (
          <option key={name} value={name} />
        ))}
      </datalist>
      <button type="submit" className="btn">
        Search
      </button>
    </form>
  );
}
