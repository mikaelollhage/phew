# PHEW! — Aktiv Utvecklingsbacklogg

**Family life, sorted.**  
**Senast avstämd mot kodbas:** 2026-12-07

> **Syfte:** Detta dokument spårar **endast** aktivt arbete, bekräftade buggar, teknisk skuld, väntande produktbeslut och utestående ägarverifiering.
> - Genomförda projekt, historiska grundorsaker och äldre testsiffror finns i [`HISTORY.md`](HISTORY.md).
> - Långsiktiga utforskande produktidéer finns i [`PROJECT_PLAN.md`](PROJECT_PLAN.md).
> - Teknisk sanning och designprinciper finns i [`ARCHITECTURE.md`](ARCHITECTURE.md) och [`DESIGN.md`](DESIGN.md).

---

## Statusdefinitioner och Arbetsprinciper

Varje punkt nedan bär en uttrycklig status så att *implementerad lokalt*, *automattestad*, *driftsatt* och *fysiskt verifierad av ägaren* aldrig blandas ihop:

- **`Aktiv utredning`** — Bekräftat problem eller beteendeavvikelse som saknar fastställd grundorsak/evidens.
- **`Planerad / Ej påbörjad`** — Godkänt eller prioriterat arbete som ännu inte implementerats.
- **`Blockerad`** — Väntar på föregående verifiering eller beslut.
- **`Produktbeslut återstår`** — Kräver ägarbeslut innan implementation.
- **`Implementerad lokalt (inväntar ägarverifiering)`** — Implementerad i kod och automattestad lokalt; fysisk enhets- eller ägarverifiering återstår.
- **`Driftsatt (inväntar slutlig verifiering)`** — Driftsatt i produktion, men saknar t.ex. iOS-verifiering eller formell ägarstängning.

**Arbetsregler för AI-agenter:**
1. *Prototype First* gäller för större visuella/interaktiva ändringar ([`DESIGN.md`](DESIGN.md)). Mindre buggfixar och avgränsade reparationer kräver ingen prototyp.
2. `TODO-UX-1` tas sist bland aktiva mobila UI-omdesignprojekt.
3. Utöka aldrig offline-skrivning (t.ex. redigering/radering/omordning) utan definierad konflikt- och återhämtningssemantik.
4. Rapportera aldrig historiska testsiffror som aktuella; verifiera alltid mot aktuell kod.

---

## Prioritet 1 — Stabilitet & Offline-UX efter WASM-migrering (`ARCH-WASM-FOLLOWUP`)

