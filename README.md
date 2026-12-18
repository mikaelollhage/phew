# PHEW!

**PHEW! — Family life, sorted.** är en modern, självhostad webbapplikation och PWA för hushållets recept, veckomeny, inköpslista, att göra-listor och familjekalender.

Applikationen är byggd i **C# och .NET 10 LTS** med en enhetlig **Blazor WebAssembly-klient (`Phew.Client`)**, **ASP.NET Core Minimal API (`Phew.Web`)**, **Microsoft Fluent UI Blazor** och en **SQLite-databas** hanterad via **Entity Framework Core** och `IDbContextFactory<AppDbContext>`. Offlinedata och väntande mutationer lagras lokalt i webbläsarens **IndexedDB** enligt principen *Local First, Server Authoritative*.

Den är utformad för att köras på en personlig Ubuntu Linux-hemserver via Docker, är helt fri från externa abonnemang och kräver **inga betalda moln-API:er eller externa AI-tjänster**. All receptimport, svensk ingredienstolkning, portionsberäkning och experimentell kvitto-OCR sker lokalt och deterministiskt.

> [!IMPORTANT]
> **Nätverkskrav och säkerhet:**
> Applikationen har medvetet ingen inbyggd användarautentisering och är avsedd att köras uteslutande på ett betrott lokalt hemnätverk (LAN/VLAN) eller skyddas bakom en autentiserande omvänd proxy (t.ex. Cloudflare Zero Trust, Tailscale eller Authelia). Exponera den inte direkt mot det publika internet.

---

## Funktioner i korthet

- **Recept & familjebetyg (`/recipes`, `/favorites`, `/categories`, `/import`)**: Skapa, redigera, duplicera, betygsätta per familjemedlem (1–5 stjärnor med Bayesiansk dämpning) och importera recept deterministiskt från webben med SSRF-skydd (`ConnectCallback`-validering mot DNS Rebinding och interna nät).
- **Matlagningsläge (`/recipes/{id}/cook`)**: Fullskärmsvy med ett steg i taget, portionsskalning och **Screen Wake Lock**.
- **Veckomeny (`/weekly-menu`)**: Veckoplanering med kategoribaserad menygenerator, skafferiminne och överföring till inköpslistan med bidragsspårning.
- **Inköpslista & röst-API (`/shopping-list`, `POST /api/voice/shopping-list/add`)**: Offline-kapabel inköpslista (IndexedDB + idempotent batchsynk), enhetsnormalisering, sammanslagning av kompatibla mått och realtidsuppdatering via SSE.
- **Att göra-listor (`/todo`)**: Flera aktiva och arkiverade listor med offline-tillägg/avbockning, engångs-`"Ångra"` och realtidssynk.
- **Familjekalender & Web Push (`/calendar`)**: Återkommande serier, enskilda undantag, relationella familjemedlemsdeltagare, medlemsfilter, svepnavigering, offline-snabbtillägg av enstaka händelser samt Web Push-påminnelser (RFC 8291/8292).
- **Startsida (`/`), inställningar & backup (`/settings`, `/backup`)**: Dagens middag, adaptiva webbläsarlokala snabbval, ljust/mörkt/systemtema, familjemedlemmar med personliga färger samt automatisk nattlig säkerhetskopiering (`03:00 Europe/Stockholm`) till lokal och extern lagring med GFS-retention (7 dagliga, 4 veckovisa, 6 månatliga), SHA-256-/SQLite-verifiering och stegvis serverstyrd återställning med obligatorisk säkerhetskopia och automatisk rollback.

---

## Teknologistack och lösningsstruktur

| Område | Teknologi |
| :--- | :--- |
| **Plattform** | .NET 10 LTS (`net10.0`) |
| **Klient** | Blazor WebAssembly SPA (`Phew.Client`), Microsoft Fluent UI Blazor (`4.13.2`), Service Worker + IndexedDB |
| **Server & Realtid** | ASP.NET Core Minimal API (`Phew.Web`), Server-Sent Events (`/api/v1/events/stream`) |
| **Databas** | SQLite 3 (WAL-läge) + Entity Framework Core (`10.0.0`) via `IDbContextFactory<AppDbContext>` |
| **Parsning & Media** | `AngleSharp` (`1.4.0`), `SixLabors.ImageSharp` (`3.1.12`), `tesseract-ocr` (`swe`/`eng` i Docker) |
| **Testning** | xUnit, FluentAssertions, bUnit, `WebApplicationFactory`, Node.js |
| **Driftsättning** | Docker multi-stage (`sdk:10.0` → `aspnet:10.0`), Docker Compose |

