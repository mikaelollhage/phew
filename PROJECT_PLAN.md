# PHEW! — Strategisk Produktplan

> **Family life, sorted.**
>
> Detta dokument beskriver PHEW!:s långsiktiga produktinriktning, strategiska grundpelare och utforskande framtidsområden.
>
> **Relation till [`BACKLOG.md`](BACKLOG.md):** `PROJECT_PLAN.md` innehåller **inga** aktiva implementationsuppgifter, buggar eller konkurrerande prioritetslistor. Allt pågående arbete, teknisk skuld, ägarverifiering och exekveringsordning styrs uteslutande i [`BACKLOG.md`](BACKLOG.md).

---

## 1. Strategiska Grundpelare

1. **Självhostad integritet & noll externa beroenden:** Applikationen körs lokalt på hushållets egen Linux-server (Docker + SQLite) utan molntjänster, abonnemang eller betalda AI-API:er. All tolkning (receptimport, svenska ingredienser, kvitto-OCR) sker lokalt och deterministiskt.
2. **Local First, Server Authoritative:** Användargränssnittet körs som en enhetlig Blazor WebAssembly-klient (`Phew.Client`) med lokal IndexedDB-lagring (`phew_offline_v1`) och bakgrundssynkronisering mot serverauktoritativ SQLite. Offline-stöd utökas endast när tydlig konflikt- och återhämtningssemantik är definierad.
3. **Mobile First, Desktop Refined:**
   - **Fas 1 — Mobile First Design:** Utforma och godkänn kärnsidor för mobil användning med bevarad desktopkompatibilitet och tillgänglighet. (`TODO-UX-1` tas sist bland aktiva mobila UI-projekt.)
   - **Fas 2 — Desktop Refinement:** Optimera vyer (inklusive kalenderlayout) för större skärmar efter mobilgodkännande.
   - **Fas 3 — Final Design Consistency Audit:** Helhetsgranskning av konsekvens, tillgänglighet och återanvändbara mönster.
4. **Prototype First:** Större visuella eller interaktiva förändringar föregås av klickbar prototyp och explicit ägargodkännande innan produktionsimplementation (se [`DESIGN.md`](DESIGN.md)).

---

## 2. Utforskande Framtidsområden (`FUTURE IDEA / EXPLORATORY`)

> [!NOTE]
> Punkterna nedan är långsiktiga produktidéer för riktning och arkitektonisk medvetenhet. **Inga** av dessa är godkända utvecklingsprojekt, har implementations-ID eller påverkar prioriteringarna i [`BACKLOG.md`](BACKLOG.md).

### 1. Hemekonomi
- Kvittoigenkänning med lokal Tesseract OCR (en experimentell POC finns på `/household-finances-poc` / `/hemekonomi-poc` utan permanent datalagring).
- Manuell registrering av utgifter, månatlig utgiftsöversikt, kategoribaserad statistik, historiska jämförelser och uppföljning av återkommande utgifter.

### 2. Hemunderhåll
- Återkommande hemunderhåll, service av vitvaror och utrustning, filterbyten, periodiska kontroller och påminnelser (eventuellt kopplat till Att göra-listor).

### 3. Familjerutiner och Hushållssysslor
- Städscheman, återkommande hushållssysslor, ansvarsfördelning mellan familjemedlemmar, morgon-/kvällsrutiner och delade packlistor.

### 4. Heminventering
- Inventarium över hushållets vitvaror och utrustning med inköpsdatum, garantiinformation, modell-/serienummer och bifogade kvitton/dokument.

### 5. Familjens Informationscentral
- Viktig kontaktinformation, tjänsteleverantörer, hantverkare, manualer, garantidokument och praktisk hushållsinformation.

### 6. Skafferi och Frys
- Inventarium för skafferi och frys, spårning av bäst före-datum, minskning av matsvinn samt integration med recept, veckomenyer och inköpslistor.

---

## 3. Tvärfunktionell Produktvision

Långsiktig princip: PHEW! ska knyta ihop information mellan befintliga moduler i stället för att skapa isolerade stuprör:
- Recept och veckomenyer matar inköpslistan.
- Veckomenyer kan ta hänsyn till familjekalenderns aktiviteter.
- Kvittodata kan stödja både utgiftsuppföljning och heminventering.
- Hemunderhåll kan generera Att göra-uppgifter.

---

## 4. Avsiktligt Bortvalda Spår

Historiska beslut om funktioner och migreringsvägar som medvetet valts bort (t.ex. `Receptbanken`-bakåtkompatibilitet i ZIP-manifest och direkt migrering av gammal produktionsvolym) dokumenteras i [`HISTORY.md`](HISTORY.md).
