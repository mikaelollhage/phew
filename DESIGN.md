# PHEW! — Design System

> Family life, sorted.
>
> **Less noise. More life.**

**Version:** 0.2 — Visual design baseline  
**Date:** 2026-12-07  
**Status:** Living document

## 1. Purpose

PHEW! should simplify family life, not add to its complexity. Its interface should feel calm, warm, modern and intuitive, even when the family's schedule is busy.

This document defines the design direction for PHEW!. It complements `ARCHITECTURE.md` (technical decisions) and `BACKLOG.md` (planned work and verification status). It is not a mandate to redesign existing pages immediately.

## 2. Design principles

- **Calm:** Reduce visual noise and unnecessary decoration.
- **Simple:** Make common actions obvious and information easy to scan.
- **Consistent:** Reuse established visual and interaction patterns across pages.
- **Human:** Preserve warmth, approachable language and the family-oriented identity.
- **Minimalism must not compromise information hierarchy:** Removing unnecessary visual elements must never remove meaningful visual boundaries.
- **Related information should form recognizable visual groups:** Users should immediately see which items belong together, even when rows are expanded.
- **Subtle surfaces and separators are appropriate when they improve comprehension:** Gentle surface tinting and restrained accents can clarify grouping without returning to heavy nested cards.
- **Spacing should communicate relationships between elements:** Use tighter spacing within a group and noticeably larger spacing between separate groups.
- **Compactness must not compromise accessibility:** Reduce unnecessary vertical whitespace while preserving comfortable touch targets (`>= 44 × 44 px` on mobile) and text contrast.
- **Validate designs using realistic content density:** Test layouts with dense, overlapping, multi-participant, and expanded items — not only sparse demonstration data.
- **Adaptive, but predictable:** Personalization should reduce friction without introducing uncertainty. Adaptive interface elements should be transparent, stable and change gradually in response to sustained user behavior. Adaptive navigation must complement predictable primary navigation, not replace it.
- **Mobile First means Android AND iOS:** Chromium-based Android PWAs and WebKit-based iOS Home Screen web apps are equally important, first-class target platforms. Build with standard cross-browser HTML, CSS, SVG and JavaScript patterns, preserve safe-area insets and standalone PWA layout behavior, avoid hover-dependent interactions, and track physical-device verification separately for both Android and iPhone.
- **Visual appeal must serve a purpose:** Decorative elements and indicators should earn their place by improving understanding, usability or emotional quality. Visual attractiveness alone is not sufficient justification for adding controls, indicators or decoration.
- **Feedback intensity must match the situation:** Information is not a warning. A warning is not an error. An incomplete result is not necessarily a failure. Use semantic colors, icons and visual prominence proportionately. Avoid presenting legitimate empty or optional states as problems requiring correction.
- **Optimize for the context of use, not for density alone:** Administrative and planning interfaces should prioritize information density and efficiency. Cooking and other practical activity-oriented interfaces (such as Recipe Details and Cooking Mode) should prioritize readability, spatial orientation, generous touch targets, and cognitive ease.

### UX Regression Prevention

Visual modernization must never degrade the usability of existing functionality.

Before modifying an existing interface:

- Inspect the current implementation and its actual rendered behavior.
- Identify existing usability strengths that must be preserved.
- Capture relevant baseline measurements and representative screenshots.

After implementation:

- Compare before-and-after screenshots using identical viewport dimensions and data.
- Verify that existing workflows do not require unnecessary additional taps, scrolling, or navigation.
- Verify that dialogs, menus, and interactive controls remain fully accessible.
- Preserve or improve readability, contrast, touch-target dimensions, and visual orientation.
- Reuse established PHEW! components and interaction patterns wherever possible.
- Do not optimize visual density at the expense of practical usability.

Any measurable usability regression must be corrected or explicitly reported and justified for product-owner approval.

Passing automated functional tests alone is not sufficient evidence of successful UX modernization.

Optimize for usability, not merely compactness. Different contexts have different requirements. For example, visually separated cooking instructions improve orientation when users repeatedly look away from the screen while preparing food.

Verification effort must be proportional to implementation scope and risk:

- Existing product-owner screenshots and observations may serve as baseline evidence.
- Approved mockups and written design decisions guide implementation.
- Routine visual changes do not require exhaustive baseline measurements, viewport matrices, or repeated screenshot campaigns.
- Physical-device visual acceptance is performed by the product owner.

### PHEW! Visual Design Standard v1 — DESIGN-BASELINE-1

The owner-approved calendar redesign (`CAL-UX-1.5`–`CAL-UX-1.6`) is the visual reference implementation for PHEW!. It establishes the quality baseline for new UI and future improvements, not a universal page template. The standard is normative; the application-wide rollout remains incremental.

**Same visual identity. Different purpose-built layouts.**

| Principle | Required design direction |
| --- | --- |
| Meaningful surface hierarchy | Distinguish page background, grouping surfaces and content surfaces where useful. Use cards to explain relationships, not to decorate every section. Avoid both flatness and unnecessary nesting. |
| Balanced density | Prioritize useful content above the fold. Remove redundant controls, excessive padding and dead space before reducing text size or touch targets. Let content determine height. |
| Semantic color | Use family and category colors consistently for identity, and brand green for primary actions, selections and meaningful states. Preserve non-color cues. |
| Progressive disclosure | Keep essential information visible. Summarize secondary controls and reveal them inline when needed; make active filters understandable even when collapsed. Do not hide essential actions merely to save space. |
| Clear hierarchy | Use readable primary titles, quieter metadata, one obvious primary action per context, and restrained secondary or destructive actions. |
| Coherent visual language | Reuse existing typography, spacing, radii, borders, icons and restrained shadows. Maintain warmth and natural Swedish wording. |
| Equal theme quality | Design Light and Dark surfaces deliberately, preserving distinct layers, readable contrast and semantic accents in both. |
| Accessible mobile-first interaction | Preserve comfortable touch targets, keyboard access, focus, natural wrapping and narrow-screen usability. Adapt layouts to desktop rather than simply stretching them. |

The calendar demonstrates these principles through compact day grouping, content-driven event cards, semantic participant rails, a clickable day axis and a collapsed filter summary. Its week layout, axis widths, rail dimensions and exact day-specific colors are module-specific decisions, not mandatory global component dimensions. Recipe imagery, shopping rows and other domain-specific layouts should retain their own useful character.

The documented calendar surface values in section 8 are concrete visual references, not newly mandated global tokens. Inspect existing shared styles and Fluent UI integration before introducing or changing tokens. Reuse shared semantic tokens where their roles match; consolidate repeated patterns incrementally when real use cases justify it. Do not create a parallel design system, speculative component library or application-wide CSS rewrite.

**Acceptance standard:** A page should feel recognizably PHEW!, make its most important content and actions immediately understandable, and use space and color intentionally. Review realistic sparse and dense content, expanded states, long labels, empty and filtered states, both themes and narrow mobile widths. Preserve existing behavior, offline parity, data integrity and accessibility. Consistency does not require identical layouts.

## 3. Brand and color

Preserve the PHEW! name, logo, tagline and established green identity.

| Reference color | Intended role |
| --- | --- |
| `#174638` | Deep brand green |
| `#397B4D` | Primary green accent |
| `#8BCB91` | Light green accent, particularly useful in dark mode |

Use warm off-white surfaces in Light mode and neutral charcoal surfaces in Dark mode. Green should primarily communicate active selections, primary actions or meaningful states rather than decorate every element.

Preserve meaningful semantic colors, including established category colors and warning, error and rating states. Do not communicate state through color alone.

Family member colors provide a consistent visual identity throughout PHEW!. Colors supplement visible names and must never be the sole means of identifying a person. The palette is intentionally restrained and shared across modules.

Family member identity attributes are edited together in a single inline editing section. Normal list rows expose one clear edit action. Infrequent destructive actions are available within the editing context rather than competing for attention in the normal list.

- **Approved unified family member editing (`FAM-COLOR-1.1`, supersedes `FAM-COLOR-1` separate color control):** In `Inställningar → Familjemedlemmar`, collapsed rows display only the member's circular color dot, name, and a single edit button (`Redigera {memberName}`, `>= 44 × 44 px` touch target). Tapping it expands one inline editing section directly beneath the row containing `Namn`, `Personlig färg` (the existing 12-color circular palette), `Avbryt`, `Spara`, a subtle separator, and `Ta bort familjemedlem`. Changes remain in a local draft until `Spara` is pressed. In recipe rating dialogs (`RecipeRatingModal`), each family member's name continues to be preceded by the shared `FamilyMemberLabel` color dot while keeping gold stars unchanged.

These colors are brand references, not a complete semantic token specification. Reuse existing theme tokens and Fluent UI integration. Verify contrast before assigning colors to specific foreground/background combinations.

## 4. Visual hierarchy and layout

- Give content more visual weight than its containers.
- Prefer fewer nested cards, borders, shadows and decorative badges.
- Use whitespace and alignment to establish grouping.
- Use natural sentence-case headings rather than unnecessary uppercase text.
- Keep secondary information visually subordinate but readable.
- Make frequently used actions easy to reach; reduce the visual weight of secondary actions.
- Prefer compact, readable rows when large cards add no value.
- Avoid unnecessary scrolling and horizontal overflow.
- Preserve the established navigation and centered mobile brand header unless a separate redesign is approved.

Exact typography, spacing, radii and component dimensions will be established through approved prototypes. Compact presentation must not compromise usable touch targets.

## 5. Components and interaction

Prefer consistent, reusable patterns built on the existing Microsoft Fluent UI Blazor foundation.