```text
phew/
├── src/
│   ├── Phew.Core/           # Domänmodeller, gränssnitt, rena algoritmer & 5 singleton-notifiers
│   ├── Phew.Infrastructure/ # EF Core/SQLite, bildlagring, SSRF-skyddad importör, Web Push, OCR, ZIP-backup
│   ├── Phew.Client/         # Enhetlig Blazor WebAssembly SPA (sidor, komponenter, HTTP-klienter)
│   └── Phew.Web/            # ASP.NET Core-värd, Minimal API (/api/v1/*), SSE, wwwroot (SW & offline JS)
└── tests/
    └── Phew.Tests/          # xUnit enhets-/integrations-/komponenttester + Node.js-tester (tests/Phew.Tests/js/)
```

---

## Bygga, köra och testa lokalt

### Förutsättningar
- [.NET 10.0 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- Node.js (för JavaScript-enhetstester)
- För driftsättning till Ubuntu-server: PowerShell 5.1/7+, OpenSSH (`ssh`, `scp`), `tar.exe` (ingen Docker Desktop krävs på Windows; Docker-bygget sker på Ubuntu-servern).

### Kör lokalt
```bash
dotnet build Phew.sln
dotnet run --project src/Phew.Web
```
Öppna webbläsaren på den URL som terminalen visar (t.ex. `http://localhost:5000`).

### Köra tester
```bash
# .NET enhets-, integrations- och komponenttester
dotnet test Phew.sln

# JavaScript-tester (Node.js)
node tests/Phew.Tests/js/local-date.test.js
node tests/Phew.Tests/js/modal-scroll.test.js
node tests/Phew.Tests/js/offline-shopping-prod.test.js
node tests/Phew.Tests/js/quick-nav.test.js
node tests/Phew.Tests/js/shopping-wasm-bridge.test.js
node tests/Phew.Tests/js/swipe-gesture.test.js
node tests/Phew.Tests/js/todo-lifecycle.test.js
node tests/Phew.Tests/js/todo-wasm-bridge.test.js
```

---

## Driftsättning och Rollback

Driftsättning sker från Windows till Ubuntu-servern (`/opt/phew`, volym `phew-data` → `/app/data`) via PowerShell-skripten i `scripts/`:

1. Konfigurera `.deploy.env` utifrån `.deploy.env.example`.
2. **Första installation:** `.\scripts\deploy.ps1 -FirstInstall`
3. **Vanlig uppdatering:** `.\scripts\deploy.ps1` (testar på Windows, packar källkod, bygger `phew:<version>` på Ubuntu medan nuvarande container kör, tar verifierad rå volymbackup + app-ZIP, startar ny container och verifierar `GET /health`). Förhandsgranska med `.\scripts\deploy.ps1 -DryRun`.
4. **Rollback:** `.\scripts\rollback.ps1` (endast Docker-image) eller `.\scripts\rollback.ps1 -RestoreData` (återställer även `phew-data` och markerar `.rotate-sync-epoch`).

**Om `.restore-pending` blockerar starten**, följ [Manuell återgång efter avbruten återställning](ARCHITECTURE.md#manuell-återgång-efter-avbruten-återställning). Behåll markören tills databas, bilder och nycklar har verifierats och återlagts tillsammans.

---

## Dokumentation och Sanningshierarki

Vid motstridig information mellan dokument och kod gäller följande strikta **sanningshierarki** (högst prioritet först):

1. **Källkod och tester** (`src/`, `tests/`) — fastställer faktiskt implementerat beteende.
2. **[`ARCHITECTURE.md`](ARCHITECTURE.md)** — aktuell verifierad teknisk arkitektur, API:er, datamodell och invarianter.
3. **[`DESIGN.md`](DESIGN.md)** — etablerade designprinciper, interaktionsmönster och tillgänglighetskrav.
4. **[`BACKLOG.md`](BACKLOG.md)** — aktivt pågående arbete, buggar, teknisk skuld och kvarstående ägarverifiering.
5. **[`PROJECT_PLAN.md`](PROJECT_PLAN.md)** — långsiktig produktinriktning och utforskande framtidsområden.
6. **[`HISTORY.md`](HISTORY.md)** — daterad utvecklingshistorik, tidigare migreringar, avvisade alternativ och historiska testsiffror.

> [!NOTE]
> **Riktlinje för AI-agenter:** Behandla aldrig historiska testsiffror eller förslag i `HISTORY.md`/`PROJECT_PLAN.md` som aktuellt tillstånd, anta aldrig att lokalt implementerade funktioner är fysiskt verifierade i produktion utan att kontrollera `BACKLOG.md`, och ta aldrig bort dataintegritetsskydd (`WriteLock`, `OfflineMutationReceipts`, SSRF-/ZIP-validering) utan att förstå deras syfte.
