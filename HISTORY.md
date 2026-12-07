# PHEW! — Utvecklingshistorik och Beslutsarkiv

> **Syfte:** Detta dokument bevarar daterad utvecklingshistorik, genomförda migreringar, grundorsaksanalyser, avvisade alternativ och historiska testbaslinjer för **PHEW!** (tidigare *Receptbanken*).
>
> **Viktigt för AI-agenter:** Historiska poster, äldre arkitekturmönster och tidigare testsiffror nedan beskriver **inte** nödvändigtvis det aktuella produktionsläget. För nuvarande teknisk sanning, se [`ARCHITECTURE.md`](ARCHITECTURE.md); för aktivt arbete och kvarstående ägarverifiering, se [`BACKLOG.md`](BACKLOG.md).

---

## 1. Sanningshierarki och Lärdomar (Vad framtida agenter inte får upprepa)

| Avvisat eller ersatt spår | Varför det avvisades / ersattes | Nuvarande regel |
| :--- | :--- | :--- |
| **Blazor Interactive Server + SignalR + separat `/offline-shopping.html`** (`OFFLINE-1D`–`1F.3`) | Krävde dubbelt UI-skal, komplex SignalR-återanslutningshantering (`reconnect-handler.js`) och gav övergångshopp mellan sidor. | Ersatt av enhetlig Blazor WebAssembly-klient (`Phew.Client`) i `ARCH-WASM`. Återinför aldrig Blazor Server-UI eller separata offline-HTML-skal. |
| **Fast absolut hysteres (`>= 2` poäng) i `HOME-NAV-1`** | Äldre destinationer med nära noll kvarvarande poäng behöll topplaceringar efter 140 dagars inaktivitet. | Använd `INACTIVITY_THRESHOLD = 0.1`, kallstartsskydd (`>= 2.0`) och `1.20x` relativ hysteres i `quick-nav.js`. |
| **Bakåtkompatibilitet för `Receptbanken` i ZIP-manifest** | Ökade komplexitet och risk för blandad legacy-data vid namnbytet. | `ZipBackupService` accepterar endast `"application": "Phew"`. |
| **Direkt migrering/namnbyte av gammal produktionsvolym** | Hög risk att skada fungerande *Receptbanken*-installation. | Ny installation (`/opt/phew`, `phew-data`, `phew.db`) med ZIP-restore valdes i stället. |
| **In-memory-idempotens för offline-mutationer** | Idempotensnycklar gick förlorade vid serveromstart eller containeruppdatering. | Ersatt av beständig SQLite-tabell `OfflineMutationReceipts` (`20261206080500_AddOfflineMutationReceipts`). |
| **Offline-redigering, radering och dra-och-släpp-omordning** | Kräver definierad v2-konfliktsemantik (t.ex. relativa grannankare) för att inte tyst skriva över eller tappa ändringar. | Medvetet online-exklusivt tills v2-konfliktsemantik är designad och godkänd. |
| **Tyst härledning av raderingar från lokal/server-skillnad** | Webbläsarens cache-/IndexedDB-rensning (*eviction*) skulle leda till dataförlust på servern. | **Säkerhetsinvariant:** Saknad/rensad lokal data utlöser alltid ny snapshot-hämtning, aldrig radering på servern. |

---

## 2. Kronologisk Utvecklingshistorik

