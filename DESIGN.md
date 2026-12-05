# PHEW! — Design System

> Family life, sorted.
>
> **Less noise. More life.**

**Version:** 0.1 — Design foundations  
**Date:** 2026-11-29  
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
3. Create an interactive prototype with representative content and relevant interactions.
4. Review and refine the prototype with the owner.
5. Obtain explicit owner approval before production implementation.
6. Translate the approved design into a focused implementation brief.
7. Implement using existing application architecture and reusable components.
8. Verify behavior, responsiveness, accessibility and both themes; perform physical-device verification where appropriate.
9. Record approved reusable patterns in this document and update the backlog.

Prototypes are design references, not production code. Their sample data and simulated interactions do not establish backend behavior. Preserve existing business rules, data integrity and functionality unless a separate functional change is approved.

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

The following evolving design patterns were established by `CAL-UX-1` and `CAL-UX-1.1` (intended as reusable references rather than rigid universal requirements for every future page):

- **Page heading and primary action:** Concise sentence-case page title (`"Kalender"`) paired alongside the primary action (`"+ Ny händelse"`) in a compact, naturally wrapping header row.
- **Compact period navigation:** Three-part navigation with compact `44 × 44 px` icon buttons on the left/right and centered period title (`Vecka 48, 2026`) plus secondary date interval (`23–29 november`), with a discreet `"Denna vecka"` return control when viewing another week.
- **Lightweight filter sections:** Integrate filters directly on the page background without a surrounding card, separated by subtle horizontal dividers and spacing, with restrained green selection styling, discreet reset control and conditional match count.
- **Flat grouped lists & hybrid grouping:** Use lightweight tinted full-width section headings (sentence-case `Torsdag 26 november`, discreet `"Idag"` indicator, compact right-aligned `+` icon button) and subtly tinted list rows with a narrow muted green left accent strip (`3 px`), keeping spacing between groups larger than spacing between items within a group and keeping empty sections compact.
- **Expandable information rows:** Three-region rows (left tabular time column, center title and secondary metadata, right chevron) where the entire summary row is an accessible button (`aria-expanded`) and expanded details share the same coherent event unit via a subtle top separator rather than a second disconnected card.
- **Secondary metadata:** Present participant summaries (`Saga`, `3 deltagare`, `Gemensam`) and Fluent UI recurrence/reminder icons as calm secondary metadata instead of prominent colored pills or emoji.
- **Empty section and empty detail states:** Concise, calm secondary text distinguishing genuinely empty sections (`"Inga aktiviteter"`) from filtered-out sections (`"Inga aktiviteter för valda filter"`), and `"Ingen övrig information."` when expanded details have no extra metadata.
- **Restrained semantic color usage:** Reserve green primarily for primary actions, selected filters, today indication and focus states, keeping Light and Dark themes equally balanced.

### Connection and recovery status — PWA-UX-1

The owner has approved a minimalist reconnection and recovery status pattern (`PWA-UX-1`) built on top of `PWA-RECONNECT-1`:

- **Neutral status surfaces:** Use the existing neutral card surface (`--rb-bg-card`) with minimal border/spacing and no heavy drop shadows or large warning backgrounds.
- **Restrained semantic colors:** Communicate state with a thin 2 px bottom accent line, a compact Fluent UI icon or discreet spinner, and clear Swedish status text — never color alone. Use green (`--rb-accent`) for active recovery (`Återansluter…`, `Återställer sessionen…`), neutral (`--rb-border`, `--rb-text-secondary`) for offline (`Ingen nätverksanslutning`), and muted amber (`--rb-accent-gold`) for failed recovery (`Kunde inte återansluta`) and blocked session expiration (`Sessionen har upphört. Ladda om sidan för att fortsätta.`).
- **Header preservation:** Keep the PHEW! brand header and centered mobile branding visible at all times. Place the status surface in `.app-top-chrome` directly below `.app-mobile-header` on mobile/tablet and at the top of `.app-main` next to `.app-sidebar` on desktop. Reserve zero space when connected (`display: none`).
- **Compact status messaging:** Pair concise primary status text with optional, visually subordinate secondary explanatory text (e.g., offline retry expectation, failure guidance, or specific reload-blocking reasons such as potential loss of unsaved changes).
- **Progressive disclosure of manual recovery actions:** Show no manual buttons during automatic recovery (`retrying`, `paused`, `offline`). Reveal `"Försök igen"` and/or `"Ladda om sidan"` only when automatic recovery stops or is blocked (`failed`, `rejected`).
- **Accessibility and responsive behavior:** Use `role="status"` and `aria-live="polite"` without redundant DOM text mutations during retry loops, maintain `>= 44 × 44 px` touch targets on mobile/coarse-pointer devices, support `prefers-reduced-motion`, preserve safe-area insets, wrap text and action buttons naturally from `320 px` up to desktop in Light, Dark and System modes, and keep manual recovery controls operable (`pointer-events: auto`, `opacity: 1`) while `.app-sidebar`, `.app-mobile-header`, `.app-top-banner` and `.app-content` are locked during disconnection.

