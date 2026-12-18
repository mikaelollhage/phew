# PHEW! — Arkitektur och Teknisk Specifikation

> **Family life, sorted.**  
> Detta dokument beskriver den verifierade, aktuella tekniska arkitekturen för **PHEW!**.
> - För etablerade designprinciper och interaktionsmönster, se [`DESIGN.md`](DESIGN.md).
> - För aktivt arbete, buggar och kvarstående ägarverifiering, se [`BACKLOG.md`](BACKLOG.md).
> - För långsiktig produktinriktning, se [`PROJECT_PLAN.md`](PROJECT_PLAN.md).
> - För historiska migreringar och avvisade alternativ, se [`HISTORY.md`](HISTORY.md).

---

## Sanningshierarki och Vägledning för AI-agenter

1. **Källkod och tester** (`src/`, `tests/`) fastställer faktiskt implementerat beteende.
2. **`ARCHITECTURE.md`** beskriver den aktuella tekniska arkitekturen.
3. **`DESIGN.md`** beskriver etablerat produkt- och interaktionsbeteende.
4. **`BACKLOG.md`** beskriver pågående arbete, buggar och prioriteringar.
5. **`PROJECT_PLAN.md`** beskriver långsiktig produktinriktning.
6. **`HISTORY.md`** bevarar historisk kontext och äldre beslut.

**Förbud för framtida agenter:**
- Återinför aldrig Blazor Server-UI, SignalR-kretsar eller det borttagna dubbla `/offline-shopping.html`-skalet.
- Utöka aldrig offline-skrivning (t.ex. redigering, radering eller omordning) utan explicit definierad konflikt- och återhämtningssemantik.
- Ta aldrig bort dataintegritetsskydd (`WriteLock`, `OfflineMutationReceipts`, `ExpectedState`, `SsrfValidator`, Zip-Bomb/Zip-Slip-skydd eller `.rotate-sync-epoch`) utan att förstå deras syfte.

---

## 1. Syfte och Omfattning

**PHEW!** är en självhostad PWA- och webbapplikation för hushållets vardagsorganisation, byggd för att köras på en lokal Ubuntu Linux-hemserver via Docker utan externa molntjänster, abonnemang eller AI-API:er.

Applikationen körs som en enhetlig **Blazor WebAssembly SPA (`Phew.Client`)** med engelska lowercase `kebab-case`-rutter (`ROUTING-1`, med bibehållna svenska ruttalias för bakåtkompatibilitet):

| Område | Primär rutt | Svenskt alias | Huvudfunktion |
| :--- | :--- | :--- | :--- |
| **Startsida** | `/` | — | Dagens middag (`GetTodaysPlannedMealAsync`), adaptiva lokala snabbval (`HOME-NAV-1`) och kalendersammanfattning |
| **Familjekalender** | `/calendar` | `/kalender` | Återkommande serier, undantag, relationella deltagare, medlemsfilter, svepnavigering och Web Push |
| **Veckomeny** | `/weekly-menu` | `/veckomeny` | Måndagsbaserad veckoplanering, kategoristyrd menygenerator, skafferiminne och inköpsöverföring |
| **Recept** | `/recipes`, `/recipes/{id}`, `/recipes/new`, `/recipes/{id}/edit` | `/recept`, `/recept/{id}`, `/recept/ny`, `/recept/{id}/redigera` | CRUD, duplicering med delad bildreferens, familjebetyg (1–5 med Bayesiansk dämpning), portionsskalning |
| **Matlagningsläge** | `/recipes/{id}/cook` | `/recept/{id}/laga` | Fullskärmsvy med ett steg i taget, ingredienspanel och Screen Wake Lock |
| **Favoriter & Kategorier** | `/favorites`, `/categories` | `/favoriter`, `/kategorier` | Filtrering av favoriter och kategorihantering |
| **Receptimport** | `/import` | `/importera`, `/importera/forhandsgranska` | Deterministisk webbimport (JSON-LD / HTML-heuristik) med SSRF-skydd och textimport |
| **Inköpslista** | `/shopping-list` | `/inkopslista` | Offline-kapabel inköpslista med enhetsnormalisering, sammanslagning och röst-API (`POST /api/voice/shopping-list/add`) |
| **Att göra-listor** | `/todo` | `/att-gora` | Flera aktiva/arkiverade listor med offline-tillägg/avbockning, engångs-`"Ångra"` och `"Rensa klara"` |
| **Inställningar** | `/settings` | `/installningar` | Familjemedlemmar (`FAM-COLOR-1.1`), tema (Ljust/Mörkt/System) och Web Push-prenumeration |
| **Säkerhetskopiering** | `/backup` | — | Automatisk nattlig säkerhetskopiering (`BACKUP-1.0`), lokal/extern lagring, GFS-retention (7/4/6), integritetsverifiering och stegvis serverstyrd återställning |
| **Kvitto-OCR (POC)** | `/household-finances-poc` | `/hemekonomi-poc` | Experimentell POC (`FIN-POC-1B`) med lokal Tesseract OCR utan permanent databassparning |

---

## 2. Teknologistack och Lösningsstruktur

| Lager / Område | Verifierad teknologi | Roll i systemet |
| :--- | :--- | :--- |
| **Plattform** | .NET 10 LTS (`net10.0`), `Nullable=enable`, `ImplicitUsings=enable` | Gemensam körtid och kompilatorinställningar (`Directory.Build.props`) |
| **Klient (SPA)** | Blazor WebAssembly (`Phew.Client`) + `Microsoft.FluentUI.AspNetCore.Components` & `.Icons` (`4.13.2`) | Enhetlig klient-SPA (`wwwroot/app.html`), IndexedDB (`phew_offline_v1`) och JS Interop |
| **Server & API** | ASP.NET Core Minimal API (`Phew.Web`) | JSON-endpoints (`/api/v1/*`, `/api/backup/export`, `/api/voice/*`, `/health`) och tillståndslös SSE (`/api/v1/events/stream`) |
| **Databas & ORM** | SQLite 3 (WAL-läge) + `Microsoft.EntityFrameworkCore.Sqlite` (`10.0.0`) | Filbaserad relationsdatabas via `IDbContextFactory<AppDbContext>` |
| **HTML, Bild & OCR** | `AngleSharp` (`1.4.0`), `SixLabors.ImageSharp` (`3.1.12`), `tesseract-ocr` (`swe`/`eng` i Docker) | HTML5-parsning, EXIF-strippad WebP-lagring och experimentell kvitto-OCR |
| **Testning** | `xUnit` (`2.9.3`), `bUnit` (`1.40.0`), `FluentAssertions` (`6.12.2`), `Microsoft.AspNetCore.Mvc.Testing` (`10.0.0`), Node.js | Enhets-, databas-, API-, komponent- och JS-tester |
| **Driftsättning** | Docker multi-stage (`sdk:10.0` → `aspnet:10.0`), Docker Compose | Icke-root-container (`USER app`) med persistent volym `/app/data` |