### 2026-11-24 — Fas 0: Namnbyte (*Receptbanken* → *PHEW!*) och Servermigrering
- **`PHEW-RENAME-0/1/2`:** Fullständigt namnbyte av .NET-projekt, UI, PWA, Docker och `deploy.ps1`/`rollback.ps1`. Engångsstädning av ZIP och borttagning av testdata.
- **Driftsättning:** Ny produktionsinstallation på `/opt/phew`, volym `phew-data`, databas `phew.db` och värdnamn `phew.ollhage.home` (tidigare *Receptbanken*-volym lämnad orörd).
- **Tidiga UX- och importmilstolpar (`2026-11-24` – `2026-11-25`):**
  - `BRAND-1`, `BRAND-1F`, `BRAND-1.1`, `PWA-ICON`: Ny grön färgpalett (`#397B4D` / `#8BCB91` / `#174638`), logotyp, PWA-ikoner, flimmerfri tema-initiering (Ljust/Mörkt/System) och visuell puts (B01–B12, inklusive `UX-ING-1` för ingrediensradens menyknapp).
  - `UX-HOME-1`, `UX-NAV-1`, `UX-NAV-1.1`: Enhetliga startsidekort, responsiv mobilheader med centrerad varumärkesgrupp ned till `320 px` och vänsterställd navigeringslåda.
  - `SHOP-IMPORT-1`–`4`, `SHOP-IMPORT-3.1`: Mängdfri import som standard, radöverstyrningar, selektiv överlappningsstatus i `ShoppingImportPreviewRow`, svensk enhetsformatering (`4,1 l` i stället för `41 dl`) samt familjestandard.
- *Historisk baslinje (`2026-11-24`):* `1 020` godkända tester i den dåvarande Blazor Server-sviten.

### 2026-11-29 — Arkitekturavstämning, Kalender, Startsida v0.5 och Buggfixar
- **`ARCH-1A` & `ARCH-1B`:** Genomlysning av kodbasen och källkodsverifierad avstämning av dokumentationen. Fastställde trestegsstrategin *Mobile First, Desktop Refined* och *Prototype First*.
- **`BUG-2` (Delad receptbildsintegritet — driftsatt och ägarverifierad):**
  - *Grundorsak:* `DuplicateRecipeAsync` delade `ImagePath`, medan `UpdateRecipeAsync` raderade den gamla bildfilen *före* `SaveChangesAsync()` utan referenskontroll och `DeleteRecipeAsync` raderade utan att kontrollera andra recepts referenser.
  - *Lösning:* Referensmedveten efter-commit-städning (`IsImageReferencedAsync`), Singleton `RecipeImageLock` per normaliserad `ImagePath` och strikt `images/recipes/`-gränskontroll i `LocalImageStorageService`.
- **`BUG-1` (Midnattsomslag — implementerad):**
  - *Grundorsak:* `SwedishLocalDateProvider` lagrade ett statiskt datum som lästes om i 30-sekunders `PeriodicTimer`-loopar.
  - *Lösning:* Tidszonsmedveten live-beräkning mot `TimeProvider`, `LocalDateSyncService` och `local-date.js` med engångstimer till nästa midnatt och förgrundsavstämning (borttagna pollingloopar).
- **`BUG-UX` (Kontrast på receptdetalj — åtgärdad):** Korrigerade låg kontrast på receptbeskrivning i ljust tema via `.recipe-detail-hero-description`.
- **`FAM-1C`, `CAL-3`, `CAL-3.1`:** Relationella kalenderdeltagare bekräftades utan `IsShared`-fält; webbläsarlokal medlemsfiltrering (`phew.calendar.memberFilter`); skydd mot tyst bortfall av okopplade legacy-CSV-deltagare.
- **`CAL-UX-1`, `CAL-UX-1.1` (Hybrid), `CAL-UX-1.2` (Svep):** Minimalistisk kalenderomdesign med tonade dagrubriker, `3 px` grön vänsterrand och horisontell veckosvepning (`swipe-gesture.js`). Godkänd på fysisk Android i ljust och mörkt tema.
- **`HOME-NAV-1`, `HOME-UX-2`, `HOME-UX-2.1` (Startsida v0.5):** Tog bort morgondagens middag och statiska genvägskort från startsidan; införde adaptiva personliga snabbval (`quick-nav.js`) med 14-dagars halveringstid, `0.1` inaktivitetströskel och `1.20x` relativ hysteres.
- **`PWA-RECONNECT-1` & `PWA-UX-1` (Blazor Server-eran — senare ersatt i `ARCH-WASM`):** Resurssnål SignalR-återanslutning och minimalistisk statusyta (`reconnect-handler.js`, `#components-reconnect-modal`). Godkändes manuellt av ägaren för Blazor Server innan WASM-migreringen ersatte hela SignalR-lagret.
- **`FIN-POC-1A` / `FIN-POC-1A.1`:** Installerade `tesseract-ocr`, `tesseract-ocr-swe` och `tesseract-ocr-eng` (`tesseract 5.3.4`, `+56,4 MB`) i `Dockerfile` runtime-image; verifierad i disponibel Docker-miljö som icke-root `uid=1654(app)`.
- **`FIN-POC-1B` / `FIN-POC-1C.1`:** Experimentell kvitto-OCR-sida (`/household-finances-poc` / `/hemekonomi-poc`) med deterministisk svensk kvittotolkning (`ReceiptTextParser`).

