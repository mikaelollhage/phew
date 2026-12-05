# PHEW! --- Development backlog

**Family life, sorted.**

Senast sammanställd: 2026-12-05

Detta är en levande backlogg för PHEW! (tidigare Receptbanken). Den bygger på våra utvecklingsdiskussioner och rapporterade implementationer, inte en ny granskning av repot. Prioriteringarna nedan är förslag där inget annat beslutats.

## Arbetsprinciper

-   Hydrogen implementerar och testar. Argon granskar skrivskyddat vid behov.
-   Funktionalitet före kosmetiska förbättringar. Mobile-first, ljust och mörkt tema.
-   Inga orelaterade ändringar eller automatisk deploy i utvecklingsuppdrag.
-   Uppdatera denna fil när en uppgift påbörjas, avslutas eller ändrar omfattning.
-   Prototype First: Större UI-ändringar ska föregås av en interaktiv klickbar prototyp och godkännande av ägaren innan produktionsimplementation. Mindre buggfixar och isolerade funktionella ändringar kräver ingen prototyp.
-   TODO-UX-1 tas sist bland de aktiva UI-projekten.

## Fas 0 --- Namnbyte och produktionsövergång

-   [x] PHEW-RENAME-0 --- Argons inventering av namnbyte, backup och produktionsrisker.
-   [x] PHEW-RENAME-1 --- Engångsstädning av ZIP, borttagning av Test och beslut om strikt backupidentifierare Phew. Användaren rapporterar lyckad testimport.
-   [x] PHEW-RENAME-2 --- Fullständigt namnbyte av .NET, UI, PWA, Docker och deploy/rollback. Hydrogen rapporterar 1 008 godkända tester, inga byggvarningar och lyckad dry-run.
-   [x] GitHub-repo phew och SSH-remote konfigurerade. SSH-problemet rapporterat löst.
-   [x] Senaste commit pushad och produktionsövergången på servern slutförd (`/opt/phew`, `phew-data`, `phew.db`).
-   [x] Ny installation: `/opt/phew`, `phew-data`, `phew.db`, `phew.ollhage.home`.
-   [x] Kontrollera `.deploy.env`, ledig host-port, Docker-bygge och healthcheck.
-   [x] Återställ förberedd ZIP med `application: Phew`, `formatVersion: 1`.
-   [x] Verifiera data, bilder, betyg, kalender, veckomenyer och att Test är borta.
-   [x] DNS/BIND9, Caddy/HTTPS, PWA och pushprenumerationer.
-   [x] Uppdatera eventuella externa genvägar till röst-API:t.
-   [x] Bevara gamla Receptbanken och dess volym/backuper tills separat beslut om städning.

**Status:** Applikationens namnbyte och servermigrering är genomförda. Efterföljande branding- och temaändringar (`BRAND-1`, `BRAND-1F`, `BRAND-1.1`) är implementerade lokalt och inväntar visuell granskning samt separat produktionsdeploy.

## Fas 1 --- Funktionella förbättringar

### SHOP-IMPORT-3 --- Befintlig vara i inköpslistan (reducerad omfattning)

-   [x] Visa selektiv befintlig status i `ShoppingImportPreviewRow.razor` utifrån redan beräknad backenddata (`ExistingOverlapSummary` och veckomenyns `ShortStatus` för komplettering/borttagen vara).
-   Kärnfunktionaliteten i backend (matchning, dubblettskydd, bevarande av befintliga mängder, mängdfri/mängdangiven hantering, enhetskompatibilitet, skydd av `Klart` och veckomenyns bidragsspårning) var redan implementerad i tidigare faser och verifierades i skrivskyddad granskning med 207 godkända tester.
-   Beslut: upprepad fristående receptimport tillåts medvetet utan separat bidragsspårning eller nya konfliktdialoger. Kompakt `SHOP-IMPORT-2.1`-layout bevaras och faktiska konflikter reserveras för varningsikonen.

### SHOP-IMPORT-4 --- Familjens standardinställning

-   [x] Spara familjens standardval för import med/utan mängder (bekräftad som slutförd och godkänd av ägaren).
-   Behåll möjlighet till tillfälliga val och individuella radöverstyrningar. Mängdfritt är nuvarande standard.

### FAM-1C --- Kalenderdeltagare

-   [x] Utredning avslutad och uppgiften stängd: relationella kalenderdeltagare (`CalendarEventParticipant`, `CalendarEventExceptionParticipant`) var redan implementerade och återanvänds utan inaktiva familjemedlemmar eller nya databasmigreringar.
-   **Godkänd semantik för gemensamma händelser:** Händelser med en eller flera tilldelade deltagare tillhör dessa deltagare; händelser utan tilldelade deltagare (`ParticipantMemberIds` tom) räknas som gemensamma familjehändelser utan något separat `IsShared`-databasfält.
-   Uppdaterade föråldrade texter och kommentarer om framtida kalenderkopplingar i `SettingsPage.razor` och `FamilyMemberService.cs`.

### CAL-3 --- Medlemsfilter i kalendern

-   [x] Implementerat och verifierat i kod och automatiserade tester (`CalendarMemberFilter.cs`, `CalendarMemberFilterBar.razor`, `CalendarPage.razor`, `CalendarDayCard.razor`, `cooking-helper.js`, `app.css`); interaktiv webbläsarverifiering över vyportar och teman återstår då `chrome_devtools` saknades i sessionen.
-   **Godkända semantikregler:** Lokal filtrering på redan expanderade `CalendarOccurrenceDto.ParticipantMemberIds` (inklusive återkommande serier, flyttade/ändrade undantag och undantag med explicit tom deltagarlista). Flera valda medlemmar använder ELLER-logik utan dubbletter; gemensamma händelser visas som standard och kan växlas oberoende via `"Visa gemensamma händelser"`. Startsidans kalendersammanfattning påverkas inte.
-   **Filter-UI & tillgänglighet:** Kompakt neutral filtersektion ovanför dagskorten (`"Visa aktiviteter för"`, `"Alla"`, medlemschips som radbryts naturligt, `"Visa gemensamma händelser"`, diskret träffräknare vid aktivt filter och `"Återställ"`). Dagskort behålls synliga med `"Inga aktiviteter för valda filter"` när filtrering döljer dagens händelser.
-   **Webbläsarlokal lagring:** Sparas enhetslokalt i `localStorage['phew.calendar.memberFilter']` med stabila familjemedlems-ID:n, läge (`all`/`custom`) och `showShared` (ingen serverlagring). Nya medlemmar inkluderas automatiskt i `Alla`-läge, namnändringar bevarar urval, borttagna medlemmar rensas, och saknad/ogiltig lagring faller tillbaka till standardläge utan skrivning vid initiering.

### CAL-3.1 --- Deltagarvisning och tomma händelsedetaljer i kalendern

-   [x] Utredning och kodåtgärder implementerade lokalt (`CalendarMemberFilter.cs`, `CalendarService.cs`, `CalendarEventFormModal.razor`, `CalendarDayCard.razor`, `app.css`); ägaren har bekräftat att Balett-deltagarfelet löstes genom att redigera det berörda enskilda tillfället. Fysisk Android PWA-/webbläsarverifiering återstår.
-   **Utredningsresultat:** `CalendarDayCard` visar ensam deltagare i det kollapsade kortet men inte i expanderade detaljer när plats/anteckningar saknas. Dessutom saknade `AddCalendarEventParticipants` datamigrering från legacy `FamilyMembersCsv`/`OverrideFamilyMembersCsv`: äldre händelser utan rader i `CalendarEventParticipants` fick tom `ParticipantMemberIds`, vilket gjorde att `CalendarMemberFilter` felaktigt klassade dem som gemensamma händelser och att `CalendarEventFormModal` visade deltagare som ovalda (och vid redigering av enstaka tillfälle kunde spara `OverrideParticipants = true` med tom deltagarlista så namnet försvann helt; äldre undantag med `OverrideFamilyMembersCsv = ""` döljer också seriens deltagare). Produktionsdatabasen har inte inspekterats eller ändrats.
-   **Åtgärder:** `CalendarMemberFilter` klassificerar endast tillfällen utan både `ParticipantMemberIds` och `FamilyMembers` som gemensamma händelser. `CalendarEventFormModal` och `CalendarService` bevarar okopplade legacy-deltagare med tydlig upplysning och explicit `"rensa"`-val i stället för tyst bortfall, och rensar `FamilyMembersCsv` när relationella deltagare sparas eller uttryckligen rensas. `CalendarDayCard` visar `"Ingen övrig information."` i sekundär stil när expanderade detaljer saknar plats, anteckningar och flerdags-/flerdeltagarinnehåll.
-   **Verifiering:** `5` nya riktade regressionstester i `CalendarMemberFilterTests`, `CalendarServiceTests` och `CalendarPageAndHomeTests`; full Release-testsvit `1 055` godkända tester (`0` misslyckade, `0` hoppade, `0` byggvarningar).

### ARCH-1A --- Arkitekturdokumentation & Kodgranskning

-   [x] Levererad och granskad av ägaren: genomlysning av kodbas, databas, PWA, kalender, säkerhet och dokumentation genomförd som underlag för `ARCH-1B`.

### ARCH-1B --- Arkitektur- och dokumentationsavstämning

-   [x] Påbörjad, slutförd och **godkänd av ägaren**: fullständig källkodsverifierad avstämning av `ARCHITECTURE.md`, `DESIGN.md`, `BACKLOG.md`, `README.md` och `PROJECT_PLAN.md` (endast dokumentation; inga kod- eller teständringar).

## Godkänd funktionell arbetsordning

Följande prioritetsordning gäller för kommande funktionella uppgifter (separata implementationsuppdrag):

1.  `ARCH-1B` --- Arkitektur- och dokumentationsavstämning *(slutförd och godkänd av ägaren)*.
2.  `BUG-2` --- Delad receptbildsintegritet *(driftsatt och verifierad av ägaren)*.
3.  `BUG-1` --- Midnattsomslag *(Medium; implementerad och verifierad lokalt; inväntar produktionsdeploy och ägarens fysiska midnattsverifiering)*.
4.  `HOME-NAV-1`, `HOME-UX-2` & `HOME-UX-2.1` --- Adaptiva snabbval och minimalistisk Startsida v0.5 *(prioriterad av ägaren före `TODO-1C`; implementerad, driftsatt och visuellt granskad med fysiska Android-skärmbilder; slutlig explicit ägarstängning ej registrerad ännu)*.
5.  `TODO-1B.2A` --- Funktionell granskning av Att göra-listor & Jarvis-beredskap *(slutförd av Argon 2026-11-29; 19 fynd identifierade, utlåtande: `NOT READY — FUNCTIONAL REPAIRS REQUIRED`)*.
6.  `TODO-1B.2B` --- Funktionell reparation av Att göra-listor *(godkänd av ägaren, 8/8 praktiska kontroller; mobil kontextmeny hanterad i `TODO-1B.2B.1`)*.
7.  `TODO-1B.2B.1` --- Fysisk mobilverifieringsavvikelse & reparation av listornas kontextmeny *(implementerad, driftsatt och **fysiskt godkänd av ägaren på Android, 10/10 kontroller**)*.
8.  `TODO-1B.2B.2` --- Dataintegritetshärdning efter fokuserad självgranskning av `TODO-1B.2B` *(godkänd av ägaren, 4/4 praktiska kontroller; total praktisk ägarverifiering för `TODO-1B.2B` + `.1` + `.2`: **22/22 godkända**)*.
9.  `TODO-1B.2D` --- Oberoende Opus-mikrogranskning *(slutförd, källkodsbaserad granskning: PASS på återställningsgränser/köade mutationer samt Ångra-säkerhet, utlåtande: `READY FOR TODO-1B.2C`)*.
10. `TODO-1B.2C` --- Interaktions- och livscykelreparation för Att göra-listor *(implementerad och verifierad lokalt i kod och automatiserade tester; ägarens fysiska/webbläsarverifiering återstår)*.
11. `TODO-1C` --- Jarvis REST-API *(fortsatt blockerad tills `TODO-1B.2C` är ägarverifierad)*.
12. `SHOP-IMPORT-5` --- Enhetlig receptimport till inköpslista.
13. `ROUTING-1` --- Engelsk ruttstandard *(uppskjuten till efter utvärdering av `ARCH-OFFLINE-1B` WebAssembly-POC; inga ruttändringar implementerade ännu)*.
14. `ARCH-OFFLINE-1B` --- Isolerad Blazor WebAssembly-POC (`/poc/shopping`) *(implementerad och verifierad lokalt; inväntar fysisk Android-verifiering och separat produktägargodkännande före produktionsmigrering)*.

### BUG-2 --- Delad receptbildsintegritet (Medium)

-   [x] Påbörjad, implementerad, driftsatt och **verifierad av ägaren** (`RecipeImageLock.cs`, `RecipeService.cs`, `LocalImageStorageService.cs`, `Program.cs`, `RecipeImageIntegrityTests.cs`, `LocalImageStorageServiceTests.cs`, `ARCHITECTURE.md`, `BACKLOG.md`). Ägaren har bekräftat att duplicering, radering av dubblett samt bildbyte fungerar utan att skada originalreceptets bild.
-   **Bekräftad grundorsak:** `RecipeService.DuplicateRecipeAsync` delade originalets `ImagePath`, medan `UpdateRecipeAsync` raderade den gamla bildfilen *före* `SaveChangesAsync()` utan referenskontroll och `DeleteRecipeAsync` raderade bildfilen efter `SaveChangesAsync()` utan att kontrollera om andra recept fortfarande refererade till samma `ImagePath`. Dessutom tillät `LocalImageStorageService.DeleteImageAsync` gränskontroll mot `BaseDataPath` i stället för strikt mot den hanterade bildkatalogen `images/recipes/`.
-   **Vald lösning:** Oföränderliga unika bildfiler (`{guid}.webp`) med delade referenser och referensmedveten efter-commit-städning (`IsImageReferencedAsync` med normaliserad sökvägsjämförelse), kombinerat med `RecipeImageLock` (Singleton per normaliserad `ImagePath` över alla scopade `RecipeService`-instanser och Blazor-kretsar) samt striktare `images/recipes/`-gränskontroll i `LocalImageStorageService.DeleteImageAsync`. Ingen databasmigrering eller ändring av ZIP-backupformatet krävdes; befintliga recept med delad `ImagePath` skyddas automatiskt.
-   **Verifiering:** `18` nya regressionstester (`17` i `RecipeImageIntegrityTests` och `1` i `LocalImageStorageServiceTests`; delade referenser, 3+ recept, befintliga delade sökvägar, databas-/bild-/städfel, deterministisk samtidighet, bildlösa recept och ZIP-backup/-restore), full Release-testsvit `1 077` godkända .NET-tester, `10` gest-JS-tester, `10` återanslutnings-JS-tester samt rent Release-bygge (`0` varningar).

### BUG-1 --- Midnattsomslag (Medium)

-   [x] Påbörjad, implementerad och verifierad lokalt i kod och automatiserade tester (`ILocalDateProvider.cs`, `SwedishLocalDateProvider.cs`, `LocalDateSyncService.cs`, `local-date.js`, `App.razor`, `MainLayout.razor`, `Home.razor`, `CalendarPage.razor`, `WeeklyMenuPage.razor`, `Program.cs`, `SwedishLocalDateProviderTests.cs`, `LocalDateRolloverComponentTests.cs`, `local-date.test.js`, `ARCHITECTURE.md`, `BACKLOG.md`); produktionsdeploy och ägarens fysiska enhetsverifiering återstår.
-   **Bekräftad grundorsak:** `SwedishLocalDateProvider.SetClientLocalDate` lagrade ett statiskt `_clientOverrideDate` (`SwedishLocalDateProvider.cs`) som `GetLocalToday()` returnerade utan att beakta `TimeProvider`. `Home.razor`, `CalendarPage.razor` och `WeeklyMenuPage.razor` satte detta värde vid första renderingen, varefter 30-sekunders `PeriodicTimer`-looparna i `Home.razor` och `CalendarPage.razor` läste samma frusna datum om och om igen.
-   **Vald lösning:** Tidszonsmedveten live-beräkning i `SwedishLocalDateProvider` (lagrar klientens IANA-tidszon tillsammans med `TimeProvider`, med säker relativ fallback vid enbart datumöverstyrning eller saknad tidszon), kretsscoped `LocalDateSyncService` som bara aviserar prenumererande sidor när det lokala datumet faktiskt ändras, samt `local-date.js` (`window.phewLocalDate`) med en enda engångstimer (`setTimeout`) till nästa lokala midnatt och händelsestyrd förgrundsavstämning (`visibilitychange`, `pageshow`, `online`, `components-reconnect-state-changed`). Båda 30-sekunders `PeriodicTimer`-looparna togs bort och inga nya bakgrundstjänster, pollingloopar, Wake Locks eller databasmigreringar infördes.
-   **Verifiering:** `13` nya .NET-regressionstester (`8` i `SwedishLocalDateProviderTests`, `5` i `LocalDateRolloverComponentTests`) och `7` nya JS-tester (`local-date.test.js`); full Release-testsvit `1 090` godkända .NET-tester, `10` gest-JS-tester, `10` återanslutnings-JS-tester, `7` lokaldatum-JS-tester samt rent Release-bygge (`0` varningar). Fysisk mobil-/PWA-verifiering över midnatt och viloläge återstår för ägaren.

### TODO-1B.2A --- Funktionell granskning av Att göra-listor & Jarvis-beredskap

-   [x] Oberoende skrivskyddad granskning slutförd av Argon (2026-11-29).
-   **Granskningsresultat & utlåtande:** `19` fynd identifierade (`0 P0`, `3 P1`, `10 P2`, `6 P3`). Utlåtande: **`NOT READY — FUNCTIONAL REPAIRS REQUIRED`**.
-   **Ägargodkända produktbeslut:**
    1.  **Unika listnamn:** Listnamn ska vara skiftlägesokänsligt unika (med trimmad vitrymd och korrekt hantering av svenska tecken `Å`, `Ä`, `Ö`) över både aktiva och arkiverade listor. Arkiverade listor reserverar fortsatt sitt namn och återställs aldrig automatiskt utan uttrycklig användaråtgärd.
    2.  **Dubblettitlar på uppgifter:** Fortsatt medvetet tillåtna vid manuell inmatning i PHEW!; för framtida Jarvis-integration (`TODO-1C`) är godkänd standard att undvika att lägga till en identisk redan öppen uppgift i samma lista (separat från API-idempotens).
    3.  **Destruktiva åtgärder:** Enskild uppgiftsradering ska erbjuda `"Ångra"` enligt inköpslistans mönster; `"Rensa klara"` ska kräva uttrycklig bekräftelse (`ConfirmDialog`); listradering behåller befintlig bekräftelsedialog.
    4.  **Vald lista per webbläsare:** Senast valda aktiva lista sparas oberoende per webbläsare i `localStorage` (implementeras i `TODO-1B.2C`).
    5.  **Utkast per lista:** Osparad snabbinmatningstext (*quick-add*) isoleras per lista i komponentminnet utan databas-/localStorage-lagring eller extra servertrafik.
    6.  **Jarvis-säkerhet:** Framtida Jarvis REST-API (`TODO-1C`) ska vara autentiserat även på det lokala nätverket och ska initialt inte tillåtas att permanent radera hela listor.