```mermaid
graph TD
    subgraph Client ["Webbläsare / PWA (Phew.Client WASM)"]
        UI["Blazor WebAssembly SPA (app.html)"]
        SW["Service Worker (sw.js)"]
        IDB[("IndexedDB (phew_offline_v1)")]
        JS["JS Interop (offline bridges, tier2-snapshot-store, cooking-helper, quick-nav, swipe-gesture, wasm-realtime)"]
    end

    subgraph WebHost ["Phew.Web (ASP.NET Core .NET 10)"]
        Endpoints["Minimal API (/api/v1/*, /api/backup/export, /api/voice/*, /health)"]
        SSE["Stateless SSE (/api/v1/events/stream)"]
        BgPush["CalendarReminderBackgroundService (30s)"]
        BgBackup["BackupSchedulerBackgroundService (03:00)"]
    end

    subgraph Infra ["Phew.Infrastructure"]
        AppSvc["Applikationstjänster (IDbContextFactory)"]
        Importers["WebRecipeImporter + SsrfValidator + TesseractReceiptOcrService"]
        Push["WebPushClient + CalendarReminderScheduler + VapidKeyProvider"]
        Backup["BackupCoordinator + RestoreCoordinator + ZipBackupService + LocalImageStorageService"]
    end

    subgraph Core ["Phew.Core"]
        Domain["Domänmodeller & Gränssnitt"]
        Algos["Parsers, Aggregator, Recurrence, MenuGenerator"]
        Notifiers["5 Singleton Notifiers"]
    end

    subgraph Data ["Persistent volym (/app/data)"]
        DB[("phew.db (SQLite WAL)")]
        Imgs["images/recipes/*.webp"]
        Keys["keys/ (DataProtection + vapid.json)"]
    end

    UI <-->|HTTP JSON| Endpoints
    UI <-->|EventSource| SSE
    UI --> JS
    JS <--> IDB
    SW --> Push
    Endpoints --> AppSvc
    Endpoints --> Backup
    Endpoints --> Importers
    BgPush --> Push
    AppSvc --> Domain
    AppSvc --> Algos
    AppSvc --> Notifiers
    AppSvc --> DB
    Importers --> DB
    Backup --> DB
    Backup --> Imgs
    Push --> Keys
```

---

## 3. Projektberoenden och Lösningsstruktur

Lösningen (`Phew.sln`) består av **5 projekt**:

```text
phew/
├── Phew.sln
├── Directory.Build.props
├── Dockerfile
├── docker-compose.yml
├── .deploy.env.example
├── scripts/
│   ├── deploy.ps1
│   └── rollback.ps1
├── src/
│   ├── Phew.Core/              # Noll externa NuGet-paket, noll projektreferenser
│   │   ├── Interfaces/         # IBackupService, IImageStorageService, ILocalDateProvider, IRandomProvider, IRecipeImporter, IWebPushClient
│   │   ├── Models/             # Entiteter, FamilyMemberColorPalette och DTO:er
│   │   └── Services/           # Rena domänalgoritmer, parsers och 5 singleton-notifiers
│   ├── Phew.Infrastructure/    # Refererar Phew.Core
│   │   ├── Backup/             # ZipBackupService
│   │   ├── Data/               # AppDbContext, DbInitializer
│   │   ├── Importers/          # WebRecipeImporter, JsonLdRecipeExtractor, HtmlFallbackExtractor, SsrfValidator, m.fl.
│   │   ├── Migrations/         # 16 EF Core-migreringar
│   │   ├── Ocr/                # TesseractReceiptOcrService, TesseractProcessRunner, ReceiptOcrConfiguration
│   │   ├── Push/               # VapidKeyProvider, PushEndpointValidator, PushSubscriptionService, WebPushClient, CalendarReminderScheduler
│   │   ├── Services/           # RecipeService, CategoryService, ShoppingListService, ShoppingListSyncService, WeeklyMenuService, CalendarService, TodoService, FamilyMemberService, RecipeRatingService
│   │   └── Storage/            # LocalImageStorageService
│   ├── Phew.Client/            # Refererar Phew.Core (Blazor WebAssembly SPA + Fluent UI)
│   │   ├── Components/         # Calendar/, Common/, Layout/, Recipes/, WeeklyMenu/
│   │   ├── Models/             # ShoppingWasmModels, TodoWasmModels
│   │   ├── Pages/              # 14 routade Razor-sidor
│   │   ├── Services/           # Typed HTTP-klienter, ConnectivityService, RealtimeEventService, Tier2SnapshotHelper, AppThemeService, AppNotificationService, LocalDateSyncService
│   │   ├── Program.cs          # WASM DI-registrering
│   │   └── WasmApp.razor       # Router
│   └── Phew.Web/               # Refererar Phew.Client, Phew.Core & Phew.Infrastructure
│       ├── Api/                # AdminApiEndpoints, ApiSecurityHelpers, CalendarAndMenuApiEndpoints, RecipeAndHomeApiEndpoints, ShoppingListApiEndpoints, TodoApiEndpoints
│   │   ├── Services/           # CalendarReminderBackgroundService, OfflineAssetManifestBuilder
│       ├── wwwroot/            # app.html, app.css, sw.js, manifest.webmanifest, ikoner, js/*, js/offline/*
│       └── Program.cs          # Server-DI, middleware, SSE, /sw.js-hashning, fallback till /app.html
└── tests/
    └── Phew.Tests/             # Refererar Phew.Core, Phew.Infrastructure, Phew.Client, Phew.Web (53 C#-testfiler + 9 Node.js-testfiler)
```

---

## 4. Dependency Injection och Tjänstelivslängder

### Server (`src/Phew.Web/Program.cs`)
- **Databasfabrik**: `AddDbContextFactory<AppDbContext>` med `UseSqlite($"Data Source={dbPath}")`. Alla tjänster skapar och disponerar kortlivade kontexter per operation (`await using var db = await _dbFactory.CreateDbContextAsync(ct)`).
- **Singletons**:
  - `TimeProvider.System`, `IRandomProvider` (`SystemRandomProvider`), `IImageStorageService` (`LocalImageStorageService`), `RecipeImageLock`
  - Domänmotorer & parsers: `ServingCalculator`, `ShoppingListAggregator`, `PantryIngredientMatcher`, `WeeklyMenuGenerationWeights`, `WeeklyMenuGenerator`, `SwedishIngredientParser`, `VoiceShoppingListParser`, `JsonLdRecipeExtractor`, `HtmlFallbackExtractor`, `HtmlRecipeTextExtractor`, `RecipeTextParser`, `ReceiptTextParser`, `ReceiptOcrConfiguration`, `ITesseractProcessRunner`, `IReceiptOcrService`
  - Realtids-notifiers: `ShoppingListNotifier`, `CalendarNotifier`, `TodoNotifier`, `FamilyMemberNotifier`, `RecipeRatingNotifier`
  - Web Push-kärna: `IVapidKeyProvider` (`VapidKeyProvider`), `PushSubscriptionService`, `CalendarReminderScheduler`
- **Scoped (per HTTP-anrop)**:
  - `ILocalDateProvider` (`SwedishLocalDateProvider`)
  - Applikationstjänster: `RecipeService`, `CategoryService`, `ShoppingListService`, `ShoppingListSyncService`, `WeeklyMenuService`, `CalendarService`, `TodoService`, `FamilyMemberService`, `RecipeRatingService`, `IBackupService` (`ZipBackupService`)
- **Transient via `AddHttpClient`** (`10 s` timeout, `SsrfValidator.CreateSafeSocketsHttpHandler()`): `IRecipeImporter` (`WebRecipeImporter`), `IWebPushClient` (`WebPushClient`).
- **Bakgrundstjänst**: `CalendarReminderBackgroundService` (`AddHostedService`) — pollar `CalendarReminderScheduler` var 30:e sekund.

### Klient (`src/Phew.Client/Program.cs`)
- **Singletons**: `TimeProvider.System`, `IRandomProvider`, `ServingCalculator`, `ShoppingListAggregator`, `SwedishIngredientParser`, `PantryIngredientMatcher`, `WeeklyMenuGenerationWeights`, `WeeklyMenuGenerator`.
- **Scoped (per WASM-session)**: `HttpClient`, `ILocalDateProvider` (`SwedishLocalDateProvider`), `LocalDateSyncService`, `AppNotificationService`, `AppThemeService`, `ConnectivityService`, `RealtimeEventService`, `ShoppingListClient`, `TodoClient`, `RecipeAndHomeClient`, `CalendarAndMenuClient`, `AdminClient`.

---

## 5. Databasarkitektur och Entitetsrelationer

`AppDbContext` hanterar **27 `DbSet`-tabeller** över **16 EF Core-migreringar**. Vid uppstart kör `DbInitializer.InitializeAsync`:
1. `context.Database.MigrateAsync()` (avbryter uppstart vid fel).
2. `PRAGMA journal_mode = WAL;` och `PRAGMA foreign_keys = ON;`.
3. Initierar `ShoppingListSyncStates` (`Id = 1`) och roterar `SyncEpoch` om engångssignalen `{DataPath}/.rotate-sync-epoch` finns.
4. Seedar 6 standardkategorier och 1 introduktionsrecept (*Klassiska Svenska Pannkakor*) om `Categories` är tom.

