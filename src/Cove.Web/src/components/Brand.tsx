export const FULL_NAME = 'Cryptographic Oversight and Visibility Engine';

// The three bands and the orange fold are separate paths in the same circular plane.
// Turn that plane before projecting it onto the tilted ellipse, keeping the gap open.
const BANDS =
  'M-82.904 55.919C-99.476 31.35 -104.297 0.696 -96.066 -27.773C-87.835 -56.243 -67.4 -79.596 -40.275 -91.531C-13.149 -103.467 17.874 -102.756 44.424 -89.591C70.975 -76.425 90.319 -52.161 97.237 -23.345C86 -49 55 -64 20 -64C-27 -64 -89 -30 -89 21C-89 33 -86 46 -82.904 55.919Z' +
  'M99.255 -12.187C101.286 4.355 99.15 21.143 93.042 36.65C86.933 52.157 77.046 65.891 64.279 76.604C52.787 86.246 39.5 92 26 92C-3 92 -34 59 -43 26C-19 58.5 23 67 58 49C83.3 35.989 97.1 12.85 99.255 -12.187Z' +
  'M-42 -32C-61 -13 -59 9 -50 35C-38 69.667 -12 96 13.917 99.027C-6.995 101.966 -28.301 98.209 -46.947 88.295C-66.1 78.116 -76.2 60 -76.2 37C-76.2 8 -62 -19 -42 -32Z';
const FOLD = 'M-34 -38C7 -65 89 -55 89 -11C89 13.1 55 44 9 49C38 33 60 0 32.5 -25C16 -40 -11.5 -43 -34 -38Z';

/** `plain` draws bands and fold in the color of the text around it, for use as an icon. */
function Orbit({ loading = false, plain = false }: { loading?: boolean; plain?: boolean }) {
  return (
    <g transform="translate(50 50) rotate(-30) scale(.52 .37)">
      <g className={loading ? 'cove-orbit-turn' : undefined}>
        <path fill={plain ? 'currentColor' : 'var(--cove-logo-ink)'} d={BANDS} />
        <path fill={plain ? 'currentColor' : 'var(--cove-logo-fold)'} d={FOLD} />
      </g>
    </g>
  );
}

/** Decorative. The adjacent product name or request status carries the accessible text. */
export function CoveMark({ className = 'size-8', loading = false }: { className?: string; loading?: boolean }) {
  return (
    <svg viewBox="0 0 100 100" className={className} aria-hidden="true">
      <Orbit loading={loading} />
    </svg>
  );
}

/**
 * Orbit as an icon, in the color of the words beside it: it stands for COVE AI. Decorative, like every icon. It turns
 * only while `loading`, and then a written status stands beside it.
 */
export function OrbitIcon({ className = 'size-[1.35rem]', loading = false }: { className?: string; loading?: boolean }) {
  return (
    <svg viewBox="0 0 100 100" className={`shrink-0 ${className}`} aria-hidden="true">
      <Orbit loading={loading} plain />
    </svg>
  );
}

/** The full logo stays still, including while the page is busy. */
export function CoveLogo({ className = 'w-32' }: { className?: string }) {
  return (
    <svg viewBox="0 0 390 100" className={className} role="img" aria-label="COVE">
      <g transform="translate(4 4) scale(.92)">
        <Orbit />
      </g>
      <g fill="var(--cove-logo-ink)" transform="translate(119,18)">
        <path d="M60.6 13.6L50 21.2C46.2 15.9 40.8 12.7 33.5 12.7C21.9 12.7 13.8 21.1 13.8 32S21.9 51.3 33.5 51.3C40.8 51.3 46.2 48.1 50 42.8L60.6 50.4C54.6 59.4 45.7 64.8 33.5 64.8C14.3 64.8 0 51.1 0 32S14.3-.8 33.5-.8C45.7-.8 54.6 4.6 60.6 13.6Z" />
        <path
          fillRule="evenodd"
          d="M104-.8a33.5 32.8 0 1 1 0 65.6a33.5 32.8 0 1 1 0-65.6ZM104 12.5a19.5 19.5 0 1 0 0 39a19.5 19.5 0 1 0 0-39Z"
        />
        <path d="M143.5.6H159L177.1 45.1L195.2.6H210.5L184 63.4H170Z" />
        <path d="M222 .6H270V13H236V25.5H266V37.8H236V51H270V63.4H222Z" />
      </g>
    </svg>
  );
}
