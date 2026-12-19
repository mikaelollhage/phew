# Påminnelser i Skolschema

Öppna en lektion eller läxa och välj **Påminnelser → Lägg till**. Varje påminnelse och återkommande regel gäller den webbläsarprofil eller installerade webbapp som skapade den. Alla som delar samma profil kan se meddelandena. Tänk på att texten kan visas på låsskärmen. Profilvalet i Skolschema väljer barn och fungerar inte som en personlig inloggning.

## Omfattning och återkommande regler (`SCH-FEATURE-1.1`)

För lektioner med tillförlitligt identifierat ämne visar dialogen sektionen **Gäller för**:

- **Endast denna lektion:** Individuell påminnelse för just det valda tillfället (inklusive anpassat datum/klockslag).
- **Alla lektioner i ämnet på denna veckodag:** Återkommande regel för samma barn, schemakälla, ämne och veckodag oavsett klockslag.
- **Alla lektioner i ämnet (rekommenderat och förvalt):** Återkommande regel för samma barn och schemakälla oavsett veckodag och klockslag.

För läxor och uppgifter samt lektioner utan stabil ämneskod skapas enbart individuella påminnelser. En individuell lektionspåminnelse kan vid redigering konverteras atomärt till en återkommande regel utan dubbelt utskick.

Samlad hantering för den aktuella enheten finns under **Skolschema → Schemapåminnelser** (`/schedule/reminders`), grupperad per familjemedlem. Där kan regler ändras, pausas, återaktiveras och tas bort. En pausad regel skapar inga utskick och återaktivering utgår enbart från framtida matchande lektioner.

## Regelbaserad arkitektur och ämnesmatchning

- **Datamodell:** Regler lagras i `ScheduleReminderRules` (`ScheduleReminderRule`) och är knutna till `PushSubscriptionId`, `OwnerId`, `SourceId`, normaliserad `Code`, `Subject`, valfri `Weekday`, `Timing`, `LocalTime`, `Message` och `Active`. Konkreta utskick lagras fortfarande som `CalendarReminderDeliveries` med `ScheduleRuleId` och unikt index `(ScheduleRuleId, ScheduleEventId)`.
- **Ämnesmatchning:** `ScheduleSubject.ForRule` använder samma strikta parsning som schemakorten och kräver formatet `Ämne (Grupp/KOD)` med upprepad ämneskod på rad 2 (t.ex. `Idrott och hälsa (7A/IDH)\nIDH`). Ingen fuzzy matching används. Matchningen är oberoende av lärarkod, sal, klockslag, visningsrubrik och externt ICS-UID, och korsar aldrig mellan olika barn eller olika schemakällor.
- **Vklass-begränsningar:** Vklass-flöden som saknar standardformatet med upprepad ämneskod på rad 2 ger ingen stabil ämneskod och tillåter då endast individuella påminnelser. Inställda lektioner upptäcks bara om Vklass markerar dem med `STATUS:CANCELLED` eller tar bort dem ur flödet vid nästa lyckade synk; fritextnotiser i beskrivningen tolkas inte automatiskt.

## Tid, synk och inställda/flyttade lektioner

- Inga påminnelser skapas automatiskt. För heldagar utgår snabbvalen från kl. 09.00 i schemats tidszon. En tid i beskrivningen är källinformation och påverkar aldrig utskicket.
- Återkommande regler stöder relativa tider (`Vid lektionens start`, `5 min`, `15 min`, `30 min`, `1 timme innan`) samt kalenderdagsbaserade tider (`Dagen innan` och `Två dagar innan` vid valt lokalt klockslag).
- Minuter och timmar räknas bakåt från startögonblicket. Dagar och gårdagskvällen räknas i svensk/schemats lokala kalendertid (sommartid och vintertid hanteras via `Europe/Stockholm`). Vid omställning till vintertid används första förekomsten av ett dubbelt klockslag. En egen tid i vårens överhoppade timme avvisas.
- **Synkbeteende (`ReconcileRulesAsync`):** Regler följer verkliga importerade lektioner, inte ett fristående veckoschema. Skollov utan lektioner ger inga utskick, extra lektioner och ny termin matchas automatiskt, ändrat externt UID/rubrik/tid räknas om, och en lektion som flyttas till ny veckodag utvärderas på nytt (matchas av *Alla lektioner i ämnet*, men inte av en regel låst till föregående veckodag). Inställda eller borttagna lektioner får sina väntande leveranser satta till `Cancelled`.
- **Misslyckad ICS-synk:** Ett tillfälligt synkfel (nätverksfel eller ogiltigt svar) kör aldrig `ReconcileFullSnapshotAsync` och raderar därför aldrig giltiga regler eller väntande påminnelser.

## Leveranssäkerhet och 45-sekundersfönstret

