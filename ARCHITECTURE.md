# PHEW! — Arkitektur och Teknisk Specifikation

> **Family life, sorted.**  
> Denna specifikation beskriver den verifierade tekniska arkitekturen för **PHEW!** (ursprungligen startad som *Receptbanken*). För visuella riktlinjer och godkända designbeslut se [`DESIGN.md`](DESIGN.md); för prioriterad utvecklingsplan och status se [`BACKLOG.md`](BACKLOG.md).

---

## 1. Syfte och Omfattning

**PHEW!** är en självhostad webbapplikation för hushållets vardagsorganisation, byggd för att köras på en lokal Ubuntu Linux-hemserver via Docker utan externa molntjänster, abonnemang eller AI-API:er.

Applikationen omfattar följande funktionella områden:

- **Startsida (`/`)**: Dagens middag (`GetTodaysPlannedMealAsync`), adaptiva webbläsarlokala snabbval (`HOME-NAV-1`) och kalendersammanfattning i Hybrid-stil (`HOME-UX-2`). Morgondagens middag har tagits bort från startsidan.
- **Recept & Familjebetyg (`/recept`, `/recept/{id}`, `/favoriter`, `/kategorier`, `/importera`, `/recept/{id}/laga`)**: Skapa, redigera, duplicera, betygsätta per familjemedlem (inklusive Bayesiansk dämpning), skala portioner, importera recept deterministiskt från webben med SSRF-skydd samt laga mat i steg-för-steg-läge med Screen Wake Lock.
- **Veckomeny (`/veckomeny`)**: Veckoplanering med kategoribaserad menygenerator (viktad matchning mot recept och skafferiminne) samt integrerad inköpslisteöverföring med bidragsspårning.
- **Delad Inköpslista (`/inkopslista` & `POST /api/voice/shopping-list/add`)**: Realtidssynkroniserad inköpslista med enhetsnormalisering, sammanslagning av kompatibla mått, mängdfri importstandard och röstintegrations-API.
- **Familjekalender (`/kalender`)**: Återkommande serier, enskilda undantag, relationella familjemedlemsdeltagare med äldre CSV-kompatibilitet, webbläsarlokal medlemsfiltrering, horisontell svepnavigering och Web Push-påminnelser (RFC 8291/8292).
- **Delade Att göra-listor (`/att-gora`)**: Flera aktiva och arkiverade listor med realtidssynk.
- **Inställningar (`/installningar`)**: Hantering av familjemedlemmar och val av tema (Ljust, Mörkt, System).
- **Säkerhetskopiering (`/backup` & `GET /api/backup/export`)**: Portabel `.zip`-export och atomär/transaktionell återställning.

### 1b. Ruttstandard (`ROUTING-1` — fastställd namnkonvention, planerad migrering)

- **Språkoberoende tekniska identifierare**: PHEW! ska använda engelska, språkoberoende tekniska identifierare och URL-sökvägar i lowercase `kebab-case`, oavsett vilket språk som är valt i användargränssnittet. Användarsynliga texter och etiketter förblir lokaliserade.
- **Målexempel**: `/inkopslista` → `/shopping-list`, `/hemekonomi-poc` → `/household-finances-poc`.
- **Migreringsstatus**: Befintliga produktionsrutter ovan gäller tills `ROUTING-1` genomförs. `ROUTING-1` är uppskjuten till efter utvärdering av `ARCH-OFFLINE-1B` (isolerad Blazor WebAssembly-POC) så att eventuell ruttmigrering samordnas med den valda klientarkitekturen. Framtida migrering ska bevara bakåtkompatibilitet där det behövs, undvika onödiga ändringar av redan etablerade engelska rutter/API-kontrakt och aldrig ogiltigförklara lokalt lagrad offlinedata eller väntande operationer.

---

## 2. Teknologistack och Lösningsstruktur

| Lager / Område | Verifierad teknologi | Roll i systemet |
| :--- | :--- | :--- |
| **Plattform** | .NET 10 LTS (`net10.0`), `Nullable=enable`, `ImplicitUsings=enable` | Gemensam körtid och kompilatorinställningar (`Directory.Build.props`) |
| **Webbramverk** | ASP.NET Core Blazor Web App (Interactive Server) + Minimal API | Realtids-UI över SignalR-krets samt lätta HTTP-endpoints (`/health`, `/api/*`) |
| **UI-komponenter** | `Microsoft.FluentUI.AspNetCore.Components` & `.Icons` (`4.13.2`) | Grundkomponenter och Fluent-ikoner |
| **Databas & ORM** | SQLite 3 (WAL-läge) + `Microsoft.EntityFrameworkCore.Sqlite` (`10.0.0`) | Filbaserad relationsdatabas via `IDbContextFactory<AppDbContext>` |
| **HTML-parsning** | `AngleSharp` (`1.4.0`) | HTML5-parsning vid receptimport (enbart DOM-läsning, ingen skriptexekvering) |
| **Bildhantering** | `SixLabors.ImageSharp` (`3.1.12`) | Magic-bytes-validering, omskalning, EXIF-strippning och WebP-kodning |
| **Testning** | `xUnit` (`2.9.3`), `bUnit` (`1.40.0`), `FluentAssertions` (`6.12.2`), `Microsoft.AspNetCore.Mvc.Testing` (`10.0.0`), Node.js | Enhets-, databas-, komponent-, fullstack- och JS-tester |
| **Driftsättning** | Docker multi-stage (`sdk:10.0` / `aspnet:10.0`), Docker Compose | Icke-root-container (`USER app`) med persistent volym `/app/data` |

```mermaid
graph TD
    subgraph Client ["Webbläsare / PWA"]
        UI["Blazor Interactive Server UI"]
        SW["Service Worker (sw.js)"]
        JS["JS Interop (cooking-helper, swipe-gesture, reconnect-handler, calendar-push)"]
    end

    subgraph WebHost ["Phew.Web (ASP.NET Core .NET 10)"]
        Circuit["SignalR Circuit + Antiforgery"]
        Endpoints["Minimal API (/health, /api/backup/export, /api/voice/shopping-list/add)"]
        BgPush["CalendarReminderBackgroundService (30s)"]
    end

    subgraph Infra ["Phew.Infrastructure"]
        AppSvc["Applikationstjänster (IDbContextFactory)"]
        Importers["WebRecipeImporter + SsrfValidator"]
        Push["WebPushClient + CalendarReminderScheduler + VapidKeyProvider"]
        Backup["ZipBackupService + LocalImageStorageService"]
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

    UI <-->|SignalR| Circuit
    UI --> JS
    SW --> Push
    Circuit --> AppSvc
    Endpoints --> AppSvc
    Endpoints --> Backup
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

## 3. Projektberoenden och Ansvarsgränser

Lösningen (`Phew.sln`) består av **4 projekt**:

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
│   │   ├── Models/             # Entiteter och DTO:er
│   │   └── Services/           # Rena domänalgoritmer, parsers och 5 singleton-notifiers
│   ├── Phew.Infrastructure/    # Refererar Phew.Core
│   │   ├── Backup/             # ZipBackupService
│   │   ├── Data/               # AppDbContext, DbInitializer
│   │   ├── Importers/          # WebRecipeImporter, JsonLdRecipeExtractor, HtmlFallbackExtractor, SsrfValidator, m.fl.
│   │   ├── Migrations/         # 12 EF Core-migreringar
│   │   ├── Push/               # VapidKeyProvider, PushEndpointValidator, PushSubscriptionService, WebPushClient, CalendarReminderScheduler
│   │   ├── Services/           # RecipeService, CategoryService, ShoppingListService, WeeklyMenuService, CalendarService, TodoService, FamilyMemberService, RecipeRatingService
│   │   └── Storage/            # LocalImageStorageService
│   └── Phew.Web/               # Refererar Phew.Core & Phew.Infrastructure
│       ├── Components/         # Layout/, Pages/, Calendar/, Common/, Recipes/, WeeklyMenu/, App.razor, Routes.razor
│       ├── Services/           # AppNotificationService, AppThemeService, CalendarReminderBackgroundService
│       ├── wwwroot/            # app.css, manifest.webmanifest, ikoner, js/*
│       └── Program.cs          # DI-registrering, middleware, Minimal API, uppstartsinitiering
└── tests/
    └── Phew.Tests/             # Refererar Phew.Core, Phew.Infrastructure, Phew.Web (76 C#-testfiler + 2 JS-testfiler)
```

---

## 4. Dependency Injection och Tjänstelivslängder

Konfigurerat i `src/Phew.Web/Program.cs`:

- **Databasfabrik**: `AddDbContextFactory<AppDbContext>` med `UseSqlite($"Data Source={dbPath}")`. Alla tjänster skapar och disponerar kortlivade kontexter per operation (`await using var db = await _dbFactory.CreateDbContextAsync(ct)`), vilket eliminerar samtidighetsfel och långlivade change-trackers i Blazor Server.
- **Singletons**:
  - `TimeProvider.System`, `IRandomProvider` (`SystemRandomProvider`), `IImageStorageService` (`LocalImageStorageService`), `RecipeImageLock`
  - Domänmotorer & parsers: `ServingCalculator`, `ShoppingListAggregator`, `PantryIngredientMatcher`, `WeeklyMenuGenerationWeights`, `WeeklyMenuGenerator`, `SwedishIngredientParser`, `VoiceShoppingListParser`, `JsonLdRecipeExtractor`, `HtmlFallbackExtractor`, `HtmlRecipeTextExtractor`, `RecipeTextParser`
  - Realtids-notifiers: `ShoppingListNotifier`, `CalendarNotifier`, `TodoNotifier`, `FamilyMemberNotifier`, `RecipeRatingNotifier`
  - Web Push-kärna: `IVapidKeyProvider` (`VapidKeyProvider`), `PushSubscriptionService`, `CalendarReminderScheduler`
- **Scoped (per SignalR-krets eller HTTP-anrop)**:
  - `ILocalDateProvider` (`SwedishLocalDateProvider`), `LocalDateSyncService`
  - Applikationstjänster: `RecipeService`, `CategoryService`, `ShoppingListService`, `WeeklyMenuService`, `CalendarService`, `TodoService`, `FamilyMemberService`, `RecipeRatingService`, `IBackupService` (`ZipBackupService`)
  - UI-tjänster: `AppNotificationService`, `AppThemeService`
- **Transient via `AddHttpClient`**:
  - `IRecipeImporter` (`WebRecipeImporter`) — `10 s` timeout, `SsrfValidator.CreateSafeSocketsHttpHandler()`
  - `IWebPushClient` (`WebPushClient`) — `10 s` timeout, `SsrfValidator.CreateSafeSocketsHttpHandler()`
- **Bakgrundstjänst**:
  - `CalendarReminderBackgroundService` (`AddHostedService`) — pollar `CalendarReminderScheduler` (Singleton) var 30:e sekund.

---

## 5. Databasarkitektur och Entitetsrelationer

`AppDbContext` hanterar **26 `DbSet`-tabeller** över **13 EF Core-migreringar**. Vid uppstart kör `DbInitializer.InitializeAsync`:
1. `context.Database.MigrateAsync()` (avbryter uppstart vid fel).
2. `PRAGMA journal_mode = WAL;` och `PRAGMA foreign_keys = ON;`.
3. Initierar `ShoppingListSyncStates` (`Id = 1`) och roterar `SyncEpoch` om engångssignalen `{DataPath}/.rotate-sync-epoch` finns.
4. Seedar 6 standardkategorier och 1 introduktionsrecept (*Klassiska Svenska Pannkakor*) om `Categories` är tom.