- **Buttons:** Clear primary and secondary hierarchy. Icon-only actions need accessible names and sufficient touch area.
- **Icons:** Prefer a coherent Fluent icon style over decorative emoji for functional controls.
- **Cards and lists:** Use containers only where they improve grouping or comprehension.
- **Filters:** Make active selections obvious; prefer immediate feedback where appropriate.
- **Menus and viewport-aware popovers (`UX-POPOVER-1`):** Contextual overflow menus (`.ingredient-row-menu-popover`, `.weekly-more-actions-menu.is-open`) use `position: fixed` viewport-aware placement (`window.phew.positionContextualMenu`) anchored to their trigger and bounded by `window.visualViewport`, sticky/fixed headers, and safe-area margins. Menus open downward when space permits, automatically flip upward when bottom space is insufficient, cap `max-height` with internal scrolling when constrained in both directions, clamp horizontally without overflow, never increase document `scrollHeight`, and maintain `>= 44 px` touch-target item heights on both Android Chromium and iPhone WebKit PWAs.
- **Compact synchronization conflict disclosure (`SHOP-UX-1.3`):** Outstanding Shopping List sync conflicts are presented in a collapsed-by-default progressive-disclosure bar (`#shopping-conflict-banner`, ~`54 px` collapsed height) above the manual-entry area using a neutral surface, restrained `--rb-accent-gold` left border and `Warning` icon, `"Offlineändringar att granska"`, singular/plural count (`"1 ändring behöver granskas"` / `"{N} ändringar behöver granskas"`), and chevron. Expanding reveals individual conflict descriptions with borderless `44 × 44 px` `"OK"` acknowledgement actions and, when multiple conflicts exist, `"Markera alla som lästa"`. Collapsing never acknowledges notifications, and notifications persist until explicitly acknowledged.
- **Forms and dialogs:** Clear labels, validation, predictable focus and explicit confirmation for destructive actions (such as deleting a list or bulk-clearing completed tasks). For single-item task or shopping-list deletion, a floating feedback toast with a single-use `"Ångra"` action provides low-friction recovery; transient per-list quick-add drafts remain isolated to their list in memory while switching lists prompts before discarding meaningful unsaved inline edits.
- **Local-first mutability for unsent offline objects (`OFFLINE-FINAL-1B` & `SHOP-OFFLINE-1`):** Anything created locally while offline (`Lokal`) supports local Edit and Delete (plus `"Ångra"` toast recovery in Shopping List and To-Do) using the same UI controls and interaction patterns normally available for that object. In Shopping List (`SHOP-OFFLINE-1`), `Redigera` and `Ta bort` remain available on locally created items both when undispatched (`everSubmitted === false`, coalesced in place) and when an upload is in-flight or uncertain (`everSubmitted === true`, queued via safe follow-up `update_item` / `delete_item` operations), while previously synchronized server items disable their overflow menu trigger offline (`"Kräver serveranslutning"`) rather than opening a menu of only disabled actions. Existing server-backed objects, manual reordering, and recurring calendar operations remain online-only.
- **Data preservation & non-destructive conflict resolution:** Backups must preserve existing user data. Restoring long-lived family information does not replace the current shopping list. New validation rules must never silently make previously valid user data unrecoverable. Legacy naming conflicts remain accessible for non-destructive manual resolution — including renaming archived lists without restoring them — while tasks inside archived lists remain immutable.
- **Local preferences, draft safety, intentional focus and calm wording (`TODO-1B.2C`):**
  - Remember browser-local preferences (such as the last selected active To-Do list) without introducing shared server state.
  - Protect meaningful unsaved drafts (including hidden per-list drafts and in-browser input) from unexpected automatic reloads without persisting drafts across sessions.
  - Move focus only in response to intentional user actions (opening inline forms, expanding notes, or restoring focus to menu triggers on `Escape`), never on initial load or external background updates.
  - Avoid redundant controls when a section or creation form is already open.
  - Use natural Swedish wording that describes the actual consequence of an action (for example `"Byta lista utan att spara?"` / `"Byt utan att spara"`).
- **Empty and loading states:** Concise, helpful and visually calm. Distinguish genuinely empty content from filtered results.
- **Feedback:** Provide meaningful success, error and connection states without unnecessary interruption. Validation feedback should appear where the user can act on it. Expected input errors belong next to the relevant field, while unexpected operational failures require clear, visible and actionable feedback. Technical diagnostics must remain separate from user-facing messages.
- **Touch gestures:** Gestures should enhance existing navigation, never replace accessible visible controls or interfere with normal scrolling.

### Focused Working Modes

Focused working modes must reuse a consistent contextual exit-action pattern. Shopping Mode and Cooking Mode use the same lightweight `Avsluta` action.

### Transient Notifications

Transient notifications are one-time events. Once displayed, they must not be replayed as a consequence of navigation, browser history, page reactivation, or application reload.

Persistent warnings must represent an actual unresolved condition.

Successful interactions that already provide clear immediate visual confirmation should not generate redundant success notifications.

These are guiding principles. Detailed component specifications will be added as patterns are approved.

## 6. Themes, accessibility and responsiveness

Light, Dark and System modes are equally important. Dark mode is not simply an inverted light theme.

- Maintain readable text, icons, focus indicators and control boundaries in both themes.
- Target WCAG 2.2 AA accessibility, including text contrast and keyboard operation.
- Provide accessible names and appropriate semantic states for interactive controls.
- Prefer touch targets of at least 44 × 44 CSS pixels for primary mobile interactions.
- Respect reduced-motion preferences.
- Support long Swedish labels, long family member names and text enlargement.
- Verify narrow mobile widths (including 320px), typical phones, mobile landscape, tablet and desktop.
- Verify touch-only interactions without hover reliance, standalone PWA safe-area handling, and compatibility across both Android (Chromium) and iOS (WebKit) targets. Chromium mobile emulation does not verify WebKit/iOS behavior, and desktop/automated checks do not replace physical Android and iPhone verification.

Accessibility targets are design requirements, not a claim that the current application has already passed a complete accessibility audit.

## 7. Prototype First

Major visual or interaction changes follow this workflow:

1. Capture the current interface using screenshots and relevant interaction examples.
2. Identify usability problems and opportunities to reduce visual complexity.
3. Explore alternatives with representative content and relevant interactions. Prefer lightweight clickable design visualizations during owner-led design discussions; a separate coded prototype is not required for ordinary UI work.
4. Review and refine the design with the owner.
5. Obtain explicit owner approval before production implementation.
6. Translate the approved design into a focused implementation brief.
7. Implement using existing application architecture and reusable components.
8. Verify behavior, responsiveness, accessibility and both themes; perform physical-device verification where appropriate.
9. Record approved reusable patterns in this document and update the backlog.

Design visualizations and prototypes are design references, not production code. Once the design is agreed, implement directly in existing components. Use a separate technical prototype only when uncertainty or risk warrants it. Their sample data and simulated interactions do not establish backend behavior. Preserve existing business rules, data integrity and functionality unless a separate functional change is approved.

Minor bug fixes and narrowly scoped accessibility or consistency corrections do not require a full prototype. Material deviations from an approved design require owner review.

## 8. Approved design decisions

### Calendar — CAL-3, CAL-UX-1, CAL-UX-1.1 (Hybrid) and CAL-UX-1.2

The owner has approved a compact, minimalist family member filter (`CAL-3`) with multi-selection, an All/reset action and independent visibility of shared events. Events without assigned participants are treated as shared. Matching uses effective occurrence participants, including recurrence exceptions. Filter preferences are browser-local, with all members and shared events visible by default.

Building on `CAL-3`, `CAL-3.1` and `CAL-UX-1`, physical Android review showed that a completely flat calendar layout made it too hard to associate events with their corresponding days. The owner therefore approved the **Hybrid** calendar pattern (`CAL-UX-1.1`, prototype v0.2), implemented in `CalendarPage.razor`, `CalendarMemberFilterBar.razor`, `CalendarDayCard.razor`, `CalendarDisplayHelper.cs` and `app.css`.

**Approval & verification status:**
- `CAL-UX-1` mobile redesign is approved by the owner.
- `CAL-UX-1.1` Hybrid grouping is approved in Light and Dark themes on physical Android.
- `CAL-UX-1.2` horizontal swipe navigation (`swipe-gesture.js`, `CalendarPage.razor`) is successfully tested and approved on physical Android.
- Physical iOS verification remains unconfirmed.
- Desktop-specific calendar optimization is intentionally deferred to **Phase 2 — Desktop Refinement**.
- **Optional future improvement:** Temporary week-change feedback when the user swipes while the week heading is scrolled outside the viewport (not a current implementation requirement).

The following historical patterns were established by `CAL-UX-1` and `CAL-UX-1.1`. Where they conflict with the later `CAL-UX-1.5`–`CAL-UX-1.6` decisions below, the later decisions take precedence. In particular, the old always-visible filter, full-width day heading and separate time column are no longer the current calendar baseline:

- **Page heading and primary action:** Concise sentence-case page title (`"Kalender"`) paired alongside the primary action (`"+ Ny händelse"`) in a compact, naturally wrapping header row.
- **Compact period navigation:** Three-part navigation with compact `44 × 44 px` icon buttons on the left/right and centered period title (`Vecka 48, 2026`) plus secondary date interval (`23–29 november`), with a discreet `"Denna vecka"` return control when viewing another week.
- **Lightweight filter sections:** Integrate filters directly on the page background without a surrounding card, separated by subtle horizontal dividers and spacing, with restrained green selection styling, discreet reset control and conditional match count.
- **Flat grouped lists & hybrid grouping:** Use lightweight tinted full-width section headings (sentence-case `Torsdag 26 november`, discreet `"Idag"` indicator, compact right-aligned `+` icon button) and subtly tinted list rows with a narrow muted green left accent strip (`3 px`), keeping spacing between groups larger than spacing between items within a group and keeping empty sections compact.
- **Expandable information rows:** Three-region rows (left tabular time column, center title and secondary metadata, right chevron) where the entire summary row is an accessible button (`aria-expanded`) and expanded details share the same coherent event unit via a subtle top separator rather than a second disconnected card.
- **Secondary metadata:** Present participant summaries (`Saga`, `3 deltagare`, `Gemensam`) and Fluent UI recurrence/reminder icons as calm secondary metadata instead of prominent colored pills or emoji.
- **Empty section and empty detail states:** Concise, calm secondary text distinguishing genuinely empty sections (`"Inga aktiviteter"`) from filtered-out sections (`"Inga aktiviteter för valda filter"`), and `"Ingen övrig information."` when expanded details have no extra metadata.
- **Restrained semantic color usage:** Reserve green primarily for primary actions, selected filters, today indication and focus states, keeping Light and Dark themes equally balanced.