### 2026-11-29 — Att göra-listor: Granskning, Reparation och Dataintegritet
- **`TODO-1B.2A` (Argons granskning):** Identifierade 19 fynd (`NOT READY — FUNCTIONAL REPAIRS REQUIRED`) och låste ägarbeslut om skiftlägesokänslig listnamnsunikhet över aktiva + arkiverade listor, engångs-`"Ångra"` vid uppgiftsradering, bekräftelse för `"Rensa klara"`, webbläsarlokal vald lista och per-lista utkast i minnet.
- **`TODO-1B.2B`:** Implementerade `ReconcileState`, utkastisolering i minnet, fältnivåns optimistiska samtidighetsskydd, listnamnsunikhet (`ÅÄÖ`), `"Ångra"`/`ConfirmDialog` och backup-validering.
- **`TODO-1B.2B.1` (Fysisk Android-reparation — 10/10 kontroller godkända):**
  - *Grundorsak:* CSS stacking-context-fälla i `@media (max-width: 640px)` där `.todo-list-menu-popover` (`z-index: 1050`) låg inuti `.todo-list-menu-anchor.is-open` (`z-index: 100`), så backdropen (`z-index: 1040`) fångade alla fysiska tryck; samt specificitetskonflikt (`.todo-list-pill:first-child`) som gav första listan smal meny.
  - *Lösning:* Höjde `.todo-list-menu-anchor.is-open` till `z-index: 1050` och utökade mobilregeln till första listan.
- **`TODO-1B.2B.2` (Dataintegritetshärdning A–F — 4/4 ägarkontroller godkända):** Efter-commit-notifieringsisolering (`A`), atomär `RestoreGeneration`-validering (`B`), tjänstenivåns engångs-`"Ångra"` (`C`), per-lista arkiveringsepok som ogiltigförklarar `"Ångra"` över arkivering (`D`), rundturkompatibilitet för legacy-dubbletter (`E`) och namnbyte på arkiverade listor med skrivskyddade uppgifter (`F`).
- **`TODO-1B.2D`:** Oberoende Opus-mikrogranskning (`PASS`, `READY FOR TODO-1B.2C`).
- **`TODO-1B.2C`:** Implementerade webbläsarlokalt listval (`phew.todo.selectedListId`), `Escape`-fokushantering, `aria-expanded`/`aria-pressed` och svensk dialogtext (`"Byta lista utan att spara?"`).
- *Historisk baslinje (`2026-11-29`):* `1 131`–`1 133` godkända .NET-tester, `50` JS-tester.