- Serverns befintliga `CalendarReminderScheduler` kontrollerar kön var 30:e sekund och kräver att utskicket påbörjas inom **45 sekunder** från vald trigger-tid. Återstående tid inom fönstret används också som `TTL` mot pushtjänsten.
- **Bedömning för återkommande schemapåminnelser:** Vid normal drift ger 30-sekunderspollen med 45-sekundersfönster minst 15 sekunders marginal och är tillräckligt robust för både korta relativa tider (`5 min innan`) och kvällspåminnelser (`Dagen innan kl. 18:00`), utan att behöva ändra kalenderns generella leveranspolicy.
- **Konsekvenser av serveravbrott:** Om servern är nere längre än 45 sekunder förbi `ScheduledTriggerUtc` markeras det specifika lektionstillfällets leverans som `Expired` (notisen för just det tillfället uteblir i stället för att komma långt för sent). Själva regeln påverkas inte och fortsätter fungera för efterföljande lektioner.
- **Idempotens och enhetsgräns:** Parallella scheduler-körningar och överlappande individuella/återkommande påminnelser med identisk tid, lektion, enhet och text dedupliceras i `CanSendAsync` så att exakt ett utskick sker. När samma enhetsprenumeration återaktiveras med oförändrade nycklar (`SubscribeOrUpdateAsync`) reconcilieras enhetens aktiva regler automatiskt så att kommande leveranser återställs; om kryptonycklarna (`P256dh`/`Auth`) ändras rensas enhetens gamla regler och leveranser av säkerhetsskäl.

## Backup och återställning

- `ScheduleReminderRules` ingår i PHEW!:s ordinarie SQLite-backup och återställning.
- Vid återställning (`RestoreCoordinator` och `DbInitializer`) körs `ExpireRestoredAsync`, som markerar alla `InProgress`-leveranser och redan förfallna `Pending`-leveranser (`ScheduledTriggerUtc <= now`) som `Expired`. Därmed undviks dubbla eller försenade utskick efter återställning, medan aktiva regler fortsätter gälla för framtida lektioner på matchande enhetsprenumeration.

## Leverans och behörigheter

Använd HTTPS och aktivera notiser under **Inställningar → Notiser**. Serverns befintliga kalenderjobb skickar krypterad Web Push med VAPID. Enhetens service worker visar notisen och öppnar Skolschema på rätt datum och barn vid tryck. Sidan kan vara stängd. Servern måste vara igång och enhetens webbläsare och operativsystem måste tillåta bakgrundsleverans.

- **iPhone och iPad** kräver iOS eller iPadOS 16.4 eller senare. Lägg webbappen på hemskärmen och öppna den därifrån. Tillåt notiser med ett aktivt knapptryck. En vanlig Safari-flik räcker inte. Kontrollera även Fokus och systemets notisinställningar. Se [WebKits dokumentation](https://webkit.org/blog/13878/web-push-for-web-apps-on-ios-and-ipados/).
- **Android och dator** kräver en webbläsare med [Push API](https://developer.mozilla.org/en-US/docs/Web/API/Push_API), en aktiv service worker och godkända notiser. Testa även installerad Android-PWA. Webbläsarens och operativsystemets bakgrundsinställningar kan påverka leveransen.

## Kända begränsningar

- Regler är knutna till en enskild enhetsprenumeration; det finns ingen användarautentisering eller automatisk synk mellan familjemedlemmars enheter.
- Vklass-lektioner utan upprepad ämneskod på rad 2 kan inte bindas till en återkommande regel.
- Driftstopp > 45 sekunder förbi en påminnelsetid gör att det enskilda utskicket löper ut (`Expired`).

## Kontroll på riktiga enheter (QA-checklista)

Kör stegen för en installerad iPhone-PWA, en installerad Android-PWA och en datorwebbläsare. Kontrollera också att en vanlig Safari-flik på iPhone visar installationsrådet.

1. Prova först nekad behörighet. Tillåt sedan notiser och skicka en testnotis från inställningarna.
2. Öppna en av barnets lektioner (t.ex. Idrott och hälsa), kontrollera att *Alla lektioner i ämnet* är förvalt, välj *Dagen innan kl. 18:00* och ange meddelandet `Packa gympakläder`. Verifiera förhandsgranskningen av *Nästa påminnelse* och spara.
3. Kontrollera att en diskret klockikon visas i tredagarsvyn, desktopveckovyn, dagvyn och listvyn på samtliga matchande lektioner, samt på läxor med individuell läxpåminnelse.
4. Stäng appen/fliken och lås skärmen. Kontrollera att exakt en notis levereras kl. 18:00 dagen innan med rätt text, och att ingen annan familjeenhet får notisen. Tryck på notisen och kontrollera barn och datum.
5. Öppna **Skolschema → Schemapåminnelser** (`/schedule/reminders`): pausa, återaktivera, ändra tid/meddelande och testa borttagning med bekräftelsedialog. Kontrollera att klockikonen uppdateras direkt.
6. Flytta en lektion, byt UID eller markera den inställd i en testkalender och synka: kontrollera att relativa tider räknas om, inställda/borttagna lektioner inte skickas, och att skollov utan lektioner inte ger några utskick.
7. Kontrollera en vanlig kalenderpåminnelse och en individuell läxpåminnelse på samma enhet. Prova även att vara frånkopplad förbi leveransfönstret och anslut sedan igen.