#### Calendar Visual Redesign — CAL-UX-1.5, CAL-UX-1.5.1 & CAL-UX-1.5.2 (Compact Clickable Day Axis & Family Color Rail)

Building on `CAL-UX-1.1`, the owner approved a visual redesign of the full-week calendar (`CalendarPage.razor`, `CalendarDayCard.razor`, `CalendarDisplayHelper.cs`, `app.css`) introducing distinct day containers, a compact clickable left-hand day axis across mobile and desktop, deliberate Light/Dark surface hierarchy, and family-color event rails:

- **Day containers & clickable left-hand day axis (`CAL-UX-1.5.1` / `1.5.2`):** Each day renders inside a softly rounded container (`.calendar-day-section`) with clear inter-day separation, compact empty-day height (`59 px` on mobile), and a subtle vertical divider separating the day axis on the left from event cards on the right. The entire day axis (`.calendar-day-axis-btn` inside `h2.calendar-day-header`) is a single accessible button (`>= 44 × 44 px` touch target, Swedish `aria-label`, keyboard activation, and `:focus-visible` ring) that opens `CalendarEventFormModal` preselected to that date alongside the global `+ Ny händelse` button. Weekday, date, and optional `"Idag"` indicator are grouped vertically on the left while a small decorative `16 px` `+` icon (`aria-hidden="true"`) sits vertically centered to their right without adding vertical height. Mobile (`< 680 px`, `68 px` axis / `62 px` below `360 px`) shows abbreviated Swedish weekdays (`Mån`, `Tis`, `Ons`) and compact dates (`7 dec`, `9 dec`); tablet/desktop (`>= 680 px`, `208 px` axis) shows the full sentence-case heading (`Måndag 7 december`) and `"Idag"` pill.
- **Continuous family-color rail:** Every event card displays a continuous `5 px` vertical color rail on its left edge spanning the full card height in both collapsed and expanded states, driven by actual relational participants (`ParticipantMemberIds` resolved against `FamilyMemberColorPalette`):
  - **Single participant:** The full rail uses that member's configured color.
  - **Multiple participants:** The rail is divided into equal-height vertical segments with `2 px` gaps matching the card background.
  - **Shared / unlinked events:** The rail uses the PHEW! green shared accent (`--cal-event-shared-accent`).
- **Two-line event card hierarchy & expanded details:** Collapsed cards show the event title as the primary line (`Lokal` badge where applicable) and time/all-day + `·` + participant summary (`Gemensam`, member name, or count) + recurrence/reminder indicators on the secondary line, paired with the right chevron. Expanded cards give location, inline participant names with `FamilyMemberLabel` colored dots (`● Pappa · ● Mamma · ● Ebba · ● Saga`), and notes the full available content width (wrapping naturally without truncation or vertical one-per-row lists), with `Redigera` and `Radera` actions positioned separately below the details and right-aligned.
- **Light and Dark surface hierarchy:** Both themes establish three clear luminance layers — page base, day container, and event card — (`#faf9f5` → `#f2efe7`/`#e9f2eb` → `#ffffff` in Light mode; `#141416` → `#1c1d22`/`#1e2622` → `#262830` in Dark mode) so dark mode avoids flatness while maintaining WCAG AA text contrast and clear family-color separation.

#### Compact Expandable Calendar Filter Bar — CAL-UX-1.6 (Approved Option D)

To surface more calendar content above the fold without cramping touch targets, `CalendarMemberFilterBar.razor`, `CalendarDisplayHelper.cs`, `CalendarPage.razor`, and `app.css` replace the always-open filter card with a compact, borderless, expandable row beneath week navigation:

- **Collapsed summary row (`.calendar-filter-toggle-btn`):** Defaults to collapsed when entering `/calendar` (and stays collapsed across reload/navigation while preserving stored filter state). Spans full width at `>= 44 px` height without an enclosing card, shadow, or horizontal dividers. Shows up to 6 family-color indicator dots on the left (filled for selected members, outlined for unselected members, plus a `+{N}` overflow badge for larger families) followed by a human-readable Swedish summary (`Alla aktiviteter`, `Ebba + gemensamma`, `2 av 4 medlemmar`, `2 av 4 medlemmar + gemensamma`, `Gemensamma`, `Inga valda`, `Ebba`, `Alla medlemmar`), and a filter icon + `"Filter"` + discreet chevron on the right.
- **Inline expanded panel (`#calendar-filter-panel`):** Expands directly beneath the row with a subtle rounded surface in Light/Dark themes, retaining `"Visa aktiviteter för"`, `"Alla"`, individual member chips (now displaying family-color dots alongside existing non-color selection states), `"Återställ"`, and `"Visa gemensamma händelser"`. Filter updates apply immediately and persist via `phew.calendarMemberFilter`, keeping the panel open while adjusting filters and preserving selections when collapsed.

**Reference acceptance:** The owner visually approved the compact filter and full-week presentation on physical Android in Light mode on 2026-12-07. Headless verification covers both themes and responsive widths. Physical Dark mode, swipe and filter persistence for the final revision are not confirmed by the latest screenshots; physical iOS remains unconfirmed.

### Connection and recovery status — PWA-UX-1 & Unified WASM Connectivity Banner

The owner approved a minimalist, non-intrusive connection and recovery status pattern (`PWA-UX-1`, originally implemented on Blazor Server and now carried forward in the unified Blazor WebAssembly `#wasm-connectivity-banner` in `MainLayout.razor`, `ConnectivityService.cs` and `app.css`):

- **Neutral status surfaces:** Use compact, calm status surfaces with minimal border/spacing and no heavy drop shadows or large warning backgrounds.
- **Restrained semantic colors:** Communicate state with a compact indicator, clear Swedish status text (`Offline-läge · Senast synkad YYYY-MM-DD HH:MM`, `Synkroniserar…`, etc.), and semantic accent styling (`is-offline`, `is-syncing`, `is-synced`, `is-error`) — never color alone.
- **Silent routine sync & layout-stable transient recovery:** Routine online mutations, initial startup refreshes, background syncs and SSE-driven updates remain completely silent in the global banner. Returning online with zero pending offline operations simply dismisses the offline banner. Persistent states (`is-offline`, `is-error`, class `is-persistent`) stay in flow inside `.app-top-chrome` so header actions remain unobstructed; transient offline-recovery feedback (`is-syncing`, `is-synced`, class `is-transient`) renders out of flow (`position: absolute; top: 100%; pointer-events: none`) directly beneath `.app-top-chrome` with zero layout jump, scroll shift or focus loss across all routes and themes.
- **Header preservation:** Keep the PHEW! brand header and centered mobile branding visible at all times. Place the status surface in `.app-top-chrome` directly below `.app-mobile-header` on mobile/tablet and at the top of `.app-main` next to `.app-sidebar` on desktop. Reserve zero space when connected and idle.
- **Offline UI parity (`OFFLINE-1F.3` principle):** Offline functionality preserves the ordinary application's visual language and interaction patterns wherever possible (e.g., `ShoppingListPage.razor` and `TodoPage.razor` render the same layout and CSS in both online and offline states, showing a discreet `Lokal`-pill on unsynced local items and hiding/guarding online-only actions with calm Swedish feedback).
- **Accessibility and responsive behavior:** Use `role="status"` / `aria-live="polite"` for connectivity/recovery updates and `role="alert"` / `aria-live="assertive"` for sync errors, maintain `>= 44 × 44 px` touch targets on mobile/coarse-pointer devices, support `prefers-reduced-motion`, preserve safe-area insets, and wrap text naturally from `320 px` up to desktop in Light, Dark and System modes.

**Status:** Superseded Blazor Server `#components-reconnect-modal` / `reconnect-handler.js` and the separate `/offline-shopping.html` shell were removed in `ARCH-WASM`. Unified WASM connectivity status is implemented in `Phew.Client/Components/Layout/MainLayout.razor` and `ConnectivityService.cs`; physical-device verification of offline freshness and platform consistency is tracked in [`BACKLOG.md`](BACKLOG.md).

### Home v0.7 — HOME-UX-3 (Owner-approved design refinement, implemented locally)

Building on `DESIGN-BASELINE-1` and the approved Calendar visual standard (`CAL-UX-1.5.2`), the owner approved the **Home v0.7** refinement (`HOME-UX-3`), keeping `HOME-NAV-1` adaptive quick navigation while focusing Home exclusively on today and harmonizing surfaces and event presentation with Calendar.

The following `HOME-UX-3` decisions supersede the earlier Home v0.5 (`HOME-UX-2` / `HOME-UX-2.1`) heading, vertical dinner card, Hybrid calendar styling, and remainder-of-week decisions while preserving `HOME-NAV-1` adaptive ranking and local-first semantics:

- **Approved section order:** (1) Existing global application header (`MainLayout.razor`), (2) compact single-row date and week heading (`Måndag 7 december` left, quieter `Vecka 50` right, wrapping naturally on narrow screens), (3) adaptive personal quick navigation (`"Dina snabbval"` with info disclosure), (4) today's dinner (`"Dagens middag"`), (5) today's activities (`"Dagens aktiviteter"`).
- **Compact quick navigation (`HOME-NAV-1` retained, heading refined):** Heading renamed from `"Dina vanligaste sidor"` to `"Dina snabbval"`. Preserves the 4-column layout, `48 × 48 px` softly tinted PHEW! green icon surfaces, Fluent icons, short Swedish labels, browser-local ranking (`quick-nav.js`), and accessible/dismissible info panel (styled with neutral surface rather than green tint).
- **Today's dinner — Approved Option B (`TodaysDinnerCard.razor`):** Compact horizontal card on a neutral content-card surface (`#ffffff` Light / `#262830` Dark) with an interactive contextual menu-status link to `/weekly-menu` aligned right in the section header (`HOME-UX-3.1`: `"Spikad meny →"` in green or `"Preliminär meny →"` in gold/amber, matching `.home-text-link` / `"Kalender →"` with status icon + Fluent `ArrowRight`, `>= 44 px` touch target, natural wrapping, and automatic `quick-nav.js` route tracking). Upper area places a `4:5` portrait-cropped recipe image (`~104–112 px` wide on mobile, `88 px` `< 360 px`) on the left and naturally wrapping full title, compact metadata (`45 min · 4 portioner`), and inline interactive rating (`★ 1,0 (4 röster)` / `☆ Betygsätt`, `>= 44 px` touch target without standalone card border/shadow) on the right; lower area places equal-width `"Laga!"` (primary green) and `"Visa recept"` (secondary neutral) buttons (`>= 44 px` height). Missing images collapse cleanly to single-column text without broken image indicators or oversized placeholders.
- **Action-oriented empty-dinner state (`HomePage.razor`):** When meal data is valid and no recipe is planned for today, displays a neutral softly rounded card with a Fluent `Food` icon, `"Ingen middag planerad"`, `"Vad är ni sugna på idag?"`, and `"Välj rätt i veckomenyn"` / `"Bläddra bland recept"`. Loading and unavailable/failed meal data remain distinct (`"Kunde inte hämta dagens middag"`) and never render as an unplanned meal.
- **Today's activities & remainder-of-week removal (`HomeCalendarSummarySection.razor`, `CalendarEventCard.razor`):** Section renamed from `"Familjens kalender"` to `"Dagens aktiviteter"` with a compact right-aligned `"Kalender →"` link (`>= 44 px` touch target). Removes the duplicated week label, the separate `"Idag · N aktiviteter"` sub-header, and the entire `"Resten av veckan"` disclosure from Home while preserving full week fetching/caching and all Calendar module features. Today's events render inside a single today-tinted grouping container using shared `CalendarEventCard` cards matching `CAL-UX-1.5.2` (continuous `5 px` `FamilyMemberColorPalette` rails, two-line summary, recurrence/reminder/Lokal indicators, inline expanded `FamilyMemberLabel` dots, location, notes, and a lightweight `"Öppna i kalendern →"` link with no direct edit/delete actions on Home). Home always shows all family members and shared events regardless of `/calendar`'s member filter.
- **Calm-day illustration & exact display semantics:** Zero effective family events for today's local date (based on valid online or current-week offline calendar data, including pending local offline events) displays a neutral softly rounded card with a centered theme-appropriate SVG (`/images/illustrations/calm-day-light.svg` or `/images/illustrations/calm-day-dark.svg`, `~190–240 px` wide, decorative `alt=""` `aria-hidden="true"`) above normal Blazor-rendered text (`"En lugn dag idag"` / `"Inga planerade aktiviteter."`). Any timed, all-day, recurring, or pending local event today suppresses the illustration; future-only events permit it; loading or missing/stale calendar data without a valid local snapshot shows an unavailable state rather than a false calm day. Theme selection resolves via `AppThemeService` (`Light`, `Dark`, and `System`) without reload, and `OfflineAssetManifestBuilder` + `sw.js` precache both SVGs into the offline shell cache automatically.

**Implementation & verification status:** Implemented locally in `HomePage.razor`, `QuickNavigationSection.razor`, `TodaysDinnerCard.razor`, `HomeCalendarSummarySection.razor`, `CalendarEventCard.razor`, `CalendarDayCard.razor`, `CalendarDisplayHelper.cs`, `CalendarAndMenuClient.cs`, `OfflineAssetManifestBuilder.cs`, `sw.js`, and `app.css`; automated component/integration/JS tests and headless Edge (Chromium) verification completed; WebKit browser verification unavailable in this Windows environment; physical Android PWA and physical iPhone PWA verification and final owner acceptance remain pending in [`BACKLOG.md`](BACKLOG.md).

### Weekly Menu — MENU-UX-1, MENU-UX-1.1 & MENU-UX-1.2 (Owner-approved design refinement, implemented locally)

Building on `DESIGN-BASELINE-1` and the approved Calendar (`CAL-UX-1.5.2`, `CAL-UX-1.6`) and Home (`HOME-UX-3`, `HOME-UX-3.1`) standards, the owner approved the **Weekly Menu** visual and interaction refinement (`MENU-UX-1`) and its physical-device follow-ups (`MENU-UX-1.1` and `MENU-UX-1.2`), implemented directly in `WeeklyMenuPage.razor`, `WeeklyMenuDayCard.razor`, `FeedbackState.cs`, `ContextualFeedback.razor`, and `app.css`.

The following `MENU-UX-1` / `MENU-UX-1.1` decisions supersede the earlier Weekly Menu layout (large `Vecka X` page heading, full-text previous/next week buttons, always-open pantry card, heavy status pills, bordered day actions, standalone `Recept` action button, thick green left-hand today rail, uppercase day headings, nested dashed empty-day container, prominent amber partial-generation warning banner, and functional emojis) while preserving all existing menu-planning business rules, generation algorithms, save/draft/confirm semantics, and local-first/offline behavior:

- **Page heading & status (`WeeklyMenuPage.razor`):** Sentence-case `h1` `"Veckomeny"` paired with restrained Fluent-icon status indicators (`Spikad` in positive green, `Utkast` in draft amber). When `hasUnsavedChanges` is true, `"Osparade ändringar"` renders in a compact, dedicated secondary row (`.weekly-unsaved-row`) beneath the heading row without reserving permanent vertical space when clean or forcing all status badges onto one crowded line.
- **Calendar-inspired week navigation:** Reuses `.calendar-week-nav` (`44 × 44 px` Fluent `ChevronLeft`/`ChevronRight` buttons with `aria-label="Föregående vecka"` / `"Nästa vecka"`, centered `"Vecka X, YYYY"` and `CalendarDisplayHelper.FormatCompactDateRangeSwedish` date range, plus `"Denna vecka"` return button when viewing another week) with existing unsaved-change guards intact.
- **Context-sensitive action hierarchy & additional actions:** Lightweight toolbar without an enclosing card. Keeps `Föreslå meny` (`Sparkle`, replacing `"Generera"` per `MENU-UX-1.2`), `Inköpslista` (`Cart`), and the compact `44 × 44 px` ellipsis button (`Fler åtgärder` -> `Återställ sparad version` with `ArrowUndo`, `Återställ standardkategorier` with `ArrowUndo`, `Rensa veckomeny` with `Delete`) in stable relative positions across states. Prioritizes `Föreslå meny` when unplanned/empty, `Spika veckomenyn` + `Spara utkast` in draft with meals/edits, `Spara ändringar i spikad meny` when confirmed with unsaved changes, and `Inköpslista` as primary green when confirmed and clean. Removes `white-space: nowrap` from action buttons to permit natural wrapping at narrow widths and enlarged text.
- **Compact Ingredients at home:** Borderless Calendar-filter-inspired disclosure row (`Ingredienser hemma` with Fluent `Food` icon, 1-line summary `"Inga angivna"` or `"Kyckling · Köttfärs"` with `+{N}` overflow, and chevron) expanding into a softly rounded neutral surface (`#f2efe7` Light / `#1c1d22` Dark) with removable ingredient chips and inline input + `44 × 44 px` `+` add button (`Lägg till ingrediens`). Hides Chromium's misleading `::-webkit-calendar-picker-indicator` dropdown triangle on `.pantry-input` while preserving `<datalist id="pantry-known-ingredients">` typing suggestions.
- **Approved D2 compact day cards & MENU-UX-1.1 / 1.2 polish (`WeeklyMenuDayCard.razor`):** Coherent softly rounded cards (`#ffffff` Light / `#262830` Dark; `#e9f2eb` Light / `#1e2622` Dark with subtle green border and `"Idag"` indicator for today, removing the old left accent rail). Compact vertical padding (`8–12 px`) and gaps (`4–6 px`) with non-overlapping `44 × 44 px` touch targets on header controls, portion `-`/`+` buttons, and day actions. Sentence-case day headings (`Måndag 7 december`), lightweight `[Tag] N [Chevron]` category disclosure (transparent/neutral without heavy green circle), and `ReOrderDotsVertical` drag/reorder handle. Horizontal recipe row with portrait `4:5` thumbnail (`78 px` mobile, `72 px` `< 360 px`, `88 px` `>= 680 px`) and full naturally wrapping title with a non-shrinking trailing `ChevronRight` flex slot (never wrapping onto an independent line) both linking directly to `/recept/{id}` (removing the redundant `Recept` button, keeping `tabindex="-1"` `aria-hidden="true"` on the image link for a single keyboard tab stop), compact `Clock` + rating metadata, rounded pill `ServingAdjuster` (`[ −  N  + ]` with `32 × 32 px` visible circles inside `44 × 44 px` non-overlapping touch targets), and borderless active-accent `Slumpa` (`ArrowShuffle`) | `Byt` (`ArrowSwap`) actions (`>= 44 px` height, using `var(--rb-accent)` when active and muted disabled styling when unavailable).
- **Category-selector contrast & empty-day surfaces:** Unselected category chips in Dark mode use readable primary foreground (`#fafafa`) on `#2c2e38` with `#424656` border (distinct from selected green state + `Checkmark` and `:disabled` state), and `.category-dot` adds a subtle contrasting ring so dark dots like `Soppor & Grytor` remain visible. Ordinary empty days use the neutral grouping surface (`#f2efe7` Light / `#1c1d22` Dark; today retains `#e9f2eb` / `#1e2622`) with `"Ingen middag vald"`, `Slumpa` (`ArrowShuffle`), and `Välj recept` (`Add`), with no nested dashed container.
- **Approved generation feedback Option C (`FeedbackState`, `ContextualFeedback`, `WeeklyMenuPage.razor`):** Inline dismissible feedback after generation with scoped Weekly Menu typography (`.rb-feedback-title` `600` weight primary text; `.rb-feedback-message` `400` weight secondary text): positive success for full generation (`"Alla 7 middagar är planerade."`), calm neutral `FeedbackSeverity.Info` for partial generation (`"X av 7 middagar planerade"` + natural Swedish singular/plural `"En dag saknar matchande recept."` / `"Två dagar saknar matchande recept."`), proportionate warning for zero matches (`"Inga matchande recept hittades."` / `"Prova att ändra kategorierna eller välja recept manuellt."`), and error treatment for technical failures (`"Veckomenyn kunde inte genereras. Försök igen."`). Local `"Inga matchande recept"` note appears on an empty day only when `Day.StatusMessage` is populated by the actual generation result, never on intentionally empty days.
- **Explicitly excluded:** Recipe-picker modal redesign (`Välj middag` / `RecipePickerModal`) and dedicated desktop layout optimization remain separate future tasks.