**Implementation & verification status:** Implemented in `MainLayout.razor`, `app.css` and `reconnect-handler.js`; verified with Release build (`0` warnings), `1 055` .NET tests, `10` JS unit tests and simulated headless Edge verification across `28` viewport/theme combinations (`320–430 px`, mobile landscape, tablet, desktop; Light, Dark and System). Physical-device PWA verification remains pending.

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

**Implementation & verification status:** Implemented in `Home.razor`, `QuickNavigationSection.razor`, `TodaysDinnerCard.razor`, `HomeCalendarSummarySection.razor`, `WeeklyMenuService.cs`, `MainLayout.razor`, `App.razor`, `quick-nav.js` and `app.css`; refined in `HOME-UX-2.1` (`Food` utensil icon for `Veckomeny` shortcut, `8 px` separation between info button and expanded panel, compact inline empty-dinner heading row, and `10 px` tighter quick-nav-to-dinner transition). Verified in automated tests, clean Release build and headless Edge across `12` viewport/theme combinations. Final owner acceptance of `HOME-UX-2.1` and physical-device verification remain separate from implementation completion.

## 10. Phased UI strategy & design review roadmap

### Mobile First, Desktop Refined (Approved 3-phase strategy)

1. **Phase 1 — Mobile First Design:** Redesign and approve all application pages for mobile use. Preserve desktop functionality, accessibility and responsive compatibility throughout this phase. Desktop-specific visual optimization is intentionally deferred. `TODO-UX-1` remains last among active mobile UI redesign projects.
2. **Phase 2 — Desktop Refinement:** After mobile design approval, review and optimize each page for larger screens, including desktop-specific calendar layout improvements.
3. **Phase 3 — Final Design Consistency Audit:** Review the entire application for consistency, accessibility, interaction quality and reusable design patterns.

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
- [x] Calendar (`CAL-3`, `CAL-UX-1`, `CAL-UX-1.1` Hybrid and `CAL-UX-1.2` swipe navigation approved on physical Android; physical iOS verification unconfirmed; desktop optimization deferred to Phase 2)
- [ ] To-do lists (`TODO-UX-1` — last among active mobile UI redesign projects)
- [ ] Notifications
- [ ] Settings
- [ ] Backup and restore
- [ ] Shared navigation, menus, dialogs and feedback states

Coordinate implementation with the existing backlog. Preserve `TODO-UX-1` as the last active UI project unless the owner changes that priority. Design exploration may proceed independently of implementation order.

## 11. Responsibilities and governance

- **Owner:** Approves design direction, prototypes and production acceptance.
- **Design collaboration:** Develops prototypes, design rationale and reusable patterns with the owner.
- **Hydrogen:** Investigates and implements approved designs; reports deviations, limitations and verification results.
- **Argon:** Performs independent read-only reviews when requested, including consistency, accessibility and regression risks.

Hydrogen and Argon should consult this document before UI-related work. Do not introduce broad visual changes during unrelated functional tasks. Update this document when the owner approves a new reusable design decision. Record implementation and verification status in `BACKLOG.md`; record technical architecture decisions in `ARCHITECTURE.md`.

## 12. Evolution

- **0.1:** Design foundations and Prototype First workflow.
- **0.2 (proposed):** Visual language, typography, spacing and semantic tokens.
- **0.3 (proposed):** Reusable component and interaction patterns.
- **1.0 (proposed):** Consolidated design system after page-by-page review and verification.

Version milestones are flexible. Do not invent precise design tokens or mark patterns as approved before they have been reviewed.

## Changelog