-   **Godkänd reparationssekvens:** Uppdelad i `TODO-1B.2B` (funktionell kärn-, synk-, samtidighets-, unikhets-, destruktiv- och backup-reparation) följt av `TODO-1B.2C` (interaktions-, fokus-, mobilmeny- och PWA-livscykelreparation) före `TODO-1C`, medan den fullständiga mobila UI-omdesignen kvarstår sist i `TODO-UX-1`.

### TODO-1B.2B --- Funktionell reparation av Att göra-listor

-   [x] Implementerad och verifierad lokalt i kod, automatiserade tester och tvåsessions-webbläsarverifiering (`TodoNotifier.cs`, `TodoService.cs`, `ZipBackupService.cs`, `TodoPage.razor`, `TodoServiceTests.cs`, `ZipBackupServiceTests.cs`, `TodoPageComponentTests.cs`, `ARCHITECTURE.md`, `DESIGN.md`, `BACKLOG.md`). **Fysisk verifiering på Android underkändes av ägaren** på grund av blockerande kontextmenyfel på mobil (hanterat i `TODO-1B.2B.1` nedan).
-   **Implementerad omfattning och status per fynd:**
    -   `TODO-AUD-03` *(Fullt åtgärdad)*: Enhetlig `ReconcileState`-avstämning i `TodoPage.razor` för både lokala mutationer och externa `TodoNotifier`-händelser samt sekvensvakt i `ReloadAsync`. Fjärrarkivering eller stängning av arkivsektionen medan en arkiverad lista visas återgår deterministiskt till första aktiva lista, rensar ogiltiga namnbytes-/redigerings-/menytillstånd med svensk varning vid osparad ändring och förhindrar att gammalt namnbytestillstånd återuppstår vid återställning.
    -   `TODO-AUD-04` *(Fullt åtgärdad)*: Osparade snabbinmatningsutkast (*quick-add*) isoleras per `TodoList.Id` i `quickAddDraftsByListId` i komponentminnet, fångar mållistans ID och inskickad text före `await`, bevarar nyare inmatad text och utkast vid fel, samt rensas vid arkivering/radering/dispose. Listbyte stänger menyer och varnar via bekräftelsedialog innan meningsfulla osparade ändringar i namnbyte, uppgiftsredigering eller ny-lista-formulär kasseras.
    -   `TODO-AUD-10` *(Fullt åtgärdad)*: Optimistiskt samtidighetsskydd i `TodoService.UpdateItemAsync` och `RenameListAsync` inuti skrivlåset (verifierar ursprunglig titel/anteckning respektive listnamn utan att påverkas av samtidig avbockning). Vid konflikt bevaras den nyare sparade versionen i SQLite utan notisutskick, medan användarens utkast behålls i UI med felmeddelande och snabbknapp (`"Läs in senaste versionen"`).
    -   `TODO-AUD-11` *(Fullt åtgärdad)*: Skiftlägesokänslig listnamnsunikhet med trimmad vitrymd och fullt stöd för `Å`, `Ä`, `Ö` över aktiva och arkiverade listor vid skapande, namnbyte, återställning och backup-återställning. Vid konflikt med arkiverad lista visas `"Det finns redan en arkiverad lista med det namnet."` och direktknappen `"Visa arkiverad lista"`. Befintliga legacy-dubbletter i databasen rörs inte automatiskt och förblir åtkomliga för manuell namnändring eller radering.
    -   `TODO-AUD-12` *(Fullt åtgärdad)*: Enskild uppgiftsradering skapar en oföränderlig `DeletedTodoItemSnapshot` (bunden till `TodoNotifier.RestoreGeneration`) och visar flytande återkoppling med engångs-`"Ångra"` som återställer titel, anteckningar, klarmarkering, tidsstämplar och relativ position med ny databasidentitet utan att skriva över samtidiga ändringar. `"Rensa klara"` kräver `ConfirmDialog` (`"Rensa klara uppgifter?"`) bunden till list-ID och den bekräftade uppsättningen uppgifts-ID:n som fortfarande är klara vid exekvering.
    -   `TODO-AUD-13` *(Fullt åtgärdad)*: `ZipBackupService.RestoreFromArchiveAsync` validerar icke-tomma listnamn och uppgiftstitlar, maxlängder (`100` / `200` / `1000` via domänkonstanter) samt skiftlägesokänslig listnamnsunikhet, normaliserar `SortOrder` deterministiskt och rullar tillbaka hela transaktionen utan `TodoNotifier`-utskick vid ogiltig data.
    -   `TODO-AUD-14` *(Fullt åtgärdad för To-Do)*: Kortslutning av no-op-operationer i `TodoService` (oförändrat namnbyte, oförändrad uppgiftsredigering, redan klar/öppen uppgift, redan arkiverad/aktiv lista, gränsflytt) utan databas- eller `UpdatedAt`-skrivning och utan notifier-inkrement. `ZipBackupService.RestoreFromArchiveAsync` koordinerar nu med `TodoService`s skrivlås och stegar upp `TodoNotifier.RestoreGeneration` (`NotifyRestored()`) efter commit.
-   **Regressionsskydd & verifiering:** `20` nya automatiserade testfall (`5` i `TodoServiceTests`, `7` i `ZipBackupServiceTests` via `[Theory]`/`[Fact]`, `8` i `TodoPageComponentTests`); full Release-testsvit `1 117` godkända .NET-tester (`0` misslyckade, `0` hoppade, `0` byggvarningar), `45` godkända JS-tester samt live tvåsessionsverifiering i headless Edge (Scenario A–F samt vyportar `320×568`, `390×844`, `768×1024`, `1280×800` i ljust och mörkt tema utan horisontell overflow).
-   **Kända begränsningar och kvarvarande risker:**
    -   Äldre backuparkiv som innehåller tomma/vita listnamn (som tidigare tyst ersattes med `"Lista"`), dubblettlistnamn, tomma uppgiftstitlar eller strängar över maxlängd avvisas nu med tydligt valideringsfel och full transaktions-rollback enligt de godkända integritetsreglerna.
    -   `ZipBackupService` koordinerar nu med `TodoService`s skrivlås och `TodoNotifier.RestoreGeneration`, men övriga applikationstjänster (`RecipeService`, `CalendarService`, `WeeklyMenuService`, `ShoppingListService`, `FamilyMemberService`) har fortsatt egna tjänstelokala `SemaphoreSlim`-lås (dokumenterat under *Övriga verifierade observationer och risker*).

### TODO-1B.2B.1 --- Fysisk mobilverifieringsavvikelse & reparation av listornas kontextmeny

-   [x] Utredning, reparation och **fysisk Android-verifiering slutförd och godkänd av ägaren (10/10 kontroller)** (`app.css`, `TodoPageComponentTests.cs`, `BACKLOG.md`); `TODO-AUD-01` flyttades fram från `TODO-1B.2C` till denna blockerande reparation.
-   **Ägarens fysiska Android-observationer efter deploy av `TODO-1B.2B`:**
    -   Listradering och omordning via kontextmenyn (`⋯`) fungerade på desktop men **fungerade inte alls på mobil** (även i inkognitoläge).
    -   Första listans kontextmeny visades som en smal meny längst ned till vänster på skärmen (`~133 px` bred vid `left: 0`), medan övriga listor visade en bred bottenmeny med `16 px` horisontella marginaler.
-   **Verifierade grundorsaker:**
    1.  **Interaktionsfel på alla mobila listkontextmenyer (CSS stacking-context-fälla):** `.todo-list-menu-popover` renderas inuti `.ingredient-row-menu-anchor.todo-list-menu-anchor.is-open`, som har `position: relative; z-index: 100;` och därmed skapar ett föräldra-*stacking context* låst till `z-index: 100` i sidans rotkontext. På desktop (`> 640px`) har `.ingredient-row-menu-backdrop` `z-index: 90` (`< 100`), så klick når menyknapparna. I `@media (max-width: 640px)` höjdes däremot `.todo-list-menu-backdrop` till `z-index: 1040` och `.todo-list-menu-popover` till `position: fixed; z-index: 1050` *utan* att höja `.todo-list-menu-anchor.is-open`. Enligt CSS-specifikationen för *stacking contexts* utvärderas barnets `z-index: 1050` endast inom föräldern (`z-index: 100`), vilket gjorde att den osynliga helskärmsbackdropen (`.todo-list-menu-backdrop`, `z-index: 1040`) låg *ovanför* hela menyträdet på mobila vyportar (`<= 640px`). `document.elementFromPoint()` vid alla synliga menyknappar returnerade `DIV.ingredient-row-menu-backdrop.todo-list-menu-backdrop`, så varje fysiskt tryck träffade backdropen och anropade `CloseAllMenus` i stället för menyåtgärden. Tidigare automatiserade tester missade detta eftersom bUnit `.Click()` och JS `element.click()` skickar syntetiska händelser direkt till DOM-noden utan koordinatbaserad hit-testing (`elementFromPoint`).
    2.  **Första listans smala mobilmeny (`TODO-AUD-01`, CSS-specificitetskonflikt):** Desktopregeln `.todo-list-pill:first-child .todo-list-menu-popover { left: 0; right: auto; }` har specificitet `(0, 3, 0)` och vann över mobilregeln `.todo-list-menu-popover { left: 16px; right: 16px; ... }` med specificitet `(0, 1, 0)` i `@media (max-width: 640px)`.
-   **Implementerad åtgärd i `src/Phew.Web/wwwroot/app.css`:**
    -   Höjde `.todo-list-menu-anchor.is-open` till `z-index: 1050` i `@media (max-width: 640px)` så att det öppna ankar-stacking-contextet ligger ovanför `.todo-list-menu-backdrop` (`z-index: 1040`).
    -   Utökade mobilregeln till `.todo-list-menu-popover, .todo-list-pill:first-child .todo-list-menu-popover` så att alla listor (`1..N`) använder samma bottenplacerade mobilmeny (`position: fixed; left: 16px; right: 16px; bottom: 16px; top: auto; min-width: 0; z-index: 1050;`) på `<= 640px` medan desktop/surfplatta (`> 640px`) behåller sin förankrade `position: absolute`-popover.
-   **Verifiering:**
    -   Reproducerat och verifierat med 7 listor över 4 rader i headless Edge med mobil touch-emulering, `document.elementFromPoint()` / `elementsFromPoint()` och faktiska CDP-touchhändelser (`Input.dispatchTouchEvent` `touchStart`/`touchEnd`) för samtliga menyåtgärder (`Flytta vänster`, `Flytta höger`, `Byt namn`, `Arkivera lista`, `Ta bort lista` inklusive avbryt, bekräfta på ovald/vald/sista lista, sidomladdning och realtidssynk till andra sessionen).
    -   Full vyports- och temamatris (`320×568`, `360×740`, `390×844`, `430×932`, `768×1024`, `1280×800` i både ljust och mörkt tema) verifierad med både touch- och musinmatning.
    -   Nytt regressionstest i `TodoPageComponentTests`; full Release-testsvit `1 118` godkända .NET-tester (`0` misslyckade, `0` hoppade, `0` byggvarningar) och `45` godkända JS-tester. Ägaren har därefter bekräftat samtliga `10/10` kontroller på fysisk Android-enhet.

### TODO-1B.2B.2 --- Dataintegritetshärdning efter fokuserad självgranskning

-   [x] Fokuserad skrivskyddad självgranskning av `TODO-1B.2B` slutförd med `6` identifierade fynd (`2 P1`, `4 P2`) och reparationer A–F implementerade lokalt (`CalendarNotifier.cs`, `TodoNotifier.cs`, `ZipBackupService.cs`, `TodoService.cs`, `TodoPage.razor`, `ZipBackupServiceTests.cs`, `TodoServiceTests.cs`, `TodoPageComponentTests.cs`, `ARCHITECTURE.md`, `DESIGN.md`, `BACKLOG.md`). Produktionsdeploy och ägarens fysiska enhetsverifiering av `TODO-1B.2B`/`TODO-1B.2B.2` återstår.
-   **Ägargodkänd backup- och namnkonfliktpolicy (Alternativ B):**
    -   Backup-återställning bevarar befintliga legacy-dubbletter av listnamn (med fortsatt avvisning av tomma namn/titlar och överskridna maxlängder).
    -   Normal skapande- och namnbyteslogik fortsätter blockera nya namnkonflikter; befintliga dubbletter förblir åtkomliga och manuellt reparerbara utan automatisk radering, sammanslagning eller omdöpning.
    -   Arkiverade listor får byta namn utan att återställas, medan uppgifter inuti arkiverade listor förblir skrivskyddade.
    -   Framtida Jarvis namnbaserad målning (`TODO-1C`) ska avvisa tvetydiga träffar i stället för att godtyckligt välja en lista.
-   **Implementerade reparationer (A–F):**
    -   **A (`P1`, Notifieringssäkerhet efter commit):** `ZipBackupService.RestoreFromArchiveAsync` spårar `committed` och publicerar domännotiser efter `CommitAsync` medan `TodoService.WriteLock` fortfarande hålls. `TodoNotifier` och `CalendarNotifier` isolerar prenumerantundantag per hanterare så att en kastande prenumerant aldrig rullar tillbaka en genomförd commit, blockerar `RestoreGeneration`-inkrement eller hindrar friska prenumeranter.
    -   **B (`P2`, Atomär `RestoreGeneration`-validering):** Samtliga ID-baserade mutationer i `TodoService` stöder `expectedRestoreGeneration` som verifieras inuti `TodoService.WriteLock` före databasskrivning, och `TodoPage.razor` skickar `_lastLoadedRestoreGeneration` vid varje åtgärd.
    -   **C (`P2`, Engångs-`"Ångra"` på tjänstenivå):** `DeletedTodoItemSnapshot` bär lokal engångsstatus som markeras förbrukad inuti `WriteLock` först efter lyckad `SaveChangesAsync`, vilket förhindrar sekventiella och samtidiga dubbletter samtidigt som återförsök efter tillfälliga fel bevaras.
    -   **D (`P2`, Invalidering av `"Ångra"` vid arkivering):** `TodoNotifier` spårar en begränsad per-lista arkiveringsepok (`MaxTrackedArchiveEpochs = 1024`) som stegas upp vid arkivering; `RestoreDeletedItemAsync` och `TodoPage.ReconcileState` avvisar snapshots som passerat en arkivering/återställning även om komponenten missat mellantillståndet, utan att påverka `"Ångra"` för andra listor.
    -   **E (`P1`, Backup-rundturkompatibilitet):** `ZipBackupService.RestoreFromArchiveAsync` bevarar aktiva och arkiverade legacy-dubbletter av listnamn med tillhörande uppgifter och ordning.
    -   **F (`P2`, Namnbyte på arkiverade listor):** `TodoService.RenameListAsync` tillåter namnbyte på arkiverade listor (med fortsatt unikhetskontroll och optimistisk samtidighetskontroll) och `TodoPage.razor` erbjuder `✏️ Byt namn` i arkivbannern utan att återställa listan eller öppna uppgifterna för redigering.
-   **Verifiering:** `1 126` godkända .NET-tester (`0` misslyckade, `0` hoppade), `45` godkända JS-tester och rent Release-bygge (`0` varningar). **Ägarverifiering bekräftad:** `TODO-1B.2B` `8/8`, `TODO-1B.2B.1` `10/10` (fysisk Android), `TODO-1B.2B.2` `4/4` — totalt **`22/22` godkända praktiska ägarkontroller**.

### TODO-1B.2D --- Oberoende Opus-mikrogranskning

-   [x] **TODO-1B.2D --- Independent Opus Micro-Review: slutförd.** *(Fokuserad, enbart källkodsbaserad granskning; ingen fullständig revision eller ytterligare testexekvering.)*
-   **Omfattning:** Återställningstransaktion och notisgränser, generationssäkerhet för köade mutationer samt engångsförbrukning av `"Ångra"` och invalidering vid arkiveringsepoken.
-   **Resultat:** Återställning och köade mutationer: **PASS**; Ångra-säkerhet: **PASS**; Utlåtande: **`READY FOR TODO-1B.2C`**.

### TODO-1B.2C --- Interaktions- och livscykelreparation för Att göra-listor

-   [x] Implementerad och verifierad lokalt i kod och automatiserade tester (`TodoPage.razor`, `cooking-helper.js`, `app.css`, `TodoPageComponentTests.cs`, `todo-lifecycle.test.js`, `ARCHITECTURE.md`, `DESIGN.md`, `BACKLOG.md`); **ägarens fysiska/webbläsarverifiering återstår** (`TODO-AUD-01` flyttades fram och åtgärdades i `TODO-1B.2B.1`):
    -   `TODO-AUD-02` --- Webbläsarlokal persistens av senast valda aktiva lista (`localStorage['phew.todo.selectedListId']`) initierad efter interaktiv rendering och listladdning med skydd mot överskrivning före läsning och asynkron kapplöpning, validering mot aktiva listor, bevarande vid arkivvisning/omordning/externa notiser samt avstämning vid backup-återställning.
    -   `TODO-AUD-05` --- `PWA-RECONNECT-1` dirty-state- och pending-markörer (`data-phew-unsaved`, `data-phew-dirty-on-input="todo"`, `data-phew-pending`, `phew.clearReconnectDirty`) på `/att-gora`, inklusive skydd för dolda per-lista-utkast och klientsidesinmatning före servertillslag.
    -   `TODO-AUD-06` --- Händelsestyrd förgrundsavstämning (`phew.registerTodoSyncListeners` på `visibilitychange`, `pageshow`, `online`, `components-reconnect-state-changed`) som endast laddar om vid ändrad `TodoService.CurrentVersion` eller `CurrentRestoreGeneration` med in-flight-spärr och full `IAsyncDisposable`-städning.
    -   `TODO-AUD-07` --- Borttagna redundanta/inaktiva knappar i tomtillståndet `"Alla listor är arkiverade"` (`Visa arkiverade` när arkivet är öppet, `+ Ny lista` när formuläret är öppet).
    -   `TODO-AUD-08` --- Avsiktlig fokushantering (`phew.focusElement`) för `+ Ny lista`, namnbyte (aktiv/arkiverad), uppgiftsredigering och expanderad anteckning, `Escape`-avbryt vid listnamnbyte, bekräftelse innan osparade ändringar kasseras vid `Escape`, samt hopfällning av anteckningar (`Dölj anteckning`) med bevarat utkast.
    -   `TODO-AUD-09` & `TODO-AUD-17` --- Kontextmenystängning via dokument-`Escape` (`phew.registerRowMenuHost` + `CloseRowMenuAsync`) med fokusåterställning till menyknappen (`⋯`) och säker fallback, korrekt `aria-expanded` på arkiv-/formulär-/anteckningsknappar, enkel `role="group"` + `aria-pressed`-semantik för listväljare samt tydlig `:focus-visible`-markering.
    -   **Ägargodkänd svensk dialogtext för listbyte:** `"Byta lista utan att spara?"` / `"Dina osparade ändringar försvinner om du byter lista."` (`"Fortsätt redigera"` / `"Byt utan att spara"`).