```mermaid
erDiagram
    Recipes ||--o{ Ingredients : "1:N (Cascade)"
    Recipes ||--o{ InstructionSteps : "1:N (Cascade)"
    Recipes ||--o{ RecipeCategories : "M:N (Cascade)"
    Categories ||--o{ RecipeCategories : "M:N (Cascade)"
    Recipes ||--o{ RecipeRatings : "1:N (Cascade)"
    FamilyMembers ||--o{ RecipeRatings : "1:N (Cascade)"
    Recipes ||--o{ ShoppingListItems : "0..1:N (SetNull)"
    WeeklyMenus ||--o{ WeeklyMenuDays : "1:N (Cascade)"
    WeeklyMenuDays ||--o{ WeeklyMenuDayCategories : "1:N (Cascade)"
    Categories ||--o{ WeeklyMenuDayCategories : "1:N (Cascade)"
    Recipes ||--o{ WeeklyMenuDays : "0..1:N (SetNull)"
    WeeklyMenus ||--o{ WeeklyMenuPantryItems : "1:N (Cascade)"
    WeeklyMenus ||--o{ WeeklyMenuShoppingContributions : "1:N (Cascade)"
    CalendarEvents ||--o{ CalendarEventExceptions : "1:N (Cascade)"
    CalendarEvents ||--o{ CalendarEventParticipants : "1:N (Cascade)"
    FamilyMembers ||--o{ CalendarEventParticipants : "1:N (Cascade)"
    CalendarEventExceptions ||--o{ CalendarEventExceptionParticipants : "1:N (Cascade)"
    FamilyMembers ||--o{ CalendarEventExceptionParticipants : "1:N (Cascade)"
    PushSubscriptions ||--o{ CalendarReminderDeliveries : "1:N (Cascade)"
    CalendarEvents ||--o{ CalendarReminderDeliveries : "1:N (Cascade)"
    TodoLists ||--o{ TodoItems : "1:N (Cascade)"
```

Samtliga 27 `DbSet`-tabeller i `AppDbContext`:
1. `Recipes`, 2. `Ingredients`, 3. `Instructions` (`InstructionStep`), 4. `Categories`, 5. `RecipeCategories`, 6. `ShoppingListItems`, 7. `WeeklyMenus`, 8. `WeeklyMenuDays`, 9. `WeeklyMenuDayCategories`, 10. `WeeklyMenuPantryItems`, 11. `WeeklyMenuShoppingContributions`, 12. `CalendarEvents`, 13. `CalendarEventExceptions` (unikt index `(CalendarEventId, OccurrenceDate)`), 14. `CalendarEventParticipants` (PK `(CalendarEventId, FamilyMemberId)`), 15. `CalendarEventExceptionParticipants` (PK `(CalendarEventExceptionId, FamilyMemberId)`), 16. `PushSubscriptions`, 17. `CalendarReminderDeliveries` (unikt index `(PushSubscriptionId, CalendarEventId, OccurrenceDate, EventTimeSignature, ReminderOffsetMinutes)`), 18. `CalendarReminderSystemStates` (singletonrad `Id = 1` med `LastContentRestoredAtUtc`), 19. `TodoLists`, 20. `TodoItems`, 21. `FamilyMembers`, 22. `RecipeRatings` (unikt index `(RecipeId, FamilyMemberId)`), 23. `ShoppingListSyncStates` (singletonrad `Id = 1`), 24. `ShoppingListSyncClients`, 25. `ShoppingListSyncReceipts` (unikt index `(ClientId, OpId)`), 26. `ShoppingListSyncItemMappings` (unikt index `(ClientId, LocalItemId)`), 27. `OfflineMutationReceipts` (PK `(Module, OperationId)`, index på `CreatedAt`; fristående tabell utan främmande nycklar för säker bakåtkompatibilitet vid rollback).

---

## 6. Recepthantering, Import, Bildlagring, Familjebetyg och Kvitto-OCR

- **CRUD, Duplicering och Delad Bildintegritet (`RecipeService`, `RecipeImageLock`)**:
  - `DuplicateRecipeAsync` delar oföränderliga bildfiler (`ImagePath`) utan filkopiering.
  - `UpdateRecipeAsync` och `DeleteRecipeAsync` sparar databasändringen först (`SaveChangesAsync`) och raderar gamla bildfiler först efter lyckad commit och kontroll (`IsImageReferencedAsync`) att inga andra recept refererar till filen.
  - `RecipeImageLock` (Singleton) serialiserar bildmuteringar per normaliserad `ImagePath` i deterministisk låsordning.
- **Deterministisk Webbimport (`WebRecipeImporter`)**:
  - `SsrfValidator.CreateSafeSocketsHttpHandler()` validerar protokoll (`http`/`https`), DNS och IP-adress direkt i `ConnectCallback` (skydd mot DNS Rebinding/TOCTOU, loopback, RFC 1918, länk-lokala, CGNAT, multicast och IPv4-mapped IPv6) samt kontrollerar manuellt upp till 5 omdirigeringar. Max svar `5 MB`, timeout `10 s`.
  - Extraherar via `JsonLdRecipeExtractor` med fallback till `HtmlFallbackExtractor` och `SwedishIngredientParser`. Importerat recept sparas aldrig automatiskt utan förhandsgranskning i `ImportPage.razor`.
- **Lokal Bildlagring (`LocalImageStorageService`)**: Validerar filändelse (`.jpg`, `.jpeg`, `.png`, `.webp`) och magic bytes (max `10 MB`), skalar om och sparar som `{guid}.webp` under `{DataPath}/images/recipes/` med `Path.GetFullPath`-gränskontroll begränsad strikt till receptbildkatalogen. Serveras via `/images`.
- **Familjebetyg (`RecipeRatingService`)**: 1–5 stjärnor per familjemedlem med check constraint `CK_RecipeRatings_Stars` och Bayesiansk dämpning.
- **Experimentell Kvitto-OCR (`TesseractReceiptOcrService`, `ReceiptTextParser`, `HouseholdFinancesPocPage`)**: Kör lokal `tesseract` (`-l swe+eng`, `20 s` timeout, `SemaphoreSlim` max 2 samtidiga körningar, `10 MB`-gräns) mot temporära PNG-filer i systemets tempkatalog (utanför `/app/data`). Ingen permanent databassparning eller backup.

---

## 7. Veckomeny och Inköpslisteintegration

- **Veckomeny (`WeeklyMenuService`, `WeeklyMenuGenerator`)**: Planerar måndagsbaserade veckor (`WeeklyMenu`, `WeeklyMenuDay`) med kategorikrav per dag (`WeeklyMenuDayCategory`) och skafferivaror (`WeeklyMenuPantryItem`).
- **Bidragsspårning (`WeeklyMenuShoppingContribution`)**: Spårar vilka råvaror och mängder som varje veckomenydag lagt till i inköpslistan så att receptbyten kan räkna om förhandsgranskningen (`WeeklyMenuShoppingPreview`) utan att radera orelaterade manuella varor.

---

## 8. Delad Inköpslista, Aggregering och Röst-API

- **Aggregering (`ShoppingListAggregator`)**:
  - Normaliserar och summerar kompatibla viktmått (`g`, `kg`, `hg` → `g`) och volymmått (`ml`, `cl`, `dl`, `l`, `krm`, `tsk`, `msk`), inklusive intervall (`Quantity`–`QuantityMax`). `FormatTotalForDisplay` föredrar befintlig rads enhet vid exakt omvandling inom två decimaler.
  - Inkompatibla enheter (t.ex. `st` vs `g`) eller motstridiga förpackningsstorlekar behålls som separata poster.
  - Poster med `IsChecked == true` ignoreras av `FindCompatibleMatch` och muteras aldrig vid nya tillägg.
