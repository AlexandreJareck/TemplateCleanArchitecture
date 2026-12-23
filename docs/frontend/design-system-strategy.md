# Frontend design-system strategy

Status: accepted by the owner on 2026-10-18.

## Direction

Procurement Hub uses a vivid but information-dense interface (visual direction "Noite elétrica", palette "Pop", chosen by the owner on 2026-12-23) without copying a branded consumer design. Tailwind CSS supplies layout/utilities; semantic CSS variables define product meaning; spartan/ui `brain` supplies reviewed behavior and accessibility primitives; copied `helm` code is owned inside Presentation and kept deliberately small. Angular CDK supplies overlay and accessibility infrastructure.

Angular Material/CDK is the documented fallback if the Phase 26B spartan spike fails compatibility, dependency, license or accessibility gates. PrimeNG and React shadcn/ui are not baseline dependencies.

## Tokens

Tokens cover:

- color: canvas, surface, elevated surface, text, muted text, border, action, action-hover, success, warning, danger, information and focus;
- typography: self-hosted Sora variable font (`@fontsource-variable/sora`, SIL OFL 1.1, an exact-version exception in `tools/check-licenses.mjs`) with a system fallback, readable body scale, compact table scale and tabular numerals for numeric columns;
- spacing: a controlled 4 px-derived scale;
- radius: 14 px controls, 22-24 px panels and round badges;
- elevation: flat panels with a hairline border; a shadow only for overlays;
- motion: short/standard durations with `prefers-reduced-motion` disabling nonessential animation;
- layout: content widths and responsive breakpoints aligned to 360 px phone, 768 px tablet and 1024 px desktop requirements.

Raw brand colors and arbitrary spacing do not appear in feature templates when a semantic token exists. Status always has text and, where useful, an icon; color alone never carries meaning.

## Theme decision

The application ships light and dark themes with the same layout; every visual change is checked in both. Bright fills are identical in the two themes and always carry the dark ink text (`--ink`):

- `--primary` magenta `#FF7DBB` for the main action and the current menu entry, `--brand-blue` `#6EA8FF` for highlights;
- `--link` for magenta as text or thin line: the bright fill is not readable on light surfaces, so the light theme uses `#A81664`;
- `--status-*` for status badges: neutral (draft, closed), success (submitted, approved), active (in sourcing), warning (waiting for a decision), info (order issued), danger (rejected, failed).

## Navigation

Desktop uses a narrow rail with an icon above each section name. A section with several permitted pages (Requisitions, Budget, Master data) opens the first one and shows the others as tabs above its list pages; detail pages keep the section highlighted and use the breadcrumb. Below 768 px the same entries open from the menu button. Sections and permissions live in `presentation/shell/navigation.ts`.

## Primitive ownership

The minimum Phase 26 set is button, link, form field, text input, native/select wrapper, checkbox, dialog, alert/toast, status badge, table, pagination, skeleton, empty state, error state, confirmation and permission visibility. Prefer native semantic elements; use `brain`/CDK only where keyboard/focus/ARIA behavior is nontrivial. Do not install an entire component suite or a second data-grid engine.

Copied spartan `helm` files live under `presentation/shared-ui`, carry source package/version/provenance in a manifest, and are reviewed as first-party code. Updating means comparing upstream, applying changes manually, running spartan health checks and rerunning component, keyboard, axe and Playwright tests. Automated replacement is forbidden once a copied component is customized.

## Accessibility

Target WCAG 2.2 AA: semantic landmarks, skip link, one `h1`, labelled controls, linked field errors and summary, visible focus, 4.5:1 text contrast, 3:1 meaningful non-text contrast, keyboard-only operation, focus restoration, live feedback, reduced motion, 200% zoom/reflow and high-contrast checks. Responsive tables become labelled cards below 768 px or use a labelled scroll region when column comparison is essential.

Automated axe checks are necessary but insufficient. The release checklist includes keyboard traversal, focus traps/restoration, screen-reader names, Windows high contrast, reduced motion and zoom.