### 2026-12-05 — Backup-policy, Familjefärger, Kalendervalidering och Offline-inköpslista
- **`CAL-UX-1.3` (Driftsatt och ägargodkänd, 8/8 kontroller):** Fältnära svensk validering i `CalendarEventFormValidator`, intern modalskrollning vid fel (`scrollModalFieldIntoView`) och separation mellan fältvalidering och driftfel.
- **`FAM-COLOR-1` / `1.1` / `1.1a`:** Central 12-färgspalett (`FamilyMemberColorPalette`), `ColorKey` på `FamilyMember` (migrering `20261205142117_AddFamilyMemberColorKey`), enhetlig inline-redigering med atomär `UpdateAsync`, och borttagen `.is-editing { padding: 8px; }` för `0,00 px` rubrikförskjutning.
- **`BACKUP-2A` / `2B` / `2B.1` (Driftsatt och ägarverifierad):** Portabel ZIP-återställning exkluderar inköpslistan och `WeeklyMenuShoppingContributions` så att aktuell inköpslista alltid bevaras, frikopplar `ShoppingListItems.RecipeId` transaktionellt vid ersättning och håller global låsordning `TodoService.WriteLock -> ShoppingListService.WriteLock`.
- **`OFFLINE-1B` (Prototyp — senare avvecklad):** Fristående offline-inköpsprototyp i `prototypes/offline-shopping/` (9/9 desktop-kontroller godkända). Avvecklad i `ARCH-WASM` Fas 7.
- **`OFFLINE-1C` / `1C.1`:** Produktionsbackend för inköpslistans offline-synk (`/api/v1/shopping-list/sync/snapshot` & `/operations`), SQLite-kvittenstabeller, sekvenskonsumtion vid konflikt, obligatorisk `ExpectedState` för `DesiredChecked = true` och teknisk rollback-signal `.rotate-sync-epoch` i `rollback.ps1 -RestoreData`.
- **`OFFLINE-1D`, `1E.1`, `1F.2`, `1F.3` (Dubbelt offline-skal & synkhärdning — skalet senare ersatt i `ARCH-WASM`):**
  - **Delad IndexedDB-grund & synkhärdning (`OFFLINE-1D`, `1E.1`):** Införde `phew_offline_v1` (modulseparerade stores, `withOfflineLock` med städad in-process-fallback och `BroadcastChannel`), nytt `clientId` + inkrementerad `contextGeneration` vid identitetsåterställning/epokbyte med bevarande av olösta operationer i `conflictReviews` (`identity_reset_preserved`) utan tyst omspelning, stopp vid noll-framsteg, transaktionell validering av `(clientId, datasetId, syncEpoch, contextGeneration)` inne i IndexedDB-transaktioner (även utan Web Locks), åtskillnad mellan nätverksfel, `HTTP 429` och övriga HTTP-fel, skydd mot partiell lokal lagringsförlust utan tyst `clientId`-generering samt Caddy-kompatibel `Origin`-portvalidering (`IsDefaultPort`).
  - **Konsekvent `Klart`-sortering (`OFFLINE-1F.2`):** Additiv migrering `20261205214000_AddShoppingListItemCheckedOrder` med monoton `CheckedOrder` speglad i `shopping-sync-model.js`.
  - **Rotorsak i Blazor Server-övergång (`OFFLINE-1F.3`):** När servern blev onåbar med `navigator.onLine === true` körde `blazor.web.js` sin interna `retrying`-loop i 1–2 minuter innan `failed` avges, vilket låste `/inkopslista` i `"Återansluter…"`. Åtgärdades temporärt med `2 s` reachability-probe innan hela det dubbla `/offline-shopping.html`-skalet frystes (`ARCH-OFFLINE-1A`) och ersattes av enhetlig `Phew.Client` WASM i `ARCH-WASM`.
- *Historisk baslinje (`2026-12-05`):* `1 253` godkända .NET-tester, `84` JS-tester i den gamla Blazor Server-kodbasen.