-   **Verifiering:** `5` nya bUnit-tester (`22/22` i `TodoPageComponentTests`), `5` nya JS-tester (`todo-lifecycle.test.js`), full Release-testsvit `1 131` godkända .NET-tester (`0` misslyckade, `0` hoppade), `50` godkända JS-tester och rent Release-bygge (`0` varningar). Live webbläsarverifiering kunde inte köras i denna session eftersom webbläsarverktyg (`chrome_devtools`) inte var tillgängliga; ägarverifiering av `TODO-1B.2C` återstår.

### TODO-1C --- Jarvis REST-API

-   [ ] Planera och implementera REST-integration för att-göra-listor med Jarvis *(fortsatt blockerad tills `TODO-1B.2C` är ägarverifierad)*.
-   **Arkitektonisk inriktning och godkända beslut:** Återanvänd `TodoService` och `TodoNotifier` (ingen duplicerad affärslogik), använd dedikerade request/response-DTO:er (undvik EF-navigeringscykler), bevara befintlig realtidssynkronisering, kräv autentiserad åtkomst även på det lokala nätverket, tillåt initialt inte att Jarvis permanent raderar hela listor, och undvik som standard att lägga till en identisk redan öppen uppgift i samma lista (separat från API-idempotens).

### SHOP-IMPORT-5 --- Enhetlig receptimport

-   [ ] Verifiera och åtgärda rapporterad inkonsekvens (från `ARCH-1A` F-06) där `RecipeDetail.razor` anropar `ShoppingListService.AddRecipeIngredientsAsync` direkt och därmed kringgår `RecipeShoppingPreviewModal` och familjens mängdfria standardval.
-   Målet är konsekvent importbeteende oavsett ingångspunkt med återanvändning av befintlig förhandsgranskning och aggregering samt bibehållna regler från `SHOP-IMPORT-3`, `SHOP-IMPORT-3.1` och `SHOP-IMPORT-4`.

### PWA-RECONNECT-1 --- Resurssnål automatisk återanslutning

-   [x] Implementerad och verifierad lokalt (`reconnect-handler.js`, `MainLayout.razor`, `App.razor`, `app.css` samt klientsidesmarkörer i `WeeklyMenuPage`, `RecipeEdit`, `ImportPlaceholder`, `CookingMode` och `SettingsPage`; fysisk Android/iOS PWA-verifiering återstår för ägaren).
-   **Återhämtningsstrategi:** Lyssnar på Blazors inbyggda `components-reconnect-state-changed` på `#components-reconnect-modal`, använder `400 ms` fördröjning innan `"Återansluter…"` visas, återupptar via `Blazor.resumeCircuit()` / `Blazor.reconnect()` vid `visibilitychange`, `pageshow` (`persisted`) och `online`, samt laddar automatiskt om aktuell URL vid `rejected` när det är säkert.
-   **Resurseffektivitet:** Ingen bakgrundspolling, ingen extra WebSocket, ingen Wake Lock för anslutningen, oförändrad serverretention (`3 min`), timers avbryts när dokumentet blir dolt eller offline, in-flight-spärr mot samtidiga återhämtningsanrop och begränsad förgrundsserie (`0 ms`, `2 s`, `5 s`, `10 s`) innan manuell `"Försök igen"` / `"Ladda om sidan"`.
-   **Omladdningssäkerhet & begränsningar:** Omladdningsloop-spärr (`max 2` automatiska omladdningar per URL inom `30 s` i `sessionStorage`). Automatisk omladdning blockeras helt på klientsidan vid `[data-phew-unsaved="true"]` (veckomeny, importutkast, familjeredigering), `[data-phew-pending="true"]`, `[data-phew-cooking-active="true"]` (aktivt matlagningsläge), smutsigt formulär under `[data-phew-dirty-on-input]` (receptskapande/-redigering), ifyllt `#settings-new-member-input` eller öppen modal (`[role="dialog"][aria-modal="true"]`); dessa fall behåller manuell `"Ladda om sidan"`-knapp och påbörjade skrivningar spelas aldrig upp automatiskt.
-   **Verifiering:** `10` JS-enhetstester (`node tests/Phew.Tests/js/reconnect-handler.test.js`), `3` bUnit-tester (`ReconnectBannerAndSafetyTests`), simulerad livscykelverifiering i headless Edge mot körande `Phew.Web` (inklusive `/recept?sort=name`-bevarande, osynlig kort störning `<400 ms`, låsning av frånkopplat UI och blockering vid osparad ändring) samt full Release-testsvit (`dotnet test Phew.sln -c Release`). Fysisk Android/iOS PWA-verifiering (bakgrundsväxling, serveromstart, nätverksbortfall) återstår för ägaren.

### FIN-POC-1A & FIN-POC-1A.1 --- Tesseract OCR i Docker-avbilden (infrastrukturberedskap)

-   [x] Infrastrukturförberedelse (`FIN-POC-1A`) och fjärrverifiering (`FIN-POC-1A.1`) slutförda och verifierade i disponibel Docker-miljö på Ubuntu-servern.
-   **Ändring i `Dockerfile`:** Stage 2 (`mcr.microsoft.com/dotnet/aspnet:10.0`) installerar `tesseract-ocr`, `tesseract-ocr-swe` och `tesseract-ocr-eng` via `apt-get install -y --no-install-recommends` med rensad apt-cache (`rm -rf /var/lib/apt/lists/*`) före `USER app`. Ingen separat OCR-container, ingen HTTP-tjänst, ingen bakgrundsprocess, inga nya portar och inga ändringar i `docker-compose.yml`, `scripts/deploy.ps1`, databas eller applikationskod.
-   **Verifiering (`FIN-POC-1A.1`):** Temporärt bygge (`phew:fin-poc-1a-verify`) utan att röra körande `phew`-container eller produktionsdata: `tesseract 5.3.4` (`leptonica-1.82.0`) körbar som icke-root `uid=1654(app)`, språkdata `eng`, `osd`, `swe` i `/usr/share/tesseract-ocr/5/tessdata/`, lyckad OCR (`-l swe+eng`) mot syntetiskt svenskt exempelkvitto (inkl. `å`/`ä`/`ö`), normal containerstart och godkänd `dotnet Phew.Web.dll --healthcheck`. Avbildningsstorlek: `374 MB` (`374 452 416` byte) mot tidigare `318 MB` (`318 046 953` byte), en ökning med `+56,4 MB`. Temporär container, avbildning och `/tmp`-filer bortstädade efter verifiering.

### FIN-POC-1B --- Integrerad experimentell kvittoigenkänning (POC)

-   [x] Implementerad lokalt och verifierad i automatiserade tester (`IReceiptOcrService`, `TesseractReceiptOcrService`, `ReceiptTextParser`, `TesseractProcessRunner`, `HemekonomiPoc.razor`); **permanent Hemekonomi-funktionalitet är fortfarande oimplementerad**, och **ägarens visuella/funktionella verifiering mot riktiga kvitton på fysisk enhet återstår**.
-   **Rutt & synlighet:** Direkt rutt `/hemekonomi-poc` utan länk i `NavMenu` eller startsidans snabbval, tydligt märkt som `EXPERIMENTELL POC`. Ingen permanent databastabell, migrering, kvittolagring eller ändring av backupformat.
-   **OCR & parsning:** Kör lokal `tesseract` (`-l swe+eng`) via `ProcessStartInfo.ArgumentList` med konfigurerbar PSM (`PSM 6`, `PSM 4`, `PSM 3`, `PSM 11`) och ImageSharp-förbehandling (`AutoOrient`, nedskalning till max `2400 px`, `Standard`/`HighContrast`/`Minimal`), temporära PNG-filer i systemets tempkatalog (utanför `/app/data`) med deterministisk borttagning i `finally`, `10 MB`-gräns, magic-bytes-/dimensions-/pixelkontroll, `20 s` timeout och `SemaphoreSlim` (`max 2` samtidiga körningar). Deterministisk C#-tolkning av butik, svenskt/ISO-datum, totalbelopp (åtskilt från moms/delsumma/växel/kortmetadata/antal varor) samt enkel minnesbaserad kategorimappning.
-   **`FIN-POC-1C.1` (Parserhärdning efter verkliga City Gross-tester):** `ReceiptTextParser` filtrerar nu bort varuantal/enheter (`Totalt 27 varor`, `artiklar`, `st`, m.fl.), utesluter rabatt-/besparings-/pantrader (`Totalt rabatt`, `Du har sparat`, `Totalt pant`) samt kräver decimaltecken eller explicit valutaangivelse (`kr`, `SEK`, `:-`) för totalbelopp så att rena heltal aldrig väljs automatiskt som belopp.
-   **Begränsningar:** Ingen AI/ML, ingen automatisk sparning, känslig för kraftigt skrynkliga/sneda kvitton där PSM/förbehandling kan behöva växlas manuellt i gränssnittet; renodlade OCR-fellästa ören (t.ex. `554.00` i stället för `554.14` vid `PSM 11 – Minimal`) är en uppströms OCR-begränsning som kräver manuell kontroll i de redigerbara fälten; rena heltal utan decimaler eller valutaangivelse väljs avsiktligt inte automatiskt; lokal `tesseract`-binär saknas i Windows-utvecklingsmiljön så riktig Tesseract-körning mot fysiska kvitton verifieras i Docker-avbilden på servern.

## Fas 2 --- Mindre UX-förbättringar och planerad UI-översyn

### PWA-UX-1 --- Minimalistiskt återanslutnings-UI

-   [x] Implementerad, verifierad lokalt och **godkänd av ägaren** efter manuell verifiering av att återanslutningen fungerade korrekt (`MainLayout.razor`, `app.css`, `reconnect-handler.js`, `ReconnectBannerAndSafetyTests.cs`, `reconnect-handler.test.js`, `DESIGN.md`).
-   **Presentation & placering:** Kompakt neutral statusyta (`--rb-bg-card`) utan tunga skuggor i `.app-top-chrome` direkt under `.app-mobile-header` på mobil/surfplatta och högst upp i `.app-main` bredvid `.app-sidebar` på desktop; tar noll utrymme som ansluten och bevarar PHEW!-headern synlig men låst vid frånkoppling.
-   **Tillstånd & tillgänglighet:** Tunn 2 px statuslinje, diskret laddningsindikator/Fluent-ikon (`CloudOff`, `Warning`), svensk primär- och valfri sekundärtext för `Återansluter…`, `Ingen nätverksanslutning`, `Återställer sessionen…`, `Kunde inte återansluta` samt blockerad automatisk omladdning (inklusive tydlig varning vid osparade ändringar). Bevarar `400 ms` fördröjning, all återhämtnings- och säkerhetslogik från `PWA-RECONNECT-1`, `role="status"`/`aria-live="polite"` utan upprepade skärmläsarutrop, `>= 44 × 44 px` tryckyta på mobil och `prefers-reduced-motion`.
-   **Verifiering:** Release-bygge (`0` varningar), `1 055` godkända .NET-tester (`dotnet test Phew.sln -c Release`), `10` godkända JS-enhetstester (`node tests/Phew.Tests/js/reconnect-handler.test.js`), simulerad webbläsarverifiering i headless Edge över `28` vyport-/temakombinationer (`320 px`, `360 px`, `390 px`, `430 px`, liggande mobil, surfplatta, desktop; Dark, Light, System) samt ägarens manuella verifiering. Separat iOS-verifiering återstår/ej bekräftad.

### Minimalist UI Refresh — Parallellt designspår (Mobile First, Desktop Refined)

Godkänd trestegsstrategi och parallellt designspår enligt `DESIGN.md` (designgodkännande innebär inte automatiskt godkännande för implementation):

1.  **Kalenderns mobila omdesign godkänd** (`CAL-UX-1`, `CAL-UX-1.1` Hybrid i ljust och mörkt tema samt `CAL-UX-1.2` svepnavigering verifierade och godkända på fysisk Android; fysisk iOS-verifiering ej bekräftad).
2.  **`HOME-UX-2` och `HOME-NAV-1`** implementerade lokalt (Home v0.5 med adaptiva genvägar `"Dina vanligaste sidor"` lokalt i webbläsaren; inväntar produktionsdeploy och ägarens fysiska verifiering).
3.  **Återstående mobila sidomdesigner** enligt *Prototype First* (bevara desktopkompatibilitet och tillgänglighet genom hela Fas 1).
4.  **`TODO-UX-1`** sist bland aktiva mobila UI-omdesignprojekt.
5.  **Desktop Refinement (Fas 2)** efter godkänd mobil design (inklusive desktopspecifik kalenderoptimering).
6.  **Final Design Consistency Audit (Fas 3)**.

### HOME-NAV-1 --- Adaptiva personliga snabbval

-   [x] Implementerad och verifierad lokalt i kod och automatiserade tester (`quick-nav.js`, `QuickNavigationSection.razor`, `MainLayout.razor`, `App.razor`, `app.css`, `quick-nav.test.js`, `HomeV05AndQuickNavTests.cs`, `DESIGN.md`, `ARCHITECTURE.md`, `BACKLOG.md`); produktionsdeploy och ägarens verifiering återstår.
-   **Prototypfynd & korrigerad rankning:** Ägaren identifierade att prototypens fasta absoluta hysteres (`>= 2` poäng) lät gamla destinationer (`Kategorier`, `Favoriter`) behålla topplaceringar efter 140 dagars inaktivitet trots att deras avklingade poäng var nära noll. Produktionsimplementationen ersätter detta med `INACTIVITY_THRESHOLD = 0.1`, kallstartsskydd (`>= 2.0` för icke-standarddestinationer vid ny/återställd profil), `14`-dagars halveringstid och ren relativ hysteres (`> 1.20x`) mellan aktiva destinationer.

### HOME-UX-2 --- Minimalistisk omdesign av Startsidan (Home v0.5)

-   [x] Implementerad och verifierad lokalt i kod och automatiserade tester (`Home.razor`, `TodaysDinnerCard.razor`, `HomeCalendarSummarySection.razor`, `WeeklyMenuService.cs`, `app.css`, `HomeV05AndQuickNavTests.cs`, `HomePageAndMealPlanTests.cs`, `LocalDateRolloverComponentTests.cs`, `RecipeRatingComponentTests.cs`, `DESIGN.md`, `ARCHITECTURE.md`, `BACKLOG.md`); produktionsdeploy och ägarens verifiering återstår.
-   **Struktur & rensning:** Exakt ordning (global header -> datum/vecka -> `"Dina vanligaste sidor"` -> `"Dagens middag"` -> `"Familjens kalender"`), borttagen morgondagens middag (inklusive `GetTodaysPlannedMealAsync` utan morgondagshämtning), borttagna statiska genvägskort, `"Preliminär meny"`-status, Calendar Hybrid-kalendersammanfattning med Fluent-ikoner utan emojis samt kollapsad `"Resten av veckan"`.

### HOME-UX-2.1 --- Visuell finputsning av Startsidan (Home v0.5)

-   [x] **Implementerad, driftsatt och visuellt granskad med fysiska Android-skärmbilder** efter ägarens positiva återkoppling på den övergripande Home v0.5-riktningen (`QuickNavigationSection.razor`, `Home.razor`, `app.css`, `DESIGN.md`, `BACKLOG.md`). Slutlig explicit ägarstängning är ännu inte registrerad.
-   **Fyra begärda finjusteringar:**
    1.  **Informationsknapp & panelavstånd:** `8 px` synligt vertikalt avstånd mellan den `44 × 44 px` stora informationsknappen och den öppna `"Personliga snabbval"`-panelen (`margin-top: 8px` på `.home-quick-nav-info-panel`, borttaget negativt vänstermarginalöverlapp och `gap: 6px` i rubrikraden samt subtil aktiv/expanderad bakgrund utan extra tomt utrymme när panelen är stängd).
    2.  **Veckomeny-genvägsikon:** Utbytt från `Icons.Regular.Size24.CalendarLtr` till `Icons.Regular.Size24.Food` (gaffel och kniv) i `QuickNavigationSection.razor` så att `Kalender` och `Veckomeny` omedelbart går att skilja åt.
    3.  **Kompakt tomt middagstillstånd:** Bestickikonen (`Icons.Regular.Size24.Food`) flyttad till en horisontell rubrikrad bredvid `"Ingen middag planerad för idag"` (`.home-empty-heading-row`) med radbrytning på smala skärmar och bibehållna `>= 44 px` åtgärdsknappar.
    4.  **Vertikalt avstånd mellan snabbval och middag:** Minskat med `10 px` (`padding-bottom: 12px` på `.home-quick-nav-section` och `margin-top: -6px` på `.home-quick-nav-section + .home-dashboard`) med bevarad avdelare och tydlig sektionsrytm.
-   **Verifiering:** Release-bygge (`0` varningar), `1 097` godkända .NET-tester (`dotnet test Phew.sln -c Release`), `18` godkända `quick-nav.test.js`, `7` godkända `local-date.test.js`, `10` godkända `reconnect-handler.test.js`, `10` godkända `swipe-gesture.test.js` samt simulerad webbläsarverifiering i headless Edge över `12` vyport-/temakombinationer (`320 px`, `360 px`, `390 px`, `430 px`, `768 px` surfplatta, `1280 px` desktop; ljust och mörkt tema) utan horisontell overflow och med verifierade `44 × 44 px` tryckytor. Fysisk Android-/iOS-granskning av finjusteringarna återstår.