- **Enhetlig importförhandsgranskning (`SHOP-UX`)**: Både receptimport (`RecipeShoppingProposal` från `/shopping-list` och `RecipeDetailPage.razor`) och veckomenyimport (`WeeklyMenuShoppingProposal` från `/shopping-list` och `WeeklyMenuPage.razor`) använder samma delade dialogkomponent (`ShoppingProposalDialog.razor`) och `ShoppingImportQuantityModeControl` med **`ShoppingImportQuantityMode.QuantityFree` ("Utan mängd och enhet") som standardval**.
- **Röst-API (`POST /api/voice/shopping-list/add`)**: Tar emot `VoiceShoppingListRequest` (`items`, max `50` fraser, max `200` tecken per fras), tolkar svenska antal/enheter via `VoiceShoppingListParser`, lägger till via `ShoppingListService.AddVoiceItemsAsync` och publicerar via `ShoppingListNotifier`.

---

## 9. Local First, Server Authoritative — Offline-arkitektur & Synkronisering

### Tre kapacitetsnivåer
1. **Tier 1 (Lokal läsning + Outbox-skrivning i `phew_offline_v1`):**
   - **Inköpslista (`shopping-wasm-bridge.js` + `ShoppingListSyncService`):** `add_item`, `set_checked` (med `CheckedOrder`-sortering), `update_item` och `delete_item` (`SHOP-OFFLINE-1`), `conflictReviews`, `serverReachable`-spärr mot förtida `everSubmitted = true` vid `lie-fi`, direkt sammanslagning/avbokning (`seq`-kompaktering) för `everSubmitted === false` samt säkra köade följdoperationer (`update_item`/`delete_item` mot `targetLocalItemId` eller mappat `targetServerItemId`) vid pågående/osäker synkronisering och `"Ångra"`.
   - **Att göra-listor (`todo-wasm-bridge.js` + `TodoApiEndpoints`):** `add_item` (idempotent via `ClientOperationId`), `set_completed`, beständig `localItemId -> serverItemId`-mappning i `itemMappings`, `BroadcastChannel`-synk mellan flikar, icke-blockerande `conflictReviews` vid `4xx`/`409` samt lokal redigering (titel/anteckning), radering (kaskaderar beroende `set_completed`) och `"Ångra"` för `everSubmitted === false`.
   - **Kalender (`CalendarAndMenuClient` + `CalendarAndMenuApiEndpoints`):** Offline-snabbtillägg av enstaka händelser (`X-Idempotency-Key` skickas även vid normal online-skapning och återanvänds med `EverSubmitted = true` vid nätverksfall), delad låsning (`_pendingStoreLock`), ärlig lagringsfelspropagering (`SaveSnapshotAsync(..., throwOnError: true)`) och per-post-uppdatering i `calendar_pending_single_events`, lokal redigering och radering via stabilt `PendingOpId` för `EverSubmitted == false`, sammanslagning i veckovyn och startsidan samt beständig lagring av avvisade händelser i `calendar_rejected_single_events`.
2. **Tier 2 (Offline-lässnapshot + Online-skrivning):**
   - Startsida, receptlista, receptdetaljer, matlagningsläge (Wake Lock), favoriter, kategorier, kalender och veckomeny via `tier2-snapshot-store.js` (`phew_offline_v1`) och begränsad bildcache (`phew-recipe-images-v1`, max `100` bilder) i `sw.js`.
3. **Tier 3 (Online-exklusiva serverkommandon i samma gränssnitt):**
   - Redigering/radering av befintliga serverbackade objekt och redan inskickade (`everSubmitted !== false`) lokala objekt, omordning/dra-och-släpp, återkommande kalenderhändelser, receptimport, kvitto-OCR, ZIP-backup/återställning, bilduppladdning, menygenerator och inställningar ger lugn svensk återkoppling offline.

### Inköpslistans synkkontrakt (`v1`, `ShoppingListSyncService`)
- `GET /api/v1/shopping-list/sync/snapshot` returnerar auktoritativ snapshot (`ContractVersion = 1`, `DatasetId`, `SyncEpoch`, `ServerRevision`, `GeneratedAtUtc`, ordnade `Items` med `CheckedOrder`).
- `POST /api/v1/shopping-list/sync/operations` tar emot ordnade batchar (max `50` operationer, max `64 KB` body) med `ClientId`, `DatasetId`, `SyncEpoch`, stabila `OpId` och strikt `Seq >= 1` för `add_item`, `set_checked`, `update_item` och `delete_item`.
- `update_item` och `delete_item` löser målpost via `targetLocalItemId` (`ShoppingListSyncItemMappings`) eller `targetServerItemId` under `WriteLock`; vid `update_item` med `targetLocalItemId` uppdateras även `ShoppingListSyncItemMapping.InitialQuantity`, `InitialQuantityMax`, `InitialUnit` och `InitialName` (`SHOP-OFFLINE-1.1`) så att klientens egna efterföljande `set_checked` inte utlöser falsk `conflict_quantity_changed`; `delete_item` är idempotent (`applied` utan mutation om posten/mappningen redan saknas) så raderade lokala varor aldrig återuppstår eller blockerar kön.
- Samtliga mutationer körs under `ShoppingListService.WriteLock` i en SQLite-transaktion som atomärt sparar `ShoppingListItems`, `ShoppingListSyncStates.ServerRevision`, `ShoppingListSyncClients`, `ShoppingListSyncReceipts` och `ShoppingListSyncItemMappings`.
- Återsända `OpId` med identisk kanonisk SHA-256-nyttolast returnerar `duplicate` med `OriginalOutcome`; återanvänt `OpId` med avvikande innehåll avvisas med `conflict_op_id_reused`; sekvensluckor avvisas med `conflict_sequence_gap`.
- Sekvensriktiga operationer (inklusive `conflict_deleted`, `conflict_missing_mapping`, `conflict_merged_item`, `conflict_quantity_changed` och `rejected_invalid`) konsumerar `Seq` och sparar kvittens så att klientens utlåda aldrig blockeras permanent.
- `ExpectedState` är obligatorisk för `set_checked(TargetServerItemId, DesiredChecked = true)` för att skydda mot ändrad mängd/enhet (`conflict_quantity_changed`).
- `CheckedOrder` (`long?`) tilldelas monotont under `WriteLock` enbart vid `false -> true` och speglas identiskt i `shopping-sync-model.js` så `Klart` visar senast avbockade vara överst utan synk-hopp.
- **Säkerhetsgräns (`ApiSecurityHelpers` + Rate Limiting):** `POST /api/v1/shopping-list/sync/operations` blockerar `Sec-Fetch-Site: cross-site` och avvikande `Origin` (`403 Forbidden`, inklusive portkontroll bakom Caddy), sätter `Cache-Control: no-store` och begränsas med fast-fönster-rate-limiter (`shopping-sync`: `60` anrop / `10 s` per IP, `429`).

### Beständig idempotens, nätverksfel och avvisade operationer (Att göra & Kalender)
- **SQLite-kvittenser (`OfflineMutationReceipts`):** `TodoService.AddItemAsync` (`Module = "todo"`, `ClientOperationId`) och `CalendarService.CreateEventAsync` (`Module = "calendar"`, `X-Idempotency-Key`) sparar kvittens i samma atomära SQLite-transaktion som posten och rensas transaktionellt vid ersättande ZIP-återställning (`replaceExisting: true`). Tabellen har inga främmande nycklar för säker bakåtkompatibilitet.
- **Nätverksfel vs HTTP-fel i `todo-wasm-bridge.js`:** Vid nätverks-/anslutningsfel (icke-HTTP `fetch`-fel eller `offline`-händelse) sätts `serverReachable = false` och `lastError = null` med synlighetsstyrd återhämtningsprobe, så att global offline-status hanteras enhetligt i `ConnectivityService` utan vilseledande modulspecifika feltexter. Vid faktiska HTTP-svar (`429` eller övriga HTTP-fel) behålls `serverReachable = true` och `lastError` visas separat.
- **Icke-blockerande felåterhämtning:** Avvisade `4xx`/`409`-operationer (utom `429`) flyttas till `conflictReviews` (Att göra) respektive `calendar_rejected_single_events` (Kalender) med bevarad nyttolast så att efterföljande operationer i kön fortsätter synkroniseras, och presenteras med `"Försök igen"` och `"OK, stäng"`. `todo-wasm-bridge.js` hanterar dessutom samtidiga `syncNow`-anrop sekventiellt via återkörningsflagga.

