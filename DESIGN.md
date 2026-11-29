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
- **Mobile First:** Prioritize everyday use on a phone without neglecting tablet and desktop layouts.
- **Functional minimalism:** Simplify presentation, never remove useful functionality merely for aesthetic reasons.

## 3. Brand and color

Preserve the PHEW! name, logo, tagline and established green identity.

| Reference color | Intended role |
| --- | --- |
| `#174638` | Deep brand green |
| `#397B4D` | Primary green accent |
| `#8BCB91` | Light green accent, particularly useful in dark mode |

Use warm off-white surfaces in Light mode and neutral charcoal surfaces in Dark mode. Green should primarily communicate active selections, primary actions or meaningful states rather than decorate every element.

Preserve meaningful semantic colors, including established category colors and warning, error and rating states. Do not communicate state through color alone.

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
- **Forms and dialogs:** Clear labels, validation, predictable focus and explicit confirmation for destructive actions.
- **Empty and loading states:** Concise, helpful and visually calm. Distinguish genuinely empty content from filtered results.
- **Feedback:** Provide meaningful success, error and connection states without unnecessary interruption.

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

### Calendar — CAL-3

The owner has approved a compact, minimalist family member filter with multi-selection, an All/reset action and independent visibility of shared events. Events without assigned participants are treated as shared. Matching uses effective occurrence participants, including recurrence exceptions. Filter preferences are browser-local, with all members and shared events visible by default.

This approval covers the filter concept, not a complete redesign of the calendar. The proposed CAL-UX-1 visual refresh remains a separate design exercise.

### Connection and recovery status — PWA-UX-1

The owner has approved a minimalist reconnection and recovery status pattern (`PWA-UX-1`) built on top of `PWA-RECONNECT-1`:

- **Neutral status surfaces:** Use the existing neutral card surface (`--rb-bg-card`) with minimal border/spacing and no heavy drop shadows or large warning backgrounds.
- **Restrained semantic colors:** Communicate state with a thin 2 px bottom accent line, a compact Fluent UI icon or discreet spinner, and clear Swedish status text — never color alone. Use green (`--rb-accent`) for active recovery (`Återansluter…`, `Återställer sessionen…`), neutral (`--rb-border`, `--rb-text-secondary`) for offline (`Ingen nätverksanslutning`), and muted amber (`--rb-accent-gold`) for failed recovery (`Kunde inte återansluta`) and blocked session expiration (`Sessionen har upphört. Ladda om sidan för att fortsätta.`).
- **Header preservation:** Keep the PHEW! brand header and centered mobile branding visible at all times. Place the status surface in `.app-top-chrome` directly below `.app-mobile-header` on mobile/tablet and at the top of `.app-main` next to `.app-sidebar` on desktop. Reserve zero space when connected (`display: none`).
- **Compact status messaging:** Pair concise primary status text with optional, visually subordinate secondary explanatory text (e.g., offline retry expectation, failure guidance, or specific reload-blocking reasons such as potential loss of unsaved changes).
- **Progressive disclosure of manual recovery actions:** Show no manual buttons during automatic recovery (`retrying`, `paused`, `offline`). Reveal `"Försök igen"` and/or `"Ladda om sidan"` only when automatic recovery stops or is blocked (`failed`, `rejected`).
- **Accessibility and responsive behavior:** Use `role="status"` and `aria-live="polite"` without redundant DOM text mutations during retry loops, maintain `>= 44 × 44 px` touch targets on mobile/coarse-pointer devices, support `prefers-reduced-motion`, preserve safe-area insets, wrap text and action buttons naturally from `320 px` up to desktop in Light, Dark and System modes, and keep manual recovery controls operable (`pointer-events: auto`, `opacity: 1`) while `.app-sidebar`, `.app-mobile-header`, `.app-top-banner` and `.app-content` are locked during disconnection.

**Implementation & verification status:** Implemented in `MainLayout.razor`, `app.css` and `reconnect-handler.js`; verified with Release build (`0` warnings), `1 055` .NET tests, `10` JS unit tests and simulated headless Edge verification across `28` viewport/theme combinations (`320–430 px`, mobile landscape, tablet, desktop; Light, Dark and System). Physical-device PWA verification remains pending.

## 9. Design review roadmap

The proposed Minimalist UI Refresh will review the following areas. This is a design inventory, not a committed implementation order or a replacement for `BACKLOG.md`.

- [ ] Home
- [ ] Recipe overview
- [ ] Recipe details
- [ ] Recipe creation and editing
- [ ] Recipe import
- [ ] Favorites
- [ ] Weekly menu
- [ ] Shopping list
- [ ] Calendar (full visual refresh; CAL-3 filter concept already approved)
- [ ] To-do lists
- [ ] Notifications
- [ ] Settings
- [ ] Backup and restore
- [ ] Shared navigation, menus, dialogs and feedback states

Coordinate implementation with the existing backlog. Preserve TODO-UX-1 as the last active UI project unless the owner changes that priority. Design exploration may proceed independently of implementation order.

## 10. Responsibilities and governance

- **Owner:** Approves design direction, prototypes and production acceptance.
- **Design collaboration:** Develops prototypes, design rationale and reusable patterns with the owner.
- **Hydrogen:** Investigates and implements approved designs; reports deviations, limitations and verification results.
- **Argon:** Performs independent read-only reviews when requested, including consistency, accessibility and regression risks.

Hydrogen and Argon should consult this document before UI-related work. Do not introduce broad visual changes during unrelated functional tasks. Update this document when the owner approves a new reusable design decision. Record implementation and verification status in `BACKLOG.md`; record technical architecture decisions in `ARCHITECTURE.md`.

## 11. Evolution

- **0.1:** Design foundations and Prototype First workflow.
- **0.2 (proposed):** Visual language, typography, spacing and semantic tokens.
- **0.3 (proposed):** Reusable component and interaction patterns.
- **1.0 (proposed):** Consolidated design system after page-by-page review and verification.

Version milestones are flexible. Do not invent precise design tokens or mark patterns as approved before they have been reviewed.

## Changelog

- **2026-11-29 — 0.1:** Established the initial minimalist design direction, brand references, accessibility goals, Prototype First workflow, approved CAL-3 concept and proposed page-by-page design inventory.
- **2026-11-29:** Documented the approved `PWA-UX-1` Connection and recovery status pattern, implementation and verification status.