### CAL-UX-1 --- Minimalistisk omdesign av kalendern

-   [x] **Implementerad, verifierad och godkänd av ägaren** för mobil användning enligt interaktiv minimalistisk kalenderprototyp v0.1 (*Prototype First*, `DESIGN.md`; `CalendarPage.razor`, `CalendarMemberFilterBar.razor`, `CalendarDayCard.razor`, `CalendarDisplayHelper.cs`, `app.css`, `CalendarPageAndHomeTests.cs`). Desktopspecifik optimering skjuts upp till Fas 2 (*Desktop Refinement*).
-   **Presentation & struktur:** Kompakt sidhuvud (`"Kalender"` + primärknappen `"+ Ny händelse"`), kompakt tredelad veckonavigering (`Vecka 48, 2026` / `23–29 november` med `44 × 44 px` ikonknappar och diskret `"Denna vecka"`), kortlös `CAL-3`-filtersektion med subtil avdelare, platta dagsektioner med rubriker i normal skrivstil (`Torsdag 26 november`), diskret `"Idag"`-markering, kompakt `+`-knapp till höger samt lätta expanderbara händelserader med tabelljusterad tid, naturlig radbrytning, sekundär deltagar-/ikonpresentation (Fluent UI-ikoner i stället för emoji) och neutral detaljyta (`"Ingen övrig information."`).
-   **Bevarad funktionalitet & avgränsning:** All befintlig kalender-, återkommande-, deltagar-, legacy- och filterlogik är oförändrad; startsidans kalendersammanfattning och befintliga modaler/bekräftelsedialoger är oförändrade. Inga avvikelser från den godkända prototypen.
-   **Verifiering:** Release-bygge (`0` varningar), `1 056` godkända .NET-tester (`dotnet test Phew.sln -c Release`), `10` godkända JS-enhetstester (`node tests/Phew.Tests/js/reconnect-handler.test.js`) samt simulerad webbläsarverifiering i headless Edge över `21` vyport-/temakombinationer (`320 px`, `360 px`, `390 px`, `430 px`, liggande mobil, surfplatta, desktop; Dark, Light, System) utan horisontell overflow och med `>= 44 × 44 px` tryckytor på mobil/surfplatta.
-   **Ägarens fysiska Android-granskning:** Granskad på fysisk Android-enhet i både ljust och mörkt tema. Ägaren godkände den minimalistiska riktningen och efterfrågade tydligare dagskoppling, vilket ledde till `CAL-UX-1.1`.

### CAL-UX-1.1 --- Visuell gruppering i kalendern (Hybrid)

-   [x] **Implementerad, verifierad och godkänd av ägaren på fysisk Android (ljust och mörkt tema)** enligt Hybrid-prototyp v0.2 (*Prototype First*, `DESIGN.md`; `app.css`, `DESIGN.md`, `BACKLOG.md`). Fysisk iOS-verifiering ej bekräftad; desktopoptimering skjuts upp till Fas 2.
-   **Visuell gruppering & avstånd:** Fullbredds tonade dagrubriker med diskret rundning (`8 px`) och kompakt höjd, lätt tonade händelserader med `3 px` dämpad grön vänsterrand, sammanhållen expanderad detaljyta inom samma händelseenhet samt tydligare avstånd mellan dagar (`14 px`) än mellan händelser (`5 px`) och kompaktare tomma dagsektioner.
-   **Verifiering:** Release-bygge (`0` varningar), `1 056` godkända .NET-tester (`dotnet test Phew.sln -c Release`), `10` godkända JS-enhetstester (`node tests/Phew.Tests/js/reconnect-handler.test.js`) samt simulerad webbläsarverifiering i headless Edge med realistisk händelsetäthet över `21` vyport-/temakombinationer (`320–430 px`, liggande mobil, surfplatta, desktop; Dark, Light, System) utan horisontell overflow och med `>= 44 × 44 px` tryckytor på mobil/surfplatta.
-   **Ägarens fysiska Android-granskning:** Hybrid-layouten godkändes i ljust och mörkt tema på fysisk Android, och ägaren efterfrågade horisontell svepnavigering mellan kalenderveckor (`CAL-UX-1.2`).

### CAL-UX-1.2 --- Horisontell svepnavigering i kalendern

-   [x] **Implementerad, verifierad och godkänd av ägaren på fysisk Android** (`swipe-gesture.js`, `CalendarPage.razor`, `App.razor`, `swipe-gesture.test.js`, `CalendarPageAndHomeTests.cs`, `DESIGN.md`, `ARCHITECTURE.md`). Fysisk iOS-verifiering ej bekräftad.
-   **Beteende & gränser:** Passiva `touchstart`/`touchmove`/`touchend`/`touchcancel`-lyssnare enbart på `.calendar-days-list` (minst `60 px` horisontell förflyttning, `|dx| >= 1,5 * |dy|`, `24 px` kantmarginal mot OS-gester, exkluderade `+`/redigera/radera-kontroller, formulärfält och öppna dialoger, samt syntetisk `click`-dämpning på `400 ms` efter godkänt svep så att händelserader inte oavsiktligt öppnas).
-   **Blazor-livscykel & återanslutning:** All gestigenkänning sker lokalt i webbläsaren med ett enda `OnSwipeWeekAsync`-anrop vid slutfört svep, återanvänder befintliga `LoadNextWeekAsync`/`LoadPreviousWeekAsync` och scrollbeteende, bevarar medlemsfilter och lokal lagring, blockerar köbildning vid frånkopplad SignalR-krets och rensar lyssnare via `phewSwipe.detach` i `DisposeAsync`.
-   **Verifiering:** Release-bygge (`0` varningar), `1 059` godkända .NET-tester (`dotnet test Phew.sln -c Release`), `10` godkända gest-JS-tester (`node tests/Phew.Tests/js/swipe-gesture.test.js`), `10` godkända återanslutnings-JS-tester (`node tests/Phew.Tests/js/reconnect-handler.test.js`), simulerad mobilverifiering i headless Edge (`390 × 844`, `touch`-emulering, ljust och mörkt tema, `Vecka 48 -> Vecka 49 -> Vecka 48` utan horisontell overflow) samt ägarens fysiska Android-test.
-   **Valfri framtida förbättring (ej krav):** Tillfällig veckobytesåterkoppling när användaren sveper medan veckorubriken är skrollad utanför vyporten.

### CAL-UX-1.3 --- Fältnära validering och användarvänliga kalenderfel

-   [x] Implementerad, driftsatt i produktion och ägargodkänd (`8/8` manuella verifieringspunkter godkända; separat fysisk iOS-verifiering ej dokumenterad).
-   **Bekräftad grundorsak:** `CalendarEventFormModal.razor` saknade fältnära validering och fångade i stället `ArgumentException`/`InvalidOperationException`/`KeyNotFoundException` från `CalendarService` och visade råa `ex.Message` (inklusive `.NET`-suffixet `(Parameter 'endTime')`) i en ensam felruta högst upp i den skrollbara modalen, ofta utanför synfältet på mobil.
-   **Implementerad lösning (`CalendarEventFormValidator.cs`, `CalendarEventFormModal.razor`, `cooking-helper.js`, `app.css`):**
    -   Fältnära svensk validering utan tekniska parameternamn eller exception-detaljer (t.ex. `"Sluttiden måste vara senare än starttiden."` direkt under `#calendar-event-end-time`) med `aria-invalid="true"`, `aria-describedby`, ikon + text och röd kantlinje i både ljust och mörkt tema.
    -   Lugn valideringstidpunkt: inga fel vid öppning av nytt formulär, validering vid meningsfull ändring (`onchange`), omvalidering av beroende fält (ändrad starttid omprövar befintlig sluttid; ändrat startdatum omprövar upprepningens slutdatum), omedelbar rensning vid korrigering/rensning av valfri sluttid eller växling till `Heldag`, samt fullständig validering före sparning.
    -   Vid ogiltigt sparförsök hålls modalen öppen med bevarat utkast, ingen sparning sker, och `window.phew.scrollModalFieldIntoView` skrollar modalens interna behållare (`#calendar-form-dialog`) så att både första ogiltiga fältet och dess felmeddelande blir synliga utan att skrolla bakomliggande sida, utan att trigga mobiltangentbord och med respekt för `prefers-reduced-motion`.
    -   Tydlig separation mot oväntade driftfel: `CalendarService`-`ArgumentException` mappas säkert via `ParamName` (utan att exponera rå text), medan `KeyNotFoundException` (`"Händelsen kunde inte hittas. Den kan ha tagits bort."`) och oväntade fel (`"Händelsen kunde inte sparas. Försök igen."`) loggas på servern och visas precis ovanför sparaknapparna (`#calendar-form-operational-error`, `role="alert"`).
-   **Ändrade filer:** `src/Phew.Web/Components/Calendar/CalendarEventFormValidator.cs`, `src/Phew.Web/Components/Calendar/CalendarEventFormModal.razor`, `src/Phew.Web/wwwroot/js/cooking-helper.js`, `src/Phew.Web/wwwroot/app.css`, `tests/Phew.Tests/Components/CalendarPageAndHomeTests.cs`, `tests/Phew.Tests/Components/CalendarEventFormValidatorTests.cs`, `tests/Phew.Tests/js/modal-scroll.test.js`, `BACKLOG.md`, `DESIGN.md`.
-   **Verifiering:** Rent Release-bygge (`0` varningar och `0` fel), `1 193` godkända .NET-tester (`dotnet test Phew.sln -c Release --no-build`), `55` godkända JS-tester (`7` local-date, `5` modal-scroll, `18` quick-nav, `10` reconnect-handler, `10` swipe-gesture, `5` todo-lifecycle), `12/12` vyport-/temakombinationer i headless Edge CDP samt `8/8` godkända manuella ägarkontroller i produktion.

### FAM-COLOR-1 --- Familjemedlemmars visuella identitet

-   [ ] Driftsatt i produktion. Ägaren har delat fysiska Android-skärmbilder där familjemedlemmarnas färgindikatorer och den implementerade paletten togs väl emot visuellt, men där de tre separata åtgärdsknapparna på varje familjemedlemsrad gav onödig visuell komplexitet. Den godkända UX-förfiningen spåras separat som `FAM-COLOR-1.1`.
-   **Designriktning:** Ägargodkänd inline-expanderbar färgväljare i `Inställningar -> Familjemedlemmar` (enligt *Prototype First*), `12` centraliserade palettfärger utan Koppar/Copper (`sage`, `lavender`, `dusty-blue`, `terracotta`, `ochre`, `rose`, `teal`, `slate`, `raspberry`, `olive`, `indigo`, `turquoise`), samt återanvändbar `FamilyMemberLabel`-komponent där färg alltid kompletterar synligt namn.
-   **Persistens & tilldelning:** `ColorKey` lagras direkt på `FamilyMember` (EF Core-migrering `AddFamilyMemberColorKey` med deterministisk tilldelning per `Id ASC` för befintliga SQLite-databaser). Nya medlemmar får i första hand en oanvänd aktiv palettfärg och tillåter återanvändning när alla `12` används; manuella dubbletter tillåts utan att ändra andra medlemmar; namnbyte och aktivering/inaktivering bevarar färgen.
-   **UI & synkronisering:** Integrerad i `SettingsPage.razor` och `RecipeRatingModal` (färgprick framför varje familjemedlems namn) samt direktsynk via `FamilyMemberNotifier`.
-   **Backup-kompatibilitet:** `ZipBackupService` exporterar och återställer `ColorKey` utan att ändra `formatVersion: 1`; äldre backuper utan färg får deterministisk icke-duplicerande tilldelning och ogiltiga/CSS-liknande nycklar saneras säkert.
-   **Ändrade filer:** `src/Phew.Core/Models/FamilyMemberColorPalette.cs`, `src/Phew.Core/Models/FamilyMember.cs`, `src/Phew.Infrastructure/Data/AppDbContext.cs`, `src/Phew.Infrastructure/Migrations/20261205142117_AddFamilyMemberColorKey.cs`, `src/Phew.Infrastructure/Migrations/20261205142117_AddFamilyMemberColorKey.Designer.cs`, `src/Phew.Infrastructure/Migrations/AppDbContextModelSnapshot.cs`, `src/Phew.Infrastructure/Services/FamilyMemberService.cs`, `src/Phew.Infrastructure/Services/RecipeRatingService.cs`, `src/Phew.Infrastructure/Backup/ZipBackupService.cs`, `src/Phew.Web/Components/Common/FamilyMemberLabel.razor`, `src/Phew.Web/Components/Pages/SettingsPage.razor`, `src/Phew.Web/Components/Recipes/RecipeRatingModal.razor`, `src/Phew.Web/wwwroot/app.css`, `tests/Phew.Tests/Infrastructure/FamilyMemberServiceTests.cs`, `tests/Phew.Tests/Infrastructure/MigrationTests.cs`, `tests/Phew.Tests/Backup/ZipBackupServiceTests.cs`, `tests/Phew.Tests/Components/SettingsPageTests.cs`, `tests/Phew.Tests/Components/RecipeRatingComponentTests.cs`, `BACKLOG.md`, `DESIGN.md`, `ARCHITECTURE.md`.
-   **Historisk verifiering (`FAM-COLOR-1`):** Rent Release-bygge (`0` varningar, `0` fel), `1 211` godkända .NET-tester, `55` godkända JS-tester samt headless Edge CDP-verifiering över `12/12` vyport-/temakombinationer.

### FAM-COLOR-1.1 --- Enhetlig redigering av familjemedlem

-   [ ] Implementerad och verifierad lokalt (Release-bygge, .NET-/JS-tester och headless Edge); fysisk enhetsverifiering av ägaren återstår före stängning.
-   **Ägargodkänd design:** *En familjemedlem, en redigeringsåtgärd, en sammanhållen redigeringsupplevelse.* Hopfällda rader i `Inställningar -> Familjemedlemmar` visar endast personlig färgpunkt, namn och en redigeringsknapp med pennikon (`aria-label="Redigera {memberName}"`); separata färg- och raderingsknappar samt instruktionstexten `"Tryck på en färg för att ändra den."` är borttagna.
-   **Sammanhållen inline-redigering:** Pennan växlar till uppåtpil när redigeringssektionen expanderar direkt under raden med `Namn`, `Personlig färg` (befintlig cirkulär 12-färgspalett utan `"Ditt färgval sparas direkt."`), `Avbryt`, `Spara`, en diskret avgränsare och `Ta bort familjemedlem` längst ned. Befintlig receptbetygsvy (`RecipeRatingModal.razor`) och palett är oförändrade.
-   **Utkast, atomär persistens & samtidighet:** Ändringar av namn och färg hålls i ett lokalt utkast tills användaren väljer `Spara`, vilket anropar atomära `FamilyMemberService.UpdateAsync` med fältnivåns optimistiska samtidighetskontroll (`FamilyMemberConcurrencyException` vid överlappande ändringar, bevarar icke-konflikterande externa ändringar och skickar en sammanhållen `FamilyMemberNotifier`-notifiering). Osparade utkast skyddas vid byte/stängning via `ConfirmDialog` (`"Vill du lämna redigeringen?"`) och `data-phew-unsaved` / `data-phew-pending`; `Avbryt` kastar utkastet direkt; extern uppdatering skriver aldrig över aktivt utkast.
-   **Layoutstabilitetskorrigering (`FAM-COLOR-1.1a`):** Efter ägarens fysiska verifiering av `FAM-COLOR-1.1` (som noterade en mindre förskjutning av färgpunkt och namn vid expandering) togs den kvarvarande `.settings-member-row.is-editing { padding: 8px; }` bort från `app.css` så att `.settings-member-row` behåller `padding: 6px 8px 6px 12px` i både hopfällt och expanderat läge. Verifierad med `getBoundingClientRect` i headless Edge CDP (`0,00 px` förskjutning på färgpunkt, namn, rubrikradshöjd och redigeringsknapp över alla `12` vyport-/temakombinationer).
-   **Ändrade filer:** `src/Phew.Infrastructure/Services/FamilyMemberService.cs`, `src/Phew.Web/Components/Pages/SettingsPage.razor`, `src/Phew.Web/wwwroot/app.css`, `tests/Phew.Tests/Infrastructure/FamilyMemberServiceTests.cs`, `tests/Phew.Tests/Components/SettingsPageTests.cs`, `tests/Phew.Tests/Components/RecipeRatingComponentTests.cs`, `BACKLOG.md`, `DESIGN.md`, `ARCHITECTURE.md`.
-   **Verifiering:** Rent Release-bygge (`0` varningar, `0` fel), `1 218` godkända .NET-tester, `55` godkända JS-tester samt headless Edge CDP-verifiering över `12/12` vyport-/temakombinationer (`320 × 568`, `360 × 740`, `390 × 844`, `430 × 932`, `768 × 1024`, `1280 × 800` i ljust och mörkt tema), kombinerad sparning + omladdning, utkastskydd, borttagningsavbryt, tvåsessionssamtidighet, direktsynk i öppen `RecipeRatingModal` samt `0,00 px` rubrikradsförskjutning vid expandering och hopfällning. Kvarstår: ägarens verifiering på fysisk enhet.

### CAL-UX-1.4 --- Bevara aktivitetens längd vid ändrad starttid

-   [ ] Produktbeslut återstår; ingen implementation godkänd.
-   **Förslag:** När en aktivitet med befintlig giltig sluttid flyttas från exempelvis `10:00–11:30` till start `13:00`, föreslås sluttid `14:30` så att längden bevaras.
-   Besluta först om automatisk justering eller explicit förslag, beteende efter manuell ändring av sluttid, saknad sluttid, heldag och passage över midnatt. Bevara användarens kontroll och befintliga kalenderregler. Samordnas med `CAL-UX-1.3` utan att blockera felreparationen.

### CAL-UX-1.5 --- Visuell hierarki och familjefärger i kalendern