### Appövergripande säkerhetsinvariant för offline-lagring och rollback
- **Beständig `everSubmitted`-invariant (`OFFLINE-FINAL-1B` + `SHOP-OFFLINE-1`):** Nyskapade lokala operationer lagras med `everSubmitted = false` och markeras beständigt `everSubmitted = true` i IndexedDB *före* nätverksanrop (`claimBatchForSubmission` i Inköp, `markPendingOpSubmitted` i Att göra, per-post pre-POST-markering i Kalender). I `shopping-wasm-bridge.js` anropas `syncNow` endast automatiskt vid mutation när `isBrowserOnline() && serverReachable` så att `everSubmitted` inte sätts till `true` i förtid vid Android `lie-fi`. Direkt omskrivning/avbokning tillåts enbart när `everSubmitted === false`; om `add_item` redan markerats `everSubmitted === true` (pågående/osäker synk) eller mappats under pågående redigering köar `ShoppingOfflineStore` i stället säkra följdoperationer (`update_item` som slås samman vid upprepade redigeringar, respektive `delete_item`) utan att skriva om den inskickade `add_item`-operationen. I Att göra och Kalender behandlas `everSubmitted === true` samt äldre poster utan fältet konservativt som oföränderliga. Lokal `"Ångra"` efter borttagning skapar alltid en ny `add_item`-operation med nytt `opId`.
- **Ingen härledd radering:** Förlust, radering eller webbläsarens rensning (*eviction*) av lokal IndexedDB-data får **aldrig** tolkas som en begäran om radering på servern; saknad lokal data utlöser alltid ny snapshot-hämtning.
- **Teknisk rollback-signal (`.rotate-sync-epoch`):** `DatasetId`, `SyncEpoch` och `ServerRevision` bevaras över normala omstarter, kod-only-rollbacks och portabla ZIP-återställningar. Vid full volym-/databasåterställning skapar `scripts/rollback.ps1 -RestoreData` `/target/.rotate-sync-epoch` (ägd av `app:app`) före containerstart; `DbInitializer` roterar `SyncEpoch` och tar bort signalen först efter lyckad persistens (vid `identity_mismatch` svarar servern `HTTP 409 Conflict` så klienten kan bevara lokala ändringar).

---

## 10. Familjemedlemmar och Kalenderdeltagare

- **Aktiva och arkiverade medlemmar (`FamilyMemberService`)**: Skiftlägesokänslig namnunika kontroller, `SortOrder`, mjuk arkivering (`IsActive = false`) och permanent radering (`DeleteAsync` som rensar kopplade `CalendarEventParticipants`, `CalendarEventExceptionParticipants` och `RecipeRatings` transaktionellt utan att radera händelser eller recept).
- **Visuell identitet (`FAM-COLOR-1` / `1.1`, `FamilyMemberColorPalette`)**: `12` centraliserade semantiska färgnycklar (`ColorKey`, standard `"sage"`), automatisk tilldelning av första oanvända aktiva färg, atomär `UpdateAsync` (namn + `ColorKey`) med fältnivåns optimistiska samtidighetskontroll (`FamilyMemberConcurrencyException`) och `FamilyMemberLabel` i `SettingsPage.razor` + `RecipeRatingModal.razor`.
- **Kalenderdeltagare & Arv (`CalendarRecurrenceExpander`, `CalendarService`)**: Händelser utan tilldelade deltagare räknas som *Gemensam*. Undantag ärver seriens deltagare om `OverrideParticipants == false`. Äldre händelser med enbart legacy-CSV (`FamilyMembersCsv`) klassificeras inte som gemensamma utan bevaras för explicit redigering.

---

## 11. Delade Att göra-listor

- **`TodoService` (`SemaphoreSlim` skrivlås + `TodoNotifier`)**:
  - Skiftlägesokänslig listnamnsunikhet över både aktiva och arkiverade listor med stöd för `Å`, `Ä`, `Ö`. Arkiverade listor får byta namn utan att återställas, medan uppgifter i arkiverade listor förblir skrivskyddade.
  - Optimistiskt samtidighetsskydd i `UpdateItemAsync` och `RenameListAsync` samt no-op-kortslutning vid oförändrade värden.
  - Valfri familjemedlemstilldelning (`TodoItem.AssignedFamilyMemberId`, FK till `FamilyMembers` med `DeleteBehavior.SetNull`) via `AssignItemAsync` (`POST /api/v1/todo/items/{id}/assign`), bevarad i `UpdateItemAsync`, `DeletedTodoItemSnapshot` och `ZipBackupService` (med ID-ommappning vid återställning).
  - Återanvändningsoperationer: `ResetListTasksAsync` (`POST /api/v1/todo/lists/{id}/reset-tasks`) återställer slutförda uppgifter med bevarade ID:n, sortering och tilldelning; `DuplicateListAsync` (`POST /api/v1/todo/lists/{id}/duplicate`) skapar en oberoende kopia med nya ID:n, idempotent via `OfflineMutationReceipts` (`Module = "todo_dup"`).
  - Engångs-`"Ångra"` vid enskild uppgiftsradering (`DeletedTodoItemSnapshot`, bunden till `RestoreGeneration` och per-lista `ArchiveEpoch` med `MaxTrackedArchiveEpochs = 1024`) och klarmarkering/återställning, samt explicit bekräftelse för `"Rensa klara"` och `"Återställ uppgifter"`.
  - Separata rutter för översikt (`/todo`, `/att-gora`), detaljvy (`/todo/{ListId}`, `/att-gora/{ListId}`) och arkiverade listor (`/todo/archived`, `/att-gora/arkiverade`) med `Navigation.LocationChanged`-synkronisering i `TodoPage.razor` (säkerställer omrendering vid ruttbyten utan ändrad `ListId` samt webbläsar-/Android-bakåt), samt per-lista snabbinmatningsutkast i komponentminnet.
  - Offline-bryggan (`todo-wasm-bridge.js`) använder `AbortController`-timeout (`10 s` / `3,5 s`), `navigator.connection`-`change`-lyssnare, `RealtimeEvents.OnReconnected` och batchsynk (`POST /api/v1/todo/sync/operations`, upp till 50 operationer i en HTTP-rundtur med atomär IndexedDB-avstämning och fallback till enskilda endpoints), skyddar mot förtida `everSubmitted = true` vid Android `lie-fi` (`isBrowserOnline() && serverReachable`), separerar intern optimistisk identitet (`IsLocalOnly`) från användarsynlig offline-status (`IsOfflinePending` / `createdOffline` så att normala online-tillägg inte blinkar `"Lokal"`), och stöder lokal redigering och radering/`"Ångra"` för både osända (`everSubmitted === false`, direkt sammanslagning/avbokning) och redan inskickade/mappade lokala uppgifter via oföränderliga följdoperationer (`update_item` med sammanslagning och idempotent `delete_item`). Tilldelning, återställning, duplicering, listhantering och manuell omordning är online-exklusiva.

---

## 12. Realtidssynkronisering (Notifiers + SSE)

Fem singleton-notifiers i `Phew.Core` (`ShoppingListNotifier`, `CalendarNotifier`, `TodoNotifier`, `FamilyMemberNotifier`, `RecipeRatingNotifier`) håller prenumeranter skyddade av `lock` med per-prenumerant-undantagsisolering.

`Phew.Web` exponerar den tillståndslösa SSE-strömmen `GET /api/v1/events/stream` (`Program.cs`, begränsad `Channel` med `25 s` keepalive), som sänder `connected`-snapshot och `changed`-händelser (`{ module, version }`) till `RealtimeEventService` och `wasm-realtime.js` i `Phew.Client` (ersatte tidigare SignalR-kretsar).

---

## 13. Notifikationer och Web Push