| ID / Område | Status | Beskrivning & Acceptanskriterier |
| :--- | :--- | :--- |
| **Krasch vid offline-navigering (Fluent UI JS-isolering)** (`P1`) | `Implementerad lokalt (inväntar ägarverifiering)` | Reproducerad på `/categories` med `TypeError: Failed to fetch dynamically imported module: .../_content/Microsoft.FluentUI.AspNetCore.Components/Components/Label/FluentInputLabel.razor.js?v=4.13.2.25331`. **Grundorsak:** `service-worker-assets.js` genererades aldrig till publicerad `Phew.Web/wwwroot` (saknade `<ServiceWorker>`-item i `Phew.Client.csproj`), så `sw.js` precacheade enbart 23 hårdkodade skalfiler och inga `_content/**/*.razor.js`-moduler eller `_framework/*`-filer. **Åtgärd:** `OfflineAssetManifestBuilder` härleder nu `/service-worker-assets.js` direkt från `Phew.Web.staticwebassets.endpoints.json` (samtliga 32 Fluent UI `.razor.js`-moduler, fingertryckt Fluent UI-CSS, `_framework/*` WASM-körtid och `Phew.Web.modules.json`, exkl. `.map`/`.txt`/Server-skript), `sw.js` precachear dessa fail-safe i batcher och matchar med `{ ignoreSearch: true, ignoreVary: true }`, och `MainLayout.razor` kapslar `@Body` i en `<ErrorBoundary>` med lugn svensk återhämtning. Verifierad mot Release-publicerad app i headless Chrome offline över samtliga 12 rutter + kall offline-omladdning. **Fysisk Android-verifiering återstår** (inkl. PWA-uppdatering och offline/online-växling på riktig enhet). |
| **Enhetlig offline-status på Android och desktop** (`P1`) | `Implementerad lokalt (inväntar ägarverifiering)` | Ägaren observerade att Android visade `"Servern nås inte just nu"` / `"Kunde inte hämta Att göra-listorna från servern nu"` medan desktop visade `"Offline - Sparade sidor fungerar lokalt"`. I `9d1ab85` infördes enhetlig `#wasm-connectivity-banner` i `MainLayout.razor`, separation av nätverksfel och HTTP-fel i `todo-wasm-bridge.js` (`lastError = null` vid nätverksfel) samt automatisk SW-cachehashning (`Phew.Web.csproj` + `Program.cs` + `pwa.js`). **Fysisk Android-verifiering återstår** för att bekräfta att global anslutningsstatus är konsekvent över Android och desktop efter PWA-uppdatering och att moduldatafel hålls separerade. |
| **Offline-färskhet och senast lyckad synk** (`P1`) | `Implementerad lokalt (inväntar ägarverifiering)` | `ConnectivityService.LastSyncedAt` (persisterad i `localStorage['phew.lastSyncedAt']` via `wasm-realtime.js` + `MainLayout.razor`) visar nu `Offline-läge · Senast synkad YYYY-MM-DD HH:MM` baserat på faktisk lyckad synk/snapshot. **Fysisk Android-verifiering återstår**, inklusive bedömning om per-modul-skiljaktigheter i synktid behöver tydligare presentation. |
| **Tyst rutinsynkronisering och layoutstabil anslutningsbanner** (`P1`) | `Implementerad lokalt (inväntar ägarverifiering)` | Fysisk Android-PWA-testning visade att rutinmässiga online-ändringar på Inköpslista och Att göra triggade den gröna `"Ändringar synkroniserade"`-bannern samt att bannern gav märkbart sidhopp på Att göra (~0,5 s). **Grundorsaker:** (1) `ConnectivityService` kopplade internt outbox-/synktillstånd (`IsSyncing`, `PendingCount: 1 -> 0`) direkt till global bannervisning, så varje optimistisk online-mutation, bakgrunds-/SSE-uppdatering och återanslutning utan väntande ändringar visade bannern (och efterföljande SSE-uppdatering på Att göra avbröt dessutom bekräftelsen inom ~0,5 s). (2) `#wasm-connectivity-banner` låg i normalt dokumentflöde inuti `position: sticky`-containern `.app-top-chrome`, vilket skiftade `<main class="app-content">` vid `scrollY == 0` (vanligt på Att göra) medan webbläsarens scroll-förankring dolde skiftet när sidan var nedscrollad (vanligt på Inköpslista). **Åtgärd:** `ConnectivityService` separerar nu internt synktillstånd (inkl. `UnresolvedConflictCount` från Inköpslista, Att göra och Kalender) från användarsynlig bannerpolicy (`BannerState`: `Hidden`/`Offline`/`Error`/`Syncing`/`Synced`), håller rutinmässiga online-mutationer, uppstart och SSE/bakgrundsuppdateringar helt tysta, avfärdar offline-bannern direkt vid återanslutning utan väntande ändringar, visar endast en samlad återhämtningsbekräftelse när alla väntande offline-ändringar över moduler synkats utan fel/olösta konflikter, och renderar transient synkåterkoppling (`is-transient`) ur dokumentflödet (`position: absolute; top: 100%; pointer-events: none`) under `.app-top-chrome` med `0 px` layout-/scrollskifte medan beständiga tillstånd (`is-offline`, `is-error`) förblir i flödet så att sidhuvudets knappar aldrig skymmas. Verifierad med 948 `.NET`-tester, 73 JS-tester samt simulerad headless Chrome CDP-verifiering (mobil 390×844 och desktop 1280×800, ljust och mörkt tema). **Fysisk Android-verifiering återstår.** |

---

## Prioritet 2 — Kvarstående Fysisk Ägarverifiering (Implementerade funktioner)

Dessa funktioner är implementerade i kod och har passerat lokala automatiserade tester/headless-kontroller, men saknar slutförd fysisk enhets- eller ägarverifiering:

### A. WASM-stabilisering (`ARCH-WASM-FOLLOWUP`, commit `9d1ab85`)
- [ ] **Kalender — omedelbar visning av lokalt skapade händelser (`P2`):** `CalendarAndMenuClient.GetCalendarWeekAsync` projicerar nu väntande lokala engångshändelser (`calendar_pending_single_events`) direkt i veckovyn och startsidan. *Verifiera fysiskt:* skapa händelse offline, kontrollera rätt dag direkt, navigera mellan veckor/sidor och starta om appen offline.
- [ ] **Att göra — visuell CSS-paritet på fysisk Android (`P2`):** Ursprunglig `.todo-*`-markup och CSS återställd i `TodoPage.razor`. *Verifiera fysiskt:* kontrollera layout på Android efter PWA-uppdatering.
- [ ] **Inköpslistans `Lokal`-markering (`P2`):** Tydlig `Lokal`-pill och kursiv stil (`.is-local-only`) i `ShoppingListPage.razor`. *Verifiera fysiskt.*
- [ ] **Start-/laddningsindikator (`P2`):** Laddningskortet i `app.html` ersattes med diskret 2 px indikator efter `500 ms`. *Ägarbeslut efter fysisk kontroll:* acceptabel eller ta bort helt?
- [ ] **`OFFLINE-FINAL-1B` — Lokal redigering, radering och `"Ångra"` för osända lokala objekt (`P2`, `Implementerad lokalt (inväntar ägarverifiering)`):** Implementerad med beständig `everSubmitted`-invariant över Inköpslista (redigera mängd/enhet/namn, ta bort obockad/avbockad med `seq`-kompaktering, `"Ångra"`), Att göra (redigera titel/anteckning, ta bort med `set_completed`-kaskad, `"Ångra"`, persisterad `itemMappings` och `BroadcastChannel`) samt Kalender (redigera/radera lokala engångshändelser via `PendingOpId`, delad låsning, per-post flush-uppdatering och `X-Idempotency-Key` vid online-fallback). Omordning, serverbackade objekt och återkommande kalenderhändelser förblir online-exklusiva. *Fysisk Android-verifiering återstår* (flygplansläge: skapa → redigera → radera → `"Ångra"` → omladdning offline → återanslutning utan dubbletter/konflikter).