-   [ ] Väntande separat implementationsuppdrag. Återanvänder familjemedlemmarnas färginfrastruktur från `FAM-COLOR-1`.
-   **Ägarobservation:** Vid verklig användning med aktiviteter nästan varje dag flyter de gröngrå dagrubrikerna och aktivitetsytorna ihop. Kalendern behöver tydligare visuell rytm och lite mer liv utan ökat visuellt brus.
-   **Ägarvalt koncept:** **Alternativ B — Family Colors**:
    -   Mjukt gröna dagrubriker.
    -   Vita aktivitetskort i ljust tema och neutralt mörka aktivitetskort i mörkt tema.
    -   Individuell färgaccent för händelser med en deltagare.
    -   PHEW!-grön accent för gemensamma händelser och händelser med flera deltagare.
    -   Individuella färgprickar intill deltagarnamn.
-   **Scope & acceptans:** Ingår inte i `FAM-COLOR-1`; genomförs i ett eget implementationspaket med bevarad kompakt mobil layout, läsbarhet, tryckytor, svep och skillnaden mellan gemensamma händelser och händelser med tilldelade deltagare enligt `FAM-1C`.

### UX-ING-1 --- Ingrediensradens markering

-   [x] Förhindra att hela ingrediensraden lyser upp när trepunktsmenyn öppnas (implementerat i `BRAND-1.1` / B07; inväntar visuell verifiering i webbläsare).
-   Endast menyknappen ska ge visuell respons. Radens bakgrund ska vara oförändrad.
-   Bevara avbockningsmarkering, menyfunktion, placering och synligt tangentbordsfokus.
-   Faktisk orsak åtgärdad: `:not(:has(...))` på rad-hover i `app.css`, rensning av kvarstående dragstatus i `ToggleRowMenu`, samt `:focus:not(:focus-visible)` på menyknappar; verifierat med bUnit-test.
-   Kvarstår: visuell kontroll i riktig webbläsare på mobil samt i ljust och mörkt tema.

### UX-2 --- Kompaktare notiser

-   [ ] Se över presentationen av notiser så att den tar mindre plats.
-   Exakt utformning beslutas senare.

### PWA-ICON --- PHEW!-ikoner

-   [x] Ta fram och implementera ny ikonografi för PHEW! (implementerat i `BRAND-1`; inväntar visuell granskning och produktionsdeploy).
-   `/favicon.svg`, `/favicon.ico`, `/icons/icon-192.png`, `/icons/icon-512.png`, fullbleed `/icons/icon-maskable-512.png` och `/apple-touch-icon.png` integrerade i `manifest.webmanifest` och `App.razor`; gamla `favicon.png` borttagen.

## Fas 3 --- Uppskjuten UX-granskning (UX-1B)

Följande är tidigare rapporterade observationspunkter från Argon. Kontrollera om de fortfarande gäller innan implementation. De är inte verifierade mot den omdöpta kodbasen.

-   [ ] SVG-ikoner i inställningar: risk för krympning.
-   [ ] Notisbadge i mörkt tema: kontrast och odefinierad CSS-variabel.
-   [ ] Favoritknapp: ARIA och tryckyta.
-   [ ] Synliga focus-visible-markeringar.
-   [ ] Dialoger: Escape och fokushantering.
-   [ ] `UX-ERROR-1` --- Appövergripande granskning av validering och felhantering. Inventera råa exceptions, tekniska parameternamn, fel utanför synfältet och otydlig återkoppling i formulär och dialoger. Föreslå konsekvent svensk feltext, fältnära validering, synlighet/fokus, bevarade utkast och säker loggning. Återanvänd lärdomar från `CAL-UX-1.3`; separat avgränsat uppdrag efter inventering, ingen bred refaktorering beslutad.
-   [x] Att-göra: radering utan ångra *(åtgärdad i `TODO-1B.2B` med flytande `"Ångra"` vid uppgiftsradering och `ConfirmDialog` vid `"Rensa klara"`)*.
-   [ ] Att-göra: emoji-knappar (`TODO-AUD-18`, samordnas med `TODO-UX-1`).
-   [ ] Att-göra: ARIA och tabbhantering (`TODO-AUD-17`, samordnas med `TODO-UX-1`).
-   [ ] Receptdetalj: hero och storlek på raderingsknapp.
-   [x] Receptdetalj: beskrivningstexten över den mörka hero-bilden har dålig kontrast och är svårläst i ljust tema *(åtgärdad i `BUG-UX` via `.recipe-detail-hero-description` i `RecipeDetail.razor` och `app.css` med högkontrastoverride i ljust tema och bevarat mörkt tema; verifierad med bUnit-/CSS-regressionstester och full Release-testsvit `1 133` godkända tester)*.
-   [ ] Receptimport/redigering: responsiva åtgärdsknappar.
-   [ ] Portionsval: layout vid valideringsfel.
-   [ ] För små tryckytor.
-   [ ] Inkonsekventa ikoner och stilar.
-   [ ] Odefinierade CSS-variabler.

## Övriga verifierade observationer och risker (från ARCH-1A / ARCH-1B)

-   **Åtgärdat UI-fel (`UX-1B` / `BUG-UX`):** `RecipeDetail.razor` använde tidigare inline-stilen `color: var(--rb-text-secondary)` för receptbeskrivningen i `.recipe-detail-hero-overlay`, vilket gav låg kontrast i ljust tema; nu används `.recipe-detail-hero-description` med högkontrastoverride i ljust tema (`rgba(255, 255, 255, 0.92)` och diskret `text-shadow`) och bevarad `--rb-text-secondary` i mörkt tema.
-   **Verifierade tillgänglighetsbegränsningar (`UX-1B`):** Anpassade modaler (`ConfirmDialog`, `CalendarEventFormModal`, `CalendarRecurringScopeDialog`, `RecipeShoppingPreviewModal`, `WeeklyMenuShoppingPreview`) saknar `Escape`-stängning och fokusfälla.
-   **Verifierad begränsning (Backup-metadata):** `ZipBackupService` exporterar och återställer `RecipeRatings` i `data.json`, men `BackupManifest`, `BackupRestoreResult` och `BackupPlaceholder.razor` saknar betygsräknare.
-   **Verifierad begränsning (JS-hjälpare):** `cooking-helper.js` lagrar enstaka globala lyssnarreferenser på `window.phew` för inköp/veckomeny/ingrediensdragning (säkert så länge högst en instans monteras åt gången).
-   **Potentiell risk (Tangentbord under frånkoppling):** CSS-låset `.phew-circuit-disconnected` blockerar pekhändelser, men tangentbordsinteraktion mot bakomliggande kontroller kan behöva ses över vid behov.
-   **Potentiell risk (Samtidighet vid backup-återställning):** `SemaphoreSlim`-skrivlås är per tjänst och hålls inte över hela `ZipBackupService`-återställningen; förlitar sig på SQLite WAL-låsning.
-   **Potentiell risk / Designkrav (API-autentisering & nätverkstillit):** Befintliga endpoints (`/api/voice/shopping-list/add`, `/api/backup/export`) saknar applikationsautentisering och förutsätter betrott LAN eller extern autentiserande proxy.
-   **Valfri förbättring (Kalendersvep):** Tillfällig veckobytesåterkoppling när användaren sveper medan veckorubriken är skrollad utanför vyporten.
-   **Valfri städning (Ej under `ARCH-1B`):** Oanvända Bootstrap-resurser (`wwwroot/lib/bootstrap/`) och kvarvarande `Receptbanken.*` IDE-filer / skräpfiler i arbetskatalogen.

## Fas 4 --- TODO-UX-1 (sist bland aktiva UI-projekt)

-   [ ] Samlad mobil-först UX-översyn av att-göra-listorna enligt *Prototype First* (hålls separat och sist bland de aktiva mobila UI-omdesignprojekten).
-   Samordna de uppskjutna visuella och tillgänglighetsrelaterade Argon-fynden (`TODO-AUD-15` tryckytor `>= 44 × 44 px`, `TODO-AUD-16` delad modal `Escape`/fokusfälla i `UX-1B`, `TODO-AUD-17` ARIA/tablist-semantik och aktiv knappstil, `TODO-AUD-18` Fluent-ikoner och `.is-danger` i menyer, samt `TODO-AUD-19` harmoniserad mobil menypresentation).
-   Fastställ konkret design och acceptanskriterier via interaktiv prototyp innan Hydrogen börjar.

## Genomfört --- referens

-   [x] BRAND-1 --- Ny visuell identitet för PHEW! med grön färgpalett (`#397B4D` / `#8BCB91` / `#174638`), `phew-logo.webp`, ny `favicon.svg` / `favicon.ico`, PWA-ikoner (`192`, `512`, `maskable-512`, `apple-touch-icon`) och uppdaterad `manifest.webmanifest` (implementerat; inväntar slutlig visuell godkännande & produktionsdeploy).
-   [x] BRAND-1F --- Förstklassigt tema för Ljust, Mörkt och System med lokal lagring (`localStorage['phew.theme']`), synkron flimmerfri uppstart i `App.razor`, `AppThemeService`, `FluentDesignTheme`-synk och utseendeväljare på `/installningar` (implementerat; inväntar slutlig visuell godkännande & produktionsdeploy).
-   [x] UX-HOME-1 --- Enhetlig kortstruktur på startsidan (`Home.razor`, `TodaysDinnerCard.razor`, `HomeCalendarSummarySection.razor`), neutrala kortytor utan grön vänsterram/gradient, nedskalad desktop-logotyp (`148 px`), neutrala PWA-systemfältsfärger (`#FFFFFF` / `#000000` i `App.razor`, `cooking-helper.js` och `manifest.webmanifest`) samt dokumenterade UI-designprinciper i `ARCHITECTURE.md` (implementerat i kod och tester; fysisk Android PWA- och webbläsarverifiering återstår för ägaren).
-   [x] UX-NAV-1 --- Responsiv mobilheader och vänsterställd navigeringslåda (*drawer*) i `MainLayout.razor`, `NavMenu.razor`, `app.css` och `cooking-helper.js` med brytpunkt `@media (max-width: 1023.98px), (max-height: 500px) and (pointer: coarse)`, `44 × 44 px` tryckytor, fokusfälla, `Escape`/backdrop-stängning, automatisk stängning vid orienterings-/desktopövergång, bevarad desktop-sidopanel samt utredning av kvarvarande grön Android-navigationsrad (implementerat och verifierat med bUnit-tester samt headless Edge över 13 vyportar; fysisk Android PWA-verifiering inklusive ev. ominstallation av PWA kvarstår för ägaren).
-   [x] UX-NAV-1.1 --- Centrerad kompakt varumärkesgrupp i mobilheadern via balanserad trekolumns CSS-grid (`minmax(44px, 1fr) auto minmax(44px, 1fr)`) utan överlappning mot hamburgerknappen från `320 px` och uppåt (implementerat och verifierat i kod, tester och headless Edge).
-   [x] BRAND-1.1 --- Visuell puts och färgkonsistens (B01–B12, inklusive `UX-ING-1`): gröna val- och drag-och-släpp-stilar i inköpsimport/recept/veckomeny, gröna sektionsrubriker, neutrala vardagsdatum, enhetlig grön "IDAG"-markering, högkontrast kalendertidsbadge i ljust tema, åtgärdad radmarkering vid trepunktsmeny (`UX-ING-1`), full illustrerad logotyp i desktop-sidopanel med kompakt mobilheader, rent tangentbordsfokus utan dubbelram i navigering, ljusare vita sekundärknappar i ljust tema, fönsterliknande temaförhandsvisningar och diskret "Om PHEW!"-kort i Inställningar (implementerat; inväntar ägarens visuella godkännande & produktionsdeploy).
-   [x] FAM-1B / FAM-1B.1 --- Familjeinställningar.
-   [x] RATE-1B / RATE-1C / RATE-1C.1 --- Receptbetyg inklusive Bayesiansk dämpning.
-   [x] SHOP-IMPORT-3 --- Befintlig vara i inköpslistan (reducerad omfattning): selektiv statusvisning i `ShoppingImportPreviewRow.razor` (`ExistingOverlapSummary`, `ShortStatus`) med bibehållen backendlogik och tillåten upprepad receptimport.
-   [x] SHOP-IMPORT-4 --- Familjens standardinställning: bekräftad som slutförd och godkänd av ägaren.
-   [x] SHOP-IMPORT-3.1 --- Naturlig mängdformatering vid överlappning (`Finns redan: 4 l · Efter tillägg: 4,1 l`): `ShoppingListAggregator.FormatTotalForDisplay` föredrar den befintliga inköpslistradens enhet när omvandlingen är exakt inom två decimaler och använder svensk decimalformatering utan att ändra underliggande aggregeringsregler.
-   [x] SHOP-IMPORT-1 / SHOP-IMPORT-2 --- Mängdfri import som standard, globalt val och radöverstyrningar, svensk A--Ö-sortering, konservativ gruppering och gemensamma hjälpfunktioner för recept/veckomenyer.
-   [x] SHOP-IMPORT-2.1 --- Ikonbaserade mängdval, varning endast vid faktiska enhetskonflikter, mindre visuellt brus.
-   [x] UX-WEEK-2.5 --- Responsiv header på veckomenyns dagskort; kontroller hålls på samma rad.
-   [x] Förbättringar av hem- och veckomeny-UI.
-   [x] Kalender: större redigerings- och raderingsknappar på mobil.

**Nuvarande verifieringsbaslinje (efter TODO-1B.2B.2):** `1 126` godkända .NET-tester (`0` misslyckade, `0` hoppade), `45` godkända JS-tester (`18` quick-nav, `7` local-date, `10` gest, `10` återanslutning), `0` byggvarningar i Release-konfiguration (`dotnet test Phew.sln -c Release`).

**Kvarstår före produktion:** Implementation av `BRAND-1`, `BRAND-1F`, `BRAND-1.1`, `UX-ING-1`, `PWA-ICON`, `CAL-3`, `CAL-3.1`, `PWA-UX-1` (godkänd av ägaren manuellt), `CAL-UX-1`, `CAL-UX-1.1` (visuellt godkänd på fysisk Android), `CAL-UX-1.2`, `BUG-1`, `HOME-NAV-1`/`HOME-UX-2`/`HOME-UX-2.1` (driftsatt och visuellt granskad med fysiska Android-skärmbilder; slutlig explicit ägarstängning ej registrerad) samt `TODO-1B.2B` är slutförd i kod och automatiserade tester (`BUG-2` driftsatt och verifierad av ägaren), men fysisk verifiering av `BUG-1` över midnatt/viloläge samt produktionsdeploy och fysisk enhetsverifiering av `TODO-1B.2B` återstår.

## Avsiktligt bortvalda uppgifter

-   Bakåtkompatibilitet för ZIP-manifest med application: Receptbanken. PHEW! accepterar endast Phew.
-   Gränssnitt för inaktiva familjemedlemmar och permanent legacy-städning. Den aktuella posten hanterades i backupen.
-   Direkt migrering eller namnbyte av gamla produktionsvolymen. Ny installation och ZIP-restore valdes istället.

---

## Framtida produktidéer (FUTURE IDEA / EXPLORATORY)

> **Status:** `FUTURE IDEA / EXPLORATORY` — Utforskande produktidéer från idéspåning för långsiktig produktplanering. **Inga** av dessa punkter är godkända utvecklingsprojekt, har implementations-ID, deadlines eller förändrar nuvarande prioriteringar i backloggen.

### 1. Hemekonomi (`FUTURE IDEA / EXPLORATORY`)

-   Kvittoigenkänning med lokal Tesseract OCR.
-   Manuell registrering av utgifter.
-   Månatlig utgiftsöversikt.
-   Kategoribaserad statistik.
-   Historiska jämförelser.
-   Möjlig uppföljning av återkommande utgifter.
-   **Notering:** `FIN-POC-1B` är för närvarande implementerad som en experimentell sida för kvittoigenkänning (`/hemekonomi-poc`). Permanent Hemekonomi-funktionalitet är ännu inte implementerad.

### 2. Hemunderhåll (`FUTURE IDEA / EXPLORATORY`)

-   Återkommande hemunderhåll.
-   Underhåll och service av vitvaror och utrustning.
-   Filterbyten och periodiska kontroller.
-   Underhållspåminnelser.
-   Möjlig integration med befintlig Att göra-funktionalitet.

### 3. Familjerutiner och hushållssysslor (`FUTURE IDEA / EXPLORATORY`)

-   Städscheman.
-   Återkommande hushållssysslor.
-   Ansvarsfördelning mellan familjemedlemmar.
-   Morgon- och kvällsrutiner.
-   Delade packlistor.

### 4. Heminventering (`FUTURE IDEA / EXPLORATORY`)

-   Inventarium över hushållets vitvaror och utrustning.
-   Inköpsdatum och garantiinformation.
-   Modell- och serienummer.
-   Bifogade kvitton och dokument.
-   Möjlig integration med Hemekonomi.

### 5. Familjens informationscentral (`FUTURE IDEA / EXPLORATORY`)

-   Viktig kontaktinformation.
-   Tjänsteleverantörer och hantverkare.
-   Manualer och garantidokument.
-   Praktisk hushållsinformation.
-   Viktiga familjedokument.

### 6. Skafferi och frys (`FUTURE IDEA / EXPLORATORY`)

-   Inventarium för skafferi och frys.
-   Spårning av bäst före-datum.
-   Minskning av matsvinn.
-   Integrationsmöjligheter med recept, veckomenyer och inköpslistor.

### Tvärfunktionell produktvision (`FUTURE IDEA / EXPLORATORY`)

Långsiktig princip: PHEW! ska knyta ihop information mellan befintliga moduler i stället för att skapa onödig fristående funktionalitet:

-   Recept kan fylla inköpslistor.
-   Veckomenyer kan ta hänsyn till familjekalenderns aktiviteter.
-   Kvittodata kan stödja utgiftsuppföljning och heminventering.
-   Hemunderhåll kan generera Att göra-uppgifter.
-   Heminventering kan referera till inköpskvitton.

---

## Säkerhetskopiering & Offline-förberedelse (`BACKUP-2` / `OFFLINE-1`)

### BACKUP-2A --- Long-lived Family Data Architecture Review

-   [x] Genomförd skrivskyddat av Neon med utlåtande: **GO — straightforward implementation.**
-   Ägargodkänt **Alternativ A** och styrande princip: *Bevara långlivad familjeinformation utan att återställa tillfällig operativ information till ett gammalt läge.*
-   Ingen databasmigrering krävs (`formatVersion: 1` bevaras).
-   Kompletterande integritetskrav identifierade och inarbetade i `BACKUP-2B`: transaktionell `RecipeId`-frikoppling, global skrivlåskoordinering (`TodoService.WriteLock -> ShoppingListService.WriteLock`), `"Ångra"`- och förhandsgranskningsskydd mot återanvända recept-ID:n, notifieringsisolering samt oförändrade tekniska server-/volymbackuper.