### 2026-12-05 – 2026-12-06 — Enhetlig Blazor WebAssembly-migrering (`ARCH-OFFLINE-1A/1B/1B.1` & `ARCH-WASM`)
- **`ARCH-OFFLINE-1A` (`2026-12-05`):** Produktbeslut för **Alternativ D** (enhetligt Blazor WebAssembly SPA-skal i `Phew.Client` mot ASP.NET Core + SQLite) och principen **Local First, Server Authoritative** i tre kapacitetsnivåer (Tier 1–3).
- **`ARCH-OFFLINE-1B` / `1B.1` (`2026-12-05`):** Isolerad WASM-POC (`/poc/shopping`) visade `2,91 MB` `.br`-paket (`_framework/`), `51,2 KB` Fluent UI, `0` omladdningar över nätverksväxlingar och snabb offline-kallstart (`80 ms` FCP). Lade till `SYNC_EVENTS`-konstanter och `navigator.connection`-återhämtning.
- **`ARCH-WASM` Fas 1–7 (`2026-12-06`, commit `9d1ab85`):**
  - Migrerade samtliga sidor och komponenter till `Phew.Client` med `/api/v1/*` Minimal API:er och tillståndslös SSE (`/api/v1/events/stream`).
  - Genomförde `ROUTING-1` (engelsk lowercase `kebab-case` med bibehållna svenska ruttalias) och löste `SHOP-IMPORT-5` i `RecipeDetailPage.razor` (använder `RecipeShoppingPreviewModal`).
  - Införde omstartssäker SQLite-idempotens (`OfflineMutationReceipts`, `20261206080500_AddOfflineMutationReceipts`), icke-blockerande hantering av avvisade offline-operationer (`conflictReviews` och `calendar_rejected_single_events`) samt automatisk SW-cacheversionering (`Phew.Client` `ModuleVersionId` + `staticwebassets.endpoints.json` + `blazor.webassembly.js` + `OfflineShellBuildInfo`).
  - **Städning (Fas 7):** Tog bort `src/Phew.Web/Components/` (59 Server-komponenter), 3 duplicerade Server-UI-tjänster, ~325 Server-kopplade bUnit-tester (ersatta av rök-/paritetssviten `WasmProductionComponentTests` och `WasmApiEndpointsTests`; kvarvarande funktionell UI-testtäckning spåras som `TECH-DEBT-WASM-UI-TESTS`), `wwwroot/lib/bootstrap/`, `prototypes/offline-shopping/`, temporär `Poc*`-kod, `/offline-shopping.html` och `reconnect-handler.js`.
  - **Rotorsaksutredningar & slutstabilisering (`2026-12-06`):**
    - *Inköpslista & pre-migrerings-IndexedDB:* Åtgärdade 7 felaktiga metod-/händelsekontrakt i `shopping-wasm-bridge.js` mot `ShoppingOfflineStore`/`ShoppingSyncEngine` (`onExternalChange`, `SYNC_EVENTS.*`, `enqueueSetChecked`, `dismissConflictReview`, `refreshSnapshot({ allowIdentityReset: true })`), eliminerade `<script type="module">`-laddningsrace via explicit ESM-`import`, lät `init()` invänta initial serverhämtning när en modul saknar snapshot i en befintlig `phew_offline_v1`-databas från Blazor Server-eran, och skilde initieringsfel (`#shopping-init-error`, `#todo-init-error`) från äkta tomma listor.
    - *Service Worker-uppdatering på Android PWA:* `service-worker-assets.js` saknades i publicerad `Phew.Web/wwwroot` (`ASSETS_VERSION` blev tom) och `OfflineShellBuildInfo` hashade bara `src/Phew.Web/wwwroot/*`, inte `Phew.Client` (`.razor`/`.wasm`). När bara `Phew.Client` ändrades blev `/sw.js` byte-för-byte identisk och Android fortsatte servera gammal cachelagrad WASM. Löst genom att hasha `Phew.Client` `ModuleVersionId`, `Phew.Web.staticwebassets.endpoints.json` och `/_framework/blazor.webassembly.js` i `/sw.js` (`no-cache, no-store`), cacha `blazor.webassembly.js` i `OFFLINE_SHELL_ASSETS` samt lägga till `updateViaCache: 'none'`, förgrunds-`registration.update()` och engångs-`controllerchange`-omladdning i `pwa.js` (med bevarad IndexedDB).
    - *Visuell paritet, dra-och-släpp & enhetlig offline-status:* Återställde `ShoppingListPage.razor` (inkl. `phew.registerShoppingTouchDrag` med 350 ms långtryck, `drag-over-above`/`drag-over-below` och pausad brygg-omrendering under `_isDragging`) och `TodoPage.razor` (`.todo-*`-CSS), införde enhetlig `#wasm-connectivity-banner`, persistent `LastSyncedAt` (`localStorage['phew.lastSyncedAt']`), separation av nätverksfel och HTTP-fel i `todo-wasm-bridge.js`, direkt visning av väntande lokala kalenderhändelser samt Tier 2-cache för betyg/favoriter/kategorier.
    - *Offline-navigeringskrasch (Fluent UI JS-isoleringsmoduler):*
      - *Grundorsak:* `Phew.Client.csproj` angav `<ServiceWorkerAssetsManifest>service-worker-assets.js</ServiceWorkerAssetsManifest>` utan något `<ServiceWorker>`-item, så MSBuild genererade aldrig `service-worker-assets.js` till publicerad `Phew.Web/wwwroot`. `sw.js` svalde felet i `importScripts('/service-worker-assets.js')` och precacheade enbart 23 hårdkodade skalfiler — varken de 32 Fluent UI `Components/**/*.razor.js`-modulerna, fingertryckt Fluent UI-CSS eller `_framework/*`-filerna. Offline-navigering till tidigare obesökta sidor (bl.a. `/categories` med `FluentInputLabel.razor.js?v=4.13.2.25331` och `/recipes` med `FluentSearch.razor.js` + `ListComponentBase.razor.js`) utlöste därför `TypeError: Failed to fetch dynamically imported module` och ohanterat Blazor-renderingsundantag.
      - *Lösning:* Lade till `OfflineAssetManifestBuilder` i `Phew.Web` som härleder `/service-worker-assets.js` (`no-cache, no-store, must-revalidate`) direkt från ASP.NET Core:s publicerade `Phew.Web.staticwebassets.endpoints.json` (samtliga `_content/*` JS-isoleringsmoduler och fingertryckt RCL-CSS, `_framework/*` WASM-körtid och `Phew.Web.modules.json`, exkl. `.map`, `.txt`, `.gz`, `.br`, `blazor.server.js`, `blazor.web.js`). Uppdaterade `sw.js` med fail-safe batchad precaching (avbryter `install` utan `skipWaiting()` vid fel) och `{ ignoreSearch: true, ignoreVary: true }` vid cache-matchning, samt lade till `<ErrorBoundary>` i `MainLayout.razor` som extra skyddslager.