### B. Tidigare implementerade funktioner som saknar fysisk/formell ägarstängning
- [ ] **`TODO-1B.2C` (Att göra — interaktion, `localStorage`-listval, `Escape`-fokus, livscykel):** Implementerad lokalt (portad till `Phew.Client/Pages/TodoPage.razor`). *Fysisk/webbläsarverifiering återstår — blockerar `TODO-1C`.*
- [ ] **`FAM-COLOR-1.1` / `1.1a` (Enhetlig inline-redigering av familjemedlem):** Implementerad lokalt (portad till `Phew.Client/Pages/SettingsPage.razor`). *Fysisk enhetsverifiering återstår.*
- [ ] **`BUG-1` (Midnattsomslag):** Tidszonsmedveten live-beräkning i `SwedishLocalDateProvider` + `local-date.js`. *Fysisk midnatts- och vilolägesverifiering återstår.*
- [ ] **`MENU-UX-1`, `MENU-UX-1.1` & `MENU-UX-1.2` — Veckomeny-omdesign & slutpolering (Ägargodkänd designriktning, `Implementerad lokalt (inväntar ägarverifiering)`):**
  - *Godkänd design & lokal implementation:* Rubrik `"Veckomeny"` med diskret status (`Spikad`/`Utkast`) samt separat kompakt rad för `"Osparade ändringar"` vid behov, kalenderinspirerad kompakt veckonavigering, kontextstyrd åtgärdshierarki (`"Föreslå meny"` med `Sparkle` / `Spika veckomenyn` + `Spara utkast` / `Inköpslista` + kompakt `…`-meny med `ArrowUndo`/`Delete`), kompakt hopfällbar `"Ingredienser hemma"`-rad (utan missvisande datalist-pil), D2-dagkort med kompakt höjd och icke-överlappande `>= 44 px` tryckytor, lättviktig `[Tag] N [Chevron]`-kategorikontroll, tydlig kategorikontrast i mörkt tema med dot-kontur, `4:5`-receptbild och klickbar titel med dedicerad högerställd `ChevronRight`-plats direkt till `/recept/{id}`, rundad pill-portionsväljare (`[ − N + ]` med `32 × 32 px` synliga cirklar och `44 × 44 px` tryckytor), aktiva `Slumpa` (`ArrowShuffle`) / `Byt` (`ArrowSwap`)-åtgärder i accentfärg, neutralt kompakta tomma dagar (`"Ingen middag vald"`) samt generationsåterkoppling Alternativ C (`FeedbackSeverity.Info` med tydlig titel-/brödtexthierarki och lokal `"Inga matchande recept"`-notis endast när `Day.StatusMessage` finns).
  - *Automatiserade tester:* Passerade `964` `.NET`-tester (inklusive `WeeklyMenuPage` och `ContextualFeedback`-tester i `WasmProductionComponentTests`) och `74` JS-tester.
  - *Chromium-verifiering (cachefri headless Edge):* Verifierad mot lokal `Phew.Web` med isolerad testdatabas och ny temporär webbläsarprofil (`Network.setCacheDisabled`) över `320`, `360`, `390`, `430` och `1280×800`, Ljust och Mörkt tema, noll horisontell overflow, noll överlappande tryckytor, uppmätta slutliga korthöjder (`205,3 px` kort titel, `226,1 px` lång titel, `127,3 px` tom dag) och 7 skärmbilder sparade.
  - *WebKit-webbläsarverifiering:* Ej utförd (ingen WebKit-/Safari-motor tillgänglig i Windows-utvecklingsmiljön).
  - *Fysisk Android-PWA-verifiering:* **Återstår** (förfining `MENU-UX-1.2` inväntar förnyad fysisk Android-kontroll).
  - *Fysisk iPhone-PWA-verifiering (iOS):* **Återstår**.
  - *Slutlig ägaracceptans i produktion:* **Återstår**.
- [ ] **`MENU-UX-2` & `MENU-UX-2.1` — Förfining & slutpolering av inköpsförslagsmodalen (`Inköpsförslag`, Ägargodkänd designriktning, `Implementerad lokalt (inväntar ägarverifiering)`):**
  - *Godkänd design & lokal implementation (`MENU-UX-2` + `MENU-UX-2.1`):* Kompakt rubrik `"Inköpsförslag"` med Fluent `Cart`-ikon, `.weekly-status-indicator` (`CheckmarkCircle`/`Edit` med konsekvent semantisk statusfärg via `var(--weekly-status-confirmed, var(--rb-accent))` / `var(--weekly-status-draft, var(--rb-accent-gold))`), `44 × 44 px` `Dismiss`-stängknapp och kompakt vecko-/datumrad (`Vecka X, YYYY · D–D månad` via `CalendarDisplayHelper.FormatCompactDateRangeSwedish`); lättviktig hopfällbar `"N planerade middagar"`-rad (`>= 44 px`) med naturligt radbrytande dag, full titel och faktiska portionsantal; kantlöst `"Mängder"`-segmentreglage (`"Utan mängder"` / `"Med mängder"`, `min-height: 44 px`) med `.visually-hidden`-beskrivning; kompakt sammanfattning (`N varor att lägga till · M redan tillagda`), kantlösa kontextuella massåtgärder (`Checkmark` + `"Markera endast nya"` utan redundant antal, `Dismiss` + `"Avmarkera alla"`, `>= 44 px`) och förklarande hjälptext (`"Avmarkera det ni redan har hemma. Tryck på vågen för att inkludera eller ta bort mängden."`); sammanhållen ingredienslista (`--rb-bg-card`, `1 px` `#383940`-avdelare i mörkt tema och `--rb-border-subtle` i ljust tema, `48–49 px` enradshöjd, `44 × 44 px` etikett-/vågknapp-tryckytor, ej nästlade knappar i `<label>`, neutrala rader vid markering, tydlig `"Redan tillagd"`-etikett); samt kompakt fast sidfot med Fluent `Cart`-ikon och lättviktig `"Avbryt"`-knapp (`env(safe-area-inset-bottom)`). Bibehåller `8` direkt synliga kompletta ingrediensrader vid `390 × 844` (`13` vid scroll) och bevarar affärs-, aggregerings-, dubblett-, importlogik samt kompatibilitet med `RecipeShoppingPreviewModal`.
  - *Automatiserade tester:* Passerade `969` `.NET`-tester (inklusive `WeeklyMenuShoppingPreview`-tester och `RecipeShoppingPreviewModal_SharedComponentsWorkWithoutRegressions` i `WasmProductionComponentTests`) och `74` JS-tester.
  - *Chromium-verifiering (cachefri headless Edge):* Verifierad mot lokal `Phew.Web` med isolerad testdatabas och ny temporär webbläsarprofil (`Network.setCacheDisabled`) över `320`, `360`, `390`, `430`, `768` och `1280×800`, Ljust och Mörkt tema, noll horisontell overflow, `44 × 44 px` interaktiva tryckytor, verifierad semantisk `Spikad`-färg (`#174638` / `#8bcb91`), `#383940` mörka avdelare, import + blandat nytt/redan-tillagt tillstånd + avbryt, `RecipeShoppingPreviewModal` samt 12 skärmbilder sparade.
  - *WebKit-webbläsarverifiering:* Ej utförd (ingen WebKit-/Safari-motor tillgänglig i Windows-utvecklingsmiljön).
  - *Fysisk Android-PWA-verifiering:* **Återstår** (förnyad fysisk kontroll av `MENU-UX-2.1`).
  - *Fysisk iPhone-PWA-verifiering (iOS):* **Återstår**.
  - *Slutlig ägaracceptans i produktion:* **Återstår**.
