# COVE Orbit

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="Vector/COVE-Orbit-lockup-reverse.svg">
  <img src="Vector/COVE-Orbit-lockup-primary.svg" alt="COVE" width="234">
</picture>

## Why Orbit replaces the Wave Fish

The Wave Fish tied COVE to the coast. At small sizes its eye and wave cutout competed for space. Orbit keeps the navy, ivory, orange and existing lettering, and uses the space between the bands to keep the mark legible.

Each band follows the same center. It is a visual shorthand for inventory, certificate and traffic records coming together in one view. The orange fold gives the eye a point to follow during a wait. The mark can turn in place without moving the word COVE or introducing a separate spinner.

## Choose an asset

| Surface | Full logo | Symbol | Pending request |
| --- | --- | --- | --- |
| Light | [Navy](Vector/COVE-Orbit-lockup-primary.svg) | [Navy](Vector/COVE-Orbit-mark-primary.svg) | [Animated SVG](Vector/COVE-Orbit-loader-primary.svg) |
| Dark | [Ivory](Vector/COVE-Orbit-lockup-reverse.svg) | [Ivory](Vector/COVE-Orbit-mark-reverse.svg) | [Animated SVG](Vector/COVE-Orbit-loader-reverse.svg) |
| One color on light | [Ink](Vector/COVE-Orbit-lockup-ink.svg) | [Ink](Vector/COVE-Orbit-mark-ink.svg) | Use text |
| One color on dark | [White](Vector/COVE-Orbit-lockup-white.svg) | [White](Vector/COVE-Orbit-mark-white.svg) | Use text |

Use the full logo at 112 CSS pixels or wider. Below that, use the symbol. Leave at least a quarter of the symbol width clear around the logo. Preserve the tilt and the gap between the orange fold and the outer band. Keep the artwork flat, even on glass.

## Use the loader

In the [console](../../../../../src/Cove.Web/src/components/Brand.tsx), use `CoveLogo` for the static signature. Use `<Skeleton label="evidence" rows={8} showOrbit />` for a blocking view. Its status is announced immediately. After 200 ms, Orbit and the visible label fill the first reserved row. The other rows stay still.

For an existing status such as a pending answer, place `<CoveMark loading className="size-6" />` beside the text. Keep the elapsed time or any real progress measure. Remove the pending status on completion, cancellation or error. Use only one live status per request.

The standalone SVGs include their own animation. For a light surface, serve the SVG as an image and show this element while the request is open.

```html
<span role="status">
  <img src="Vector/COVE-Orbit-loader-primary.svg" width="24" height="24" alt="">
  Loading reports…
</span>
```

Each turn lasts 1.6 seconds. The paths rotate together inside a fixed tilted ellipse so the orange fold never crosses a band. Reduced motion, print and viewers without CSS animation get a still mark. The visible status carries the meaning in every mode.

Keep [the app styles](../../../../../src/Cove.Web/src/index.css), [browser and touch icons](../../../../../src/Cove.Web/public/) and exported artwork in sync. Review against both menu and page backgrounds and check the 16 px icon separately. When the browser or touch icons change, raise the `?v=` number on their links in [index.html](../../../../../src/Cove.Web/index.html) and in [site.webmanifest](../../../../../src/Cove.Web/public/site.webmanifest): a browser keeps a tab icon for weeks and only fetches it again from a new address. The page names the tab icon as `cove-icon.svg`, `cove-icon.ico` and `cove-touch-icon.png` with a number; when the artwork changes, change those names or the number in `index.html` and `site.webmanifest`, and put the same artwork under `favicon.ico`, `favicon.svg` and `apple-touch-icon.png`, which browsers ask for unprompted.
