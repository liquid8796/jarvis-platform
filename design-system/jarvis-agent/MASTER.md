# Jarvis design system (Agent + Control)

Release: 1.0.115. Platforms: the Jarvis Agent WPF desktop app and the Jarvis Control web dashboard (including the OAuth consent page). Both share one visual language: a vivid, friendly dark theme built on a violet → indigo → cyan brand gradient. Page overrides for the Agent are in `design-system/jarvis-agent/pages/`.

## Principles

- **Lively but calm.** Gradients, soft glows and color-coded icons give each area its own identity. Motion is limited to short micro-interactions (hover sheen, press scale, live-status pulse, page entrance). Motion never carries meaning on its own. The web disables all animation under `prefers-reduced-motion`.
- **Friendly and explicit.** Every state is stated in words, not color alone (status chips, badges, empty states, inline errors). Empty states explain the next step. Confirmations name the action ("Arm control", "Delete") and default to Cancel or Deny.
- **Accessible by default.** Normal text meets WCAG AA (4.5:1). Every input has an accessible name, keyboard focus is always visible, and lists stay bounded and virtualized.
- **Same safety model.** The redesign changes presentation only. Arm/Pause, Tool permissions, local approval and the server CSP keep their behavior.

## Agent (WPF) tokens

Semantic brushes (`Themes/Controls.xaml`):

| Key | Color | Use |
| --- | --- | --- |
| Bg | #0B0E1A | Window background |
| Panel | #141A2E | Cards and lists |
| PanelRaised / Hover / Input | #1B2240 / #232B4A / #0D1122 | Buttons, hover rows, text inputs |
| Line / CardBorder | #283152 / gradient #36406E→#222A48 | Dividers, card edges |
| Text / Muted / Subtle | #F1F3FB / #A3ABC6 / #8A93B4 | Body, secondary, tertiary text |
| Accent / AccentBright | #7C3AED / #A78BFA | Fills behind white text / accent text and indicators |
| OnAccent | #FFFFFF | Text on Accent and PrimaryGradient (5.7:1) |
| Success / Warning / Danger / Info / Pink / Blue | #34D399 / #FBBF24 / #FB7185 / #22D3EE / #F472B6 / #60A5FA | Semantic tones; each has a translucent `*Soft` companion for tinted backgrounds |
| BrandGradient / PrimaryGradient | #C084FC→#8B5CF6→#6366F1→#22D3EE / #7C3AED→#4F46E5 | Logo glow, selected nav icon, primary buttons |
| HeroGradient / ArmedGradient | violet–navy / green–teal | Control hero while paused / armed |

Contrast on Panel: Text 15.6, Muted 7.6, Subtle 5.7, Danger 6.4, Warning 10.3, AccentBright 6.3, and OnAccent/Accent 5.7. `tests/test_session_ui_assets.py` enforces the core pairs. Vendored JarvisCode keys (`Text100Brush`, `Bg100Brush`, `AccentBrandBrush`, …) are kept and mapped onto this palette.

Typography: Segoe UI only (no bundled fonts). Body 13 DIP, hints 11.5–12, section titles 16, page titles 29 bold; monospace values use Cascadia Mono → Consolas. Icons are glyphs from the OS icon font (`Segoe Fluent Icons`, falling back to `Segoe MDL2 Assets`). Spacing scale: 6/8/12/16/20/24 DIP. Corner radii: 10 (controls), 12–14 (banners, lists), 16–20 (cards, heroes).

## Agent components

- **Sidebar:** each destination has its own tone: Connection violet, Tool permissions green, Limits amber, Sessions cyan, Prompts pink, ImageGen blue. The selected item gets a gradient icon and an accent bar. The footer shows the version and the Ctrl + Alt + Pause keycaps.
- **Header:** a breadcrumb for the current page plus two live chips. The control chip is violet when paused and green when armed. The connection chip is green (pulsing) when connected, amber while connecting or retrying, and slate when off.
- **Buttons:** `Primary` uses the gradient with a soft glow; `SecondaryButton` is the default; `DangerButton` is rose-tinted; `SubtleButton` is ghost. All buttons have a hover sheen, a press scale and a 2-DIP focus ring.
- **Inputs:** 10-DIP rounded fields with a hover border and a focus halo. Validation errors tint the field rose. `ToggleSwitch` is a CheckBox style used for on/off preferences; plain CheckBoxes keep tri-state.
- **Lists:** rounded containers; rows highlight on hover and show a gradient indicator when selected. Session status badges are colored by state.
- **Dialogs:** `ThemedDialog` replaces `MessageBox` for Arm control, session deletion and prompt-draft confirmations. Approval and question prompts (`LocalPrompts`) use a hero header, the requested tool chip and a monospace argument viewer. Deny or Cancel is always the default and the Esc action. `WindowTheme` darkens the native title bar on Windows 10 20H1+ and 11.
- **High contrast:** `SessionPalette` maps every surface, ink and accent brush (including gradients) to Windows system colors.

## Web (Jarvis Control)

`wwwroot/styles.css` holds all tokens as CSS custom properties. Dark is the default. A light theme follows `prefers-color-scheme` and can be toggled in the top bar or the sign-in page; the choice is remembered in `localStorage`. The consent page follows the OS theme. The same tone palette colors metrics, tool categories, activity kinds and status pills. The hero and sign-in story stay dark in both themes.

The strict CSP is unchanged (`default-src 'self'; style-src 'self'; script-src 'self'`). There are no inline styles or scripts and no external fonts, images or CDNs. Dynamic values such as meter widths are set through CSSOM (`style.setProperty`), which the CSP allows. Every page is checked for horizontal overflow from 320 to 1440 px.

## Verification

- `tests/test_session_ui_assets.py`: semantic contrast, accessible field names, Ctrl+S / F5, focus styles, and a bounded, selectable sessions layout.
- `Jarvis.Agent.UiSmoke`: renders every Agent page (default and 870×650) with synthetic data. It checks bindings (0 errors), persistence and selection behavior, and never connects or arms the user's agent.
- `tests/web-ui-test.py` and `scripts/Verify-BulkToolSelection.py`: exercise the real web assets against API fixtures, including mobile overflow, escaping, and the bulk-publication contract.

Live screen-reader, OS high-contrast and multi-monitor interaction remain manual acceptance items.