- [ ] **`MENU-UX-3` & `MENU-UX-3.1` — Förfining & slutpolering av receptväljaren (`Välj middag`, Ägargodkänd designriktning, `Implementerad lokalt (inväntar ägarverifiering)`):**
  - *Godkänd design & lokal implementation (`MENU-UX-3` + `MENU-UX-3.1`):* Kompakt tvånivårubrik (`"Välj middag"` + mål-dagens veckodag/datum, inkl. år vid årsskifte), `"Sök recept…"` med Fluent `Search`, rensningsknapp, bevarad namn-/ingrediens-/kategorisökning samt mobilvänlig fokusstyrning utan automatiskt tangentbord; direktåtkomlig, layoutstabil `44 px` `"Favoriter"`-knapp med reserverad `Checkmark`-plats (`0,0 px` breddförskjutning vid växling); förenklad hopfälld-som-standard kategorirad (`[Filter] Alla kategorier` resp. `[Filter] [Färgprick] <Kategori>` med `aria-label="Kategorier: …"`) och inline-expanderande `.day-category-option`-chip; `16:10` tvåkolumnskort (`4` fullt synliga kort vid `390 × 844`) med `"Planerad"`-markering, naturligt radbrytande svenska titlar, tillagningstid + familjebetyg i primär läskontrast (`#fafafa` i mörkt tema, `600`-vikt, underordnat röstantal resp. `"Inga betyg"`) + portioner utan kategorirader på korten; undertryckt `"0 recept"`-räknare vid tomt utfall med kontextmedvetna tomma tillstånd och riktade återställningsknappar; samt kompakt fast sidfot med `"Ingen middag"` + `"Avbryt"` (endast `"Avbryt"` för tom dag).
  - *Automatiserade tester:* Passerade `974` `.NET`-tester (inklusive 6 `RecipePickerModal`/`WeeklyMenuDayCard`-tester i `WasmProductionComponentTests`) och `77` JS-tester (inklusive 3 tester i `recipe-picker.test.js`).
  - *Chromium-verifiering (cachefri headless Edge):* Verifierad mot lokal `Phew.Web` med isolerad testdatabas och ny temporär profil (`Network.setCacheDisabled`) över `320`, `360`, `390`, `430`, `768` och `1280×800`, Ljust och Mörkt tema, noll horisontell overflow, `>= 44 px` tryckytor, exakt `0,00 px` layoutförskjutning på `"Favoriter"` och sökfält vid `320 px` och `390 px`, verifierad mörk betygskontrast (`rgb(250, 250, 250)`, `600`), och 11 `MENU-UX-3.1`-skärmbilder sparade.
  - *WebKit-webbläsarverifiering:* Ej utförd (ingen WebKit-/Safari-motor tillgänglig i Windows-utvecklingsmiljön).
  - *Fysisk Android-PWA-verifiering:* **Återstår** (förnyad fysisk kontroll av `MENU-UX-3.1`).
  - *Fysisk iPhone-PWA-verifiering (iOS):* **Återstår**.
  - *Slutlig ägaracceptans i produktion:* **Återstår**.