- **VAPID & Kryptering**: `VapidKeyProvider` lagrar P-256 ECDSA-nycklar i `{DataPath}/keys/vapid.json`. `WebPushClient` implementerar **RFC 8291** (`aes128gcm`) och **RFC 8292** (`vapid` ES256 JWT) med .NET:s inbyggda kryptografi.
- **Validering & Leverans**: `PushEndpointValidator` kräver HTTPS, godkänd push-leverantör (FCM, Mozilla, Apple, WNS) och publik IP. `CalendarReminderBackgroundService` kör `CalendarReminderScheduler.RunOnceAsync` var 30:e sekund med 2-minuters lease (`CalendarReminderDeliveries`), avaktiverar prenumerationer vid HTTP 404/410 och undertrycker utskick före `CalendarReminderSystemState.LastContentRestoredAtUtc`.

---

## 14. Blazor WebAssembly-livscykel, Tema och Lokal Datumhantering

- **`wwwroot/app.html` & `MainLayout.razor`**: Startar `Phew.Client` (`WasmApp.razor`) med synkron `<head>`-initiering av tema (`localStorage['phew.theme']` → `data-theme="light"|"dark"` och `meta[name="theme-color"]`), delat `MainLayout`, `NavMenu`, `ConnectivityService` och `RealtimeEventService`.
- **Delat anslutningstillstånd, separerad bannerpolicy och beständig `LastSyncedAt` (`ConnectivityService.cs`, `MainLayout.razor`, `wasm-realtime.js`)**:
  - `ConnectivityService` separerar internt synktillstånd (`IsBrowserOnline`, `IsServerReachable`, `IsEffectivelyOnline`, per-modul `_moduleStates` med `IsSyncing`, `PendingCount`, `LastSyncError` och `UnresolvedConflictCount` för `shopping`, `todo`, `calendar` m.fl.) från användarsynlig bannerpolicy (`BannerState`: `Hidden`, `Offline`, `Error`, `Syncing`, `Synced`).
  - Rutinmässiga online-mutationer, uppstartssynk, bakgrundsuppdateringar och SSE-drivna uppdateringar hålls tysta i den globala bannern. Vid återanslutning utan väntande offline-ändringar avfärdas offline-bannern direkt. Vid återanslutning med väntande offline-ändringar startas en återhämtningssession som visar transient synkprogress och en enda självrensande `3,5 s` bekräftelse (`"Ändringar synkroniserade"`) först när samtliga moduler nått `PendingCount == 0`, `!IsSyncing`, `LastSyncError == null` och `UnresolvedConflictCount == 0`.
  - `LastSyncedAt` uppdateras monotont vid faktiska lyckade synk-/snapshot-svar (`RecordSuccessfulSync` / `TryRecordSuccessfulSyncIso` från `ShoppingListPage`, `TodoPage`, `CalendarAndMenuClient`, `RecipeAndHomeClient` och `AdminClient`), persisteras webbläsarlokalt i `localStorage['phew.lastSyncedAt']` via `wasm-realtime.js` (`phewRealtime.getLastSyncedAt` / `setLastSyncedAt`) och återläses i `MainLayout.razor` vid start.
  - `#wasm-connectivity-banner` i `MainLayout.razor` renderar beständiga tillstånd (`is-offline`, `is-error`, klass `is-persistent`; `role="alert"` vid fel) i dokumentflödet inuti `.app-top-chrome` så att sidhuvudets kontroller aldrig skymmas, och transient återhämtningsåterkoppling (`is-syncing`, `is-synced`, klass `is-transient`) ur dokumentflödet (`position: absolute; top: 100%; left: 0; right: 0; pointer-events: none`) direkt under `.app-top-chrome` med `0 px` layout-, scroll- eller fokusskifte över alla rutter, teman och skärmstorlekar.
- **Lokal datumhantering (`SwedishLocalDateProvider`, `local-date.js`, `LocalDateSyncService`)**: `GetLocalToday()` beräknas dynamiskt från `TimeProvider.GetUtcNow()` och klientens IANA-tidszon. `MainLayout` initierar `phewLocalDate.init` med engångstimer till nästa lokala midnatt och förgrundsavstämning vid `visibilitychange`, `pageshow` och `online` (utan pollingloopar).

---

## 15. PWA-livscykel och Service Worker

- **Service Worker (`wwwroot/sw.js`, `wwwroot/js/pwa.js`, `Program.cs`, `OfflineAssetManifestBuilder.cs`)**:
  - Registreras med `updateViaCache: 'none'`, kontrollerar uppdateringar vid start/`visibilitychange`/`online` och laddar om en gång vid `controllerchange` utan att röra IndexedDB.
  - `/service-worker-assets.js` härleds vid uppstart av `OfflineAssetManifestBuilder` direkt från ASP.NET Core:s publicerade `Phew.Web.staticwebassets.endpoints.json` (utan manuellt underhållna listor) och serveras med `Cache-Control: no-cache, no-store, must-revalidate`. Manifestet inkluderar samtliga publicerade `_content/*` JS-isoleringsmoduler (t.ex. Fluent UI `Components/**/*.razor.js`) och fingertryckt RCL-CSS, samtliga `_framework/*` WASM-körtidsfiler (exkl. `blazor.server.js`/`blazor.web.js`) och `Phew.Web.modules.json`, medan `.map`, `.txt`, `.gz` och `.br` exkluderas.
  - Cache-namnet `phew-offline-shell-__OFFLINE_CACHE_HASH__-<manifestVersion>` beräknas dynamiskt i `Program.cs` från `OfflineShellBuildInfo.AssetManifest`, `Phew.Client`-assemblyns `ModuleVersionId`, `OfflineAssetManifest.Version`, `Phew.Web.staticwebassets.endpoints.json` och `/_framework/blazor.webassembly.js` (serveras med `Cache-Control: no-cache, no-store, must-revalidate`).
  - `sw.js` precachear app-skalet samt manifestets `_framework/*`- och `_content/*`-filer i begränsade batcher med fail-safe `install` (avbryter utan `skipWaiting()` vid fel så att fungerande cache bevaras), matchar med `{ ignoreSearch: true, ignoreVary: true }` så versionerade query-strängar (t.ex. `?v=4.13.2.25331`) och `Vary: Accept-Encoding` aldrig ger cache-miss, rensar äldre `phew-offline-shell-*`-cacher vid `activate`, cachar receptbilder i `phew-recipe-images-v1` (max `100` bilder) och lämnar `/api/*` helt ocacheade.
  - Som extra skyddslager kapslar `MainLayout.razor` `@Body` i en `<ErrorBoundary>` med svensk återhämtningsvy och automatisk återställning vid ruttbyte (`LocationChanged`).

---

## 16. JavaScript Interop och Adaptiva Snabbval

- **Horisontell svepnavigering (`swipe-gesture.js`, `window.phewSwipe`)**: Passiva touch-lyssnare på `.calendar-days-list` (`minHorizontalPx: 60`, `ratio: 1.5`, `edgeGuardPx: 24`, `clickSuppressMs: 400`) med städning i `DisposeAsync`.
- **Adaptiva snabbval (`quick-nav.js`, `window.phewQuickNav`, `HOME-NAV-1`)**: Lagrar enbart `scores`, `displayedOrder` och `hasEstablishedRanking` i `localStorage['phew.home.quickNavigation']` (inga personuppgifter/URL:er). Använder 14-dagars exponentiell halveringstid, `INACTIVITY_THRESHOLD = 0.1`, kallstartsskydd (`>= 2.0`) och `1.20x` relativ hysteres.
- **Övriga moduler**: `cooking-helper.js` (Wake Lock, tema, drawer, kalenderfilter i `localStorage`, touch/desktop drag-och-släpp för inköp/veckomeny/ingredienser), `calendar-push.js` och `recipe-picker.js`.

---

## 17. Autentisering, Auktorisering och Nätverkstillit