- **2026-11-29 — 0.1:** Established the initial minimalist design direction, brand references, accessibility goals, Prototype First workflow, approved CAL-3 concept and proposed page-by-page design inventory.
- **2026-11-29:** Documented the approved `PWA-UX-1` Connection and recovery status pattern, implementation and verification status.
- **2026-11-29:** Documented the approved `CAL-UX-1` Minimalist Calendar redesign and its evolving reusable patterns.
- **2026-11-29:** Documented `CAL-UX-1.1` Hybrid calendar visual grouping refinement and updated design principles (hierarchy, visual grouping, spacing, realistic density validation).
- **2026-11-29:** Added the reusable touch gesture principle (`CAL-UX-1.2`): gestures enhance existing navigation without replacing accessible visible controls or interfering with normal scrolling.
- **2026-11-29 (`ARCH-1B`):** Recorded owner approval of `CAL-UX-1`, `CAL-UX-1.1` (Hybrid) and `CAL-UX-1.2` on physical Android (with iOS unconfirmed and desktop optimization deferred to Phase 2), added the 3-phase *Mobile First, Desktop Refined* strategy, added the *Adaptive, but predictable* principle, and recorded `HOME-UX-2` and `HOME-NAV-1` as planned design directions.
- **2026-11-29 (`HOME-NAV-1` & `HOME-UX-2`):** Recorded the owner-approved Home v0.5 design (removal of tomorrow's dinner and static shortcut cards, adaptive quick navigation `"Dina vanligaste sidor"`, today's dinner states, and Calendar Hybrid Home summary) and documented that stability must not become stagnation.
- **2026-11-29 (`HOME-UX-2.1`):** Documented the four Home v0.5 visual polish refinements (`Food` fork-and-knife icon for `Veckomeny`, `8 px` info button-to-panel separation, compact inline empty-dinner heading row, and `10 px` tighter quick-nav-to-dinner vertical spacing).
- **2026-11-29 (`TODO-1B.2B`):** Documented the owner-approved destructive-action and draft interaction principles for To-Do lists (single-task deletion with floating `"Ångra"`, explicit confirmation for `"Rensa klara"` and list deletion, and per-list in-memory quick-add draft isolation).
- **2026-11-29 (`TODO-1B.2B.2`):** Documented the backup data-preservation principle, non-destructive resolution of legacy naming conflicts, and archived task immutability with permitted list-name maintenance.
- **2026-12-05 (`BACKUP-2B`):** Documented the user-facing backup policy principle that restoring long-lived family information does not replace the current shopping list, and updated `BackupPlaceholder.razor` Swedish copy accordingly.
- **2026-12-05 (`OFFLINE-1D`):** Integrated the owner-approved offline shopping UX (`offline-shopping.html`, `offline-shopping.css`, `MainLayout.razor`, `ShoppingPlaceholder.razor`): explicit `"Fortsätt handla offline"` action in `#components-reconnect-modal` when a local snapshot exists, direct offline cold-start fallback, clear initial-online explanation when uninitialized, calm Swedish status/conflict/reset messaging without technical jargon, automatic foreground sync with clear return to full PHEW!, Light & Dark theme parity, and `>= 44 px` touch targets down to `320 px` viewports.
- **2026-12-05 (`OFFLINE-1F.2`):** Simplified the offline shopping UI (`offline-shopping.html`, `offline-shopping.css`, `offline-shopping-app.js`) into a seamless extension of PHEW!: centered `PHEW! / Family life, sorted.` header, live `light`/`dark`/`system` theme inheritance without a separate offline theme switcher, compact `PWA-UX-1`-style status bar (`"Handlar offline"`) with progressive disclosure of manual recovery actions only when needed, removal of redundant permanent offline badges/metadata, high-contrast dark-mode checkboxes (`--checkbox-border`), compact horizontal quick-add down to `320 px`, and consistent most-recently-checked-first `Klart` ordering (`CheckedOrder`) across online and offline views.
- **2026-12-05 (`OFFLINE-1F.3`):** Established the product principle that **offline functionality preserves the ordinary application's visual language and interaction patterns wherever possible**. Replaced the separate offline checkbox-list styling with direct reuse of `/app.css` and the production shopping page's `.app-mobile-header`, `.rb-reconnect-modal` status bar, `.shopping-quick-add-card`, `.shopping-list-card`, `.shopping-row-check-target` row-tap interaction, and `Klart` presentation (omitting server-only drag handles and item menus), and removed manual `"Synkronisera"` / `"Öppna PHEW!"` buttons during normal offline operation.
- **2026-11-29 (`TODO-1B.2C`):** Documented browser-local preference persistence without shared state, reload protection for meaningful drafts, intentional-only focus movement, avoidance of redundant controls, and natural consequence-oriented Swedish dialog wording.
- **2026-12-05 (`CAL-UX-1.3`):** Added the validation-feedback principle under Components and interaction: expected input errors belong next to the relevant field, unexpected operational failures require clear, visible and actionable feedback, and technical diagnostics must remain separate from user-facing messages.
- **2026-12-05 (`FAM-COLOR-1`):** Documented the family member visual identity principle, approved inline expandable color picker interaction in Settings, and recipe rating color dot integration.
- **2026-12-05 (`FAM-COLOR-1.1`):** Updated the Settings family member editing pattern to the unified inline editor (one edit action per collapsed row, local draft for name + color with explicit Save/Cancel, and removal action inside the editing context).