### BACKUP-2B --- Long-lived Family Data Implementation

-   [x] Implementerad, driftsatt och **verifierad av ägaren** (`ShoppingListNotifier.cs`, `TodoNotifier.cs`, `ShoppingListService.cs`, `ZipBackupService.cs`, `BackupPlaceholder.razor`, `RecipeDetail.razor`, `ZipBackupServiceTests.cs`, `WeeklyMenuShoppingServiceTests.cs`, `ContextualFeedbackComponentTests.cs`, `BACKLOG.md`, `ARCHITECTURE.md`, `DESIGN.md`). Förenklad via `BACKUP-2B.1` efter `BACKUP-2C` (`SIMPLIFICATION RECOMMENDED`): oanvänd `OnSourceRestored`/`PublishSourceRestored`/`NotifySourceRestored` samt `CapturedSourceRestoreGeneration` borttagna, `"Ångra"`-valideringen använder auktoritativ låsregistrerad raderingsgeneration och frikopplar osäkra/föråldrade `RecipeId`, samt tydlig svensk varning i `RecipeDetail.razor`. Ägaren har bekräftat att portabel ZIP-återställning bevarar aktuell inköpslista.
-   **Godkänd backup-policy:**
    -   Nya applikationsnivå-ZIP-backuper exkluderar inköpslistan (`ShoppingListItemCount = 0`, tom `shoppingListItems`) och `WeeklyMenuShoppingContributions` (tom `shoppingContributions`) utan att ändra databasen vid export.
    -   ZIP-återställning (`replaceExisting: true` och `false`) bevarar alltid aktuell inköpslista (ID:n, mängder, enheter, kommentarer, avdelningar, kryssstatus, ordning och tidsstämplar) och ignorerar eventuella arkiverade inköpsvaror och bidrag i äldre ZIP-filer.
    -   Ersättningsåterställning frikopplar `ShoppingListItems.RecipeId` transaktionellt före receptradering så bevarade varor aldrig kan kopplas till orelaterade återställda recept.
    -   Återställda veckomenyer bevarar hela måltidsplanen men startar utan historisk bidragsstatus; efterföljande inköpsförhandsgranskning utvärderar den faktiska aktuella inköpslistan utan att rekonstruera bidragshistorik.
    -   Global låsordning `TodoService.WriteLock -> ShoppingListService.WriteLock`; `SourceRestoreGeneration` skyddar `"Ångra"`-snapshots och recept-/veckomenyförhandsgranskningar utan att stega `OrderingVersion` eller rensa manuell `"Ångra"`-historik.
    -   Tekniska full-databas- och volymbackuper (`deploy.ps1` / `rollback.ps1`) är helt oförändrade.
-   **Kända begränsningar & kvarstående risker:**
    -   Efter ZIP-återställning saknas historisk bidragsspårning för veckomenyer, vilket innebär att ingredienser som redan finns på inköpslistan är markerade som valda som standard (`IsSelectedByDefault = true`, med synlig överlappningsstatus) och ökar mängden om användaren bekräftar på nytt.
    -   Allmän prenumerantundantagsisolering i `ShoppingListNotifier.NotifyChanged()` kvarstår som förutsättning för `OFFLINE-1C`.

### OFFLINE-1 --- Offline-inköpslista

-   `OFFLINE-1A` (arkitekturgranskning) uppdaterad med konsekvenser från `BACKUP-2B`: portabel ZIP-återställning ersätter inte längre inköpslistans identiteter och kräver inte blankettogiltigförklaring av vanliga manuella offline-operationer; framtida synk-metadata ska hållas utanför portabla ZIP-backuper.
-   [x] `OFFLINE-1B` (Fristående interaktiv offline-prototyp) implementerad, verifierad och **godkänd av ägaren** (samtliga **9/9 praktiska desktop-kontroller** godkända; `prototypes/offline-shopping/*`, `tests/Phew.Tests/js/offline-shopping-proto.test.js`, `BACKLOG.md`).
    -   **Isoleringsstrategi:** Fristående HTML/CSS/JS-prototyp på egen lokal origin (`http://127.0.0.1:4173/` via `prototypes/offline-shopping/server.mjs`), egen Service Worker (`prototypes/offline-shopping/sw.js`, cache `phew-offline-proto-v1`), egen IndexedDB-databas (`phew_offline_shopping_proto_v1` med separata object stores `snapshot`, `pendingOps`, `meta`) och `localStorage['phew.offlineProto.theme']`. Rör inte produktions-`sw.js`, `Phew.Web`, databas eller riktig familjedata.
    -   **Avvecklingsplan för prototypen:** `prototypes/offline-shopping/` behålls som isolerad referensimplementation under `OFFLINE-1C` och `OFFLINE-1D`, ansluts aldrig till riktig familjedata och tas bort först efter lyckad produktionsintegration och verifiering av `OFFLINE-1D` (med bibehållande av återanvändbar kod och tester).
-   [x] `OFFLINE-1C` (Backend för offline-synkronisering av inköpslista) implementerad och verifierad lokalt (`ShoppingListSyncModels.cs`, `ShoppingListSyncEntities.cs`, `ShoppingListNotifier.cs`, `AppDbContext.cs`, `20261205174000_AddShoppingListSyncState.cs`, `DbInitializer.cs`, `ShoppingListSyncStateHelper.cs`, `ShoppingListAggregator.cs`, `ShoppingListService.cs`, `ShoppingListSyncService.cs`, `Program.cs`, `ShoppingListSyncServiceTests.cs`, `ShoppingListSyncApiTests.cs`, `ARCHITECTURE.md`, `BACKLOG.md`).
    -   **Synkkontrakt (`v1`):** `GET /api/v1/shopping-list/sync/snapshot` och `POST /api/v1/shopping-list/sync/operations` med `DatasetId`, `SyncEpoch`, `ServerRevision`, klient-ID, sekvensnummer (`seq`), stabila `opId`, per-operation kvittens/utfall och resulterande auktoritativ snapshot. Stödjer `add_item` (råtext via `SwedishIngredientParser` + `ShoppingListAggregator`) och `set_checked` (mot `targetServerItemId` eller `targetLocalItemId` via hållbar lokal-till-server-mappning).
    -   **Konflikter, atomicitet & notifieringar:** Alla synkmutationer körs under `ShoppingListService.WriteLock` i en enda SQLite-transaktion tillsammans med `ShoppingListSyncStates`, `ShoppingListSyncClients`, `ShoppingListSyncReceipts` och `ShoppingListSyncItemMappings` (samtliga exkluderade ur portabel ZIP-backup). Samtliga 15 online-/import-mutationsvägar i `ShoppingListService` stegar upp `ServerRevision`. Konservativ konflikthantering bevarar servervaror vid ändrad mängd (`conflict_quantity_changed`), sammanslagen ny vara (`conflict_merged_item`), raderad vara (`conflict_deleted`), sekvenslucka (`conflict_sequence_gap`) och återanvänt `opId` (`conflict_op_id_reused`). `ShoppingListNotifier` isolerar nu prenumerantundantag och publicerar utanför skrivlåset.
    -   **Teknisk rollback (`OFFLINE-1C.1`):** `scripts/rollback.ps1 -RestoreData` skapar nu `/target/.rotate-sync-epoch` (ägd av `app:app`) efter lyckad volymåterställning och före containerstart; normala omstarter och kod-only-rollbacks roterar aldrig `SyncEpoch`. `DbInitializer` tar bort signalen först efter lyckad databaspersistens av ny `SyncEpoch` (och avbryter uppstart vid fel). Manuell full-databas- eller volymåterställning måste följa samma procedur.
    -   **Kontraktshärdning (`OFFLINE-1C.1`):** `ExpectedState` är nu obligatorisk för `set_checked(TargetServerItemId, DesiredChecked = true)`, sekvensriktiga `rejected_invalid`- och konfliktoperationer konsumerar `Seq` med kvittens så att klientens utlåda inte blockeras, och återuppspelade operationer bevarar `OriginalOutcome`.
-   [x] `OFFLINE-1F.3` (Fysiska verifieringskorrigeringar och visuell paritet) implementerad och verifierad i automatiserade tester (`reconnect-handler.js`, `offline-shopping-app.js`, `offline-shopping.html`, `offline-shopping.css`, `sw.js`, `Phew.Web.csproj`, `reconnect-handler.test.js`, `ARCHITECTURE.md`, `DESIGN.md`, `BACKLOG.md`).
    -   **Bekräftad grundorsak (automatisk offline-övergång):** När servern blir onåbar medan `navigator.onLine === true` kör `blazor.web.js` sin interna återanslutningsloop (`show`/`retrying`) i 1–2 minuter innan `failed` avges. Eftersom `reconnect-handler.js` bara utlöste offline-övergång vid `offline` eller efter `failed` + `retryIndex >= 2` fastnade sidan i `"Återansluter…"` trots att servern inte gick att nå.
    -   **Åtgärder:** (1) `reconnect-handler.js` kör nu en avgränsad `checkServerReachability()`-probe efter `2 s` (`RECONNECT_REACHABILITY_GRACE_MS`) under pågående `reconnecting`-tillstånd på `/inkopslista` (utan att återställas av upprepade `retrying`-händelser) och går automatiskt över till `/offline-shopping.html` när servern bekräftats onåbar, med bibehållet utkast-, mutations- och rutt-skydd. (2) `offline-shopping-app.js` döljer manuella `"Synkronisera"`- och `"Öppna PHEW!"`-knappar vid normal offline-drift och visar dem endast vid faktiska fel, identitetskonflikter eller pausad automatisk återgång. (3) `offline-shopping.html` och `offline-shopping.css` länkar nu `/app.css` direkt (inkluderat i `sw.js` och `Phew.Web.csproj` automatiska cachehash) och återanvänder produktionssidans exakta header-, kort-, snabbinmatnings-, rad- och `Klart`-struktur med radtryck (`role="checkbox"`), utan draghandtag eller artikelmenyer.
    -   **Verifiering:** Rent Release-bygge (`0` varningar), `1 253` godkända .NET-tester och `84` godkända JS-tester (`14` i `reconnect-handler.test.js`). Live webbläsarverifiering och sid-vid-sida-skärmbilder kunde inte köras i denna miljö eftersom `chrome_devtools` MCP och Playwright saknas; fysisk enhetsverifiering återstår hos ägaren.
-   [x] `OFFLINE-1F.2` (Sömlös offline-inköpslista: konsekvent `Klart`-ordning, automatiska övergångar och förenklat gränssnitt) implementerad och verifierad lokalt (`ShoppingListItem.cs`, `20261205214000_AddShoppingListItemCheckedOrder.cs`, `ShoppingListSyncModels.cs`, `ShoppingListService.cs`, `ShoppingListSyncService.cs`, `shopping-sync-model.js`, `ShoppingPlaceholder.razor`, `shopping-online-bridge.js`, `reconnect-handler.js`, `offline-transition-coordinator.js`, `offline-shopping-app.js`, `offline-shopping.html`, `offline-shopping.css`, `sw.js`, `Phew.Web.csproj`, `ShoppingListServiceTests.cs`, `ShoppingListSyncServiceTests.cs`, `ShoppingListRealtimeComponentTests.cs`, `offline-shopping-prod.test.js`, `reconnect-handler.test.js`, `ARCHITECTURE.md`, `DESIGN.md`, `BACKLOG.md`).
    -   **Del 1 (`CheckedOrder`):** Additiv EF Core-migration med `long? CheckedOrder` på `ShoppingListItem` och `ShoppingListSyncItemDto`. Tilldelas monotont under `WriteLock` endast vid faktisk `false -> true`-övergång (bevaras vid idempotenta omförsök/no-op samt vid ångrad radering, rensas vid avmarkering, `SortOrder` för `Att handla` oförändrad, deterministisk fallback för äldre `NULL`-rader). `shopping-sync-model.js` speglar samma regel så `Klart` visar senast avbockade vara överst utan synk-hopp.
    -   **Del 2 (Option A automatiska övergångar & återhämtning):** `/inkopslista` övergår automatiskt med `location.replace('/offline-shopping.html')` när anslutningstapp bekräftats (`1,5 s` offline-grace vid `navigator.onLine === false`, efter misslyckade inledande återförsök vid `failed`, eller `rejected` med onåbar server-probe), användbar snapshot finns och inga osparade utkast/pågående mutationer/öppna dialoger blockerar (`data-phew-unsaved`, `data-phew-dirty-on-input="shopping"`, `data-phew-pending`). Offline-skalet synkar och återgår automatiskt efter `2,5 s` interaktions-/stabilitetsdebounce när allt är synkat, konfliktfritt och utan snabbvalstext, med delad övergångsbudget (`max 2 / 60 s` + `10 s` cooldown i `sessionStorage`). Vid långvarigt serveravbrott medan `navigator.onLine === true` körs lågfrekvent begränsad backoff-kontroll (`[10, 20, 30, 60] s`) endast när sidan är synlig och väntar på serveråterkomst.
    -   **Del 3 (Förenklat offline-UI & SW-versionering):** Centrerat PHEW!-huvud, live-ärvt tema (`light`/`dark`/`system` utan temaväljare), kompakt `PWA-UX-1`-liknande statuslist (`"Handlar offline"`) med progressiv visning av manuella åtgärder först vid behov, borttagna redundanta indikatorer/metadata, höjd checkbox-kontrast i mörkt tema samt `offline-transition-coordinator.js` inkluderad i `sw.js` och `Phew.Web.csproj` automatiska cachehash.
    -   **Verifiering:** Rent Release-bygge (`0` varningar), `1 253` godkända .NET-tester (`0` misslyckade, `0` hoppade) samt `83` godkända JS-tester (`20` i `offline-shopping-prod.test.js`, `13` i `reconnect-handler.test.js`). Live webbläsarverifiering kunde inte köras i denna session eftersom `chrome_devtools` MCP och Playwright saknades i miljön; fysisk enhetsverifiering och slutligt godkännande kvarstår hos ägaren (`prototypes/offline-shopping/` bevaras tills vidare).
-   [x] `OFFLINE-1E.1` (Riktade integritetskorrigeringar efter Neons `OFFLINE-1E`-granskning) implementerad och verifierad lokalt (`phew-offline-db.js`, `shopping-sync-model.js`, `shopping-offline-store.js`, `shopping-sync-engine.js`, `shopping-online-bridge.js`, `offline-shopping-app.js`, `cooking-helper.js`, `ShoppingPlaceholder.razor`, `reconnect-handler.js`, `Program.cs`, `sw.js`, `offline-shopping-prod.test.js`, `ShoppingListSyncApiTests.cs`, `ARCHITECTURE.md`, `BACKLOG.md`).
    -   **Åtgärdade fynd:** P0 (nytt `clientId` vid identitetsåterställning/epokbyte, bevarande av olösta operationer i `conflictReviews` utan tyst omspelning samt stopp vid noll-framstegsbatchar utan falsk `synced`-status), P1 (transaktionell kontextvalidering av `clientId`, `datasetId`, `syncEpoch` och `contextGeneration` vid synk- och snapshot-svar även utan Web Locks), P2 (ifylld `itemLabel` på lokala avbockningar, förtydligade svenska konfliktmeddelanden, åtskillnad mellan nätverksfel, `HTTP 429` och övriga HTTP-fel samt säker hantering av partiell lokal lagringsförlust) samt mindre fynd (städning av in-process-låskarta, eliminering av bryggracet via `phew.syncOfflineShoppingSnapshot`, bekräftelseskydd för osparade utkast vid övergång till offline-läge, portvalidering bakom Caddy reverse proxy samt automatisk innehållshashad Service Worker-cacheversionering via `ComputeOfflineShellCacheVersion` i `Phew.Web.csproj` + `Program.cs` utan manuella steg).
    -   **Verifiering:** Rent Release-bygge (`0` varningar), `1 249` godkända .NET-tester (`0` misslyckade, `0` hoppade), `78` godkända JS-tester (inklusive `18` i `offline-shopping-prod.test.js`) samt live headless Edge CDP-verifiering mot isolerad `Phew.Web` med engångs-SQLite. Fysisk enhets- och verklig Ubuntu-volymåterställningsverifiering återstår för ägaren.
-   **Kvarvarande förutsättningar inför slutlig ägarstängning:**
    -   Produktionsdeploy av `OFFLINE-1C`/`OFFLINE-1C.1` + `OFFLINE-1D` + `OFFLINE-1E.1` samt ägarens praktiska verifiering på fysisk mobil/webbläsare.
    -   Avveckling av `prototypes/offline-shopping/` efter godkänd ägarverifiering.
-   [x] `OFFLINE-1D` (Produktionsintegration av offline-inköpslista) implementerad och verifierad lokalt (`phew-offline-db.js`, `shopping-sync-model.js`, `shopping-offline-store.js`, `shopping-sync-engine.js`, `offline-shopping-app.js`, `shopping-online-bridge.js`, `offline-shopping.html`, `offline-shopping.css`, `sw.js`, `MainLayout.razor`, `reconnect-handler.js`, `ShoppingPlaceholder.razor`, `App.razor`, `app.css`, `offline-shopping-prod.test.js`, `ShoppingListSyncApiTests.cs`, `WebAppIntegrationTests.cs`, `CalendarPushSettingsCardTests.cs`, `ARCHITECTURE.md`, `DESIGN.md`, `BACKLOG.md`).
    -   **Delad offline-grund (`phew_offline_v1`):** Modulseparerad IndexedDB med separata object stores (`snapshots`, `pendingOps` med unik `['module', 'seq']`-index, `syncMeta`, `itemMappings`, `conflictReviews`), `withOfflineLock` (`navigator.locks` + in-process-fallback) och `BroadcastChannel` (`phew_offline_sync_v1`).
    -   **Klient-synk & UX:** Händelsestyrd förgrundssynk med `6 s` request-timeout, `2,5 s` reachability-probe och begränsat förgrundsschema `[2, 5, 15, 30] s`. Explicit `"Fortsätt handla offline"` i `#components-reconnect-modal` när användbar snapshot finns, direkt offline-kallstart via `sw.js` (`phew-offline-shell-v1` med `2,5 s` navigationstimeout, bevarad `push`/`notificationclick` och utan caching av Blazor-sidor/SignalR/API), lugn svensk status-, konflikt- och återställningsåterkoppling utan teknisk jargong samt automatisk synk och återgång till fullständiga PHEW!.
    -   **Verifiering:** Rent Release-bygge (`0` varningar), `1 248` godkända .NET-tester (`0` misslyckade, `0` hoppade), `70` godkända JS-tester (inklusive `10` nya i `offline-shopping-prod.test.js`) samt live headless Edge CDP-verifiering mot isolerad `Phew.Web` + engångs-SQLite (inklusive stoppad server vid kallstart, offline-lägg-till/avbockning, omladdning, `320×568` + `1280×800` i ljust/mörkt tema och automatisk förgrundssynk vid serveromstart). Fysisk enhetsverifiering återstår i `OFFLINE-1E`.