**Implementation & verification status:** `MENU-UX-1`, `MENU-UX-1.1`, and `MENU-UX-1.2` implemented locally and verified with automated bUnit/.NET/JS tests and cache-free headless Edge (Chromium) across `320`–`1280 px` viewports and Light/Dark themes; WebKit verification unavailable on Windows; physical Android PWA, physical iPhone PWA, and final owner acceptance remain pending in [`BACKLOG.md`](BACKLOG.md).

### Shopping Suggestion Dialog — MENU-UX-2 & MENU-UX-2.1 (Owner-approved design refinement and polish, implemented locally)

Building on `DESIGN-BASELINE-1` and the approved Weekly Menu (`MENU-UX-1.2`), the owner approved the visual and interaction refinement of the Shopping Suggestion dialog (`Inköpsförslag`, `MENU-UX-2`) and its physical-device follow-up polish (`MENU-UX-2.1`), implemented directly in `WeeklyMenuShoppingPreview.razor`, `ShoppingImportQuantityModeControl.razor`, `ShoppingImportPreviewRow.razor`, and `app.css`:

- **Compact dialog header, week context & semantic status (`WeeklyMenuShoppingPreview.razor`):** Replaces the oversized combined heading and emoji badges with a compact `18 px` `"Inköpsförslag"` heading paired with a Fluent `Cart` icon, the existing `.weekly-status-indicator` (`CheckmarkCircle` + `"Spikad"` using `var(--weekly-status-confirmed, var(--rb-accent))` — `#174638` Light / `#8bcb91` Dark — or `Edit` + `"Utkast"` using `var(--weekly-status-draft, var(--rb-accent-gold))`, ensuring consistent semantic status color outside `.weekly-menu-page`), a `44 × 44 px` Fluent `Dismiss` close button, and compact secondary week/date context (`Vecka X, YYYY · D–D månad` via `CalendarDisplayHelper.FormatCompactDateRangeSwedish`, preserving cross-month and cross-year handling).
- **Planned-meal disclosure:** Lightweight full-width disclosure row (`>= 44 px` height, Fluent `ChevronDown` on the right, collapsed by default) expanding inline into the dialog's single scroll region with subtle separators and naturally wrapping `DayName` + `RecipeTitle · PlannedServings ServingsUnit` rows so long titles and varying meal portion counts remain readable without a rigid 3-column table or nested scrollbars.
- **Quantity-import mode (`ShoppingImportQuantityModeControl.razor`):** Replaces the enclosing card box with a borderless `"Mängder"` heading (plus `.visually-hidden` description clarifying quantities and units) and a segmented control (`"Utan mängder"` / `"Med mängder"`, `min-height: 44 px`) with distinct selected and readable unselected states, preserving all aggregation, mode-specific counts, and per-item override semantics.
- **Compact selection summary, lightweight bulk actions & quantity-control instruction (`MENU-UX-2.1`):** Borderless summary row (`N varor att lägga till · M redan tillagda`), borderless contextual bulk actions matching Weekly Menu's `Slumpa`/`Byt` pattern (`Checkmark` + `"Markera endast nya"` without redundant count, `Dismiss` + `"Avmarkera alla"`, `>= 44 px` height, `var(--rb-accent)` when enabled and muted disabled state), and clear secondary helper text (`"Avmarkera det ni redan har hemma. Tryck på vågen för att inkludera eller ta bort mängden."`) directly above the list.
- **High-density calm ingredient list & Dark-mode separators (`ShoppingImportPreviewRow.razor`):** Coherent list container (`--rb-bg-card`) with `1 px` separators (`#383940` in Dark mode for clear scanning against `#202024`, `--rb-border-subtle` `#e5e0d4` in Light mode) and `>= 48 px` single-line row height (`44 × 44 px` label hit area and `44 × 44 px` right-side `Scales` quantity button; grouped `N förekomster` button placed outside `<label>` to avoid nested interactive elements). Neutral row surfaces keep 50+ selected items calm, unchecked items remain clearly readable rather than looking disabled, active vs inactive vs unavailable quantity-control states are visually distinct, and already-added items display a quiet `"Redan tillagd"` secondary label.
- **Fixed compact footer, modal scrolling & shared-component compatibility:** Single scrollable `.weekly-shopping-preview-body` between the fixed header and compact footer (`"Lägg till i inköpslistan (N)"` with Fluent `Cart` icon + lightweight `"Avbryt"` text button, `>= 44 px` touch targets, `env(safe-area-inset-bottom)` clearance), preserving `8` initially visible complete ingredient rows at `390 × 844` (`13` when scrolled) across Light, Dark, and System themes and Android/iOS PWA targets while maintaining compatibility with `RecipeShoppingPreviewModal`.

**Implementation & verification status:** Implemented locally and verified with `969` `.NET` tests, `74` JS tests, and cache-free headless Edge (Chromium) across `320`–`1280 px` viewports and Light/Dark themes; WebKit verification unavailable on Windows; physical Android PWA, physical iPhone PWA, and final owner acceptance remain pending in [`BACKLOG.md`](BACKLOG.md).

### Recipe Picker Refinement — MENU-UX-3 & MENU-UX-3.1 (Owner-approved design direction and final polish, implemented locally)

Building on `DESIGN-BASELINE-1` and the approved Weekly Menu (`MENU-UX-1.2`) and Shopping Suggestion (`MENU-UX-2.1`) standards, the owner approved the **Recipe Picker** refinement (`MENU-UX-3`) and its physical-device follow-up polish (`MENU-UX-3.1`), implemented directly in `RecipePickerModal.razor`, `RecipePickerCard.razor`, `WeeklyMenuDayCard.razor`, `WeeklyMenuPage.razor`, `ShoppingListApiDtos.cs`, `ShoppingListApiEndpoints.cs`, `recipe-picker.js`, and `app.css`:

- **Compact two-level dialog header:** Displays `"Välj middag"` (`18 px`, `700` weight) with secondary target-day date (`"Måndag 7 december"`, including year when `TargetDate.Year != ReferenceDate.Year`, derived from `Day.Date` via `CalendarDisplayHelper.FormatDayHeadingSentenceCase`) and a `44 × 44 px` Fluent `Dismiss` close button.
- **Search & stable Favorites hierarchy (`MENU-UX-3.1`):** Compact search input with Fluent `Search` icon, `"Sök recept…"` placeholder, accessible search-scope description (`aria-describedby`), clear-search button (`"Rensa sökning"`), and adjacent `44 px`-tall `"Favoriter"` pill (`Star` in `--rb-accent-gold`). The Favorites pill reserves the `16 × 16 px` `.recipe-picker-favorites-check` slot (`aria-hidden="true"`, `opacity: 0` when inactive, `opacity: 1` when active) with constant `font-weight: 600` so toggling the filter produces `0.0 px` layout shift on both the button and search field without rigid pixel widths. Opening on mobile/coarse-pointer devices focuses the dialog container (`.recipe-picker`) rather than the search input so the software keyboard does not obscure the recipe grid; desktop fine-pointer retains search-input focus.
- **Simplified progressive category disclosure (`MENU-UX-3.1`):** Replaces the permanent `"Kategorier |"` prefix with a collapsed-by-default `44 px` disclosure row showing `[Filter] Alla kategorier [Chevron]` (`aria-label="Kategorier: …"`) when no category is selected and `[Filter] [CategoryDot] <Kategori> [Chevron]` when a category is active, expanding inline into `.day-category-option` chips (`Alla kategorier` + user-defined categories with `.category-dot` and `Checkmark`).
- **Image-led two-column browsing, rating typography & card hierarchy (`MENU-UX-3.1`):** Retains the two-column grid on mobile (`repeat(2, minmax(0, 1fr))` down to `320 px`, single-column fallback `<= 300 px`), `16:10` landscape recipe images (`object-fit: cover`, Fluent `Food` placeholder when missing), `"Planerad"` pill (`Checkmark`) top-left with restrained green card outline when matching the target day's recipe, and reorganized card metadata: (1) image, (2) naturally wrapping Swedish title (`13.5 px`, `overflow-wrap: break-word; word-break: normal; hyphens: auto`, no line-clamp truncation), (3) `Clock` duration (`TotalMinutes`) + `·` + `Star` family rating (harmonized with Weekly Menu: numerical rating in `var(--rb-text-primary)` `600` weight, subordinate `(N)` vote count in `var(--rb-text-muted)` `400` weight, or `"Inga betyg"` in muted `400` weight when unrated), (4) `People` servings, with category rows removed from cards.
- **Zero-result count suppression, context-aware empty states & compact footer (`MENU-UX-3.1`):** Suppresses the visible result counter when `filteredRecipes.Count == 0` so `"0 recept"` is not duplicated above the contextual empty state (`role="status"`). Replaces emoji empty states with Fluent icons and state-specific Swedish copy/actions (`"Inga recept hittades"` / `"Rensa sökning"`, `"Inga matchande favoriter"` / `"Visa alla recept"`, `"Inga recept i det här urvalet"` / `"Rensa filter"`, `"Inga recept matchar ditt urval"` / `"Rensa sökning och filter"`, and `"Det finns inga sparade recept ännu."`). Compact fixed footer (`env(safe-area-inset-bottom)`) displays `"Ingen middag"` + borderless `"Avbryt"` (`>= 44 px` height) when a recipe is planned, and only `"Avbryt"` when the day is empty or `AllowClear` is `false`.
- **Light/Dark surface hierarchy & compatibility:** Scopes `--rp-dialog-bg`, `--rp-control-bg`, and `--rp-card-bg` (`#faf9f5` / `#f2efe7` / `#ffffff` Light; `#141416` / `#1c1d22` / `#262830` Dark) on `fluent-dialog.recipe-picker-dialog` without altering global tokens or `ShoppingListPage` (`AllowClear="false"`).

