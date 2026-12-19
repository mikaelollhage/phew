# Påminnelser i Skolschema

Öppna en lektion eller läxa och välj **Påminnelser → Lägg till**. Varje påminnelse gäller den webbläsarprofil eller installerade webbapp som skapade den. Alla som delar samma profil kan se meddelandena. Tänk på att texten kan visas på låsskärmen. Profilvalet i Skolschema väljer barn och fungerar inte som en personlig inloggning.

## Tid och synk

- Inga påminnelser skapas automatiskt. För heldagar utgår snabbvalen från kl. 09.00 i schemats tidszon. En tid i beskrivningen är källinformation. Den påverkar aldrig utskicket.
- Minuter och timmar räknas bakåt från startögonblicket. Dagar och gårdagskvällen räknas i lokal kalendertid. Vid omställning till vintertid används första förekomsten av ett dubbelt klockslag. En egen tid i vårens överhoppade timme avvisas.
- Samma kalenderkälla och externa händelse-ID behåller kopplingen vid ny import. En flytt räknar om relativa tider. En anpassad tid ligger kvar om den fortfarande infaller senast på schemadagen. En saknad, ersatt eller inställd post avbryter väntande utskick. En ny UID är en ny post även om rubriken är densamma.
- Servern kontrollerar kön var 30:e sekund. Utskicket måste påbörjas inom 45 sekunder från vald tid. Återstående tid begränsar också hur länge pushtjänsten får köa meddelandet. Ett längre driftstopp eller en frånkopplad enhet kan därför leda till en missad notis. Skickad betyder att pushtjänsten accepterat anropet. Operativsystemet kan fördröja eller dölja visningen.
- När leveransen väl pågår kan den inte återkallas. Öppna dialogen på nytt för aktuell leveransstatus. Om prenumerationen försvinner behöver enheten aktiveras igen. Påminnelser överförs inte till en ny prenumeration.

## Leverans och behörigheter

Använd HTTPS och aktivera notiser under **Inställningar → Notiser**. Serverns befintliga kalenderjobb skickar krypterad Web Push med VAPID. Enhetens service worker visar notisen och öppnar Skolschema på rätt datum och barn vid tryck. Sidan kan vara stängd. Servern måste vara igång och enhetens webbläsare och operativsystem måste tillåta bakgrundsleverans.

- **iPhone och iPad** kräver iOS eller iPadOS 16.4 eller senare. Lägg webbappen på hemskärmen och öppna den därifrån. Tillåt notiser med ett aktivt knapptryck. En vanlig Safari-flik räcker inte. Kontrollera även Fokus och systemets notisinställningar. Se [WebKits dokumentation](https://webkit.org/blog/13878/web-push-for-web-apps-on-ios-and-ipados/).
- **Android och dator** kräver en webbläsare med [Push API](https://developer.mozilla.org/en-US/docs/Web/API/Push_API), en aktiv service worker och godkända notiser. Testa även installerad Android-PWA. Webbläsarens och operativsystemets bakgrundsinställningar kan påverka leveransen.

## Kontroll på riktiga enheter

Kör stegen för en installerad iPhone-PWA, en installerad Android-PWA och en datorwebbläsare. Kontrollera också att en vanlig Safari-flik på iPhone visar installationsrådet.

1. Prova först nekad behörighet. Tillåt sedan notiser och skicka en testnotis från inställningarna.
2. Skapa två påminnelser på samma lektion med olika texter. Ändra den ena och ta bort den andra. Stäng sidan och lås skärmen. Kontrollera att exakt en notis kommer vid den nya tiden och att en annan familjeenhet inte får den.
3. Tryck på notisen och kontrollera barn och datum. Upprepa med en heldagsläxa med tid i beskrivningen och en egen påminnelsetid.
4. Flytta en lektion med bibehållen UID i en testkalender. Synka och kontrollera den nya relativa tiden och den fasta anpassade tiden. Ta bort lektionen och kontrollera att inget utskick sker.
5. Kontrollera en vanlig kalenderpåminnelse på samma enhet. Prova även att vara frånkopplad förbi leveransfönstret och anslut sedan igen.