### Recept, Betyg, Veckomeny och Inköpslista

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
```

### Familjekalender, Web Push och Att göra-listor

```mermaid
erDiagram
    CalendarEvents ||--o{ CalendarEventExceptions : "1:N (Cascade)"
    CalendarEvents ||--o{ CalendarEventParticipants : "1:N (Cascade)"
    FamilyMembers ||--o{ CalendarEventParticipants : "1:N (Cascade)"
    CalendarEventExceptions ||--o{ CalendarEventExceptionParticipants : "1:N (Cascade)"
    FamilyMembers ||--o{ CalendarEventExceptionParticipants : "1:N (Cascade)"
    PushSubscriptions ||--o{ CalendarReminderDeliveries : "1:N (Cascade)"
    CalendarEvents ||--o{ CalendarReminderDeliveries : "1:N (Cascade)"
    TodoLists ||--o{ TodoItems : "1:N (Cascade)"
```

Samtliga 26 `DbSet`-tabeller i `AppDbContext`:
1. `Recipes`, 2. `Ingredients`, 3. `Instructions` (`InstructionStep`), 4. `Categories`, 5. `RecipeCategories`, 6. `ShoppingListItems`, 7. `WeeklyMenus`, 8. `WeeklyMenuDays`, 9. `WeeklyMenuDayCategories`, 10. `WeeklyMenuPantryItems`, 11. `WeeklyMenuShoppingContributions`, 12. `CalendarEvents`, 13. `CalendarEventExceptions` (unikt index på `(CalendarEventId, OccurrenceDate)`), 14. `CalendarEventParticipants` (sammansatt PK `(CalendarEventId, FamilyMemberId)`), 15. `CalendarEventExceptionParticipants` (sammansatt PK `(CalendarEventExceptionId, FamilyMemberId)`), 16. `PushSubscriptions`, 17. `CalendarReminderDeliveries` (unikt index på `(PushSubscriptionId, CalendarEventId, OccurrenceDate, EventTimeSignature, ReminderOffsetMinutes)`), 18. `CalendarReminderSystemStates` (singletonrad `Id = 1` med `LastContentRestoredAtUtc`), 19. `TodoLists`, 20. `TodoItems`, 21. `FamilyMembers`, 22. `RecipeRatings` (unikt index på `(RecipeId, FamilyMemberId)`), 23. `ShoppingListSyncStates` (singletonrad `Id = 1`), 24. `ShoppingListSyncClients`, 25. `ShoppingListSyncReceipts` (unikt index på `(ClientId, OpId)`), 26. `ShoppingListSyncItemMappings` (unikt index på `(ClientId, LocalItemId)`).

---

## 6. Recepthantering, Import, Bildlagring och Familjebetyg

- **CRUD, Duplicering och Delad Bildintegritet (`RecipeService`, `RecipeImageLock`)**: Hanterar recept, ingredienser (`Quantity`, `QuantityMax`, `Unit`, `Name`, `Preparation`, `Comment`, `GroupHeader`), instruktionssteg och kategorier.
  - **Delad referenssemantik (`BUG-2` åtgärdad)**: `DuplicateRecipeAsync` delar oföränderliga bildfiler (`ImagePath`) utan filkopiering eller schemaändring, vilket även skyddar befintliga recept med delad `ImagePath` och bevarar full ZIP-backupkompatibilitet.
  - **Commit-ordning och referenskontroll**: `UpdateRecipeAsync` och `DeleteRecipeAsync` sparar alltid databasändringen först (`SaveChangesAsync`) och raderar den gamla bildfilen först efter lyckad commit och kontroll av att inga andra recept (inklusive normaliserade sökvägsvarianter) refererar till filen.
  - **Felhantering och samtidighet**: Misslyckade eller avbrutna databasoperationer lämnar befintliga bildfiler intakta, och fysiska städ­fel efter lyckad databascommit loggas som varning utan att ge sken av databas-rollback. `RecipeImageLock` (Singleton) serialiserar bildmuteringar per normaliserad `ImagePath` över samtliga scopade `RecipeService`-instanser och Blazor-kretsar i deterministisk låsordning.
- **Deterministisk Webbimport (`WebRecipeImporter`)**:
  - `SsrfValidator.CreateSafeSocketsHttpHandler()` validerar protokoll (`http`/`https`), DNS och IP-adress direkt i `ConnectCallback` (skydd mot DNS Rebinding/TOCTOU, loopback, RFC 1918, länk-lokala, CGNAT, multicast och IPv4-mapped IPv6) samt kontrollerar manuellt upp till 5 omdirigeringar. Max svar `5 MB`, timeout `10 s`.
  - Extraherar via `JsonLdRecipeExtractor` (Schema.org `Recipe` / `@graph`, ISO 8601-tider, `HowToStep`/`HowToSection`) med fallback till `HtmlFallbackExtractor` och `SwedishIngredientParser`.
  - Importerat recept sparas aldrig automatiskt; användaren granskar alltid utkastet innan lagring.
- **Lokal Bildlagring (`LocalImageStorageService`)**: Validerar filändelse (`.jpg`, `.jpeg`, `.png`, `.webp`) och magic bytes (max `10 MB`), skalar om och sparar som `{guid}.webp` under `{DataPath}/images/recipes/` med `Path.GetFullPath`-gränskontroll begränsad strikt till den hanterade receptbildkatalogen vid borttagning. Serveras via `/images`.
- **Familjebetyg (`RecipeRatingService`)**: 1–5 stjärnor per familjemedlem med check constraint `CK_RecipeRatings_Stars` och Bayesiansk dämpning för sortering/visning.

---

## 7. Veckomeny och Inköpslisteintegration

- **Veckomeny (`WeeklyMenuService`, `WeeklyMenuGenerator`)**: Planerar måndagsbaserade veckor (`WeeklyMenu`, `WeeklyMenuDay`) med kategorikrav per dag (`WeeklyMenuDayCategory`) och skafferivaror (`WeeklyMenuPantryItem`).
- **Bidragsspårning (`WeeklyMenuShoppingContribution`)**: Spårar vilka råvaror och mängder som varje veckomenydag lagt till i inköpslistan. När ett recept byts ut eller tas bort från en dag räknas förhandsgranskningen (`WeeklyMenuShoppingPreview`) om så att tidigare bidrag kan justeras utan att orelaterade manuella varor raderas.

---

## 8. Delad Inköpslista, Aggregering och Röst-API

- **Aggregering (`ShoppingListAggregator`)**:
  - **Enhetsnormalisering & kompatibla mått**: Normaliserar enheter och summerar kompatibla viktmått (`g`, `kg`, `hg` -> `g`) och volymmått (`ml`, `cl`, `dl`, `l`, `krm`, `tsk`, `msk`), inklusive intervall (`Quantity`–`QuantityMax`). `FormatTotalForDisplay` föredrar befintlig rads enhet vid överlappning om omvandlingen är exakt inom två decimaler.
  - **Inkompatibla enheter och förpackningsstorlekar**: Råvaror med inkompatibla mått (t.ex. `st` vs `g`) eller motstridiga förpackningsstorlekar slås **inte** samman och görs inte om till mängdfria rader, utan behålls som **separata poster**.
  - **Mängdfria poster**: En mängdfri post kan slås samman med en kompatibel mängdangiven eller annan mängdfri post för samma kanoniska råvara (om den mängdfria posten saknar inkompatibel enhet); kommentarer bevaras.
  - **Skydd av avbockade varor**: Poster med `IsChecked == true` ignoreras av `FindCompatibleMatch` och muteras aldrig vid nya tillägg.
- **Importförhandsgranskning & Standardval**:
  - Både `RecipeShoppingPreviewModal` (från `/inkopslista`) och `WeeklyMenuShoppingPreview` (från `/veckomeny`) använder `ShoppingImportQuantityModeControl`, som har **`ShoppingImportQuantityMode.QuantityFree` ("Utan mängd och enhet") som standardval** med möjlighet till tillfällig växling och per-rad-överstyrning.
  - *Känd inkonsekvens (`SHOP-IMPORT-5`):* Knappen "Lägg till i inköpslista" i `RecipeDetail.razor` anropar direkt `ShoppingListService.AddRecipeIngredientsAsync` utan förhandsgranskning och importerar med mängder.
- **Röst-API (`POST /api/voice/shopping-list/add`)**: Tar emot `VoiceShoppingListRequest` (`items`, max `50` fraser, max `200` tecken per fras), tolkar svenska antal/enheter via `VoiceShoppingListParser`, lägger till ej befintliga oavbockade varor via `ShoppingListService.AddVoiceItemsAsync` och notifierar öppna kretsar via `ShoppingListNotifier`.

---

## 8b. Offline-synkronisering för Inköpslistan (`OFFLINE-1C`)

- **Versionerat synkkontrakt (`v1`, `ShoppingListSyncService`)**:
  - `GET /api/v1/shopping-list/sync/snapshot`: Returnerar auktoritativ snapshot (`ContractVersion = 1`, `DatasetId`, `SyncEpoch`, `ServerRevision`, `GeneratedAtUtc`, ordnade `Items`).
  - `POST /api/v1/shopping-list/sync/operations`: Tar emot ordnade batchar (max `50` operationer, max `64 KB` body) med `ClientId`, `DatasetId`, `SyncEpoch`, stabila `OpId` och strikt sekvensnummer (`Seq >= 1`). Stödjer `add_item` (`LocalItemId`, `RawText` via `SwedishIngredientParser` + `ShoppingListAggregator.MergeSingleItem`) och `set_checked` (`TargetServerItemId` eller `TargetLocalItemId`, `DesiredChecked`, obligatorisk `ExpectedState` när `TargetServerItemId` markeras som `DesiredChecked = true`). Returnerar per-operation kvittens och resulterande auktoritativ snapshot.
- **Transaktioner, låsning & idempotens**:
  - Samtliga synkmutationer körs under `ShoppingListService.WriteLock` (utan nästlad låsning) i en enda SQLite-transaktion som atomärt sparar `ShoppingListItems`, `ShoppingListSyncStates.ServerRevision`, `ShoppingListSyncClients`, `ShoppingListSyncReceipts` och `ShoppingListSyncItemMappings`.
  - Samtliga online-, röst-, recept- och veckomenymutationsvägar i `ShoppingListService` stegar upp `ShoppingListSyncStates.ServerRevision` via `ShoppingListSyncStateHelper.IncrementRevisionAsync`.
  - Återsända `OpId` med identisk kanonisk SHA-256-nyttolast returnerar `duplicate` tillsammans med `OriginalOutcome` (inklusive ursprungligt konflikts- eller avvisningsutfall) och ursprunglig mappning utan att dubbla mängder; återanvänt `OpId` med avvikande innehåll avvisas med `conflict_op_id_reused`; sekvensluckor avvisas med `conflict_sequence_gap`.
  - **Sekvenskonsumtion**: Alla sekvensriktiga operationer (`Seq == LastAcceptedSeq + 1`) — inklusive `applied`, terminala affärskonflikter (`conflict_deleted`, `conflict_missing_mapping`, `conflict_merged_item`, `conflict_quantity_changed`) och payload-ogiltiga operationer (`rejected_invalid`) — konsumerar `Seq` och sparar kvittens så att klientens utlåda (*outbox*) aldrig blockeras permanent.
- **Konservativ konflikthantering**:
  - Vid oförändrad vara gäller senast accepterade `set_checked`-operation (*desired-state*).
  - Raderad vara (`conflict_deleted`) återskapas aldrig, och ny vara med samma namn får nytt `Autoincrement`-ID.
  - Om `ExpectedState` saknas vid `set_checked(TargetServerItemId, DesiredChecked = true)` avvisas operationen med `rejected_invalid` (kan inte kringgå mängdskyddet). Om servervarans mängd/enhet/namn ändrats sedan klientens snapshot (`ExpectedState`) eller sedan lokalt skapande nekas `DesiredChecked = true` med `conflict_quantity_changed` och servervaran bevaras.
  - Om offline-tillagd vara slagits samman med en befintlig oavbockad servervara (`MergedIntoExisting = true`) nekas efterföljande `set_checked` med `conflict_merged_item` så att orelaterade servermängder aldrig tyst bockas av.
- **Identitet & teknisk rollback**:
  - `DatasetId`, `SyncEpoch` och `ServerRevision` bevaras över normala omstarter, kod-only-rollbacks och portabel ZIP-återställning (synktabellerna exkluderas helt ur `ZipBackupService`).
  - Vid inkompatibelt `DatasetId` eller `SyncEpoch` avvisas batchen med `HTTP 409 Conflict` (`Status = "identity_mismatch"`, `MismatchReason = "dataset_mismatch" | "epoch_mismatch"`) så att klienten kan bevara väntande operationer för granskning.
  - Vid teknisk databas-/volymåterställning skapar `scripts/rollback.ps1 -RestoreData` engångssignalen `/target/.rotate-sync-epoch` (ägd av `app:app`) efter `tar -xzf` och före containerstart. `DbInitializer` roterar `SyncEpoch` i SQLite vid uppstart och tar bort signalen först efter lyckad databaspersistens (vid fel avbryts uppstarten så osäker synk aldrig tillåts). **Manuell full-databas- eller volymåterställning måste följa samma procedur** (skapa `{DataPath}/.rotate-sync-epoch` innan applikationen startas).
- **Klientintegrationskrav (`OFFLINE-1D` & `OFFLINE-1E.1` — implementerad)**:
  - **Delad offline-grund (`wwwroot/js/offline/phew-offline-db.js`)**: Produktionsdatabas `phew_offline_v1` (IndexedDB) med modulseparerade object stores (`snapshots`, `pendingOps` med unik `['module', 'seq']`-index, `syncMeta`, `itemMappings`, `conflictReviews`) samt `withOfflineLock` (`navigator.locks` med städad in-process-fallback) och `BroadcastChannel` (`phew_offline_sync_v1`) för fliksäker koordinering. Framtida moduler (`calendar`, `todo`, `recipes`) kan lagra egna modulposter utan att ersätta inköpsimplementationen.
  - **Inköpsklient & synkmotor (`shopping-sync-model.js`, `shopping-offline-store.js`, `shopping-sync-engine.js`, `shopping-online-bridge.js`)**: Atomär lokal sparning före UI-bekräftelse, härledd vy från snapshot + `pendingOps`, obligatorisk `ExpectedState` för `set_checked` mot servervaror, `OriginalOutcome`-kontroll på `duplicate`, bevarande av nyare operationer skapade under pågående synk, monoton `ServerRevision`-acceptans inom samma `(DatasetId, SyncEpoch)`, sekvenskonsumerande konflikthantering i `conflictReviews` samt bevarande av väntande operationer vid `HTTP 409` (`identity_mismatch`) och partiell lokal lagringsförlust (`partial_storage_loss` utan tyst `clientId`-generering). Vid identitetsåterställning eller dataset-/epokbyte tilldelas alltid nytt `clientId`, `contextGeneration` inkrementeras och olösta operationer bevaras i `conflictReviews` (`identity_reset_preserved`) utan att spelas upp på nytt. Varje synk- och snapshotmutation validerar `(clientId, datasetId, syncEpoch, contextGeneration)` inne i IndexedDB-transaktionen så att fördröjda svar från inaktuella kontexter aldrig påverkar nytt tillstånd (även utan Web Locks). Synkmotorn avbryter vid noll-framsteg (`blocked`/`no_progress`) och skiljer nätverksfel/timeout (`unreachable`) från `HTTP 429` (`rate_limited`) och övriga HTTP-fel (`http_error`).
  - **Händelsestyrd förgrundssynk**: Triggas vid start, `visibilitychange`, `pageshow`, `online` och lokala mutationer med `6 s` request-timeout, `2,5 s` reachability-probe och begränsat förgrundsschema `[2, 5, 15, 30] s` utan Background Sync eller polling i bakgrunden.
  - **Online-konsistens (`ShoppingPlaceholder.razor`, `cooking-helper.js`)**: Synkar utlådan och uppdaterar den lokala snapshoten via `phew.syncOfflineShoppingSnapshot()` (utan laddningsrace mot ES-modulen) vid sidladdning och efter onlinemutationer/realtidsuppdateringar utan att duplicera C#-affärslogik.
  - **Konsekvent `Klart`-sortering (`OFFLINE-1F.2`)**: `ShoppingListItem.CheckedOrder` (`long?`, additiv EF Core-migration `20261205214000_AddShoppingListItemCheckedOrder`) tilldelas monotont under `ShoppingListService.WriteLock` enbart vid faktisk `false -> true`-övergång (bevaras vid idempotenta omförsök, no-op och `RestoreDeletedItemAsync`, rensas vid avmarkering; äldre `NULL`-rader faller tillbaka deterministiskt på `SortOrder, CreatedAt, Id`). Sortering för `Att handla` (`SortOrder ASC`) är oförändrad. `ShoppingListSyncItemDto.CheckedOrder` och `shopping-sync-model.js` (`deriveShoppingListState`) använder exakt samma regel så att nymarkerade varor visas överst i `Klart` utan synk-hopp.
  - **Automatisk anslutningslivscykel — Option A (`OFFLINE-1F.2`)**:
    - `/inkopslista` → `/offline-shopping.html` (`reconnect-handler.js`, `ShoppingPlaceholder.razor`): Utlöses enbart på `/inkopslista` när dokumentet är synligt, användbar snapshot finns, inga osparade utkast/pågående mutationer/öppna dialoger föreligger (`data-phew-unsaved`, `data-phew-dirty-on-input="shopping"`, `data-phew-pending`) och anslutningsförlust bekräftats (`1,5 s` grace vid `navigator.onLine === false`, `2 s` reachability-probe under Blazors `reconnecting`-tillstånd när `navigator.onLine === true` och servern är onåbar, efter `failed`, eller `rejected` + onåbar server-probe). Övergången använder `location.replace` och skyddas av delad `sessionStorage['phew.offline.transitionHistory']` (`max 2` automatiska övergångar per `60 s` samt `10 s` cooldown). Övriga sidor använder alltid manuell `PWA-UX-1`-återställning.
    - `/offline-shopping.html` → `/inkopslista` (`offline-transition-coordinator.js`, `offline-shopping-app.js`): Återgår automatiskt efter `2,5 s` interaktions-/stabilitetsdebounce när servern är nåbar, `pendingOps` och `conflicts` är tomma, inget identitets-/lagrings-/HTTP-fel visas och snabbvalsfältet är tomt. Under långvariga serveravbrott där `navigator.onLine === true` körs lågfrekvent begränsad backoff-kontroll (`[10, 20, 30, 60] s`) enbart medan offline-sidan är synlig och väntar på serveråterkomst (stoppas omedelbart vid `hidden`, `offline` eller återkomst).
  - **Kvarvarande begränsningar**: Ingen bakgrundssynk när appen är stängd; enbart bocka av, avmarkera och lägga till vara stöds offline (redigering, radering, omordning och receptimport kräver serveranslutning). Prototypen `prototypes/offline-shopping/` behålls isolerad tills slutlig ägarverifiering slutförts.
- **Notifieringsisolering**: `ShoppingListNotifier` isolerar per-prenumerant-undantag i `PublishChanged`/`NotifyChanged` och publicerar externa synknotifieringar utanför `ShoppingListService.WriteLock`.
- **Säkerhetsgräns (LAN / WireGuard VPN)**: Ingen användar- eller JWT-autentisering; `POST /api/v1/shopping-list/sync/operations` blockerar `Sec-Fetch-Site: cross-site` och avvikande `Origin` (`403 Forbidden`, inklusive portkontroll med `IsDefaultPort` bakom Caddy reverse proxy när `Request.Host.Port` saknas), begränsar kroppstorlek (`64 KB`, `413`), sätter `Cache-Control: no-store` och skyddas med fast-fönster-rate-limiter (`shopping-sync`: `60` anrop / `10 s` per IP, `429`). Inget varuinnehåll loggas.
- **Appövergripande säkerhetsinvariant för offline-lagring (gäller `OFFLINE-1C` och alla framtida offline-moduler)**:
  - Förlust, radering, korruption eller webbläsarens rensning (*eviction*) av webbläsarlokal data får **aldrig** tolkas som en begäran om radering på servern.
  - Saknad eller oinitierad lokal lagring ska alltid utlösa en ny snapshot-initiering (`GET .../snapshot`), aldrig destruktiv synkronisering.
  - Servermutationer får endast uppstå från explicita, validerade operationer — raderingar får **aldrig** härledas ur saknade poster eller skillnader mellan lokal och serverbaserad snapshot.
- **Framtida offline-riktning (`FUTURE DIRECTION` — ej godkänd omfattning)**: Utvecklingen är avgränsad till inköpslistan, men håller generell synkidentitet/kvittensspårning åtskild från inköpsspecifik aggregerings- och konflikthantering för att underlätta eventuell framtida expansion (t.ex. skrivskyddad offline-åtkomst för recept/kalender/veckomenyer/Att göra samt offline-skapande/-avbockning för kalender och Att göra), med ovanstående säkerhetsinvariant som gemensam grundregel.

---

## 9. Familjemedlemmar och Kalenderdeltagare

- **Aktiva och arkiverade medlemmar (`FamilyMemberService`)**: Unika namn (normaliserad skiftlägesokänslig kontroll), sortering (`SortOrder`) och mjuk arkivering (`IsActive = false`).
- **Visuell identitet och färgtilldelning (`FAM-COLOR-1`, `FamilyMemberColorPalette`)**:
  - **Persistens & migrering**: Stabil `ColorKey` (`MaxLength = 32`, standard `"sage"`) lagras direkt på `FamilyMember`. EF Core-migreringen `AddFamilyMemberColorKey` tilldelar befintliga rader deterministiska distinkta färger sorterade på `Id ASC` i SQLite utan omberäkning vid appstart.
  - **Central palett & validering**: `FamilyMemberColorPalette` i `Phew.Core.Models` definierar de `12` godkända semantiska färgnycklarna (utan `copper`), validerar/normaliserar inkommande nycklar i `FamilyMemberService` och tilldelar nya medlemmar första oanvända aktiva färg med deterministisk återanvändning när alla `12` är upptagna. Manuella dubbletter tillåts; namnbyte och aktivering/inaktivering bevarar `ColorKey`.
  - **Atomär uppdatering & samtidighet (`FAM-COLOR-1.1`, `UpdateAsync`)**: `FamilyMemberService.UpdateAsync` validerar både namn och `ColorKey` före låsning och sparar båda i en enda `SaveChangesAsync`-operation inom `WriteLock`, med no-op-kortslutning vid oförändrade värden och en sammanhållen notifiering. När ursprungsvärden anges tillämpas fältnivåns optimistiska samtidighetskontroll: externt ändrade fält som den lokala användaren inte rört bevaras, medan överlappande ändringar på samma fält avvisas med `FamilyMemberConcurrencyException` utan partiell sparning.
  - **Utkast & synk**: `SettingsPage` håller namn- och färgändringar i ett lokalt utkast (`MemberEditDraft`) med `data-phew-unsaved` / `data-phew-pending`, skyddar osparade ändringar vid radbyte/stängning och bevarar aktivt utkast vid extern `FamilyMemberNotifier`-uppdatering. Den delade komponenten `FamilyMemberLabel` löser upp färger centralt utan databasanrop och används i `SettingsPage` och `RecipeRatingModal` (`FamilyMemberRatingRowDto.ColorKey`).
  - **Backup-kompatibilitet**: `ZipBackupService` exporterar och återställer `ColorKey` additivt i `BackupFamilyMemberDto` (utan ändring av `formatVersion: 1`), bevarar giltiga explicita färger, reserverar dem före deterministisk tilldelning för äldre poster utan färg och sanerar okända/CSS-liknande nycklar säkert.
- **Permanent radering (`DeleteAsync`)**: Tillåter permanent radering av både aktiva och arkiverade medlemmar. Raderar explicit kopplade `CalendarEventParticipants`, `CalendarEventExceptionParticipants` och `RecipeRatings` via `ExecuteDeleteAsync` inom en databastransaktion utan att radera själva kalenderhändelserna eller recepten. I `AppDbContext` har dessa främmande nycklar även `DeleteBehavior.Cascade`.
- **Kalenderdeltagare & Arv (`CalendarRecurrenceExpander`, `CalendarService`)**:
  - Händelser utan tilldelade deltagare (`ParticipantMemberIds` och `FamilyMembers` tomma) räknas som gemensamma familjehändelser (*Gemensam*).
  - Enskilda undantag (`CalendarEventException`) ärver seriens deltagare om `OverrideParticipants == false`, eller överstyr dem (inklusive explicit tom deltagarlista) om `OverrideParticipants == true`.
  - **Legacy-CSV & `CAL-3` / `CAL-3.1`**: Äldre händelser som saknar rader i `CalendarEventParticipants` men har `FamilyMembersCsv`/`OverrideFamilyMembersCsv` klassificeras inte som gemensamma händelser av `CalendarMemberFilter`; `CalendarEventFormModal` visar en upplysning och bevarar okopplade CSV-namn tills användaren aktivt väljer relationella deltagare eller klickar på `"rensa"`.
  - **Backup/Restore (`ZipBackupService`)**: Exporterar och återställer både `ParticipantNames` (validerade mot återställda `FamilyMembers` med fel vid okänt namn) och `FamilyMembersCsv` / `OverrideFamilyMembersCsv`.

---

## 10. Kalenderåterkomst och Undantag

`CalendarRecurrenceExpander` expanderar serier för `None`, `Daily`, `Weekly` (med `RecurrenceDaysOfWeekMask`), `Monthly` och `Yearly` med `RecurrenceInterval` (1–99) och valfritt `RecurrenceEndDate`. Enskilda ändringar eller borttagningar lagras i `CalendarEventExceptions` med unik nyckel `(CalendarEventId, OccurrenceDate)` (`IsCancelled`, ändrad tid/datum, plats, anteckningar eller deltagaröverstyrning).

---

## 11. Delade Att göra-listor

`TodoService` hanterar flera `TodoList`-poster (inklusive arkivering och ordning) och `TodoItem`-poster med trådsäkert skrivlås (`SemaphoreSlim`) och realtidssynk via `TodoNotifier`.

- **Unika listnamn och arkiverade namnbyten (`TODO-AUD-11`, `TODO-1B.2B.2`)**: `TodoService` tillämpar skiftlägesokänslig unikhet med trimmad vitrymd och fullt stöd för svenska tecken (`Å`, `Ä`, `Ö`) över både aktiva och arkiverade listor (`AreListNamesEquivalent`, `StringComparison.OrdinalIgnoreCase`). En arkiverad lista reserverar fortsatt sitt namn; vid konflikt i `TodoPage.razor` erbjuds en direkt åtgärd (`"Visa arkiverad lista"`) utan automatisk återställning. Arkiverade listor får byta namn utan att återställas så att äldre dubbletter kan lösas icke-destruktivt, medan uppgifter och ordning i arkiverade listor förblir skrivskyddade. Renodlat skiftlägesbyte på samma lista tillåts och dubblettitlar på uppgifter är fortsatt medvetet tillåtna vid manuell inmatning.
- **Tillståndsavstämning och utkastisolering (`TODO-AUD-03`, `TODO-AUD-04`)**: `TodoPage.razor` använder en gemensam `ReconcileState`-mekanism för både lokala åtgärder och externa `TodoNotifier`-uppdateringar samt sekvensvakt i `ReloadAsync`. Osparade snabbinmatningsutkast (*quick-add*) lagras per lista i komponentminnet (`Dictionary<int, string>` nycklat på `TodoList.Id`) utan extra servertrafik eller `localStorage` och rensas när en lista arkiveras, raderas eller komponenten disponeras.
- **Samtidighetsskydd och no-op-konsistens (`TODO-AUD-10`, `TODO-AUD-14`)**: `TodoService.UpdateItemAsync` och `RenameListAsync` verifierar förväntade ursprungsvärden inuti skrivlåset för att förhindra tysta *Last-Write-Wins*-överskrivningar mellan sessioner utan att påverkas av orelaterade avbockningar. Vid konflikt behålls användarens utkast i UI med möjlighet att läsa in senaste versionen. Oförändrade namnbyten, uppgiftsredigeringar, arkiveringar/återställningar, färdigmarkeringar och gränsflyttar kortsluts utan onödiga databasskrivningar, `UpdatedAt`-ändringar eller `TodoNotifier`-inkrement.
- **Säkra destruktiva åtgärder & backup-validering (`TODO-AUD-12`, `TODO-AUD-13`, `TODO-AUD-14`, `TODO-1B.2B.2`)**: Enskild uppgiftsradering returnerar en oföränderlig `DeletedTodoItemSnapshot` (bunden till `TodoNotifier.RestoreGeneration` och per-lista arkiveringsepoken `TodoNotifier.GetListArchiveEpoch`) med tjänstenivåns engångsförbrukning som markeras först efter lyckad `SaveChangesAsync` inuti `TodoService.WriteLock`. Arkivering av en lista inkrementerar listans begränsade arkiveringsepok (`MaxTrackedArchiveEpochs = 1024`), vilket ogiltigförklarar äldre `"Ångra"`-snapshots för den listan även efter efterföljande återställning utan att påverka andra listor. Samtliga ID-baserade `TodoService`-mutationer stöder atomär `expectedRestoreGeneration`-kontroll inuti `WriteLock`. `"Rensa klara"` kräver uttrycklig bekräftelse (`ConfirmDialog`) och raderar endast de bekräftade uppgifts-ID:n som fortfarande är avklarade vid exekvering. `ZipBackupService.RestoreFromArchiveAsync` koordinerar med `TodoService`s skrivlås, validerar domängränser (blanka namn/titlar och maxlängder) samtidigt som befintliga legacy-dubbletter av listnamn bevaras för rundturkompatibilitet, normaliserar `SortOrder` deterministiskt, begår transaktionen före notifiering och publicerar `TodoNotifier.NotifyRestored()` med per-prenumerant- och per-domän-isolering innan `WriteLock` släpps.

- **Webbläsarlokal listpreferens (`TODO-AUD-02`)**: Senast valda aktiva lista lagras enhetslokalt i `localStorage['phew.todo.selectedListId']` via `phew.getTodoSelectedListId` och `phew.setTodoSelectedListId` (`cooking-helper.js`) utan databaskolumner eller serverlagring. `TodoPage.razor` initierar persistensen först efter interaktiv rendering och slutförd listladdning (`OnAfterRenderAsync`) utan att skriva över lagrat värde med initialt reservval före läsning. En generationsräknare (`_selectionMutationVersion`) förhindrar att ett inaktuellt lagrat ID skriver över en användarvald lista under asynkron initiering. Lagrat ID valideras mot aktuella aktiva listor (arkiverade/raderade/ogiltiga faller tillbaka till första aktiva lista), arkivvisning skriver aldrig över aktiv listpreferens, och listomordning, vanliga externa notiser samt backup-återställning (`RestoreGeneration`) stämmer av valet säkert.
- **PWA-omladdningsskydd, händelsestyrd förgrundsavstämning och livscykel (`TODO-AUD-05`, `TODO-AUD-06`, `TODO-AUD-09`)**: `TodoPage.razor` deltar i `PWA-RECONNECT-1` med `data-phew-unsaved` (inklusive dolda per-lista-utkast i `quickAddDraftsByListId`, uppgiftsredigering, listskapande och listnamnbyte), `data-phew-dirty-on-input="todo"` (skyddar klientsidesinmatning innan servern hunnit rendera, och rensas via `phew.clearReconnectDirty` / `phew:clear-dirty` när tillståndet är rent) samt `data-phew-pending` vid pågående mutationer (`isBusy`). Vid återkomst till förgrunden eller återanslutning lyssnar `phew.registerTodoSyncListeners` på `visibilitychange`, `pageshow`, `online` och `components-reconnect-state-changed` (`hide`) och anropar `OnClientResumedAsync()`, som bara laddar om vid ändrad `TodoService.CurrentVersion` eller `CurrentRestoreGeneration` med `_isResumeReloadInFlight`-spärr mot överlappande omladdningar och bevarade utkast. `TodoPage` implementerar `IAsyncDisposable`, registrerar/avregistrerar `phew.registerRowMenuHost` (dokument-`Escape` med fokusåterställning) och `phew.registerTodoSyncListeners`, samt avslutar `TodoService.OnChanged` i `DisposeAsync`.

---

## 12. Realtidssynkronisering och Notifier-arkitektur

Fem singleton-notifiers (`ShoppingListNotifier`, `CalendarNotifier`, `TodoNotifier`, `FamilyMemberNotifier`, `RecipeRatingNotifier`) håller prenumeranter i minnet skyddade av `lock`. Vid sändning tas en ögonblicksbild av prenumeranterna, eventuella `ObjectDisposedException` från avslutade kretsar fångas, och anropande Razor-komponenter (t.ex. `ShoppingPlaceholder`, `CalendarPage`, `TodoPage`, `Home`, `SettingsPage`, `RecipeListPage`, `RecipeDetail`, `WeeklyMenuPage`, `RecipeRatingModal`) laddar om data via `InvokeAsync` och avregistrerar sig alltid i `Dispose` / `DisposeAsync`.

---

## 13. Notifikationer och Web Push

- **VAPID & Kryptering**: `VapidKeyProvider` genererar/laddar P-256 ECDSA-nycklar i `{DataPath}/keys/vapid.json`. `WebPushClient` implementerar **RFC 8291** (`aes128gcm` ECDH P-256 + HKDF-SHA256 + AES-128-GCM) och **RFC 8292** (`vapid` ES256 JWT) direkt med .NET:s inbyggda kryptografi.
- **Validering & Leverans**: `PushEndpointValidator` kräver HTTPS, godkänd push-leverantör (FCM, Mozilla, Apple, WNS) och publik IP. `CalendarReminderBackgroundService` kör `CalendarReminderScheduler.RunOnceAsync` var 30:e sekund med 2-minuters lease (`CalendarReminderDeliveries`), avaktiverar prenumerationer vid HTTP 404/410 och undertrycker utskick för händelser som inte ändrats efter `CalendarReminderSystemState.LastContentRestoredAtUtc` (förhindrar notisstorm efter backup-återställning).

---

## 14. Blazor Interactive Server-livscykel och Lokal Datumhantering

`App.razor` renderar `<Routes @rendermode="InteractiveServer" />` med synkron `<head>`-initiering av tema (`localStorage['phew.theme']` -> `data-theme="light"|"dark"` och `meta[name="theme-color"]`). SignalR-hubben konfigureras med `MaximumReceiveMessageSize = 1 MB` för stora inklistrade JSON-LD-recept.

- **Sanningskälla & tidszonssemantik (`SwedishLocalDateProvider`)**: `GetLocalToday()` beräknas alltid dynamiskt från `TimeProvider.GetUtcNow()`. När webbläsaren rapporterar lokal dag och IANA-tidszon (`Intl.DateTimeFormat().resolvedOptions().timeZone`) används klientens tidszon för exakt beräkning över midnatt, DST-övergångar, månad-/årsskiften och ISO-veckoskiften; vid avvikande manuell enhetsklocka spåras datumet relativt `TimeProvider`, och vid saknad eller ogiltig klientinformation sker fallback till `Europe/Stockholm` (`ResolveSwedishOrLocalTimeZone()`). Serverns kalenderpåminnelser (`CalendarReminderScheduler`) fortsätter att använda `Europe/Stockholm`.
- **Händelsestyrt midnattsomslag & förgrundsavstämning (`local-date.js`, `LocalDateSyncService`, `MainLayout.razor`)**: `MainLayout` initierar `phewLocalDate.init` en gång per krets. Webbläsaren schemalägger en enda engångstimer (`setTimeout`) till nästa lokala midnatt och stämmer av omedelbart vid `visibilitychange` (synlig), `pageshow`, `online` och `components-reconnect-state-changed` (`hide`). När dokumentet är dolt eller kretsen frånkopplad rensas timern och inga `.NET`-anrop görs. Om datum och tidszon är oförändrade skickas ingen servertrafik; vid faktiskt datumskifte aviserar `LocalDateSyncService` prenumererande sidor (`Home`, `CalendarPage`, `WeeklyMenuPage`) utan 30-sekunders pollingloopar. Fysisk mobil-/PWA-verifiering över midnatt och viloläge återstår för ägaren.

---

## 15. PWA-livscykel och Kretsåteranslutning

- **Service Worker (`wwwroot/js/pwa.js`, `wwwroot/sw.js`, `Phew.Web.csproj`, `Program.cs`)**: Produktions-worker för PWA-installerbarhet, `push`-/`notificationclick`-hantering samt explicit offline-inköpsskal (`phew-offline-shell-<12-hex-hash>`). Cachar enbart de statiska resurser som krävs för `/offline-shopping.html` (`/css/offline-shopping.css`, `/js/offline/*.js`, ikoner och manifest) och lämnar `/api/*`, `/_blazor*`, `/_framework/*`, `/images/*` samt serverrenderade Blazor-sidor helt ocacheade. Vid `navigate` använder workern en `2,5 s` nätverkstimeout (`AbortController`) och faller tillbaka till cachade `/offline-shopping.html` när servern inte kan nås (även om `navigator.onLine` är `true`); cachestädning vid uppdatering rensar endast gamla `phew-offline-shell-*`-cacher och rör aldrig IndexedDB.
  - **Automatisk byggtidsbaserad cacheversionering**: MSBuild-målet `ComputeOfflineShellCacheVersion` i `Phew.Web.csproj` beräknar deterministiskt SHA-256-hashar för samtliga precachade offline-resurser före kompilering (`OfflineShellBuildInfo.g.cs`), och `Program.cs` serverar `/sw.js` med `Cache-Control: no-cache` och infogar den 12-teckniga innehållshashen i `OFFLINE_CACHE_NAME` utan några manuella versionssteg i `deploy.ps1` eller koppling till IndexedDB-/synkprotokollversioner. Nya resurser cachas i `install` innan gamla cacher tas bort i `activate`; misslyckade uppdateringar bevarar föregående fungerande cache utan påtvingade sidomladdningar.
- **Återanslutning (`MainLayout.razor`, `wwwroot/js/reconnect-handler.js`)**:
  - Vid avbruten onlinesession (`retrying`, `offline`, `failed`, `rejected`) visar `#components-reconnect-modal` knappen `"Fortsätt handla offline"` när en användbar lokal inköpssnapshot finns i IndexedDB, utan att kringgå befintliga omladdningsspärrar för osparade utkast (kräver uttrycklig bekräftelse vid osparade ändringar).
  - Använder `#components-reconnect-modal` placerad i `.app-top-chrome` överst i `.app-main` (tar noll utrymme när ansluten; låser `.app-container` med `.phew-circuit-disconnected` när synlig).
  - Lyssnar på Blazors `components-reconnect-state-changed` samt `visibilitychange`, `pageshow` (`persisted`), `online` och `offline` (inga `focus`- eller tangent-/trycklyssnare).
  - Väntar `400 ms` (`BANNER_GRACE_MS`) innan `"Återansluter…"` visas; återupptar `paused` krets via `Blazor.resumeCircuit()` och `failed` via `Blazor.reconnect()` med begränsat förgrundsschema `[0, 2000, 5000, 10000] ms` (timers rensas omedelbart när sidan blir dold eller offline).
  - Vid `rejected`: laddar om aktuell URL automatiskt endast om omladdningsbudgeten (`max 2` omladdningar per URL inom `30 s` i `sessionStorage['phew.reconnect.reloadHistory']`, rensad efter `5 s` stabil anslutning) tillåter och inga spärrar finns (`[data-phew-unsaved="true"]`, `[data-phew-pending="true"]`, `[data-phew-cooking-active="true"]`, smutsiga `[data-phew-dirty-on-input]`-formulär, ifyllt `#settings-new-member-input` eller öppen modal `[role="dialog"][aria-modal="true"]`).

---

## 16. JavaScript Interop och Återanvändbara Pekgester

- **Horisontell svepnavigering (`wwwroot/js/swipe-gesture.js`, `window.phewSwipe`)**:
  - Används av `CalendarPage.razor` på `.calendar-days-list` via `phewSwipe.attach` och städas upp via `phewSwipe.detach` i `DisposeAsync`.
  - Registrerar passiva `touchstart`, `touchmove`, `touchend`, `touchcancel` samt en capturing `click`-lyssnare per handtag i `Map`.
  - Standardparametrar: `minHorizontalPx: 60`, `horizontalToVerticalRatio: 1.5`, `edgeGuardPx: 24`, `clickSuppressMs: 400`.
  - Blockerar vid frånkopplad krets (`phew-circuit-disconnected` / `#components-reconnect-modal`), öppen modal och exkluderade kontroller (formulärfält, kalenderknappar, filterbar, dialoger). Skickar ett enda `OnSwipeWeekAsync`-anrop per giltigt svep.
- **Övriga JS-moduler**: `quick-nav.js` (`window.phewQuickNav` för `HOME-NAV-1` klientlokal spårning och rankning), `cooking-helper.js` (Screen Wake Lock, tema-synk, navigeringslåda, kalenderfilter i `localStorage`, drag-och-släpp för inköp/veckomeny/ingredienser), `calendar-push.js` (PushManager-prenumeration) och `recipe-picker.js`.

---

## 16b. Adaptiva Snabbval och Minimalistisk Startsida (`HOME-NAV-1` & `HOME-UX-2`)

- **Integritet & lagring (`localStorage['phew.home.quickNavigation']`)**:
  - Lagrar enbart `version: 1`, `scores` (`{ score, updatedAt }` per tillåtet destinations-ID), `displayedOrder` (4 unika ID:n) och `hasEstablishedRanking` (boolean).
  - Inga URL:er, frågesträngar, receptnamn/ID:n, kalenderdata, familjemedlemmar, databasmigreringar, cookies eller extern telemetri. Saknad, ogiltig eller blockerad `localStorage` faller säkert tillbaka till standardordningen.
- **Navigationsspårning (`wwwroot/js/quick-nav.js`)**:
  - Initieras en gång per krets i `MainLayout.razor` (`phewQuickNav.init()`) och städas upp i `DisposeAsync` (`phewQuickNav.dispose()`).
  - Lyssnar lokalt i webbläsaren på `history.pushState`, `history.replaceState` och `popstate` utan extra serveranrop eller timers.
  - **Tillåtna destinationer & gruppering**: `shopping-list` (`/inkopslista`), `calendar` (`/kalender`), `weekly-menu` (`/veckomeny`), `todo` (`/att-gora`), `recipes` (`/recept` och `/recept/{id}`), `favorites` (`/favoriter`), `categories` (`/kategorier`).
  - **Exkluderade rutter**: `/` (återställer grupp så att retur till Hem följt av nytt besök räknas), `/installningar`, `/backup`, `/importera`, `/recept/ny`, `/recept/{id}/redigera` och `/recept/{id}/laga` (bevarar `recipes`-gruppen så att matlagningsläge inte blåser upp poängen vid retur). Omladdningar, omritningar, SignalR-återanslutningar och enbart query/hash-ändringar räknas aldrig.
- **Poängmodell & rankning (`evaluateRanking`)**:
  - **Exponentiell avklingning**: `effectiveScore = storedScore * 0.5^(elapsedDays / 14)` (`HALF_LIFE_DAYS = 14`, lat beräkning utan timers, skydd mot bakåtställd klocka/framtida tidsstämplar).
  - **Inaktivitetströskel (`INACTIVITY_THRESHOLD = 0.1`)**: Destinationer med `effectiveScore < 0.1` är inaktiva och förlorar all historisk rankningsfördel. Om alla är inaktiva återställs `DEFAULT_ORDER` och kallstartsskyddet (`hasEstablishedRanking = false`).
  - **Kallstartsskydd (`COLD_START_ADMISSION_THRESHOLD = 2.0`)**: I en ny eller återställd webbläsare kräver icke-standarddestinationer minst `2.0` effektiv poäng för att ersätta en standardgenväg.
  - **Relativ hysteres (`RELATIVE_HYSTERESIS_FACTOR = 1.20`)**: Mellan aktiva destinationer krävs `challengerScore > incumbentScore * 1.20` (20% relativ fördel) för att byta plats. Den tidigare fasta absoluta tröskeln (`>= 2` poäng) avvisades eftersom den lät gamla destinationer med nästan noll kvarvarande poäng behålla topplaceringar efter lång inaktivitet (t.ex. 140 dagar).
  - **Determinism & stabilitet**: `QuickNavigationSection.razor` anropar `phewQuickNav.getShortcuts()` exakt en gång per besök på Hem (`OnAfterRenderAsync(firstRender: true)`) och ändrar aldrig ordningen under pågående besök.
- **Datahämtning på Hem (`HOME-UX-2`)**:
  - `Home.razor` använder `WeeklyMenuService.GetTodaysPlannedMealAsync(currentLocalToday)` som enbart hämtar innevarande veckas meny utan morgondagslogik. `GetHomeMealPlanAsync` bevaras i `WeeklyMenuService` för bakåtkompatibilitet i tjänstetester.

---

## 17. Autentisering, Auktorisering och Nätverkstillit

- **Ingen inbyggd användarautentisering**: Applikationen har inga användarkonton, inga inloggningsformulär och ingen token-/nyckelvalidering på HTTP- eller SignalR-anrop.
- **Nätverkskrav**: Utformad enbart för ett betrott lokalt hemnätverk (LAN/VLAN) eller bakom en autentiserande omvänd proxy. **LAN-isolering är inte detsamma som applikationsautentisering** — alla klienter som når porten har full läs- och skrivrättighet, inklusive `GET /api/backup/export` och `POST /api/voice/shopping-list/add`.
- **Reverse proxy & HTTPS**: `Program.cs` konfigurerar **inte** `UseForwardedHeaders`. `Security:EnableHttpsRedirection` är `false` i `docker-compose.yml` (TLS termineras i förekommande fall i extern omvänd proxy). `UseAntiforgery()` skyddar Blazor-komponenter och formulär.

---

## 18. Säkerhetskopiering och Återställning

PHEW! skiljer mellan två typer av säkerhetskopior:
1. **Portabel applikationsnivå-ZIP (`ZipBackupService`)**: Avsedd för långlivad familjedata (recept, ingredienser, kategorier, receptbetyg, bilder, veckomenyer exklusive inköpsbidrag, att göra-listor, familjemedlemmar och familjekalender). **Inköpslistan och `WeeklyMenuShoppingContributions` exkluderas** från nya exporter (`shoppingListItemCount: 0`, tomma arrayer) och **bevaras oförändrade vid återställning**; äldre ZIP-arkiv med inköpsposter eller bidrag accepteras men dessa fält ignoreras. Framtida offline-synkroniseringsmetadata ska hållas utanför det portabla ZIP-kontraktet.
2. **Teknisk databas- och volymbackup (`scripts/deploy.ps1`, `scripts/rollback.ps1`)**: Fullständig katastrofåterställning av hela `/app/data` inklusive `phew.db` med inköpslistor och operativ metadata. Lämnas oförändrad av `BACKUP-2B`.

`ZipBackupService` exporterar ett `.zip`-arkiv (strömmas via `MemoryStream` från `GET /api/backup/export` eller `/backup`) med:
- `manifest.json`: `formatVersion: 1`, `application: "Phew"`, `exportedAtUtc` samt antal poster (`shoppingListItemCount: 0`; `RecipeRatings` exporteras och återställs i `data.json` utan separat räknare).
- `data.json`: JSON-representation av långlivad familjedata (med tomma `shoppingListItems` och `shoppingContributions`).
- `images/recipes/*`: Alla refererade receptbilder.

Vid återställning kontrolleras Zip-Bomb-gränser (`MaxArchiveSizeBytes = 100 MB`, `MaxTotalUncompressedBytes = 500 MB`, `MaxEntryCount = 5 000`, `MaxJsonEntryBytes = 50 MB`) och Zip-Slip (`Path.GetFullPath`). Datan packas upp i temporär katalog (`phew_stage_{guid}`), referenser förvalideras, befintliga bilder skuggas till `phew_shadow_{guid}` och databasen uppdateras inom en atomär SQLite-transaktion med full rollback vid fel.

Integritets- och samtidighetsgarantier vid ZIP-återställning (`BACKUP-2B`):
- **Deterministisk låsordning:** `ZipBackupService.RestoreFromArchiveAsync` förvärvar skrivlås i den strikta globala ordningen `TodoService.WriteLock -> ShoppingListService.WriteLock` och släpper alltid båda i `finally` vid framgång, fel och avbrott.
- **Transaktionell frikoppling av `RecipeId`:** Före receptradering i ersättningsläge (`replaceExisting: true`) nollställer `ExecuteUpdateAsync` `ShoppingListItems.RecipeId` inom samma transaktion så att bevarade inköpsvaror aldrig kan peka på ett nytt recept som återanvänder samma databas-ID. I icke-ersättningsläge (`replaceExisting: false`) bevaras giltiga `RecipeId`-kopplingar och befintliga veckomenyers operativa bidrag.
- **Veckomenybidrag (Alternativ A):** Ersatta veckomenyer raderar sina gamla `WeeklyMenuShoppingContributions` och återställda veckomenyer startar utan historisk bidragsstatus; efterföljande inköpsförhandsgranskning utvärderar den faktiska aktuella inköpslistan via befintlig överlappningsanalys utan att rekonstruera bidragshistorik.
- **Generationsskydd & notifieringar:** Efter `CommitAsync` men innan låsen släpps stegar `TodoNotifier.RecordRestoredState()` upp `RestoreGeneration` och `ShoppingListNotifier.IncrementSourceRestoreGeneration()` upp `SourceRestoreGeneration` (endast vid ersättningsåterställning). Externa prenumeranter notifieras först efter att skrivlåsen släppts med per-prenumerant-isolering. `ShoppingListNotifier.OrderingVersion` inkrementeras inte och `ClearDeletedItems()` anropas inte, vilket bevarar manuell `"Ångra"`-historik och förhindrar falska sorteringskonflikter. Pre-restore `"Ångra"`-snapshots med `RecipeId` frikopplas automatiskt vid `RestoreDeletedItemAsync` om `SourceRestoreGeneration` ändrats eller saknar auktoritativ raderingsgeneration i notifieraren, och öppna recept-/veckomenyförhandsgranskningar samt `AddRecipeIngredientsAsync` avvisar föråldrade generationsstämplar.
- **Konsekvens för framtida `OFFLINE-1C`:** Eftersom portabel ZIP-återställning bevarar inköpslistans identiteter kräver den inte blankettogiltigförklaring av vanliga manuella offline-operationer. Teknisk full-databasåterställning kan dock fortfarande rulla tillbaka hela inköpslistan och revisionsnummer (t.ex. från revision 100 tillbaka till 80, vilket en klient på revision 70 inte kan upptäcka via enbart revisionsjämförelse), varför `OFFLINE-1C` måste inkludera en tillförlitlig `SyncEpoch`/identitetsrotation vid teknisk återställning.

---

## 19. Docker-driftsättning, Persistens och Rollback

- **`Dockerfile`**: Multi-stage (`mcr.microsoft.com/dotnet/sdk:10.0` -> `aspnet:10.0`), kör som icke-root `USER app`, exponerar port `8080`, `VOLUME ["/app/data"]` och `HEALTHCHECK` via `dotnet Phew.Web.dll --healthcheck` (anropar `GET /health` som kör `SELECT 1;`).
- **`docker-compose.yml`**: Namngiven volym `phew-data:/app/data` (innehåller `phew.db`, `images/recipes/`, `keys/` med DataProtection-nycklar och `vapid.json`), `TZ=Europe/Stockholm`, `Security__EnableHttpsRedirection=false`, `Push__Vapid__Subject` och `stop_grace_period: 15s`.
- **`scripts/deploy.ps1`**: Kör `dotnet build -c Release` och `dotnet test -c Release` på Windows, packar källkod (`.tar.gz`), för över till Ubuntu (`/opt/phew/builds/<version>/`), bygger ny image medan gammal container kör, stoppar gammal container, skapar rå volymbackup (`volume-<version>.tar.gz` + `.sha256`) och applikationsbackup (`app-<version>.zip`), startar ny version, verifierar `/health` och behåller som standard 10 backuper (`BACKUP_RETENTION_COUNT`) och 5 images (`IMAGE_RETENTION_COUNT`). Kräver `-FirstInstall` vid nyinstallation.
- **`scripts/rollback.ps1`**: Återställer föregående Docker-image (lämnar `phew-data` orörd som standard). Med `-RestoreData` krävs bekräftelsen `RESTORE` och en extra säkerhetsbackup (`pre-rollback-<timestamp>.tar.gz` + `.sha256`) skapas före volymåterställning.

---

## 20. Automatiserad Testning och Verifiering

Testprojektet `tests/Phew.Tests` omfattar **79 C#-testfiler** och **4 Node.js-testfiler**:

- **Domänenhetstester (`Core/`)**: `SwedishIngredientParser`, `VoiceShoppingListParser`, `ServingCalculator`, `ShoppingListAggregator`, `WeeklyMenuGenerator`, `CalendarRecurrenceExpander`, `CalendarMemberFilter`, `SwedishLocalDateProvider`, m.fl.
- **Integrationstester (`Infrastructure/`, `Integration/`)**: Riktig SQLite i minnet/temp, `ZipBackupService`-transaktioner och Zip-Slip/Zip-Bomb, SSRF-blockering, Web Push-kryptering och `WebApplicationFactory<Program>`-tester (inklusive `/api/voice/shopping-list/add`, `/health` och `deploy.ps1 -DryRun -SkipTests`).
- **UI-komponenttester (`Components/`)**: `bUnit`-tester för Blazor-sidor, kalender, inköpsimport, matlagningsläge och återanslutningsbanner.
- **JavaScript-tester (`tests/Phew.Tests/js/`)**: `reconnect-handler.test.js`, `swipe-gesture.test.js`, `local-date.test.js` och `quick-nav.test.js` körs direkt med `node`.

---

## 21. Provisorisk Målarkitektur och Isolerad WebAssembly-POC (`ARCH-OFFLINE-1A` / `ARCH-OFFLINE-1B`)

> [!NOTE]
> **Nuvarande produktion vs. provisorisk målarkitektur:** Avsnitt 1–20 ovan beskriver den **nuvarande produktionsarkitekturen** (Blazor Interactive Server + fristående `/offline-shopping.html`-skal för `/inkopslista`, där vidare `OFFLINE-1F`-övergångsjusteringar nu är frysta utom vid bekräftade dataintegritetsfel). Nedanstående målarkitektur är **provisorisk** och inväntar fysisk utvärdering av POC:n samt separat godkännande före produktionsmigrering.

- **Provisoriskt långsiktigt mål (Alternativ D via Alternativ C):** Ett enhetligt **Blazor WebAssembly SPA-skal (`Phew.Client`)** med klientbaserad routing och layout som kommunicerar med den befintliga ASP.NET Core-servern (`Phew.Web` + `Phew.Infrastructure` + SQLite WAL) via versionerade Minimal API:er (`/api/v1/*`) och tillståndslös Server-Sent Events (SSE). Övergången planeras stegvis via modulvis ruttmigrering (Alternativ C som övergångsmekanism).
- **Vägledande princip — *Local First, Server Authoritative*:**
  - **Tier 1 (Lokal läsning + Outbox-skrivning):** Inköpslista, Att göra-listor, Kalender-snabbtillägg — omedelbar rendering från IndexedDB och lokal utlåda (`pendingOps`) med bakgrundssynk mot serverauktoritativ konflikthantering.
  - **Tier 2 (Offline-lässnapshot + Online-skrivning):** Recept, Matlagningsläge, Veckomeny, Startsidans sammanfattning — full läsbarhet offline från lokal snapshot.
  - **Tier 3 (Online-exklusiva serverkommandon):** Webbreceptimport (`SsrfValidator`), kvitto-OCR (`Tesseract`), ZIP-backup/återställning, bilduppladdning, menygenerator och inställningar — körs i samma gränssnitt med lugnt lokalt tillgänglighetsbesked offline.
- **Isolerad POC (`ARCH-OFFLINE-1B`):**
  - Projektet `src/Phew.Client` kompileras till WebAssembly med `StaticWebAssetBasePath = poc` och serveras isolerat på `/poc/shopping` (`wwwroot/poc/index.html`, `/poc/manifest.webmanifest`, `/poc/sw.js` med scope `/poc/` och cacheprefix `phew-poc-wasm-`).
  - Återanvänder `Phew.Core.ServingCalculator`, Fluent UI-ikoner, `app.css` och befintliga offline-JS-moduler (`phew-offline-db.js`, `shopping-sync-model.js`, `shopping-offline-store.js`, `shopping-sync-engine.js`) via den tunna bryggan `wwwroot/poc/poc-shopping-bridge.js` mot den isolerade IndexedDB-databasen `phew_offline_poc_v1` och separat `BroadcastChannel` (`phew_offline_poc_sync_v1`).
  - Minimal realtidsuppdatering via `GET /api/v1/poc/shopping-events` (`text/event-stream` kopplad till `ShoppingListNotifier`). Produktionsrutter, `NavMenu`, `/sw.js`, `phew_offline_v1`, databasschema och driftsättning är orörda.