- **Ingen inbyggd användarautentisering**: Applikationen har inga användarkonton eller tokens på HTTP/SSE.
- **Nätverkskrav**: Avsedd enbart för betrott LAN/VLAN eller bakom autentiserande omvänd proxy. Alla klienter som når porten har full läs-/skrivrättighet, inklusive `GET /api/backup/export` och `POST /api/voice/shopping-list/add`.
- **Reverse proxy & HTTPS**: `Program.cs` konfigurerar inte `UseForwardedHeaders`; `Security:EnableHttpsRedirection` är `false` i `docker-compose.yml`.

---

## 18. Säkerhetskopiering och Återställning

PHEW! har tre former av säkerhetskopiering.

1. **Portabel applikationsnivå-ZIP (`ZipBackupService`):** Exporterar och återställer långlivad familjedata (`manifest.json` med `formatVersion: 1`, `application: "Phew"`, `data.json`, `images/recipes/*`). **Inköpslistan och `WeeklyMenuShoppingContributions` exkluderas** från exporter (`shoppingListItemCount: 0`) och bevaras oförändrade vid återställning.
   - Zip-Bomb-gränser: `MaxArchiveSizeBytes = 100 MB`, `MaxTotalUncompressedBytes = 500 MB`, `MaxEntryCount = 5 000`, `MaxJsonEntryBytes = 50 MB`, samt Zip-Slip-kontroll (`Path.GetFullPath`).
   - Atomär SQLite-transaktion med global låsordning `TodoService.WriteLock -> ShoppingListService.WriteLock`, transaktionell `RecipeId`-frikoppling på bevarade inköpsvaror vid `replaceExisting: true`, rensning av `OfflineMutationReceipts` vid `replaceExisting: true` samt `RestoreGeneration`/`SourceRestoreGeneration`-uppdatering före notifiering.
2. **Teknisk volymbackup (`scripts/deploy.ps1`, `scripts/rollback.ps1`):** Råkopia av `/app/data` inklusive `phew.db` och operativ synkmetadata.
3. **Serverstyrd återställning från `/backup` (`RestoreCoordinator`).** Före filbytet sparas en SQLite-snapshot, bilder och nycklar i datavolymen. Vid avbrott kan följande manuella åtgärd behövas.

### Manuell återgång efter avbruten återställning

**Använd bara vid startfelet `Ofullständig återställning. Kontrollera .restore-pending …`.** Målet är att återgå till läget **före** återställningsförsöket. Markören anger vilken katalog som hör till försöket. Den visar inte hur långt filbytet kom. Även en fungerande live-databas kan ha fel bilder eller nycklar. Ta aldrig bort markören som första åtgärd.

Gäller standardinstallationen på Ubuntu med lokal Docker, containern `phew` och den namngivna volymen `phew-data` på `/app/data`. Kör blocken i ordning i **samma separata Bash-session** med Docker-behörighet. Använd en skyddad värddisk med plats för hela volymen och en extra databas. Volymen behöver plats för ytterligare en uppsättning databas, bilder och nycklar. Arkivet innehåller privata nycklar. Håll klienter, driftsättningar och andra skrivare borta under hela arbetet.

`Program.cs` kontrollerar `/app/data/.restore-pending` före databasinitiering. Filen innehåller den absoluta containersökvägen till `/app/data/phew_restore_rollback_<32 hextecken>`. I kommandona nedan är detta `$rb`. `RestoreCoordinator.BackupLiveStateToRollbackDirAsync` sparar följande delar tillsammans.

| Bevarat underlag | Återläggs till |
|---|---|
| `$rb/database/phew.db` | `/app/data/phew.db` |
| `$rb/images/` | `/app/data/images/` |
| `$rb/keys/` | `/app/data/keys/` |

**Kör ett block i taget. Vid fel eller osäkerhet, avbryt.** Kör inte nästa block. Behåll volymen, markören och alla underlag. Välj aldrig katalog efter datum. Om markören är oläslig eller underlaget saknas, är skadat eller verkar ofullständigt krävs separat granskning av en känd god kopia. `rollback.ps1 -RestoreData` ersätter hela volymen och kan förstöra underlaget.

#### 1. Bekräfta installationen och stoppa skrivningar

```bash
bash
```

```bash
set -euo pipefail
umask 077
command -v sqlite3
docker context show
docker info --format 'Docker-värd: {{.Name}}'
docker logs --tail 80 phew 2>&1
docker inspect -f '{{range .Mounts}}{{println .Type .Name .Destination}}{{end}}' phew
vol=$(docker inspect -f '{{range .Mounts}}{{if eq .Destination "/app/data"}}{{.Name}}{{end}}{{end}}' phew)
test "$vol" = phew-data
docker inspect -f '{{range .Config.Env}}{{println .}}{{end}}' phew | grep -Fx 'Storage__DataPath=/app/data'
img=$(docker inspect -f '{{.Image}}' phew)
cid=$(docker inspect -f '{{.Id}}' phew)
```

Kontrollera värdnamnet och att loggen visar startspärren för `.restore-pending` innan du stoppar containern. Om SQLite-klienten saknas, installera den på Ubuntu med `sudo apt-get install sqlite3` och börja om från steg 1.

```bash
test "$(docker inspect -f '{{.Id}}' phew)" = "$cid"
docker stop -t 30 phew
stopped() {
  test "$(docker inspect -f '{{.Id}}' phew)" = "$cid"
  test "$(docker inspect -f '{{.State.Status}}' phew)" = exited
  docker volume inspect "$vol" >/dev/null
  local writers
  writers=$(docker ps -q --filter "volume=$vol")
  test -z "$writers"
}
stopped
work=$(mktemp -d "$HOME/phew-recovery.XXXXXXXX")
printf 'Skyddad arbetskatalog: %s\n' "$work"
df -h "$work"
```

Följande hjälpanrop använder den stoppade containerns exakta image utan att starta PHEW! eller montera extern lagring.

#### 2. Identifiera underlaget och säkra hela volymen

```bash
ro() {
  docker run --rm --network none --user app --entrypoint /bin/sh \
    --mount "type=volume,src=$vol,dst=/app/data,readonly" "$img" -eu -c "$@"
}
rb=$(ro 'cd /app/data; test -f .restore-pending; test ! -L .restore-pending; cat .restore-pending')
[[ "$rb" =~ ^/app/data/phew_restore_rollback_[0-9a-f]{32}$ ]]
printf 'Underlag: %s\n' "$rb"
ro '
  cd /app/data
  command -v cmp
  command -v diff
  printf %s "$1" | cmp - .restore-pending
  test -d "$1" && test ! -L "$1" || exit 1
  test -s "$1/database/phew.db"
  test -f "$1/database/phew.db"
  test -d "$1/images"
  test -d "$1/keys"
  unexpected=$(find "$1" ! -type f ! -type d -print)
  test -z "$unexpected"
  test ! -s "$1/database/phew.db-wal"
  test ! -s "$1/database/phew.db-journal"
  du -sh /app/data
  du -sh "$1/database" "$1/images" "$1/keys"
  df -h /app/data
  find "$1/images" "$1/keys" -type f -printf "%s %p\n"
' sh "$rb"
```

Kontrollera utrymme, förväntade bilder och nyckelfiler. En tom katalog kan vara avsiktlig. Avbryt om det inte går att förklara innehållet. En icke-tom WAL eller journal i rollbackkatalogen behöver särskild SQLite-granskning. Kopiera aldrig sådana filer till den återlagda databasen.

```bash
stopped
rootro=(docker run --rm -i --network none --user 0 --entrypoint tar
  --mount "type=volume,src=$vol,dst=/app/data,readonly" "$img")
"${rootro[@]}" -C /app/data -cf - . < /dev/null > "$work/before.tar"
"${rootro[@]}" -C /app/data -df - < "$work/before.tar"
(cd "$work" && sha256sum before.tar > before.sha256 && sha256sum -c before.sha256)
```

`tar -d` ska avslutas utan skillnader och kontrollsumman ska ge `OK`. Kopian omfattar även markören, befintliga livefiler, WAL/SHM, lokala backuper och rollbackkatalogen.

#### 3. Verifiera den bevarade databasen utan att ändra källan