**Implementation & verification status:** Implemented locally and verified with `974` `.NET` tests, `77` JS tests, and cache-free headless Edge (Chromium) across `320`–`1280 px` viewports and Light/Dark themes; WebKit verification unavailable on Windows; physical Android PWA, physical iPhone PWA, and final owner acceptance remain pending in [`BACKLOG.md`](BACKLOG.md).

### Recipe Overview, Category Management & Navigation Consolidation — RECIPE-UX-1 (Owner-approved design direction, implemented locally)

Building on `DESIGN-BASELINE-1` and the approved Recipe Picker (`MENU-UX-3.1`), Shopping List (`SHOP-UX-1.1`), and To-Do (`TODO-UX`) patterns, `RECIPE-UX-1` consolidates Recipe sub-features under `Recept` and redesigns `RecipeListPage.razor`, `RecipeCard.razor`, `CategoriesPage.razor`, `NavMenu.razor`, and `app.css`:

- **Main navigation consolidation (`NavMenu.razor`):** Removes `Favoriter`, `Kategorier`, and `Importera recept` as top-level navigation entries, retaining the 4-group structure (`Hem`/`Kalender`, `Veckomeny`/`Recept`, `Inköpslista`/`Att göra`, `Inställningar`/`Säkerhetskopia`). `NavMenu` highlights `Recept` across all recipe subpages (`/recipes`, `/recept`, `/favorites`, `/favoriter`, `/categories`, `/kategorier`, `/import`, `/importera`, details, edit, cooking mode). `/favorites` and `/favoriter` resolve directly in `RecipeListPage.razor` with `LocationChanged` synchronization and zero duplicate history entries.
- **Recipe Overview header, search & Favorites (`RecipeListPage.razor`):** Compact header (`"Recept"`, singular/plural `"1 sparat recept"` / `"{N} sparade recept"`, primary green `"Importera recept"` with `ArrowDownload` icon, and borderless `44 × 44 px` `…` overflow menu for `"Nytt recept"` and `"Hantera kategorier"`). Search row (`"Sök recept…"`) sits beside the layout-stable `44 px` `"Favoriter"` pill (`0.0 px` width shift via reserved `Checkmark` slot), combining seamlessly with search, category, rating, and sorting.
- **Progressive filter disclosure & result toolbar (`RECIPE-UX-1.1` / `1.2`):** Collapsed-by-default `[Filter] Alla kategorier [Chevron]` row summarizes active category (with `.category-dot`) and active rating filter on a second line without expanding. Expanding reveals compact rounded Recipe-Picker-harmonized category chips with discreet counts and `44 × 44 px` touch targets (rendering `Checkmark` only when selected without reserving space on inactive chips, without a redundant visible `"Kategorier"` heading, and without a dot on `"Alla kategorier"`), a subtle divider, a compact `"Betyg"` row with a PHEW!-styled `UX-POPOVER-1` selection listbox (`Alla betyg`, `5 stjärnor`, `Minst 4 stjärnor`, `Minst 3 stjärnor`, `Obetygsatta`), and contextual `"Rensa filter"` when matching recipes exist (suppressed when a contextual empty state is shown, preserving search, Favorites, and sort). Immediately above the grid sits the conditional `"1 recept"` / `"{N} recept"` counter (rendered only when search, Favorites, category, or rating filters are active; suppressed by default, on sorting alone, and at `0` results) paired with the right-aligned borderless sorting control (`[ArrowSort] Senast skapade [ChevronDown]` in `--rb-accent`) opening a PHEW!-styled `UX-POPOVER-1` listbox matching Shopping List and Todo overflow menus (`--rb-bg-card` surface, `--rb-accent-subtle` + `Checkmark` selection, `Escape`/outside-click/Android Back dismissal via `RegisterLocationChangingHandler` with focus restoration).
- **Two-column mobile cards (`RecipeCard.razor`, `RECIPE-UX-1.1`):** `repeat(2, minmax(0, 1fr))` on mobile down to `320 px` (`auto-fill, minmax(210px, 1fr)` `>= 640 px`) using CSS Grid `subgrid` (`grid-template-rows: subgrid; grid-row: span 5;`) so image, title, duration + rating, portions, and categories align horizontally across each grid row without fixed card heights or JS measurement (reserving category track space only in rows where a neighbor has categories). Includes `16:10` `object-fit: cover` image (Fluent `Food` placeholder when missing), independent `44 × 44 px` favorite toggle (`z-index: 2`, stretched `.recipe-card-link::after` with no nested interactive elements), naturally wrapping Swedish title, no description excerpt, `Clock` + primary-contrast `Star` rating (or `"Inga betyg"`), `People` servings, and discreet `.category-dot` category labels (omitted when empty).
- **Contextual empty states & SVG asset:** Deterministic precedence across State A (empty collection: `/images/illustrations/recipe-empty.svg` at `clamp(120px, 38vw, 152px)`, `alt=""` `aria-hidden="true"`, `"Vad ska vi laga?"`, single primary `"Importera recept"`), State B (no favorites exist: `"Inga favoriter ännu"` / `"Visa alla recept"`), State C (favorites exist but excluded by search/filters: `"Inga matchande favoriter"` / `"Rensa sökning och filter"`), State D (search mismatch: `"Inga matchande recept"` / `"Rensa sökning"`), and State E (category/rating mismatch: `"Inga recept i det här urvalet"` / `"Prova att ändra dina filter."` / `"Rensa filter"`), keeping loading/error/offline states distinct and precaching `recipe-empty.svg` via `OfflineAssetManifestBuilder` + `sw.js`.
- **Category Management (`CategoriesPage.razor`, `RECIPE-UX-1.1` / `1.2` / `1.2.1`):** Dedicated subpage (`← Recept`, `"Kategorier"`, `"1 kategori"` / `"{N} kategorier"`, `"+ Ny kategori"`). Displays existing categories first in one coherent `--rb-bg-card` list surface with `1 px` dividers, color dot, name, `"{N} recept"`, and `44 × 44 px` viewport-aware overflow menu (`Redigera`, destructive `Ta bort` with `ConfirmDialog`). Both `"Ny kategori"` and `"Redigera"` use integrated `--rb-bg-elevated` inline forms with `3 px` `--rb-accent` left stripe, persistent `"Kategorinamn"` / `"Färg"` labels, all 11 circular preset colors + a `28 × 28 px` rounded-square (`6 px` radius) rainbow-gradient custom color swatch (`44 × 44 px` touch target, `aria-label="Välj egen färg"` on `<input type="color">`, displaying the chosen custom color with selected outline and `Checkmark` when active and restoring the rainbow gradient when a preset color is selected), and `"Inga kategorier ännu"` empty state.

### Recipe Detail Page — RECIPE-UX-2 (Owner-approved design direction, implemented locally)

Applying **"Optimize for the context of use, not for density alone"**, `RecipeDetailPage.razor`, `RecipeRatingModal.razor`, and `app.css` replace the dark image-overlay hero and inline administrative toolbar with a calm, family-cookbook presentation:

- **Header & standalone hero (`RecipeDetailPage.razor`):** Top bar pairs `← Recept` with a borderless `44 × 44 px` `…` overflow menu (`UX-POPOVER-1`, `Escape`, outside-tap, and Android Back dismissal via `RegisterLocationChangingHandler`) housing `Redigera`, `Duplicera`, and destructive `Ta bort` (`ConfirmDialog`). Below sits a standalone `16:9` (`max-height: 400 px`) rounded photograph (or Fluent `Food` placeholder) with `RecipeCard`-consistent `44 × 44 px` favorite toggle top-right, followed on the page surface by `.category-dot` categories, naturally wrapping `h1` title, compact metadata (`Clock` total time, `People` base servings, interactive `RecipeRatingBadge`), full description, and primary green `"Börja laga"` CTA (Fluent `Food` icon).
- **Ingredients & servings:** Retains visible PHEW!-styled checkboxes (`22 × 22 px` custom checkbox inside `>= 44 px` full-row `<label>`), `--rb-accent` emphasized quantities/units, ingredient groups, and unchanged checked-item ordering (with strikethrough in place), paired with `44 × 44 px` `ServingAdjuster` controls and `"Lägg till i inköpslistan (N portioner)"` (Fluent `Cart`).
- **Instructions, rating dialog & source footer:** Lightweight `"Instruktioner"` + step count heading above distinct `.step-item` cards (`--rb-bg-card`, `gap: 14 px`, prominent numbered circles) directly on the page surface; `RecipeRatingModal` with `44 × 44 px` close/star targets, Fluent icons, and responsive narrow-width wrapping; and a bottom contextual `"Källa: …"` link with Fluent `Link` icon.

### Home v0.5 — HOME-UX-2 and HOME-NAV-1 (Superseded for Home layout by HOME-UX-3; HOME-NAV-1 adaptive algorithm retained)