-   **Godkänd arkitekturriktning (`ARCH-OFFLINE-1A` — 2026-12-05):**
    -   **Provisoriskt långsiktigt mål:** **Alternativ D** (enhetligt Blazor WebAssembly SPA-skal i `Phew.Client` mot befintlig ASP.NET Core-server och SQLite-backend), villkorat av lyckad POC-utvärdering (`ARCH-OFFLINE-1B`).
    -   **Inkrementell migreringsväg:** **Alternativ C** (stegvis ruttmigrering till WASM som övergångsmekanism, ej permanent slutmål).
    -   **Vägledande princip:** **Local First, Server Authoritative** i tre kapacitetsnivåer (Tier 1: lokal läsning + outbox-skrivning; Tier 2: offline-lässnapshot + online-skrivning; Tier 3: online-exklusiva serverkommandon i samma gränssnitt).
    -   **Frysning av `OFFLINE-1F`:** Ytterligare övergångs- och paritetskorrigeringar i det dubbla `OFFLINE-1F`-skalet (`/inkopslista` ↔ `/offline-shopping.html`) är frysta, med undantag för bekräftade dataintegritetsfel.
    -   **Offline dra-och-släpp-omordning:** Uppskjuten från POC (kräver synkprotokoll v2 med relativa grannankare).

### ARCH-OFFLINE-1B --- Isolerad Blazor WebAssembly-POC (`/poc/shopping`)

-   [x] Implementerad och verifierad lokalt i kod, Release-publicering, JS-svit och live headless Edge CDP (`src/Phew.Client/*`, `wwwroot/poc/*`, `Program.cs`, `Phew.Web.csproj`, `Phew.sln`, `ARCHITECTURE.md`, `BACKLOG.md`). Fysisk Android PWA-verifiering återstår hos ägaren; produktionsmigrering kräver separat godkännande.
-   **Isolering & säkerhet:** Separat IndexedDB (`phew_offline_poc_v1`), separat `BroadcastChannel` (`phew_offline_poc_sync_v1`), separat Service Worker (`/poc/sw.js`, scope `/poc/`, cache `phew-poc-wasm-v1`), separat manifest (`/poc/manifest.webmanifest`) samt engångstestdatabas vid lokal verifiering. Befintliga produktionsrutter, `NavMenu`, `sw.js`, `phew_offline_v1`, databasschema och driftsättning är helt oförändrade.
-   **POC-omfattning:** Endast `/poc/shopping` med återanvänd `Phew.Core.ServingCalculator`, Fluent UI-ikoner, `app.css`, `phew-offline-db.js`, `shopping-sync-model.js`, `shopping-offline-store.js`, `shopping-sync-engine.js`, lokal avbockning/snabbtillägg, `CheckedOrder`, bevarade utkast/skroll över upprepade nätverksväxlingar, offline-kallstart samt minimal SSE-realtid (`/api/v1/poc/shopping-events`).
-   **Uppmätta Release-värden & lokal CDP-verifiering:** Total `_framework/*.br` `2,91 MB` (`3 048 794 B`, mål `<= 3,5 MB`); trimmade Fluent UI-ikoner `1,7 KB` `.br` (`Icons.Regular` ned från `9,86 MB`; `Icons.Filled` 0 B); total Fluent UI-komponenter + ikoner `51,2 KB` `.br` (mål `< 250 KB`). Headless Edge CDP (`390×844` mot isolerad Release-server): `0` omladdningar över `10` nätverksväxlingar, bevarat utkast och skroll (`180 px`), snabb lokal respons (`5,2–43,1 ms`), offline-kallstart FCP `80 ms` och interaktiv `1 234,3 ms`, `9,38 MB` JS-heap samt SSE-realtid `PASS`.

### ARCH-OFFLINE-1B.1 --- Automatisk serveråterhämtning i WASM-POC

-   [x] Implementerad och verifierad lokalt (`shopping-sync-engine.js`, `poc-shopping-bridge.js`, `sw.js`, `Phew.Web.csproj`, `Program.cs`, `poc-shopping-bridge.test.js`, `BACKLOG.md`). Fysisk Android-omverifiering av Wi-Fi ↔ 5G-växling återstår hos ägaren.
-   **Grundorsak:** (1) `poc-shopping-bridge.js` lyssnade på fel händelsenamn från `ShoppingSyncEngine` (`sync_start`/`sync_complete`/`sync_error` i stället för `sync_started`/`sync_completed`/`sync_failed`), så misslyckade eller lyckade synkförsök uppdaterade inte `serverReachable` när `navigator.onLine` förblev `true`. (2) Det saknades en begränsad återhämtningsprobe och `navigator.connection`-lyssnare när servern varit onåbar utan att webbläsaren avger ett nytt `online`-event.
-   **Åtgärd:** Exporterade delade `SYNC_EVENTS`-konstanter i `shopping-sync-engine.js` (används av både producent och `poc-shopping-bridge.js`), kopplade `navigator.connection?.addEventListener('change', ...)` för omedelbar nätverksbytesavstämning (Wi-Fi ↔ 5G), införde en synlighetsstyrd begränsad backoff-probe (`[3, 5, 10, 20, 30] s` via `syncEngine.checkServerReachability()`), återställde SSE (`/api/v1/poc/shopping-events`) vid återkomst samt införde automatisk byggtidsbaserad innehållshashning för `/poc/sw.js` (`PocAssetManifest` / `__POC_CACHE_HASH__` i `Phew.Web.csproj` + `Program.cs`) enligt *Zero Manual Maintenance*.
-   **Verifiering:** `poc-shopping-bridge.test.js` (`2/2` godkända brygg-till-motor-kontraktstester), `offline-shopping-prod.test.js` (`20/20` godkända), rent Release-bygge samt live headless Edge CDP mot Release-publicerad `Phew.Web` med disponibel SQLite över `2` upprepade serveravbrott medan `navigator.onLine === true` (`0` omladdningar, bevarat utkast/skroll, automatisk synk och återställd SSE).

### ROUTING-1 --- Engelsk ruttstandard (Uppskjuten till efter `ARCH-OFFLINE-1B`-utvärdering)

-   [ ] `ROUTING-1` (Engelsk, språkoberoende ruttstandard i lowercase `kebab-case`) — **uppskjuten, ej påbörjad** (schemalagd efter utvärdering av `ARCH-OFFLINE-1B` så ruttmigrering samordnas med eventuell WASM-migrering).
-   **Produktbeslut:** PHEW! ska använda engelska, språkoberoende tekniska identifierare och URL-sökvägar i lowercase `kebab-case` oavsett valt gränssnittsspråk (t.ex. `/inkopslista` → `/shopping-list`, `/hemekonomi-poc` → `/household-finances-poc`), medan användarsynliga texter och etiketter förblir lokaliserade.
-   **Framtida implementationsomfattning:**
    -   Inventera alla befintliga applikationsrutter och identifiera svenska, inkonsekventa eller föråldrade ruttnamn.
    -   Föreslå en konsekvent engelsk ruttstruktur och bevara bakåtkompatibilitet med befintliga URL:er där det behövs.
    -   Granska navigeringslänkar, Service Worker-beteende, offline-övergångar, återanslutningsskydd, pushnotisdestinationer, PWA-manifest, djuplänkar, lokala preferenser (t.ex. `HOME-NAV-1`) och automatiserade tester.
    -   Undvika onödiga ändringar av redan etablerade engelska rutter eller API-kontrakt.
    -   Säkerställa att ruttändringar inte ogiltigförklarar lokalt lagrad offlinedata eller väntande operationer (`phew_offline_v1`).

---

## Ändringslogg

-   2026-12-05: `ARCH-OFFLINE-1B.1` (Automatisk serveråterhämtning i WASM-POC): exporterade delade `SYNC_EVENTS`-konstanter i `shopping-sync-engine.js` och använde dem i både motor och `poc-shopping-bridge.js`; lade till `navigator.connection`-lyssnare, synlighetsstyrd begränsad återhämtningsprobe (`[3, 5, 10, 20, 30] s`), automatisk innehållshashad `/poc/sw.js`-versionering (`PocAssetManifest` / `__POC_CACHE_HASH__` i `Phew.Web.csproj` + `Program.cs`) samt `poc-shopping-bridge.test.js` (`2/2` brygg-till-motor-kontraktstester). Verifierad med rent Release-bygge, `22` JS-tester (`2` nya + `20` i `offline-shopping-prod.test.js`) och live headless Edge CDP över `2` upprepade serveravbrott med `navigator.onLine === true`.

-   2026-12-05: `ARCH-OFFLINE-1B` (Isolerad Blazor WebAssembly-POC på `/poc/shopping`) implementerad och verifierad lokalt efter godkända produktbeslut från `ARCH-OFFLINE-1A` (Alternativ D provisoriskt långsiktigt mål via Alternativ C, *Local First, Server Authoritative* i tre nivåer, `OFFLINE-1F`-frysning utom dataintegritet, `ROUTING-1` uppskjuten). Nytt `Phew.Client`-projekt med `PocShoppingPage.razor`, tunn JS-brygga (`poc-shopping-bridge.js`) mot `phew_offline_poc_v1`, isolerad SW (`/poc/sw.js`), manifest (`/poc/manifest.webmanifest`) och minimal SSE-endpoint (`/api/v1/poc/shopping-events`). Uppmätt Release-paket: `2,91 MB` `.br` (`_framework/`), trimmad `Icons.Regular` `1,7 KB` `.br`; `84` JS-tester godkända samt live headless Edge CDP-verifiering (`0` omladdningar över `10` växlingar, `5,2–43,1 ms` lokal latens, `80 ms` FCP / `1 234,3 ms` interaktiv offline-kallstart, `9,38 MB` heap, SSE `PASS`). Fysisk Android-verifiering och separat produktägargodkännande återstår före eventuell produktionsmigrering.

-   2026-12-05: `OFFLINE-1F.3` (Fysiska verifieringskorrigeringar och visuell paritet): åtgärdade fördröjd automatisk offline-övergång genom `2 s` reachability-probe under Blazors `reconnecting`-läge (`reconnect-handler.js`), tog bort permanenta `"Synkronisera"`/`"Öppna PHEW!"`-knappar vid normal offline-drift (`offline-shopping-app.js`) och införde visuell paritet med `/inkopslista` genom att återanvända `/app.css` och produktionens kort-/rad-/radtrycksstruktur (`offline-shopping.html`, `offline-shopping.css`, `sw.js`, `Phew.Web.csproj`). Verifierad med rent Release-bygge (`0` varningar), `1 253` .NET-tester och `84` JS-tester; live webbläsar- och fysisk enhetsverifiering återstår hos ägaren.

-   2026-12-05: `ROUTING-1` (Engelsk ruttstandard) registrerad som planerad uppgift efter `OFFLINE-1F`-ägarverifiering i `BACKLOG.md` och fastställd som namnkonvention i `ARCHITECTURE.md` (endast dokumentation; inga ruttändringar genomförda).

-   2026-12-05: `OFFLINE-1F.2` (Sömlös offline-inköpslista) implementerad och verifierad lokalt: monoton `long? CheckedOrder` med EF Core-migration (`20261205214000_AddShoppingListItemCheckedOrder.cs`) och identisk optimistisk `Klart`-sortering i `shopping-sync-model.js`; Option A automatiska övergångar (`/inkopslista` ↔ `/offline-shopping.html`) med utkast-/mutationsskydd (`ShoppingPlaceholder.razor`), delad loop-budget (`max 2 / 60 s`, `10 s` cooldown) och lågfrekvent backoff-återhämtning (`[10, 20, 30, 60] s`) vid serveravbrott med `navigator.onLine === true`; förenklat offline-UI med live temaärvning (`system`/`light`/`dark`), kompakt `PWA-UX-1`-statuslist och förbättrad checkbox-kontrast. Verifierad med rent Release-bygge (`0` varningar), `1 253` .NET-tester och `83` JS-tester; live webbläsar- och fysisk enhetsverifiering återstår hos ägaren.

-   2026-12-05: `OFFLINE-1E.1` (Riktade integritetskorrigeringar efter `OFFLINE-1E`) implementerad och verifierad lokalt (`phew-offline-db.js`, `shopping-sync-model.js`, `shopping-offline-store.js`, `shopping-sync-engine.js`, `shopping-online-bridge.js`, `offline-shopping-app.js`, `cooking-helper.js`, `ShoppingPlaceholder.razor`, `reconnect-handler.js`, `Program.cs`, `sw.js`, `offline-shopping-prod.test.js`, `ShoppingListSyncApiTests.cs`, `ARCHITECTURE.md`, `BACKLOG.md`): nytt `clientId` och bevarade olösta operationer vid identitetsåterställning, stopp vid noll-framsteg, transaktionell `contextGeneration`-validering för fördröjda svar, svenska konfliktmeddelanden/lokala etiketter, HTTP 429/4xx/5xx-åtskillnad, skydd vid partiell lagringsförlust, åtgärdat låskarte-läckage, race-fri online-brygga, utkastskydd vid offline-övergång, Caddy-kompatibel `Origin`-portvalidering och `phew-offline-shell-v2`. Verifierad med rent Release-bygge (`0` varningar), `1 249` .NET-tester, `78` JS-tester och live headless Edge CDP.

-   2026-12-05: `OFFLINE-1D` (Produktionsintegration av offline-inköpslistan) implementerad och verifierad lokalt (`phew_offline_v1` delad IndexedDB-grund, `shopping-sync-model.js`, `shopping-offline-store.js`, `shopping-sync-engine.js`, `offline-shopping.html`, `offline-shopping.css`, `sw.js`, `MainLayout.razor`, `reconnect-handler.js`, `ShoppingPlaceholder.razor`, `App.razor`, `app.css`, `offline-shopping-prod.test.js`, `ShoppingListSyncApiTests.cs`, `WebAppIntegrationTests.cs`, `CalendarPushSettingsCardTests.cs`, `ARCHITECTURE.md`, `DESIGN.md`, `BACKLOG.md`). Verifierad med rent Release-bygge (`0` varningar), `1 248` .NET-tester (`0` misslyckade, `0` hoppade), `70` JS-tester samt live headless Edge CDP-verifiering mot isolerad `Phew.Web` med engångs-SQLite; fysisk enhetsverifiering och `OFFLINE-1E` återstår.

-   2026-12-05: `OFFLINE-1B` markerad som **godkänd av ägaren (9/9 praktiska desktop-kontroller)** med dokumenterad avvecklingsplan för prototypen. `OFFLINE-1C` & `OFFLINE-1C.1` (backend för offline-synkronisering av inköpslistan + teknisk rollback-sentinel i `scripts/rollback.ps1` + härdat synkkontrakt) implementerade och verifierade lokalt (`ShoppingListSyncModels.cs`, `ShoppingListSyncEntities.cs`, `ShoppingListNotifier.cs`, `AppDbContext.cs`, `20261205174000_AddShoppingListSyncState.cs`, `DbInitializer.cs`, `ShoppingListSyncStateHelper.cs`, `ShoppingListAggregator.cs`, `ShoppingListService.cs`, `ShoppingListSyncService.cs`, `Program.cs`, `scripts/rollback.ps1`, `ShoppingListSyncServiceTests.cs`, `ShoppingListSyncApiTests.cs`, `ARCHITECTURE.md`, `BACKLOG.md`), inklusive appövergripande offline-säkerhetsinvariant och framtida offline-riktning (`FUTURE DIRECTION`). Verifierad med rent Release-bygge (`0` varningar), `1 247` .NET-tester (`0` misslyckade, `0` hoppade), `60` JS-tester och `rollback.ps1 -RestoreData -DryRun`.

-   2026-12-05: `BACKUP-2B` & `BACKUP-2B.1` markerade som driftsatta och verifierade av ägaren (portabel ZIP-återställning bevarar aktuell inköpslista). `OFFLINE-1B` (isolerad offline-inköpslisteprototyp i `prototypes/offline-shopping/` med IndexedDB, fristående Service Worker, syntetisk snapshot-initiering och mobil-först ljust/mörkt UI) implementerad och verifierad med `5` nya JS-enhetstester och headless Edge CDP; `OFFLINE-1C`-förutsättningar bevarade.

-   2026-12-05: `BACKUP-2A`, `BACKUP-2B` & `BACKUP-2B.1` registrerade, implementerade, förenklade och verifierade lokalt (`ShoppingListNotifier.cs`, `TodoNotifier.cs`, `ShoppingListService.cs`, `ZipBackupService.cs`, `BackupPlaceholder.razor`, `RecipeDetail.razor`, `ZipBackupServiceTests.cs`, `WeeklyMenuShoppingServiceTests.cs`, `ContextualFeedbackComponentTests.cs`, `BACKLOG.md`, `ARCHITECTURE.md`, `DESIGN.md`): inköpslistan och `WeeklyMenuShoppingContributions` exkluderas ur portabla ZIP-exporter, aktuell inköpslista bevaras vid återställning med transaktionell `RecipeId`-frikoppling, legacy-ZIP-kompatibilitet bibehålls, global låsordning `TodoService.WriteLock -> ShoppingListService.WriteLock`, auktoritativ `SourceRestoreGeneration`-validering för `"Ångra"` och förhandsgranskningar samt svensk varning vid ogiltigförklarat receptunderlag. Tekniska volym-/DB-backuper oförändrade; fysisk enhetsverifiering återstår.

