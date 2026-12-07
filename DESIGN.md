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
- **Forms and dialogs:** Clear labels, validation, predictable focus and explicit confirmation for destructive actions (such as deleting a list or bulk-clearing completed tasks). For single-item task or shopping-list deletion, a floating feedback toast with a single-use `"Ångra"` action provides low-friction recovery; transient per-list quick-add drafts remain isolated to their list in memory while switching lists prompts before discarding meaningful unsaved inline edits.
- **Local-first mutability for unsent offline objects (`OFFLINE-FINAL-1B`):** Anything created locally while offline (`Lokal`) whose creation has not yet been submitted to the server supports local Edit and Delete (plus `"Ångra"` toast recovery in Shopping List and To-Do) using the same UI controls and interaction patterns normally available for that object. Already-submitted/syncing local items, existing server-backed objects, reordering, and recurring calendar operations remain online-only.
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

### Home v0.5 — HOME-UX-2 and HOME-NAV-1 (Owner-approved direction, implemented)

The owner has approved the minimalist **Home v0.5** redesign (`HOME-UX-2`) and adaptive personal quick navigation (`HOME-NAV-1`), prioritizing them ahead of `TODO-1C`.

**Approved mobile-first structure (exact order):**
1. Existing global application header (`MainLayout.razor` — unchanged).
2. Current date and week number (`Söndag 29 november` / `Vecka 48` in sentence-case Swedish).
3. Personalized quick navigation (`"Dina vanligaste sidor"` with discreet accessible info disclosure).
4. Today's dinner (`"Dagens middag"`).
5. Family calendar (`"Familjens kalender"` in Calendar Hybrid visual language).

**Key approved decisions:**
- **Tomorrow's dinner removed:** Home focuses exclusively on today's dinner; tomorrow's meal card and Home-specific tomorrow retrieval are removed completely. Future meals remain in `Veckomeny`.
- **Static shortcut cards removed:** The large `"Snabbval i vardagen"` cards are replaced by a lightweight 4-column horizontal row (`QuickNavigationSection.razor`) directly below the date/week heading, with `~48 × 48 px` softly tinted icon surfaces, consistent Fluent line icons, short Swedish labels, and `>= 44 × 44 px` touch targets without an enclosing card.
- **Adaptive, but predictable (stability must not become stagnation):** Default order for new/unavailable storage is `Inköpslista`, `Kalender`, `Veckomeny`, `Att göra`. The ranking updates only when Home is entered (never while Home is visible), adapts gradually via 14-day exponential decay and 20% relative hysteresis, protects cold-start defaults until meaningful usage (`>= 2.0` for non-defaults), and recovers cleanly from prolonged inactivity (`< 0.1` inactive threshold) so stale historical items never retain positions over active usage.
- **Today's dinner states:** Section heading `"Dagens middag"` outside the softly tinted surface with discreet semantic status (`"Spikad meny"` in green or `"Preliminär meny"` in gold/amber), `16:7` compact mobile image ratio when available, equal-width `"Laga!"` and `"Visa recept"` actions, rating interaction, and lightweight `"Visa hela veckomenyn →"` link. Empty state shows a calm utensil icon, `"Ingen middag planerad för idag"`, and `"Välj rätt i veckomenyn"` / `"Bläddra bland recept"`.
- **Home calendar Hybrid presentation:** Reuses `CAL-UX-1.1` Hybrid tokens without an enclosing card: softly tinted `"Idag · N aktiviteter"` header, compact event rows with `3 px` muted green left accent, tabular time column, participants, location (Fluent `Location` icon), Fluent `ArrowSync`/`Alert` icons (no emojis), compact `"En lugn dag idag"` empty state, collapsed-by-default `"Resten av veckan"` disclosure with day-grouped Hybrid rows, and lightweight `"Öppna kalendern →"` link.

**Next design review:** Home is the next owner-led design discussion under the new visual baseline. The existing Home v0.5 decisions remain in force until replacements are explicitly approved. Its older Hybrid calendar presentation is a candidate for harmonization, not an instruction to copy the full calendar layout.

**Implementation & verification status:** Implemented in `HomePage.razor`, `QuickNavigationSection.razor`, `TodaysDinnerCard.razor`, `HomeCalendarSummarySection.razor`, `MainLayout.razor`, `app.html`, `quick-nav.js` and `app.css`; refined in `HOME-UX-2.1` (`Food` utensil icon for `Veckomeny` shortcut, `8 px` separation between info button and expanded panel, compact inline empty-dinner heading row, and `10 px` tighter quick-nav-to-dinner transition). Final owner acceptance and physical-device verification are tracked in [`BACKLOG.md`](BACKLOG.md).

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

- [x] Home (`HOME-UX-2` and `HOME-NAV-1` implemented in v0.5; physical-device verification pending)
- [ ] Recipe overview
- [ ] Recipe details
- [ ] Recipe creation and editing
- [ ] Recipe import
- [ ] Favorites
- [ ] Weekly menu
- [ ] Shopping list
- [x] Calendar (`CAL-3`, `CAL-UX-1`, `CAL-UX-1.1` Hybrid and `CAL-UX-1.2` swipe navigation approved on physical Android; `CAL-UX-1.5` / `1.5.1` / `1.5.2` day containers, compact clickable mobile/desktop day axis, two-line card hierarchy & family color rail approved on physical Android; `CAL-UX-1.6` compact expandable filter bar implemented locally and verified in headless Edge at 320, 360, 390, 430 px and 1280×800 desktop in Light/Dark themes and with 8-member family; `CAL-UX-1.6` visually approved on physical Android in Light mode; final physical Dark mode, swipe and filter persistence checks unconfirmed)
- [ ] To-do lists (`TODO-UX-1` — last among active mobile UI redesign projects)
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