- [ ] **`UX-DESKTOP-1` — Dedikerad desktop-förfining (`Planerad / Ej påbörjad`):** Separat fas för desktop-anpassad layout (bl.a. kalender och veckomeny) efter mobil godkännandefas.
- [ ] **`HOME-NAV-1`, `HOME-UX-2`, `HOME-UX-2.1` (Startsida v0.5 & adaptiva snabbval):** Ersatta visuellt av `HOME-UX-3` nedan; `HOME-NAV-1`-algoritmen (`quick-nav.js`) kvarstår och ingår i `HOME-UX-3`-verifieringen.
- [ ] **`HOME-UX-3` / `HOME-UX-3.1` — Startsida v0.7 & kontextuell veckomenylänk (Ägargodkänd designriktning, `Implementerad lokalt (inväntar ägarverifiering)`):**
  - *Godkänd design & lokal implementation:* Kompakt enrads datum-/veckorubrik, `"Dina snabbval"` (`HOME-NAV-1` bevarad med neutral infopanel), horisontellt Option B-middagskort (`4:5`-bild, naturligt radbrytande rubrik, kompakt metadata, integrerad betygsknapp med `>= 44 px` tryckyta och hellånga `"Laga!"`/`"Visa recept"`-knappar), kontextuell menystatuslänk till `/weekly-menu` i rubrikraden (`HOME-UX-3.1`: `"Spikad meny →"` / `"Preliminär meny →"` i `.home-text-link`-stil med `>= 44 px` tryckyta och bevarade statusikoner/färger), handlingsinriktat tomt middagstillstånd (`"Ingen middag planerad"` / `"Vad är ni sugna på idag?"`), `"Dagens aktiviteter"` med delad `CalendarEventCard` (familjefärgräls via `FamilyMemberColorPalette`, expanderbar detaljvy med `FamilyMemberLabel` och `"Öppna i kalendern →"`, utan `"Resten av veckan"`), samt temastyrd lugn-dag-illustration (`/images/illustrations/calm-day-light.svg` och `calm-day-dark.svg`) för giltig tom dagsdata inklusive automatisk SW-precaching via `OfflineAssetManifestBuilder` + `sw.js`.
  - *Automatiserade tester:* Passerade `959` `.NET`-tester (`WasmProductionComponentTests`, `OfflineAssetsServiceWorkerTests` m.fl.) och `74` JS-tester (`service-worker-offline.test.js`, `quick-nav.test.js` m.fl.).
  - *Chromium-verifiering (headless Edge):* Verifierad mot Release-publicerad app över `320`, `360`, `390`, `430`, `768` och `1280×800`, Ljust/Mörkt/System-tema, normal/fulltecknad/lugn/tom middag/preliminär/bildlös dag, offline-omladdning via Service Worker och lokal offline-händelsecykel.
  - *WebKit-webbläsarverifiering:* Ej utförd (ingen WebKit-/Safari-motor tillgänglig i Windows-utvecklingsmiljön).
  - *Fysisk Android-PWA-verifiering:* **Återstår** (installerad Chrome-PWA på riktig Android-enhet, touch, offline/online, ljust/mörkt/systemtema).
  - *Fysisk iPhone-PWA-verifiering (iOS):* **Återstår** (installerad WebKit-hemskärmsapp på riktig iPhone, safe-area-marginaler, touch, `4:5`-bild/SVG-rendering, offline/online och ljust/mörkt/systemtema).
  - *Slutlig ägaracceptans i produktion:* **Återstår**.