-   2026-12-05: `FAM-COLOR-1.1a` åtgärdad och verifierad (`app.css`, `SettingsPageTests.cs`, `BACKLOG.md`): borttagning av den föråldrade CSS-regeln `.settings-member-row.is-editing { padding: 8px; }` eliminerade horisontell (`4 px`) och vertikal (`2 px`) förskjutning av färgpunkt och namn vid expandering. Verifierad med Release-bygge (`0` varningar), `1 218` .NET-tester, `55` JS-tester och `getBoundingClientRect` i headless Edge CDP (`0,00 px` förskjutning över `12/12` vyport-/temakombinationer); fysisk enhetsverifiering återstår.
-   2026-12-05: `FAM-COLOR-1.1` implementerad och verifierad lokalt (`FamilyMemberService.cs`, `SettingsPage.razor`, `app.css`, `FamilyMemberServiceTests.cs`, `SettingsPageTests.cs`, `RecipeRatingComponentTests.cs`, `BACKLOG.md`, `DESIGN.md`, `ARCHITECTURE.md`): en redigeringsknapp per hopfälld familjemedlemsrad, sammanhållen inline-redigering av namn + personlig färg med `Spara`/`Avbryt` och `Ta bort familjemedlem` längst ned, atomär `UpdateAsync` med fältnivåns samtidighetskontroll samt utkastskydd. Verifierad med Release-bygge (`0` varningar, `0` fel), `1 217` .NET-tester, `55` JS-tester och headless Edge CDP över `12/12` vyport-/temakombinationer samt tvåsessionssamtidighet; fysisk enhetsverifiering återstår. `FAM-COLOR-1` uppdaterad med produktionsdeploy och ägarens Android-skärmbilder.
-   2026-12-05: `CAL-UX-1.3` markerad som produktionsdriftsatt och ägargodkänd (`8/8` manuella kontroller, bevarade verifieringssiffror `1 193` .NET-tester / `55` JS-tester / `12/12` vyportar/teman / `0` varningar). `FAM-COLOR-1` implementerad och verifierad lokalt (`FamilyMemberColorPalette.cs`, `FamilyMember.cs`, `AppDbContext.cs`, `20261205142117_AddFamilyMemberColorKey.cs`, `FamilyMemberService.cs`, `RecipeRatingService.cs`, `ZipBackupService.cs`, `FamilyMemberLabel.razor`, `SettingsPage.razor`, `RecipeRatingModal.razor`, `app.css`, `1 211` .NET-tester, `55` JS-tester, `12/12` vyportar/teman i headless Edge CDP); fysisk enhetsverifiering återstår. `CAL-UX-1.5` uppdaterad med ägarens val av **Alternativ B — Family Colors** (fortsatt väntande).
-   2026-12-05: `CAL-UX-1.3` implementerad och verifierad lokalt (`CalendarEventFormValidator.cs`, `CalendarEventFormModal.razor`, `cooking-helper.js`, `app.css`, `CalendarPageAndHomeTests.cs`, `CalendarEventFormValidatorTests.cs`, `modal-scroll.test.js`, `DESIGN.md`, `BACKLOG.md`): fältnära svensk validering utan exponerade `.NET`-parametrar, beroende omvalidering mellan start- och sluttid, intern modalskrollning vid ogiltigt sparförsök samt tydlig åtskillnad mellan fältvalidering och oväntade driftfel. Verifierad med Release-bygge (`0` varningar), `1 193` .NET-tester, `55` JS-tester och headless Edge CDP över `12` vyport-/temakombinationer; fysisk Android-/iOS-verifiering av ägaren återstår.
-   2026-12-05: Dokumenterat ägarens kalenderobservationer från verklig mobilanvändning: `CAL-UX-1.3` (fältnära validering och begripliga fel), `CAL-UX-1.4` (förslag om bevarad aktivitetslängd, produktbeslut återstår), `CAL-UX-1.5` (visuell hierarki och familjefärger, Prototype First) samt `UX-ERROR-1` (framtida appövergripande felhanteringsgranskning). Endast backloggändring; inga implementationer eller nya verifieringsresultat.

-   2026-11-29: `FIN-POC-1A` / `FIN-POC-1A.1` (infrastrukturförberedelse och fjärrverifiering): `Dockerfile` uppdaterad i runtime-steget (`mcr.microsoft.com/dotnet/aspnet:10.0`) med `tesseract-ocr`, `tesseract-ocr-swe` och `tesseract-ocr-eng` (`--no-install-recommends`, rensad apt-cache, körbar för `USER app`, inga nya tjänster/portar och oförändrad `docker-compose.yml`/deploy). Verifierad i disponibel temporär Docker-miljö på Ubuntu-servern utan att påverka körande produktionscontainer: `tesseract 5.3.4`, språk `eng`/`osd`/`swe`, `uid=1654(app)`, lyckad svensk kvitto-OCR (`-l swe+eng`), godkänd `dotnet Phew.Web.dll --healthcheck` och avbildningsstorlek `374 MB` vs `318 MB` (`+56,4 MB`). Temporära artefakter bortstädade; ingen deploy eller kvittoigenkänning i applikationen.
-   2026-11-29: `TODO-1B.2B.1` markerad som **fysiskt godkänd av ägaren på Android (10/10 kontroller)** och `TODO-1B.2B.2` implementerad samt verifierad lokalt efter fokuserad dataintegritetssjälvgranskning (`CalendarNotifier.cs`, `TodoNotifier.cs`, `ZipBackupService.cs`, `TodoService.cs`, `TodoPage.razor`, `ZipBackupServiceTests.cs`, `TodoServiceTests.cs`, `TodoPageComponentTests.cs`, `ARCHITECTURE.md`, `DESIGN.md`, `BACKLOG.md`): säker efter-commit-notifiering utan felaktig rollback (`A`), atomär `RestoreGeneration`-validering inuti `TodoService.WriteLock` (`B`), tjänstenivåns engångs-`"Ångra"` (`C`), begränsad per-lista arkiveringsepok som ogiltigförklarar `"Ångra"` över arkivering/återställning (`D`), backup-rundturkompatibilitet för legacy-dubbletter (`E`) samt namnbyte på arkiverade listor med fortsatt skrivskyddade uppgifter (`F`). Verifierad med `1 126` .NET-tester, `45` JS-tester och rent Release-bygge (`0` varningar); produktionsdeploy och fysisk enhetsverifiering återstår.

-   2026-11-29: `TODO-1B.2A` (Argons funktionella granskning med 19 fynd och ägargodkända produktbeslut) registrerad och `TODO-1B.2B` implementerad samt verifierad lokalt (`TodoNotifier.cs`, `TodoService.cs`, `ZipBackupService.cs`, `TodoPage.razor`, `TodoServiceTests.cs`, `ZipBackupServiceTests.cs`, `TodoPageComponentTests.cs`, `ARCHITECTURE.md`, `DESIGN.md`, `BACKLOG.md`): enhetlig tillståndsavstämning (`TODO-AUD-03`), per-lista snabbinmatningsutkast i minnet (`TODO-AUD-04`), optimistiskt samtidighetsskydd mot tysta överskrivningar (`TODO-AUD-10`), skiftlägesokänslig listnamnsunikhet över aktiva och arkiverade listor med stöd för `ÅÄÖ` (`TODO-AUD-11`), engångs-`"Ångra"` vid uppgiftsradering och selektiv `ConfirmDialog` för `"Rensa klara"` (`TODO-AUD-12`), domänvalidering och `SortOrder`-normalisering vid ZIP-återställning (`TODO-AUD-13`) samt no-op-kortslutning och skrivlåskoordinering/generationsspårning vid backup-återställning (`TODO-AUD-14`). `TODO-1B.2C` tillagd för kvarvarande interaktions- och livscykelfynd (`TODO-AUD-01`, `02`, `05`–`09`) före `TODO-1C`. Verifierad med `1 117` .NET-tester, `45` JS-tester (`0` varningar) och tvåsessionsverifiering i headless Edge (Scenario A–F).

-   2026-11-29: `HOME-UX-2.1` implementerad och verifierad lokalt (`QuickNavigationSection.razor`, `Home.razor`, `app.css`, `DESIGN.md`, `BACKLOG.md`) efter ägarens positiva återkoppling på Home v0.5: `8 px` separation mellan informationsknapp och öppen panel, `Icons.Regular.Size24.Food` för `Veckomeny`-genvägen, kompakt horisontell rubrikrad i tomt middagstillstånd samt `10 px` tätare övergång mellan snabbval och `"Dagens middag"`. Verifierad med Release-bygge (`0` varningar), `1 097` .NET-tester, `45` JS-enhetstester (`18` quick-nav, `7` local-date, `10` reconnect, `10` swipe) och headless Edge över `12` vyport-/temakombinationer; slutligt ägargodkännande inväntas.
-   2026-11-29: `HOME-NAV-1` och `HOME-UX-2` prioriterade före `TODO-1C`, implementerade och verifierade lokalt (`quick-nav.js`, `QuickNavigationSection.razor`, `Home.razor`, `TodaysDinnerCard.razor`, `HomeCalendarSummarySection.razor`, `WeeklyMenuService.cs`, `MainLayout.razor`, `App.razor`, `app.css`, `quick-nav.test.js`, `HomeV05AndQuickNavTests.cs`, `DESIGN.md`, `ARCHITECTURE.md`, `BACKLOG.md`). Korrigerade prototypens 140-dagars inaktivitetsregression med `0.1` inaktivitetströskel, kallstartsskydd och `1.20x` relativ hysteres.
-   2026-11-29: `BUG-1` påbörjad, implementerad och verifierad lokalt (`ILocalDateProvider.cs`, `SwedishLocalDateProvider.cs`, `LocalDateSyncService.cs`, `local-date.js`, `App.razor`, `MainLayout.razor`, `Home.razor`, `CalendarPage.razor`, `WeeklyMenuPage.razor`, `Program.cs`, `SwedishLocalDateProviderTests.cs`, `LocalDateRolloverComponentTests.cs`, `local-date.test.js`, `ARCHITECTURE.md`, `BACKLOG.md`); `BUG-2` markerad som driftsatt och verifierad av ägaren. Verifierad med rent Release-bygge (`0` varningar), `1 090` .NET-tester, `10` gest-JS-tester, `10` återanslutnings-JS-tester och `7` lokaldatum-JS-tester; produktionsdeploy och fysisk enhetsverifiering av `BUG-1` återstår.
-   2026-11-29: `BUG-2` påbörjad, implementerad och verifierad lokalt (`RecipeImageLock.cs`, `RecipeService.cs`, `LocalImageStorageService.cs`, `Program.cs`, `RecipeImageIntegrityTests.cs`, `LocalImageStorageServiceTests.cs`, `ARCHITECTURE.md`, `BACKLOG.md`); `ARCH-1B` markerad som godkänd av ägaren. Verifierad med rent Release-bygge (`0` varningar), `1 077` .NET-tester, `10` gest-JS-tester och `10` återanslutnings-JS-tester; produktionsdeploy och ägarverifiering återstår.
-   2026-11-29: `ARCH-1B` påbörjad och slutförd: fullständig källkodsverifierad dokumentationsavstämning av `ARCHITECTURE.md`, `DESIGN.md`, `BACKLOG.md`, `README.md` och `PROJECT_PLAN.md`; `ARCH-1A` markerad som levererad och granskad; godkänd funktionell arbetsordning (`BUG-2`, `BUG-1`, `TODO-1C`, `SHOP-IMPORT-5`), trestegsstrategin *Mobile First, Desktop Refined*, godkänd kalenderstatus (`CAL-UX-1`, `CAL-UX-1.1`, `CAL-UX-1.2` på fysisk Android) samt planerad `HOME-UX-2`/`HOME-NAV-1` dokumenterade.

-   2026-11-29: `BUG-UX` åtgärdad och verifierad (`RecipeDetail.razor`, `app.css`, `UX2E1BAccessibilityTests.cs`, `BACKLOG.md`): receptbeskrivningen i `.recipe-detail-hero-overlay` använder nu `.recipe-detail-hero-description` i stället för inline `color: var(--rb-text-secondary)`, vilket bevarar mörkt tema oförändrat och ger hög kontrast (`rgba(255, 255, 255, 0.92)` med diskret `text-shadow`) mot den mörka hero-gradienten i ljust tema. Verifierad med `2` nya regressionstester och full Release-testsvit (`1 133` godkända, `0` misslyckade, `0` överhoppade).
-   2026-11-29: `CAL-UX-1.2` implementerad och verifierad (`swipe-gesture.js`, `CalendarPage.razor`, `App.razor`, `swipe-gesture.test.js`, `CalendarPageAndHomeTests.cs`, `DESIGN.md`, `ARCHITECTURE.md`, `BACKLOG.md`) efter ägarens fysiska Android-granskning av `CAL-UX-1.1` i ljust och mörkt tema och önskemål om horisontell svepnavigering. Verifierad med Release-bygge (`0` varningar), `1 059` .NET-tester, `10` gest-JS-tester, `10` återanslutnings-JS-tester och simulerad mobilverifiering i headless Edge (ljust och mörkt tema); fysisk Android/iOS-verifiering återstår.
-   2026-11-29: `CAL-UX-1.1` implementerad och verifierad (`app.css`, `DESIGN.md`, `BACKLOG.md`) efter ägarens fysiska Android-granskning av `CAL-UX-1` och godkännande av Hybrid-prototyp v0.2; `ARCH-1A` och `ARCH-1B` dokumenterade före `TODO-1C`. Verifierad med Release-bygge (`0` varningar), `1 056` .NET-tester, `10` JS-tester och `21` simulerade headless Edge-kontroller med realistisk händelsetäthet; ägarens slutliga visuella godkännande återstår.
-   2026-11-29: `CAL-UX-1` implementerad och verifierad (`CalendarPage.razor`, `CalendarMemberFilterBar.razor`, `CalendarDayCard.razor`, `CalendarDisplayHelper.cs`, `app.css`, `CalendarPageAndHomeTests.cs`, `DESIGN.md`); `PWA-UX-1` markerad som godkänd av ägaren. Verifierad med Release-bygge (`0` varningar), `1 056` .NET-tester, `10` JS-tester samt `21` simulerade headless Edge-kontroller över vyportar och teman; ägarens visuella granskning och fysisk enhetsverifiering återstår.
-   2026-11-29: `PWA-UX-1` implementerad och verifierad (`MainLayout.razor`, `app.css`, `reconnect-handler.js`, `ReconnectBannerAndSafetyTests.cs`, `reconnect-handler.test.js`, `DESIGN.md`); `CAL-3.1` uppdaterad med ägarens bekräftelse att Balett-deltagarfelet löstes genom redigering av det enskilda tillfället. Verifierad med Release-bygge (`0` varningar), `1 055` .NET-tester, `10` JS-tester och `28` simulerade headless Edge-kontroller över vyportar och teman; fysisk PWA-verifiering återstår.
-   2026-11-29: `CAL-3.1` utredd och implementerad (`CalendarMemberFilter.cs`, `CalendarService.cs`, `CalendarEventFormModal.razor`, `CalendarDayCard.razor`, `app.css`, `ARCHITECTURE.md` samt `5` nya regressionstester; full Release-svit `1 055` godkända tester, `0` byggvarningar). `CAL-UX-1` och appövergripande Minimalist UI Refresh (`DESIGN.md`) tillagda som planerade.
-   2026-11-29: `FAM-1C` stängd (relationella deltagare verifierade, godkänd semantik för gemensamma händelser dokumenterad, föråldrad text/kommentar åtgärdad i `SettingsPage.razor` och `FamilyMemberService.cs`) och `CAL-3` implementerad (`CalendarMemberFilter.cs`, `CalendarMemberFilterBar.razor`, `CalendarPage.razor`, `CalendarDayCard.razor`, `cooking-helper.js`, `app.css`, `ARCHITECTURE.md` samt `12` nya enhets-/bUnit-tester; full Release-svit `1 050` godkända tester). Interaktiv webbläsarverifiering över vyportar och teman återstår för manuell kontroll.
-   2026-11-29: Backlogguppdatering: `SHOP-IMPORT-4` markerad som slutförd och godkänd av ägaren; kontrastproblem för receptbeskrivning över mörk hero-bild i ljust tema tillagt under `UX-1B`.
-   2026-11-29: `PWA-RECONNECT-1` implementerad (`reconnect-handler.js`, `MainLayout.razor`, `App.razor`, `app.css` och klientsidesmarkörer för osparade ändringar/matlagningsläge) samt dokumenterad i `ARCHITECTURE.md` och `BACKLOG.md` (inklusive arbetsprincipen *Prototype First*). Verifierad med JS-enhetstester, bUnit, simulerad headless Edge-verifiering och full Release-testsvit; fysisk Android/iOS PWA-verifiering återstår för ägaren.
-   2026-11-25: `SHOP-IMPORT-3.1` implementerad (`ShoppingListAggregator.FormatTotalForDisplay` och `ShoppingListService.TrySimulateMergedTotal` visar överlappningssummor i befintlig enhet när de kan representeras exakt inom två decimaler med svensk decimalformatering, t.ex. `4,1 l` i stället för `41 dl`).
-   2026-11-25: `SHOP-IMPORT-3` slutförd med reducerad omfattning (selektiv statusvisning för befintliga varor och veckomenystatus i `ShoppingImportPreviewRow.razor`, temastöd/radbrytning i `app.css` samt bUnit-tester; befintlig backendlogik bevarad och dokumenterad, upprepad receptimport tillåten utan bidragsspårning).
-   2026-11-25: `UX-NAV-1.1` implementerad (horisontellt centrerad kompakt varumärkesgrupp i `.app-mobile-header` med balanserad trekolumnsgrid utan överlappning ned till `320 px`).
-   2026-11-25: `UX-NAV-1` implementerad (kompakt mobilheader + vänsterställd navigeringslåda för stående/liggande mobil och små surfplattor, bevarad desktop-sidopanel, tillgänglighet/fokushantering, utredning av Android PWA-navigationsrad, uppdaterad `ARCHITECTURE.md` och `MainLayoutAndNavigationTests.cs`). Fysisk Android PWA-verifiering återstår för ägaren.
-   2026-11-24: `UX-HOME-1` implementerad i kod och tester (enhetliga startsidekort, `148 px` desktop-logotyp, `#FFFFFF`/`#000000` PWA `theme-color`, delade UI-principer i `ARCHITECTURE.md`). Fysisk Android PWA- och webbläsarverifiering återstår för ägaren.
-   2026-11-24: Uppdaterad efter BRAND-1, BRAND-1F och BRAND-1.1. Fas 0 (namnbyte och servermigrering) markerad som slutförd. BRAND-1, BRAND-1F, BRAND-1.1, UX-ING-1 och PWA-ICON markerade som implementerade (baslinje: 1 020 godkända tester), med tydlig åtskillnad mot kvarstående visuell granskning och produktionsdeploy.
-   2026-11-24: Första samlade backloggen. UX-ING-1 tillagd. Namnbytesstatus och kvarvarande serververifiering dokumenterade.