The owner has approved the minimalist **Home v0.5** redesign (`HOME-UX-2`) and adaptive personal quick navigation (`HOME-NAV-1`), prioritizing them ahead of `TODO-1C`.

**Historical v0.5 structure (superseded by Home v0.7 above, except header order and `HOME-NAV-1` algorithm):**
1. Existing global application header (`MainLayout.razor` — unchanged).
2. Current date and week number (`Söndag 29 november` / `Vecka 48` in sentence-case Swedish).
3. Personalized quick navigation (`"Dina vanligaste sidor"` with discreet accessible info disclosure).
4. Today's dinner (`"Dagens middag"`).
5. Family calendar (`"Familjens kalender"` in Calendar Hybrid visual language).

**Key decisions (adaptive ranking retained; v0.5 visual layout superseded by `HOME-UX-3`):**
- **Tomorrow's dinner removed:** Home focuses exclusively on today's dinner; tomorrow's meal card and Home-specific tomorrow retrieval are removed completely. Future meals remain in `Veckomeny`.
- **Static shortcut cards removed:** The large `"Snabbval i vardagen"` cards are replaced by a lightweight 4-column horizontal row (`QuickNavigationSection.razor`) directly below the date/week heading, with `~48 × 48 px` softly tinted icon surfaces, consistent Fluent line icons, short Swedish labels, and `>= 44 × 44 px` touch targets without an enclosing card.
- **Adaptive, but predictable (stability must not become stagnation):** Default order for new/unavailable storage is `Inköpslista`, `Kalender`, `Veckomeny`, `Att göra`. The ranking updates only when Home is entered (never while Home is visible), adapts gradually via 14-day exponential decay and 20% relative hysteresis, protects cold-start defaults until meaningful usage (`>= 2.0` for non-defaults), and recovers cleanly from prolonged inactivity (`< 0.1` inactive threshold) so stale historical items never retain positions over active usage.
- **Today's dinner states (v0.5 — superseded by Option B):** Section heading `"Dagens middag"` outside the softly tinted surface with discreet semantic status (`"Spikad meny"` in green or `"Preliminär meny"` in gold/amber), `16:7` compact mobile image ratio when available, equal-width `"Laga!"` and `"Visa recept"` actions, rating interaction, and lightweight `"Visa hela veckomenyn →"` link. Empty state showed `"Ingen middag planerad för idag"`.
- **Home calendar Hybrid presentation (v0.5 — superseded by `HOME-UX-3`):** Reused `CAL-UX-1.1` Hybrid tokens, `"Idag · N aktiviteter"` header, compact event rows with `3 px` left accent, and collapsed-by-default `"Resten av veckan"` disclosure.

## 9. Phased UI strategy & design review roadmap

### Mobile First, Desktop Refined (Approved 3-phase strategy)

1. **Phase 1 — Mobile First Design:** Assess all application pages against the visual baseline and approve their mobile presentation; redesign only where justified. Preserve desktop functionality, accessibility and responsive compatibility throughout this phase. Desktop-specific visual optimization is intentionally deferred. `TODO-UX-1` remains last among active mobile UI redesign projects.
2. **Phase 2 — Desktop Refinement:** After mobile design approval, review and optimize each page for larger screens, including desktop-specific calendar layout improvements.
3. **Phase 3 — Final Design Consistency Audit:** Review the entire application for consistency, accessibility, interaction quality and reusable design patterns.

### Incremental visual consistency initiative

Review Home next, then assess the remaining pages in coordination with `BACKLOG.md`. Classify each page after reviewing its actual mobile presentation:

- **Retain:** Already meets the standard; no changes for their own sake.
- **Harmonize:** Focused adjustments to shared visual patterns, spacing, surfaces, controls or metadata.
- **Reconsider:** Owner-led design discussion where information hierarchy, density or interaction needs meaningful improvement.

For substantial changes, agree on the design before implementation. Verify both themes, responsive behavior and affected interactions, then obtain physical-device approval. Record approved patterns here and implementation/verification status in the backlog. Do not pre-approve redesigns or introduce broad changes during unrelated work. Keep desktop refinement and the final consistency audit as separate phases.

### Page-by-page design inventory

The proposed Minimalist UI Refresh will review the following areas. This is a design inventory, not a committed implementation order or a replacement for `BACKLOG.md`.