- [ ] **`FIN-POC-1B` / `HouseholdFinancesPocPage` (Experimentell kvitto-OCR):** Implementerad på `/household-finances-poc` (`/hemekonomi-poc`). *Fysisk verifiering mot verkliga kvitton i Docker-miljön återstår.*
- [ ] **`BRAND-1`, `BRAND-1F`, `BRAND-1.1`, `UX-ING-1`, `PWA-ICON`:** Implementerade. *Slutlig visuell ägargranskning återstår.*
- [ ] **`CAL-UX-1.1`, `CAL-UX-1.2`, `CAL-UX-1.3`:** Godkända på fysisk Android; *fysisk iOS-verifiering ej bekräftad.*
- [x] **`CAL-UX-1.5` / `CAL-UX-1.5.1` / `CAL-UX-1.5.2` — Visuell omdesign av kalendern och kompakt klickbar dagaxel (`P2`, `Godkänd på fysisk Android`):** Godkänd av ägaren på fysisk Android efter `CAL-UX-1.5.2`-kompakteringen av dagaxeln.
- [ ] **`CAL-UX-1.6` — Kompakta kalenderkontroller / expanderbar filterrad (`P2`, `Implementerad lokalt (inväntar ägarverifiering)`):** Ersätter det ständigt öppna filterkortet med designalternativ D: en kompakt, kantlös och hopfälld-som-standard filterrad (`>= 44 px` klickyta) i `CalendarMemberFilterBar.razor`, `CalendarDisplayHelper.cs`, `CalendarPage.razor` och `app.css` med familjefärgprickar (fyllda för valda, konturerade för ej valda, `+{N}` vid större familjer), läsbar svensk sammanfattning (`Alla aktiviteter`, `2 av 4 medlemmar + gemensamma` m.fl.) samt inline-expanderande filterpanel (`#calendar-filter-panel`) med färgprickar på medlemsknapparna. Åtgärdade även omladdningsbugg där sparat filter lästes innan medlemmarna laddats (`_hasLoadedStoredFilter`). Verifierad med bUnit-, JS- och `.NET`-tester samt headless Edge (`320`–`430 px` + `1280×800`, ljust och mörkt tema, 8-medlemsfamilj). *Fysisk Android-verifiering av `CAL-UX-1.6` återstår.*

---

## Prioritet 3 — Teknisk Skuld (`TECH-DEBT-WASM-UI-TESTS`)

- [ ] **`TECH-DEBT-WASM-UI-TESTS` (`Planerad / Ej påbörjad`):** Under `ARCH-WASM` togs ~325 Blazor Server-kopplade komponenttester bort tillsammans med `src/Phew.Web/Components/`. Utöver rök-/paritetssviten `WasmProductionComponentTests` bör ~295–300 funktionella bUnit UI-tester återuppbyggas stegvis för `Phew.Client`:
  1. `TodoPage` (listkontextmeny, inline-redigering, per-lista utkast, arkivering, `"Ångra"`, `"Rensa klara"`).
  2. `CalendarPage` & `HomePage` (medlemsfilter, deltagarvisning, svepnavigering, undantag, startsidans sammanfattning).
  3. `WeeklyMenuPage` (skafferi, dagkategorier, slumpning, omordning, navigationsspärr, inköpsförhandsgranskning).
  4. `SettingsPage` (`FAM-COLOR-1.1` inline-redigering, temaval, `CalendarPushSettingsCard`).
  5. `ImportPage` (URL-, text- och JSON-LD-import med utkastgranskning).
  6. `RecipePickerModal` (sökning, kategorifilter, rensning, listgrid).
  7. Tillgänglighets- och kontrastregressioner (motsvarande tidigare `UX2E1BAccessibilityTests`).

---

## Prioritet 4 — Planerade Funktionella Uppgifter & Produktbeslut

1. **`TODO-1C` — Jarvis REST-API (`Blockerad`):** Blockerad tills `TODO-1B.2C` är ägarverifierad.
   - *Låsta beslut:* Återanvänd `TodoService` och `TodoNotifier` med dedikerade DTO:er; kräv autentiserad åtkomst även på LAN; tillåt initialt inte permanent radering av hela listor; undvik som standard att lägga till identisk redan öppen uppgift i samma lista; avvisa tvetydiga namnmatchningar vid legacy-dubbletter.