```bash
ro 'cat "$1/database/phew.db"' sh "$rb" > "$work/snapshot.db"
hash=$(sha256sum "$work/snapshot.db" | cut -d' ' -f1)
ro 'printf "%s  %s/database/phew.db\n" "$2" "$1" | sha256sum -c -' sh "$rb" "$hash"
uri="file:$work/snapshot.db?mode=ro&immutable=1"
test "$(sqlite3 -bail "$uri" 'PRAGMA integrity_check;')" = ok
fk=$(sqlite3 -bail "$uri" 'PRAGMA foreign_key_check;')
test -z "$fk"
sqlite3 -bail -header -column "$uri" \
  'SELECT count(*) AS Recipes FROM Recipes;
   SELECT count(*) AS ShoppingListItems FROM ShoppingListItems;
   SELECT count(*) AS FamilyMembers FROM FamilyMembers;
   SELECT SyncEpoch FROM ShoppingListSyncStates WHERE Id=1;'
printf 'SHA-256: %s\n' "$hash"
```

Kontrollera att antalen stämmer med förväntat läge före avbrottet. Anteckna `SyncEpoch`. `RestoreCoordinator` sparar de ursprungliga SHA-256-värdena endast i minnet. Efter en omstart kan kontrollerna visa att databasen är strukturellt läsbar och att kopieringen är exakt. De kan inte bevisa att underlaget varit oförändrat sedan avbrottet. Jämför med oberoende underlag om det finns.

#### 4. Återlägg en verifierad kopia och behåll de avbrutna livefilerna

Fortsätt bara om du har godkänt underlaget och vill återgå till det. Blocket nedan körs som `app`, kopierar till en ny katalog på samma volym och flyttar undan tidigare livefiler. Det lämnar både originalunderlaget och `local-backups/` orörda. Markören ligger kvar under hela bytet.

```bash
stopped
(cd "$work" && sha256sum -c before.sha256)
rw() {
  docker run --rm --network none --user app --entrypoint /bin/sh \
    --mount "type=volume,src=$vol,dst=/app/data" "$img" -eu -c "$@"
}
rw '
  cd /app/data
  umask 077
  printf %s "$1" | cmp - .restore-pending
  hold=$(mktemp -d /app/data/manual-recovery.XXXXXXXX)
  echo "Undanlagda livefiler: $hold"
  mkdir "$hold/new"
  cp "$1/database/phew.db" "$hold/new/phew.db"
  cp -R "$1/images" "$1/keys" "$hold/new/"
  verify() {
    printf "%s  %s/phew.db\n" "$2" "$3" | sha256sum -c -
    diff -qr "$1/images" "$3/images"
    diff -qr "$1/keys" "$3/keys"
  }
  verify "$1" "$2" "$hold/new"
  for f in phew.db phew.db-wal phew.db-shm phew.db-journal images keys .rotate-sync-epoch; do
    if test -e "$f" || test -L "$f"; then mv "$f" "$hold/"; fi
  done
  mv "$hold/new/phew.db" "$hold/new/images" "$hold/new/keys" .
  verify "$1" "$2" /app/data
  touch .rotate-sync-epoch
  sync
' sh "$rb" "$hash"
```

Anteckna sökvägen `manual-recovery.…`. Vid avbrott mitt i bytet, behåll även denna katalog och den första `before.tar`. Starta inte containern med en blandad uppsättning filer. Signalen `.rotate-sync-epoch` följer samma rutin som vid teknisk databasåterställning. `DbInitializer` roterar inköpslistans synkepok vid uppstart.

#### 5. Frigör startspärren och kontrollera PHEW!

**Först när alla kontroller ovan har lyckats** får markören tas bort. Kontrollera på nytt att den pekar på samma underlag. Starta den befintliga containern med samma image och inställningar.

```bash
stopped
rw '
  cd /app/data
  test ! -L .restore-pending
  printf %s "$1" | cmp - .restore-pending
  printf "%s  phew.db\n" "$2" | sha256sum -c -
  diff -qr "$1/images" images
  diff -qr "$1/keys" keys
  for f in phew.db-wal phew.db-shm phew.db-journal; do
    test ! -e "$f"
    test ! -L "$f"
  done
  mkdir -p images/recipes
  test -f .rotate-sync-epoch
  rm -- .restore-pending
  sync
' sh "$rb" "$hash"
docker start "$cid"
healthy=no
for attempt in {1..30}; do
  if docker exec phew dotnet Phew.Web.dll --healthcheck &&
     docker exec phew sh -ec "test ! -e /app/data/.restore-pending; test ! -e /app/data/.rotate-sync-epoch"; then
    healthy=yes
    break
  fi
  sleep 2
done
if test "$healthy" != yes; then
  docker stop -t 30 phew
  docker logs --tail 100 phew 2>&1
  exit 1
fi
docker logs --tail 80 phew 2>&1
docker inspect -f '{{.State.Status}} {{.State.Health.Status}}' phew
```

Den inbyggda kontrollen anropar `/health` på containerport 8080 och kontrollerar SQLite. Docker kan fortfarande visa `starting` fram till nästa hälsokontroll. Vänta på `healthy`. Kontrollera recept, bilder, familjemedlemmar, inköpslista och synkronisering i en kontrollerad klient innan övrig trafik släpps på. Vid fel efter att spärren tagits bort, stoppa med `docker stop -t 30 phew` och behåll allt underlag för manuell felsökning. Automatisk rollback körs inte av denna procedur. Behåll säkerhetskopian och de undanlagda filerna skyddade tills återgången är godkänd.

---

## 19. Docker-driftsättning, Persistens och Rollback

- **`Dockerfile`**: Multi-stage (`mcr.microsoft.com/dotnet/sdk:10.0` → `aspnet:10.0` med `tesseract-ocr`, `tesseract-ocr-swe`, `tesseract-ocr-eng`), kör som icke-root `USER app`, port `8080`, `VOLUME ["/app/data"]` och `HEALTHCHECK` via `dotnet Phew.Web.dll --healthcheck` (`/health` → `SELECT 1;`).
- **`docker-compose.yml`**: Volym `phew-data:/app/data` (`phew.db`, `images/recipes/`, `keys/`), `TZ=Europe/Stockholm`, `Security__EnableHttpsRedirection=false`, `stop_grace_period: 15s`.
- **`scripts/deploy.ps1` & `scripts/rollback.ps1`**: Se [`README.md`](README.md) för kommandon och flöde.

---

## 20. Automatiserad Testning

Testprojektet `tests/Phew.Tests` innehåller **53 C#-testfiler** och **9 Node.js-testfiler**:
- **Domänenhetstester (`Core/`)**: `SwedishIngredientParser`, `VoiceShoppingListParser`, `ServingCalculator`, `ShoppingListAggregator`, `WeeklyMenuGenerator`, `CalendarRecurrenceExpander`, `CalendarMemberFilter`, `SwedishLocalDateProvider`, m.fl.
- **Integrationstester (`Infrastructure/`, `Integration/`, `Backup/`, `Push/`, `Storage/`)**: SQLite-tester, `ZipBackupService`, `SsrfValidator`, Web Push, `OfflineMutationReceipts` samt `WebApplicationFactory<Program>` (`WasmApiEndpointsTests`, `ShoppingListSyncApiTests`, `WebAppIntegrationTests`, `OfflineAssetsServiceWorkerTests`).
- **Komponenttester (`Components/`)**: `WasmProductionComponentTests` (rök- och paritetstester för `Phew.Client`) samt kvarvarande validator-/hjälpartester. (Stegvis återuppbyggnad av full funktionell UI-testtäckning spåras under `TECH-DEBT-WASM-UI-TESTS` i [`BACKLOG.md`](BACKLOG.md).)
- **JavaScript-tester (`tests/Phew.Tests/js/`)**: `local-date.test.js`, `modal-scroll.test.js`, `offline-shopping-prod.test.js`, `quick-nav.test.js`, `service-worker-offline.test.js`, `shopping-wasm-bridge.test.js`, `swipe-gesture.test.js`, `todo-lifecycle.test.js`, `todo-wasm-bridge.test.js`.