- [x] Home (`HOME-UX-3` / Home v0.7 owner-approved design implemented locally, retaining `HOME-NAV-1` adaptive quick navigation; verified with automated bUnit/.NET/JS tests and headless Chromium/Edge across mobile/desktop viewports, Light/Dark/System themes, and offline Service Worker caching; WebKit verification unavailable on Windows; physical Android PWA and physical iPhone PWA verification and final owner acceptance pending)
- [x] Recipe overview & category management (`RECIPE-UX-1` owner-approved design implemented locally: consolidated `NavMenu` under `Recept`, `/favorites` & `/favoriter` handled directly in `RecipeListPage` with `LocationChanged` sync, compact `"Recept"` header + `"Importera recept"` + `44 × 44 px` `…` menu, search + layout-stable `"Favoriter"`, collapsed-by-default category & rating disclosure, Swedish-locale sorting with `0 recept` suppression, `16:10` two-column mobile `RecipeCard` grid without nested interactive elements, States A–E empty states with precached `/images/illustrations/recipe-empty.svg`, and redesigned `CategoriesPage` coherent list surface with inline create/edit and `44 × 44 px` color/overflow targets; verified with automated `.NET`/JS tests and cache-free headless Edge across `320`–`1280 px` and Light/Dark themes; WebKit unavailable on Windows; physical Android PWA, physical iPhone PWA, and final owner acceptance pending)
- [x] Recipe details (`RECIPE-UX-2` & `RECIPE-UX-2.1` owner-approved design and refinements implemented locally: `← Alla recept` reusing Todo's `todo-back-btn` pattern (shared with `CategoriesPage`) + `44 × 44 px` `…` overflow menu, standalone `16:9` photo with `44 × 44 px` favorite toggle, surface-based categories/title/metadata/description + `"Börja laga"` CTA, lightweight borderless `RecipeRatingBadge` with trailing `ChevronRight` (`>= 44 px`), visible PHEW! ingredient checkboxes preserving item order with `--rb-accent` quantities, `--rb-checkbox-border` Dark-mode contrast (`>= 3:1`, `5.21:1`/`5.69:1`), scoped `-webkit-tap-highlight-color: transparent` / `user-select: none` on ingredient rows/labels without disabling focus-visible, and `44 × 44 px` `ServingAdjuster`, distinct `.step-item` instruction cards, compact single-row-at-390px `RecipeRatingModal` list surface with `44 × 44 px` star targets and responsive narrow-width fallback, restrained top/header vertical spacing, and bottom `"Källa: …"` link; verified with automated `.NET`/JS tests and cache-free headless Edge across `320`, `390`, `430`, `1280 px` and Light/Dark themes; WebKit unavailable on Windows; physical Android PWA, physical iPhone PWA, and final owner acceptance pending)
- [x] Recipe creation and editing (`RECIPE-UX-3` & `RECIPE-UX-3.1` mobile-first Recipe Editor UX modernization and refinement implemented locally: compact progressive-disclosure ingredient rows in `RecipeIngredientEditor` / `RecipeIngredientRow` showing drag handle, Recipe-Details-harmonized summary (`--rb-accent` quantity/unit via `.recipe-ingredient-qty` + normal-weight ingredient name), and harmonized lightweight transparent `44 × 44 px` `…` trigger (matching Todo/Shopping without sticky mobile hover); expanding one row at a time inline immediately reveals all five fields (`Mängd`, `Enhet`, `Råvara *`, `Kommentar`, `Beredning`) without a nested `Fler fält` toggle plus `Klar` collapse action; subtle accent-tinted ingredient section headers preserving drag-and-drop and empty-section feedback; compact readable instruction step cards in `RecipeInstructionEditor` / `RecipeInstructionRow` showing step number, optional section heading when present, readable preview text, and lightweight `…` trigger, expanding one step at a time inline with `Sektionsrubrik (valfritt)`, auto-growing `FluentTextArea` (`phew.autoResizeInstructionTextareas`), and `Klar` collapse control; compact responsive two-column `Grunduppgifter` metadata grid (`Förberedelsetid` + `Tillagningstid`, `Portioner` + `Portionsenhet` with single-column fallback below `320 px`) and auto-growing `Beskrivning` textarea reusing `phew.autoResizeInstructionTextareas`; sticky mobile bottom save bar (`Avbryt` + `Spara ändringar` at `z-index: 80` with `env(safe-area-inset-bottom)` and bottom padding on `.recipe-edit-sections`, with closed `.ingredient-row-menu-anchor` kept out of elevated stacking and `cooking-helper.js` contextual menu viewport bounds clamped above the fixed save bar); `16:10` bounded recipe image preview with grouped actions; and preserved `InstructionStep.GroupHeader` round-trip in `RecipeEditPage`; verified with `1010` `.NET` tests and `86` JS tests; live browser and physical Android/iPhone PWA verification pending)
- [x] Cooking mode (`RECIPE-UX-4` owner-approved focused working mode implemented locally: global header/navigation hidden via `:has(.cooking-mode-container)` preserving safe-area insets, compact local header with `PHEW!` logo and `Avsluta` (`>= 44 px`), wrapping recipe title, live wake-lock status pill (`Skärmen hålls vaken` / `Skärmlås ej aktivt`) and `Ingredienser (N)` trigger, `Steg X av Y` + `%` with solid `--rb-accent` progress bar, single rounded step card with `22–24 px` readable text and circular step badge inside a scrollable content area, fixed side-by-side `54 px` bottom bar (`Föregående`, `Nästa steg` / `Klart!`), and full-screen Option B `Ingredienser` overlay with `ServingAdjuster`, `44 px` PHEW! ingredient checklist, `Tillbaka till steget`, `Escape`/focus management, and `RegisterLocationChangingHandler` Back dismissal preserving step, checked state, and scaled portions; verified with `1000` `.NET` tests, `85` JS tests, and cache-free headless Edge at `390 × 844` in Light and Dark themes; WebKit unavailable on Windows; physical Android PWA, physical iPhone PWA, and final owner acceptance pending)
- [ ] Recipe import
- [x] Favorites (consolidated into Recipe overview in `RECIPE-UX-1`)
- [x] Weekly menu (`MENU-UX-1`, `MENU-UX-1.1` & `MENU-UX-1.2` owner-approved design and polish implemented locally: Calendar-inspired week nav, state-dependent action hierarchy with `"Föreslå meny"`, compact `Ingredienser hemma` disclosure, D2 compact day cards with `4:5` thumbnails, direct recipe image/title links with trailing `ChevronRight` flex slot, rounded pill `ServingAdjuster` with `44 × 44 px` touch targets, lightweight `[Tag] N [Chevron]` category toggle, active-accent `Slumpa` (`ArrowShuffle`) / `Byt` (`ArrowSwap`), compact neutral empty days, and Option C generation feedback; `MENU-UX-2` & `MENU-UX-2.1` Shopping Suggestion dialog (`Inköpsförslag`) implemented locally with compact header, semantic `Spikad`/`Utkast` status colors, week context, planned-meal disclosure, segmented `"Mängder"` control, borderless contextual bulk actions, quantity-control helper sentence, `#383940` Dark-mode separators, `48–49 px` coherent ingredient rows exposing `8` rows on initial open at `390 × 844`, `>= 44 px` touch targets, and fixed compact footer; `MENU-UX-3` & `MENU-UX-3.1` Recipe Picker (`Välj middag`) implemented locally with compact two-level header + target-day date, `"Sök recept…"` + layout-stable `"Favoriter"`, simplified collapsed-by-default category disclosure (`[Filter] Alla kategorier` / `[Filter] [Dot] <Kategori>`), `16:10` two-column cards with `"Planerad"` badge, naturally wrapping titles, duration + primary-contrast family rating + servings metadata, zero-result count suppression with context-aware empty states, and compact `"Ingen middag"` / `"Avbryt"` footer; verified with automated bUnit/.NET/JS tests and cache-free headless Edge across `320`–`1280 px` and Light/Dark themes; WebKit unavailable on Windows; physical Android PWA, physical iPhone PWA, and final owner acceptance pending)
- [x] Shopping list (`SHOP-UX-1` & `SHOP-UX-1.1` owner-approved mobile-first Shopping List & Shopping Mode redesign and visual refinement implemented locally: compact header (`Inköpslista`, semantic remaining/completed count, `Handla` primary action + `…` overflow menu with destructive `Töm hela listan`), lightweight borderless add-item area preserving the intentional `T.ex. 1,5 l mjölk` placeholder (communicating item, quantity, unit, and format without extra vertical help text), `44 × 44 px` `+` button, borderless `Från recept` / `Från veckomeny` contextual actions using `var(--rb-accent)` foreground (harmonized with Weekly Menu `Slumpa`/`Byt`), natural sentence-case section headings (`Att handla`, `Klart (N)`) matching Home typography, coherent `--rb-bg-card` list surface with `#383940` Dark-mode / `--rb-border-subtle` Light-mode dividers, `46 px` ordinary row height (`12` visible items on initial load at `390 × 844`, `15` in Shopping Mode), `>= 44 × 44 px` touch targets, inline `quantity + unit` emphasis in `--rb-accent` matching `WeeklyMenuShoppingPreview`, checkbox-free tap-to-complete / tap-to-restore row interaction model, Fluent drag handle & overflow menu (`Flytta upp`, `Flytta ned`, `Redigera`, `Ta bort`), integrated inline editing surface (`--rb-bg-elevated` with restrained `3 px` left accent indicator, persistent `Vara` / `Mängd` / `Enhet` labels without redundant `Mängd`/`Enhet` placeholders, primary `Spara`, and borderless `Avbryt`), subordinate `Klart (N)` section with borderless `Rensa klara`, cardless Shopping Mode (`Handlingsläge`) header (`Inköpslista`, remaining count, borderless `Avsluta` with `aria-label="Avsluta handlingsläge"`, and suppressed `Att handla` heading), compact floating Undo toast, and distinct empty/all-completed states using transparent theme-neutral SVG assets `src/Phew.Web/wwwroot/images/illustrations/shopping-empty.svg` (State A: `"Vad behöver ni handla?"`) and `src/Phew.Web/wwwroot/images/illustrations/shopping-completed.svg` (State B: `"Allt är handlat!"` / `"Inget kvar på inköpslistan."`), rendered at `clamp(120px, 38vw, 152px)` with `alt=""` and `aria-hidden="true"` and automatically precached offline via `OfflineAssetManifestBuilder` + `sw.js`; verified with `976` `.NET` tests, `77` JS tests, and cache-free headless Edge across `320`–`1280 px`, Light/Dark themes, and offline/reconnection sync; WebKit unavailable on Windows; physical Android PWA, physical iPhone PWA, and final owner acceptance pending)
- [x] Calendar (`CAL-3`, `CAL-UX-1`, `CAL-UX-1.1` Hybrid and `CAL-UX-1.2` swipe navigation approved on physical Android; `CAL-UX-1.5` / `1.5.1` / `1.5.2` day containers, compact clickable mobile/desktop day axis, two-line card hierarchy & family color rail approved on physical Android; `CAL-UX-1.6` compact expandable filter bar implemented locally and verified in headless Edge at 320, 360, 390, 430 px and 1280×800 desktop in Light/Dark themes and with 8-member family; `CAL-UX-1.6` visually approved on physical Android in Light mode; final physical Dark mode, swipe and filter persistence checks unconfirmed)
- [x] To-do lists (`TODO-UX-1` through `TODO-UX-6`, `TODO-FIX-1` through `TODO-FIX-8`, `TODO-ASSIGN-1`, `TODO-REUSE-1`, `TODO-OFFLINE-1` implemented locally: separate overview (`/todo`, `/att-gora`), detail (`/todo/{ListId}`, `/att-gora/{ListId}`), and archived overview (`/todo/archived`, `/att-gora/arkiverade`) routes with `LocationChanged` synchronization so single-tap and browser/Android Back navigation work across `/todo` and `/todo/archived`; compact header (`Att göra`, `N aktiva listor`, `+ Ny lista` without duplicate header cancel button when create form is open); single-column overview rows with visible drag handles, progress summaries without `0/0` bars, `CheckmarkCircle` + `Alla uppgifter klara`, borderless `44 × 44 px` viewport-aware overflow menus (`z-index: 120` on `.has-open-menu`), and subordinate `Arkiverade listor (N)` entry; detail view with `← Alla listor` (preserving `--rb-accent` without sticky touch-hover color shift), single progress bar, Shopping-List-harmonized quick entry (`Lägg till uppgift…` + `44 × 44 px` `+`), coherent task list (`--rb-bg-card` with `gap: 0` and `border: none; border-radius: 0` on inner rows, uniform `46 px` ordinary single-line row height across first/middle/last rows, `16 px` weight-`500` task titles, `>= 44 × 44 px` touch targets, no visible checkboxes, tap-to-complete/restore with `Ångra` toast, visible drag handles, inline editing with `Spara`/`Avbryt`, subordinate `Klart (N)` container + `Rensa klara`, non-struck-through `Lokal` badge on completed offline tasks); read-only archived empty state (`Inga uppgifter` / `Den här arkiverade listan innehåller inga uppgifter.`); optional family-member assignment (`Tilldela person`) using Calendar's canonical `FamilyMember` identities and `FamilyMemberColorPalette` (full-height `4 px` left-edge color rail + consistent leading alignment + discreet secondary name, `Ingen person` option); reusable lists via `Återställ uppgifter` (preserving IDs/order/assignments) and `Duplicera lista` (new IDs, all incomplete); supplied SVG illustrations (`todo-no-lists.svg`, `todo-empty-list.svg`, `todo-completed.svg`) at `clamp(120px, 38vw, 152px)` with `alt=""` `aria-hidden="true"`; Light & Dark themes; verified with `987` `.NET` tests, `88` JS tests, and cache-free headless Edge across `320`–`1280 px` with touch emulation; WebKit unavailable on Windows; physical Android PWA, physical iPhone PWA, and final owner acceptance pending)
- [ ] Notifications
- [ ] Settings
- [ ] Backup and restore
- [ ] Shared navigation, menus, dialogs and feedback states

Coordinate implementation with the existing backlog. Preserve `TODO-UX-1` as the last active UI project unless the owner changes that priority. Design exploration may proceed independently of implementation order.

## 10. Responsibilities and governance

- **Owner:** Approves design direction, prototypes and production acceptance.
- **Design collaboration:** Develops prototypes, design rationale and reusable patterns with the owner.
- **Hydrogen:** Investigates and implements approved designs; reports deviations, limitations and verification results.
- **Neon (formerly Argon):** Performs independent read-only reviews when requested, including consistency, accessibility and regression risks.

Hydrogen and independent reviewers should consult this document before UI-related work. Do not introduce broad visual changes during unrelated functional tasks. Update this document when the owner approves a new reusable design decision. Record implementation and verification status in `BACKLOG.md`; record technical architecture decisions in `ARCHITECTURE.md`.

## 11. Evolution

- **0.1:** Design foundations and Prototype First workflow.
- **0.2:** Visual Design Standard v1 established from the approved calendar; incremental harmonization and owner-led design visualization workflow. Full token consolidation remains future work.
- **0.3 (proposed):** Reusable component and interaction patterns.
- **1.0 (proposed):** Consolidated design system after page-by-page review and verification.

Version milestones are flexible. Do not invent precise design tokens or mark patterns as approved before they have been reviewed.

> For the chronological history of implemented design milestones and superseded Blazor Server / dual-shell offline experiments, see [`HISTORY.md`](HISTORY.md).