2. **`CAL-UX-1.4` — Bevara aktivitetens längd vid ändrad starttid (`Produktbeslut återstår`):** Besluta automatisk justering vs explicit förslag, hantering av manuell sluttid, heldag och midnattspassage.
3. **`CAL-UX-1.6` — Kompakta kalenderkontroller / expanderbar filterrad (`Implementerad lokalt (inväntar ägarverifiering)`):** Se Prioritet 2B ovan; fysisk Android-verifiering återstår innan slutlig ägarstängning.
4. **`UX-2` — Kompaktare notiser (`Produktbeslut återstår`):** Se över notispresentation så att den tar mindre plats.
5. **Kalender — `"Redigera & försök igen"` för avvisade offline-händelser (`Planerad / Ej påbörjad`):** Uppskjuten från `OFFLINE-FINAL-1B`. Låt användaren öppna `CalendarEventFormModal` förifylld från `RejectedOfflineCalendarEvent.Input` direkt från `#calendar-rejected-offline-banner` för att korrigera valideringsfel (t.ex. borttagen deltagare eller ogiltig tid) innan omförsök.

---

## Prioritet 5 — Uppskjuten UX- & Kvalitetsskuld (`UX-1B` & Städning)

### Kvarstående `UX-1B`-punkter *(historiska Server-observationer — kontrollera mot `Phew.Client` före åtgärd)*
- [ ] **`UX-ERROR-1`:** Appövergripande inventering av validering, råa felmeddelanden, fel utanför synfältet och fokus/utkastbevarande (med lärdomar från `CAL-UX-1.3`).
- [ ] **Modaler (`Escape` & fokusfälla):** Anpassade modaler (`ConfirmDialog`, `CalendarEventFormModal`, `CalendarRecurringScopeDialog`, `RecipeShoppingPreviewModal`, `WeeklyMenuShoppingPreview`) saknar `Escape`-stängning och fokusfälla.
- [ ] **Övriga okontrollerade `UX-1B`-punkter:** SVG-ikoner i inställningar (krymprisk), notisbadge i mörkt tema, favoritknappens ARIA/tryckyta, `:focus-visible`-markeringar, receptdetaljens hero/raderingsknapp, responsiva knappar i import/redigering, portionsval vid valideringsfel, för små tryckytor, inkonsekventa ikoner/stilar samt eventuella odefinierade CSS-variabler.

### Övriga tekniska observationer
- [ ] **Backup-metadata:** `ZipBackupService` exporterar/återställer `RecipeRatings`, men `BackupManifest`, `BackupRestoreResult` och `BackupPage.razor` saknar betygsräknare.
- [ ] **Global JS-städning:** `cooking-helper.js` lagrar enstaka globala lyssnarreferenser på `window.phew` för inköp/veckomeny/ingrediensdragning (säkert vid en instans åt gången).
- [ ] **Samtidighet vid backup-återställning:** `ZipBackupService` koordinerar `TodoService.WriteLock -> ShoppingListService.WriteLock`, medan övriga applikationstjänster förlitar sig på egna `SemaphoreSlim`-lås och SQLite WAL-låsning.
- [ ] **Skräpfiler i rotkatalogen:** Kvarvarande `-w`, `Receptbanken.sln.DotSettings.user` och `src/Phew.Web/Receptbanken.Web.csproj.user`.

---

## Sist i UI-spåret — `TODO-UX-1` & Fas 2/3 UI-översyn

- [ ] **`TODO-UX-1` (`Planerad / Ej påbörjad` — sist bland aktiva mobila UI-projekt):** Samlad *Mobile First*-omdesign av Att göra-listorna enligt *Prototype First*, inklusive samordning av `TODO-AUD-15` (`>= 44 × 44 px` tryckytor), `TODO-AUD-16` (modal `Escape`/fokusfälla), `TODO-AUD-17` (ARIA/tablist-semantik), `TODO-AUD-18` (Fluent-ikoner & `.is-danger`) och `TODO-AUD-19` (harmoniserad mobil menypresentation).
- [ ] **Övriga mobila sidomdesigner (Fas 1) & Desktop Refinement (Fas 2) & Audit (Fas 3):** Enligt sidinventeringen i [`DESIGN.md`](DESIGN.md).