- **`OFFLINE-FINAL-1A` & `OFFLINE-FINAL-1B` (`2026-12-06`):**
  - *Granskning (`1A`):* Inventerade samtliga moduler och bekräftade att beständiga offline-mutationer enbart finns i Tier 1 (Inköpslista, Att göra, Kalender), samt identifierade onödiga låsningar på lokalt skapade osända objekt och två dataintegritetsluckor (flyktig `localToServerId`-mappning/saknad `BroadcastChannel`-lyssnare i Att göra; saknad låsning mellan kö/flush och saknad `X-Idempotency-Key` vid online-skapning med fallback i Kalender).
  - *Implementation (`1B`):* Införde beständig `everSubmitted`-invariant (sätts `true` i IndexedDB före `fetch`, äldre poster utan fält behandlas som oföränderliga) och aktiverade lokal redigering + radering (samt `"Ångra"` via nytt `opId` i Inköp och Att göra) för osända lokala objekt i Inköpslista (med `claimBatchForSubmission`, `set_checked`-kaskad och sammanhängande `seq`-kompaktering), Att göra (med persisterad `itemMappings`, `BroadcastChannel`-lyssnare och `set_completed`-kaskad) och Kalender (med stabilt `PendingOpId`, delad låsning + ärlig lagringsfelspropagering via `throwOnError`, per-post flush-uppdatering och `X-Idempotency-Key`-återanvändning vid online-fallback). Avvisad kalenderhändelses `"Redigera & försök igen"` sköts upp till `BACKLOG.md`; omordning, serverbackade objekt och återkommande kalenderhändelser förblev online-exklusiva.
- *Verifierad testbaslinje (`2026-12-06`):* `942` godkända .NET-tester (`0` fel, `0` överhoppade), `73` godkända JS-tester (`9` testsviter) samt Release-publicerad headless Chrome-offlineverifiering över samtliga 12 applikationsrutter + kall offline-omladdning (fysisk Android-verifiering återstår i `BACKLOG.md`).

---

## 3. Arkiverade *Receptbanken*-dokument

Katalogen `temp-docs/` innehåller bevarade gransknings- och designanteckningar från den tidigare *Receptbanken*-kodbasen (`cal-1a-family-calendar-design.md`, `code-1d-reorder-design.md`, `code-quality-review.md`, `code-reliability-review.md`). De speglar historiska filnamn (`Receptbanken.*`) och Blazor Server-antaganden och ska enbart läsas som historisk kontext.
