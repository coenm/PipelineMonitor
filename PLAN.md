# PipelineMonitor - bouwplan

## Doel en status

Een moderne WPF-desktopapplicatie die uitsluitend zelf geselecteerde Azure
DevOps-pipelines of afzonderlijke runs monitort. De gebruiker ziet voortgang,
stages, looptijden en approvalverzoeken en krijgt meldingen bij relevante
statuswijzigingen.

Dit plan verwerkt de feedback van de gebruiker. Bevestigde keuzes staan hieronder;
resterende aannames zijn expliciet benoemd. Na de UI-iteraties heeft de gebruiker
opdracht gegeven de backend te implementeren. Azure DevOps REST-monitoring,
DPAPI-opslag, persistente selectie en de desktopkoppeling zijn nu gebouwd.
Windows-notificaties en de systeemtray zijn echt gekoppeld; globale hotkeys volgen later.
BuildMonitor en RepoM zijn op de opgegeven paden gelezen voor een eerste analyse
van architectuur, codingstijl, tests, hotkeys, DevOps-toegang en credentialopslag.

## Backend gebruiken

Vereist Windows en de .NET 10 SDK of een compatibele nieuwere SDK met de
.NET 10 Desktop Runtime. Vanuit de repository:

```powershell
dotnet run --project .\src\PipelineMonitor.Desktop\PipelineMonitor.Desktop.csproj
```

De normale start gebruikt echte monitoring en begint zonder samplepipelines.

1. Open **Preferences**. Vul onder **Azure DevOps connection** de organisatienaam
   (geen URL), het project en lokaal een PAT in. Gebruik minimaal **Build (Read)**
   en geef de gebruiker leesrechten op de gewenste projecten en pipelines.
   Deel de PAT niet in chat, broncode of testbestanden.
2. Kies **Validate and save PAT**. Eerst wordt een beperkte leesaanvraag naar dat
   project uitgevoerd; pas na succes wordt de PAT versleuteld opgeslagen.
   Een nieuwe PAT voor dezelfde organisatie vervangt de oude. **Delete PAT**
   verwijdert de credential, niet de gevolgde pipelines.
3. Gebruik **Add pipeline**. Plak een pipeline/runlink of zoek op minimaal twee
   tekens binnen een organisatie en project. Zoeken is server-side gefilterd,
   heeft 450 ms debounce en paginering via **Load more**; er wordt geen volledige
   catalogus bij startup geladen. Slepen uit de browser ondersteunt tekst en
   `UniformResourceLocator`/`UniformResourceLocatorW`.
4. Kies pipeline-monitoring of **Follow one specific run only**. Voor een
   pipelinelink moet bij eenmalig volgen expliciet een recente run worden gekozen.
   Een runlink selecteert die run vooraf. Een optioneel branchfilter is exact,
   bijvoorbeeld `main` of `refs/heads/main`; leeg volgt alle branches, ook PR-refs.
5. Kies **Save / Done** in Preferences om de weergavevoorkeuren, notificatiekeuze
   en pollingintervallen te bewaren. Intervallen zijn 5-3600 seconden; defaults
   zijn 15 seconden actief en 60 seconden inactief. Titelbalktoggles werken meteen;
   always-on-top wordt vanuit de titelbalk direct opgeslagen en bij opstarten hersteld.
   De thematoggle wordt bewaard via Save / Done.
6. Open **Manage** naast Add pipeline om alle gevolgde pipelines en losse runs
   te beheren, onafhankelijk van de zoek-/statusfilter in het hoofdvenster.
   Voeg selecties toe, wijzig het branchfilter, of zet **Monitoring enabled** uit
   om een selectie te pauzeren. **Save changes** bewaart de wijzigingen direct.
   Een gewijzigd branchfilter verwijdert de oude runweergave en start een nieuwe
   stille baseline. Hervatten haalt gemiste wijzigingen op en kan dus meldingen geven.
   Gepauzeerde selecties blijven zichtbaar met `(paused)` en bevroren timers.
   Als een andere, actieve selectie dezelfde run volgt, blijft die run wel bijgewerkt.
   In demomodus kun je samples toevoegen/verwijderen; monitoringinstellingen zijn
   alleen in live modus te wijzigen.

### Geimplementeerd gedrag

- Aparte Core- en AzureDevOps-projecten; een kleine `IPipelineProvider`-interface,
  async I/O, cancellation en Simple Injector voor de compositie.
- Alleen toegevoegde YAML-pipelines/runs. Runlinks worden via hun echte definitie
  opgelost; Classic-definities worden afgewezen. `dev.azure.com` en de oude
  `organisatie.visualstudio.com`-links worden naar HTTPS `dev.azure.com` genormaliseerd.
  Willekeurige hosts, userinfo, afwijkende poorten en redirects worden geweigerd.
- De PAT wordt per organisatie met DPAPI **CurrentUser** opgeslagen in een `.pat`-
  bestand onder `%LOCALAPPDATA%\PipelineMonitor`. De map krijgt gebruikersgebonden
  toegangsrechten. Alleen ciphertext wordt geschreven, ook in tijdelijke bestanden.
  Er is geen plaintext-fallback; beschadigde credentials worden niet automatisch vervangen.
- `monitor.json` in dezelfde map bevat voorkeuren, selecties, checkpoints en beperkte
  run-/notificatiestatus, nooit de PAT. Bestanden worden via een tijdelijke file
  atomair vervangen. Onleesbare configuratie wordt expliciet gemeld, niet overschreven.
  Herstel die file en herstart de app; verwijder hem alleen bewust voor een lege selectie.
- Polls overlappen niet en voeren HTTP-aanvragen sequentieel uit. Actieve runs,
  recent gequeue-de runs en recent afgeronde runs worden gericht opgehaald met
  paginering en vijf minuten checkpoint-overlap. Oudere actieve runs blijven gevolgd.
  Bij eerste synchronisatie vormen recente runs en alle actieve runs een stille baseline.
- Het overzicht groepeert runs in inklapbare pipelinegroepen. Bij een gevolgde pipeline
  blijft alleen de nieuwste bekende run per branch zichtbaar (queue-tijd, daarna run-ID),
  plus alle nog actieve runs, inclusief queued en approvals. Oudere afgeronde runs
  hebben geen historie-uitklapper. Zoek- en statusfilters werken op deze selectie,
  zodat oude fouten niet opnieuw zichtbaar worden door een filter.
  Expliciet gevolgde runs hebben een pin en blijven staan tot hun selectie wordt verwijderd.
  In-/uitklappen blijft behouden tijdens verversen en filteren, niet na herstart.
  Groepen worden gescheiden op organisatie/project/pipeline-ID, niet alleen op naam.
  De eerste synchronisatie kent alleen de door de API opgehaalde recente/actieve runs;
  dit is geen volledige historische inventarisatie van alle branches.
- Parallelle actieve runs blijven afzonderlijk zichtbaar, inclusief runnummer. Een run die
  via zowel een pipeline als een runselectie wordt gevolgd, deelt detailaanvragen
  binnen de poll en verschijnt maar eenmaal. Per selectie worden alle actieve
  runs, de nieuwste bekende run per branch en maximaal twintig overige recente afgeronde
  runs bewaard. Verbergen verandert de monitoring of notificatieafhandeling niet.
- Timelines tonen stages, jobs, pogingen en maximaal twintig issues per stage.
  De laatste poging per stage wordt getoond. Warnings, skipped, cancelled en
  onbekende statussen worden niet als succes behandeld.
- Approvals worden getoond en gemeld wanneer een actieve `Checkpoint.Approval`-
  timelinerecord aan een stage kan worden gekoppeld; de beschikbare starttijd
  wordt voor de wachttimer gebruikt. Ontbrekende tijden worden als onbekend getoond.
  Er wordt niet gegokt op basis van een langlopende of queued stage.
- Geslaagde en mislukte runs, stagefouten en nieuwe approvals leveren meldingen op. Eerste
  synchronisatie verstuurt geen historische meldingen. Deduplicatie (maximaal 4096
  eventkeys) wordt voor aflevering opgeslagen en overleeft een herstart.
  Gelijktijdige in-app meldingen worden in een wachtrij gezet; sluit de popup om
  de volgende te zien. Deze popups staan in het monitorvenster, niet erbuiten;
  kies Windows-notificaties voor zichtbaarheid terwijl het venster verborgen is.
  Bestandsopslag en Windows-aflevering zijn niet atomair: bij een crash precies
  daartussen kan een melding uitblijven; er wordt geen exactly-once-garantie geclaimd.
- Netwerk-/toegangsproblemen houden de laatste goede data vast, met `(stale)`,
  laatste succesvolle update en een zichtbare fout. Exponentiele backoff en
  `Retry-After` worden gerespecteerd, ook als Refresh wordt aangeklikt.
- **Open** of een dubbelklik op de runregel opent de bijbehorende run-URL in de
  standaardbrowser. Een dubbelklik op een stagebolletje opent de logsweergave van
  die stage in dezelfde run; een enkele klik toont de details na de ingestelde Windows-
  dubbelkliktijd, zodat het bolletje niet tussen de twee klikken verplaatst. De prullenbak opent
  geen browser. De prullenbak op de groepskop stopt **Follow pipeline**; expliciet
  vastgezette runs blijven gevolgd. De prullenbak op een vastgezette run verwijdert
  uitsluitend die runselectie (**Unpin run**). De run kan zichtbaar blijven wanneer
  hij ook via een gevolgde pipeline in aanmerking komt. De footer gebruikt dezelfde scopes.
  Pipeline-links kiezen standaard pipeline volgen; run-links kiezen alleen die run,
  met de mogelijkheid om in het toevoegvenster alsnog de hele pipeline te volgen.
  **Remove selection** in Manage verwijdert alleen de gekozen selectie; een run kan
  dan zichtbaar blijven via een andere selectie. Er wordt niets verwijderd in Azure
  DevOps en de PAT blijft behouden. Verwijderen/wijzigen wordt eerst opgeslagen,
  daarna zonder een extra API-poll in de UI verwerkt. Opslagfouten laten de bestaande
  selectie intact en worden getoond. Sluiten naar tray laat monitoring doorlopen.
- Een tweede live instantie wordt geweigerd om dubbele polling/meldingen en
  concurrerende configuratieschrijfacties te voorkomen; gebruik het trayicoon.

### Grenzen van deze backendstap

- Azure DevOps **Services**, geen on-premises Server-URL's.
- Alleen publiek beschikbare Build/Timeline REST-aanvragen met API-versie 7.1.
  Geen interne browser-API's, automatisch goedkeuren of volledige logdownload.
- Approvalcorrelatie is getest met synthetische timelines, nog niet met de eigen
  pipelines van de gebruiker. Andere environment checks en approveridentiteiten
  worden nog niet opgehaald. Een actieve `ManualValidation`-taak wordt als context
  getoond, niet ten onrechte als environment approval behandeld.
- Polling is de enige monitoringmodus. SignalR/Service Hook-relay, MCP,
  globale hotkey, vensterpositieherstel, .NET-toolpakket en installer blijven vervolgwerk.
- Alle geautomatiseerde DevOps-tests gebruiken lokale HTTP-testdoubles.
  Live endpoint-/rechtenvalidatie gebeurt pas met de lokaal ingevoerde PAT.

## Mockprototype starten

```powershell
dotnet run --project .\src\PipelineMonitor.Desktop\PipelineMonitor.Desktop.csproj -- --demo
```

De afzonderlijke demomodus houdt de bestaande UI-preview beschikbaar: geen
DevOps-verzoeken en geen wijzigingen aan opgeslagen monitoringinstellingen.

- Zes samplepipelines met actieve, afgeronde, mislukte, geannuleerde, queued en
  approvalstatus. Het compacte hoofdvenster start op 780 x 540 met alle zes
  samples zichtbaar, zonder grote overzichtskaarten. Status, looptijd en
  stagebolletjes staan in een tweeregelige pipelineregel.
- Stagenamen staan in tooltips. Klik op een bolletje om het sluitbare detailpaneel
  met jobs, context en foutinformatie te openen; standaard blijft dit verborgen.
- Het venster kan worden verkleind tot 360 x 240. Alleen onder 600 pixels breed
  schakelt het naar compacte weergave: stagebolletjes verdwijnen en het gekleurde
  runstatuslabel en de timer blijven staan. Zo blijven running, succeeded, failed,
  approval, queued, cancelled en skipped van elkaar te onderscheiden.
  De hoogte heeft geen invloed op deze weergave. Zoeken en het statusfilter staan
  naast de afkorting PM in de titelbalk, zonder DevOps-label. Add pipeline en Manage
  staan als tekstacties in de statusbalk, net als Refresh en Open. Titelbalkknoppen
  en hoverzone blijven bereikbaar. Het detailpaneel wordt bij een smal venster
  tijdelijk verborgen; bij verbreden keren de bolletjes en eerder geopende details
  terug, zonder verlies van selectie.
- Stagebolletjes bevatten geen play-, vink- of andere symbolen: blauw voor actief,
  groen voor geslaagd, rood voor fouten, amber voor approvals/waarschuwingen en
  neutrale ringen voor overige toestanden. Geslaagde stages zijn volledig groen gevuld.
  Geannuleerde stages zijn volledig grijs gevuld.
  Actieve stages en approvals hebben een bewegende golf in plaats van knipperen.
  De rand vult vanaf boven met de klok mee op basis van afgeronde jobs binnen de stage.
  De golf beweegt in 2,4 seconden rond; pauzeren, verbergen of verwijderen stopt de animatie.
  Tooltips, toegankelijkheidsinformatie en stagedetails blijven de status in tekst tonen.
  Het golfniveau vult van onder naar boven op basis van afgeronde
  jobs binnen de stage (bijvoorbeeld 1/6). Ook failed, skipped en cancelled jobs tellen
  als afgerond zodra hun timeline-status completed is; de kleur blijft de uitkomst tonen.
  Alleen de laatste jobpoging telt. Dit is geen tijdsinschatting: jobs kunnen ongelijk
  lang duren en DevOps kan later meer jobs aan de timeline toevoegen. Zonder jobgegevens
  wordt geen gedeeltelijke voortgang geschat. Tooltips tonen de aantallen.
  De golf blijft tijdens activiteit tussen 15% en 85% hoog zodat de beweging ook
  bij nul of alle afgeronde jobs zichtbaar blijft; alleen de rand toont het exacte percentage.
- Zoeken en statusfilter, lokale looptijd en approvalwachttijd.
- Preferences: dark/light, always-on-top, opacity van 20% tot 100%, notificatiekeuze
  en instelbare zichtbaarheid in de Windows-taakbalk (standaard aan).
  Het preferencesvenster zelf blijft ondoorzichtig om opacity te kunnen herstellen.
- Pin- en thematoggles staan direct naast Preferences in de titelbalk.
  De opacity-slider staat alleen in Preferences.
  De opacity gebruikt echte venstertransparantie via WPF per-pixel opacity.
- Alleen hover over de statusbalk onderaan activeert tijdelijk 100% opacity in 500 ms.
  In passieve always-on-topstand verdwijnen titelbalk, zoek-/filterbalk, tellers,
  scope-labels, verwijderknoppen en statusbalktekst. De geselecteerde run behoudt
  zijn groene achtergrond en rand; overige run- en vensterachtergronden zijn
  transparant. Pipeline-/runinformatie en stagebolletjes
  blijven zichtbaar op het ingestelde opacitypercentage.
  De layout blijft op zijn plaats. Een klein label **Hover to interact** onderaan
  markeert de statusbalkzone waarmee de volledige UI terugkomt. Het label verdwijnt
  zodra de bediening actief is. Zonder always-on-top blijft de gewone UI behouden.
  Daarna blijft het venster ondoorzichtig zolang de muis binnen het venster blijft.
  Gewoon binnenkomen via de titelbalk of runlijst verandert de opacity niet.
  In de passieve stand gaan klikken en slepen door het venster heen naar de
  onderliggende applicatie (native WS_EX_TRANSPARENT op het layered window).
  De statusbalk wordt iedere 50 ms via schermcoordinaten gecontroleerd omdat het
  passieve venster geen muisevents ontvangt. Hover geeft geen focus; na activatie
  via de statusbalk zijn klikken en dubbelklikken weer beschikbaar.
  Tijdens een ingedrukte muisknop activeert de statusbalk niet, zodat slepen/selecteren
  in de onderliggende applicatie niet wordt onderbroken.
  Focus maakt het venster altijd ondoorzichtig. Als focus en de geactiveerde hover weg zijn,
  animeert het terug naar de ingestelde waarde. De ingestelde waarde blijft
  behouden in Preferences, ook tijdens tijdelijke volle opacity.
  Een onderbroken overgang gaat vloeiend verder vanaf de huidige opacity.
- Windows-notificaties zijn de standaard en worden echt aan Windows aangeboden,
  ook wanneer het monitorvenster geminimaliseerd of verborgen is. Via Preferences
  kan ook de in-app popup worden gekozen. Send test notification test het gekozen
  kanaal met fictieve data. Windows-notificaties zijn standaard zonder geluid.
  Ze tonen een eigen app-icoon, titel, bericht en Open monitor-knop.
  De basisvormgeving van deze native meldingen wordt door Windows bepaald.
- Klikken op een Windows-notificatie of Open monitor toont/activeert de monitor. De toolkit regelt
  de registratie voor deze unpackaged desktopapp onder de huidige gebruiker.
  Uitgeschakelde notificaties en afleverfouten worden expliciet gemeld.
  Windows-instellingen en Niet storen bepalen of ook een banner verschijnt.
  De app moet draaien om nieuwe meldingen te maken.
- Een eigen pipeline-icoon wordt gebruikt in titelbalk, taakbalk, systeemtray en
  Windows-notificaties. Het icoon bevat 16/24/32/48/64/256-pixelvarianten.
  De bron is [tools/Generate-Icon.ps1](tools/Generate-Icon.ps1).
- Het kruisje verbergt naar de systeemtray; monitoring blijft actief.
  Klik op het trayicoon om de monitor te herstellen. Rechtsklikken biedt Show,
  Hide, Preferences en Exit Pipeline Monitor. Exit sluit de app echt af.
  De systeemtray blijft beschikbaar wanneer de taakbalkvermelding uit staat.
- Add pipeline opent een mockcatalogus. Zoek op `Inventory worker` voor een nieuw
  sample, kies pipeline of afzonderlijke run en probeer ook een duplicaat.
  Alleen de getoonde fictieve samplelinks worden herkend; plak ze of sleep tekst
  naar de achtergrond van het hoofdvenster. Echte browserlinks werken in de normale modus.
- Complete demo run simuleert voltooiing en een melding. Reset herstelt
  de samples. Voorkeuren en selectie worden nog niet opgeslagen.
- DPAPI en polling worden in demomodus niet gebruikt.

### Prototype valideren

```powershell
dotnet build .\PipelineMonitor.slnx
dotnet run --project .\tests\PipelineMonitor.Desktop.Tests\PipelineMonitor.Desktop.Tests.csproj
```

De tests draaien met de xUnit v3 executable runner. Naast mocklogica wordt de
echte WPF-app op een STA-thread gestart voor binding-, interactie- en renderchecks.
Daarbij worden de titelbalktoggles, de native per-pixel-opacity-modus en de
gerenderde alpha bij een ingestelde opacity gecontroleerd. Opacitytests dekken
de statusbalk-hover, vasthouden binnen het venster, focus, de Preferences-slider en
tussentijdse animatieomkering. Native topmoststatus wordt na opstarten met en zonder
taakbalkknop gecontroleerd; de titelbalkknop bewaart zijn instelling direct.
Ook taakbalkzichtbaarheid, sluiten naar tray, herstel en expliciet afsluiten worden getest.
Een interactieve Windows-desktopsessie is daarvoor nodig. Optioneel schrijven de
tests PNG-previews als `PIPELINEMONITOR_PREVIEW_DIRECTORY` is ingesteld.
Met `PIPELINEMONITOR_TEST_WINDOWS_TOAST=1` verstuurt de WPF-test ook een echte
Windows-melding terwijl het venster verborgen is, controleert die in het
meldingencentrum inclusief logo en actieknop en verwijdert uitsluitend die eigen testmelding achteraf.
De suite bevat ook tests voor URL-validatie, gepagineerde en mislukte HTTP-responses,
timelinecorrelatie/retries, overlappende runs, branchfilters, notificatiededuplicatie,
backoff, cancellation, persistente selectie en echte DPAPI-roundtrips met synthetische
credentials. De WPF-test gebruikt daarnaast de echte monitoringengine met een
testprovider en controleert statusupdates, behouden stagedetails en stale-weergave.
Bij runtime-API-fouten wordt geen pipelinefout gesimuleerd.

## Keuzes en resterende aannames

- WPF, MVVM en dependency injection met **Simple Injector**. .NET 10 blijft
  het voorstel binnen de oorspronkelijke keuze voor .NET 10 of 11.
- Windows 11; Engelse UI.
- YAML-pipelines, inclusief multi-stage. Geen Classic builds/releases.
  Azure DevOps Services (cloud) blijft een aanname; YAML zegt niet of de
  organisatie cloud of een eigen DevOps Server gebruikt.
- Ontwerpen voor circa 10 pipelines verspreid over 1 of 2 organisaties.
  Dit zijn gebruiksaantallen, geen harde limieten. Credentials per verbinding.
- Bij iedere toevoeging de gebruiker laten kiezen wat gevolgd moet worden:
  de pipeline blijvend of een afzonderlijke run. Eerst controleren of de
  pipeline/run al gemonitord wordt; nooit ongemerkt een duplicaat toevoegen.
- Branchfilters per pipeline; alle branches inclusief PR-runs als voorlopige default.
- Parallelle runs blijven zichtbaar; een nieuwe run verdringt geen actieve run.
- Eigen moderne popups en Windows-notificaties ondersteunen; de gebruiker kiest
  het notificatiekanaal in Preferences. Windows is de standaard; niet dubbel uitsturen.
- Approvals tonen en in DevOps openen. Goedkeuren vanuit de app is niet gevraagd
  en valt buiten scope; de eerdere vraag hierover vervalt.
- Opacity van het hele monitorvenster instellen met een slider en numerieke
  procentwaarde: 100% is ondoorzichtig, 30% is grotendeels doorschijnend.
  Tekst en iconen worden daarbij ook doorschijnend.
- Configureerbare globale sneltoets, tray en always-on-top.
- Portable distributie heeft voorkeur. Installatie via `dotnet tool install`
  is ook gewenst als distributieroute; geen klassieke installer als vereiste.
- Monitoringmodus en pollingintervallen instelbaar in Preferences. Polling
  altijd beschikbaar; voorstel voor defaults is 15 seconden actief, 60 seconden
  inactief. SignalR/push als keuze aanbieden als een ondersteunde koppeling
  technisch bewezen en geconfigureerd is, niet op basis van interne browser-API's.

## Architectuur

Houd vier onderdelen gescheiden, zonder uitgebreid pluginsysteem:

1. **Desktop:** WPF-views/viewmodels, thema's en Windows-integratie.
2. **Core:** selectie, monitoring, statusovergangen en notificatiebeleid.
3. **AzureDevOps:** URL-resolutie, gericht zoeken, runs, timelines en approvals.
4. **Tests:** gerichte tests van Core, adapter en viewmodels.

Gebruik **xUnit v3** voor PipelineMonitor, niet xUnit v2. Neem de teststijl van
RepoM over, maar niet zijn v2-frameworkkeuze. Kies v3-compatibele testhelpers,
snapshotintegratie en tooling; toets WPF/STA-ondersteuning bij het opzetten.

Een kleine providerinterface maakt later GitHub mogelijk. Modelleer
provider-onafhankelijke pipelines, runs, stages en relevante capabilities,
maar voeg geen abstracties toe zonder concrete behoefte. Windows-specifieke
credentialopslag, tray, hotkeys en popups staan achter testbare grenzen.

Simple Injector is de composition root, met constructorinjectie, expliciete
lifetimes en containerverificatie bij startup en in tests. Geen tweede
applicatiecontainer of service locator introduceren.

Gebruik async I/O, cancellation, begrensde concurrency, vervangbare tijd en
HTTP-testdoubles. Volg de hieronder beschreven RepoM-conventies.
Toets een bestaande Fluent-achtige WPF-controlbibliotheek op compatibiliteit,
onderhoud, licentie, thema's, toegankelijkheid en transparantie.

### Bevindingen uit de voorbeeldprojecten

- BuildMonitor: `C:\dev\public\BuildMonitor`.
- RepoM: `C:\dev\private\RepoM.worktrees\main feature_support-worktrees`.
- RepoM gebruikt file-scoped namespaces, usings binnen de namespace, vier spaties
  voor C#, Allman-braces, expliciete toegankelijkheid en private `_camelCase`
  fields. `var` bij ingebouwde/duidelijke types, anders expliciete types.
- RepoM scheidt WPF-viewmodels en services, gebruikt constructorinjectie en
  Simple Injector-registraties in een bootstrapper. Viewmodels gebruiken
  `INotifyPropertyChanged` en commands. Dit is het uitgangspunt voor PipelineMonitor.
- RepoM-tests gebruiken xUnit v2, FakeItEasy en AwesomeAssertions. PipelineMonitor
  wijkt op verzoek af met xUnit v3. Verify wordt gebruikt waar snapshots nuttig
  zijn, met v3-compatibele integratie; niet als verplichting voor iedere test.
- RepoM bevat een aparte hotkeyregistratieservice die het hoofdvenster activeert.
  PipelineMonitor krijgt expliciet de gevraagde configureerbare show/hide-toggle,
  inclusief foutmelding bij registratieconflicten.
- BuildMonitor is hier een providergerichte monitor met een WinForms-Windowshead,
  niet een WPF-app. Het haalt in zijn DevOps-discovery pipelines per project op.
  Dat discoverygedrag en de andere codingstijl nemen we niet over.
- BuildMonitor bevat een DPAPI-secretstore en een .NET-tool-launcher die een
  desktopapp start. Bruikbare referenties, geen reden om zijn multi-platform-
  architectuur of broncode integraal over te nemen.

## Functioneel ontwerp

### Toevoegen en selectie

- Browserlinks slepen naar het hoofdvenster; plakken als toegankelijk alternatief.
- Pipeline- en runlinks herkennen, inclusief ondersteunde DevOps-hostvormen,
  URL-encoding en queryparameters. Ongeldige links expliciet afwijzen.
- Organisatie/project/pipeline veilig resolven; ontbrekende verbinding instellen.
- Gericht zoeken met server-side filtering waar ondersteund, debounce en paginering.
- Alleen expliciet gekozen pipelines bewaren; geen volledige catalogus vooraf laden.
- Stabiele IDs gebruiken, duplicaten herkennen en filters kunnen aanpassen.
- Bij iedere toevoeging een expliciete keuze voor permanent of eenmalig volgen.
  Een runlink levert de run-ID; bij een pipelinelink moet voor eenmalig volgen
  eerst een run worden gekozen. Een bestaande selectie tonen/hergebruiken:
  eenmalig volgen blijft mogelijk bij een reeds gevolgde pipeline, maar dezelfde
  run wordt slechts eenmaal opgehaald en veroorzaakt geen dubbele notificaties.
- Geen credentials naar willekeurige gesleepte hosts of ongecontroleerde redirects.

### Monitoring en betrouwbaarheid

- Nieuwe en actieve runs volgen, inclusief overlappende runs en stagepogingen.
- Succes, succes met waarschuwingen, fout, annulering, overslaan, wachten,
  actief en onbekend expliciet onderscheiden.
- Een netwerkfout of ontbrekend recht is geen mislukte pipeline.
- Laatste succesvolle update en verouderde gegevens zichtbaar tonen.
- Niet-overlappende polls, backoff en Retry-After respecteren.
- Na slaapstand, herstart en netwerkherstel opnieuw synchroniseren.
- Alleen de nieuwste run ophalen is onvoldoende: tussen polls afgeronde runs
  niet missen; gebruik een checkpoint, overlap en waar nodig paginering.
- Looptijd lokaal bijwerken op basis van API-tijden; wachttijd apart tonen.
- Instellingen, selecties en beperkte notificatie/checkpointgegevens atomair
  opslaan onder het gebruikersprofiel. Geen onbeperkte log- of runhistorie.

### Polling en optionele push

- Preferences bevat een monitoringmodus en afzonderlijke intervallen voor actieve
  en inactieve pipelines, met validatie en opslaan van de gekozen waarden.
- Eerst toetsen of Azure DevOps een publiek ondersteunde SignalR-koppeling biedt
  voor de benodigde run-, stage- en approvalgebeurtenissen en PAT-authenticatie.
  Dat is nog niet vastgesteld; geen directe SignalR-ondersteuning beloven.
- De gedocumenteerde pushroute is Service Hooks/webhooks. Een webhook vereist
  een bereikbaar ontvangstadres; dat is niet vanzelf beschikbaar in een portable
  desktopapp. Een eigen webhook-naar-SignalR-relay zou extra infrastructuur,
  beveiliging en beheer vragen en wordt niet zonder instemming toegevoegd.
- Alleen een werkende, ondersteunde pushoptie selecteerbaar maken; anders in
  Preferences uitleggen waarom die niet beschikbaar is. Polling blijft kiesbaar.
- Push is een aanleiding om actuele gegevens op te halen, geen vervanging voor
  REST-synchronisatie. Bij gemiste events, reconnects en ontbrekende eventtypen
  periodiek opnieuw synchroniseren. Verbindingsverlies en terugval op polling zichtbaar
  maken; wisselen van modus mag geen dubbele watchers of meldingen veroorzaken.

### UI en Windows-integratie

- Compact overzicht: naam, branch, runnummer, status, looptijd en actieve stages.
- Klikbare gekleurde stagebolletjes zonder symbolen, met een golf en voortgangsrand voor
  actieve stages en approvals. Statuslabels in tooltips, toegankelijkheidsinformatie
  en details blijven beschikbaar. Parallelle stages niet misleidend als sequentieel presenteren.
- Detailpaneel met stages/jobs, status, tijden, poging, beschikbare foutinformatie
  en een browserlink. Volledige logviewer is niet vereist voor versie 1.
- Approvalindicator met wachttijd en beschikbare details; ontbrekende informatie
  expliciet aangeven in plaats van een goedkeuringsstatus te raden.
- Dark, light en systeemthema; toetsenbordbediening en duidelijke focus.
- Opacity-slider voor het volledige monitorvenster, los van always-on-top.
  De slider is alleen in Preferences beschikbaar. Statusbalk-hover activeert 100%
  tot de muis het venster verlaat; focus geeft altijd 100%. Anders terug naar de
  ingestelde waarde, steeds met een overgang van 500 ms. De configuratie zelf
  verandert niet door hover/focus. Preferences blijft ondoorzichtig.
- Globale sneltoets toont/verbergt het venster; registratieconflicten melden.
- Sluiten verbergt naar tray; expliciet afsluiten stopt monitoring.
- Instelbare Windows-taakbalkvermelding; het systeemtrayicoon blijft beschikbaar.
- Trayacties voor openen, monitoring pauzeren/hervatten, instellingen en afsluiten.
- Positie en formaat bewaren; herstel na monitorwissel, DPI-wijziging en
  onbereikbare schermcoordinaten. Een enkele appinstantie voorkomt dubbele meldingen.

### Meldingen en PAT

- Popups bij geslaagd, mislukt en approval vereist; overige uitkomsten instelbaar.
- Eigen popup of Windows-notificatie kiezen in Preferences; dezelfde
  gebeurtenisselectie en deduplicatie gelden voor beide kanalen.
- Klikken opent de relevante run/stage. Geluid standaard uit.
- Meldingen dedupliceren op run, stage/poging en gebeurtenis, ook na herstart.
- Eerste synchronisatie als baseline behandelen: geen storm van oude meldingen.
- Later ontdekte afgeronde runs volgens een expliciet catch-upbeleid verwerken.
- PAT opslaan met **DPAPI** (Windows Data Protection API), via `ProtectedData`
  met `DataProtectionScope.CurrentUser`. Dit is de gekozen oplossing op verzoek
  van de gebruiker; Windows Credential Manager wordt niet gebruikt.
- Alleen versleutelde credentialbestanden onder het gebruikersprofiel bewaren;
  configuratie bevat alleen een referentie. Toegangsrechten beperken en atomair
  schrijven/vervangen, zonder plaintext tijdelijke bestanden.
- Ontsleutelings- en opslagfouten expliciet melden; nooit terugvallen op plaintext.
  Bij een onleesbaar credential de gebruiker opnieuw een PAT laten instellen,
  zonder het bestaande bestand ongemerkt te overschrijven.
- DPAPI is aan de Windows-beveiligingscontext gebonden; portable betekent
  hier geen automatisch overdraagbare PAT tussen machines of gebruikers.
- PAT niet loggen, exporteren of in tests opnemen; fouten en diagnostiek redigeren.
- Minimale rechten gebruiken en per benodigde API controleren.
- Verlopen/ingetrokken PAT, ontoereikende rechten en onbereikbaarheid onderscheiden.
- Credential kunnen vervangen en verwijderen. Lokale opslag beveiligt niet tegen
  malware die reeds onder dezelfde Windows-gebruiker draait.

## Fasering en acceptatie

Actuele stand: de UI-fase is vrijgegeven en de verticale backendbasis plus de
bovenaan beschreven monitoringfuncties zijn geimplementeerd. Live verificatie van
eigen pipelines/approvalvarianten en de expliciet genoemde desktop-/distributie-
en MCP-vervolgstappen staan nog open. Onderstaande fasen blijven de roadmap.

### 0. Eerst de UI met mockdata

Deze fase gaat vooraf aan de functionele implementatie. Eerst samen de UI
beoordelen en bijstellen; pas na expliciete goedkeuring van de gebruiker doorgaan
met DevOps-toegang, PAT-opslag, monitoring en overige integraties.

- Een interactief WPF-prototype met uitsluitend fictieve, lokale mockdata.
- Representatieve voorbeelden: actief, geslaagd, mislukt, geannuleerd, queued,
  parallelle stages en wachten op approval.
- Moderne compacte pipelinelijst met klikbare stagebolletjes, een detailpaneel,
  looptijden en een afzonderlijke approvalwachttijd.
- Dark/light mode, opacity-slider en always-on-top visueel en interactief beoordelen.
- Zoeken/filteren in mockdata en de toevoegkeuze met duplicaatmelding demonstreren.
- Preferences en notificaties gebruiken fictieve pipelinegegevens. Windows-toasts
  zijn op verzoek wel echt geintegreerd, inclusief werking met een verborgen
  monitorvenster. Trayintegratie en optionele taakbalkvermelding zijn ook echt;
  de globale sneltoets volgt later.
- Demo-overgangen en resetmogelijkheid voor herhaalbare beoordeling; geen echte
  API-aanroepen, PAT-invoer, credentialbestanden of approvals uitvoeren.
- Werkende en alleen gesimuleerde functies duidelijk onderscheiden. Voorkeuren
  hoeven in deze eerste visuele fase nog niet persistent te zijn.
- xUnit v3-tests voor de interactieve mocklogica en een WPF-build/rendercontrole.

**Gereed wanneer:** de gebruiker het prototype kan openen, de verschillende
toestanden en stage-details kan beoordelen en expliciet akkoord is met de
UI-richting. Tot die tijd geen backendimplementatie; onderstaande fasen volgen later.

### 1. Voorbeelden en technische risico's

- De eerste analyse van BuildMonitor en RepoM is uitgevoerd; de bovenstaande
  RepoM-conventies vertalen naar projectconfiguratie en gerichte tests.
- Met een representatieve pipeline timeline, parallelle stages, retries en
  stage/approvalcorrelatie bewijzen.
- Environment approvals, andere checks en ManualValidation apart onderzoeken.
- Browserdrag-and-drop en vensteropacity met de gekozen WPF-stijl toetsen.
- Ondersteunde push/SignalR-mogelijkheden en benodigde rechten vaststellen.
  Polling blijft de basis wanneer push extra, niet-goedgekeurde infrastructuur vraagt.
- Een WPF-launcher als .NET-tool en een portable publish technisch toetsen,
  inclusief runtimevereisten, tray en Windows-notificatieactivatie.

**Gereed wanneer:** ondersteunde URL- en approvalvormen zijn vastgelegd, een
leesbare transparante UI technisch bewezen is en de projectconventies bekend zijn.
Een niet-ondersteunde variant wordt als beperking gemeld, niet stilzwijgend gemapt.

### 2. Verticale basis

- Solution, Simple Injector-bootstrapper, configuratie en xUnit v3-testproject opzetten.
- Verbinding met veilige PAT-opslag, link plakken en een pipeline volgen.
- Run/stageweergave, pollcyclus en eenmalige voltooiingspopup.
- Unit tests en buildvalidatie direct opnemen.

**Gereed wanneer:** een geselecteerde pipeline van actief naar afgerond gevolgd
wordt met correcte stages en precies een melding voor de waargenomen overgang.

### 3. Volledige monitoring

- Zoeken, browserdrag-and-drop, filters en meerdere organisaties/projecten.
- Parallelle runs, retries, approvals, timers en herstelgedrag.
- Persistente selectie en notificatiededuplicatie.
- Preferences voor pollingintervallen en monitoringmodus; push uitsluitend
  implementeren wanneer de technische proef een ondersteunde route heeft bewezen.

**Gereed wanneer:** alleen geselecteerde pipelines periodiek gemonitord worden,
overlappende runs niet verdwijnen en API-fouten geen valse buildfoutmelding geven.

### 4. Desktopafwerking

- Moderne styling, alle thema's, details, transparantie en always-on-top.
- Tray, hotkey, vensterherstel en single-instancegedrag.
- Instelbare eigen popups en Windows-notificaties.
- Portable ZIP/publish en .NET-toolpakket met desktoplauncher. SDK-/runtimevereisten
  documenteren; een portable self-contained variant voorkomt een runtime-installatie.
  Configuratie en credentials niet naast de uitgepakte binaries schrijven.
- Gebruikersdocumentatie met rechten, configuratie, updatepad en beperkingen.

**Gereed wanneer:** monitoring en popups blijven werken met verborgen venster,
de hotkey betrouwbaar toggelt en tray/afsluiten correct functioneren.

### 5. Eindvalidatie

- Unit tests: URL-resolutie/afwijzing, duplicaten, filters, statusmapping,
  parallelle runs, stage-retries, approvals, timers en notificatiebeleid.
- Tests voor de keuze bij iedere toevoeging, bestaande pipeline/run-selecties,
  intervalvalidatie, wisselen van monitoringmodus en keuze van notificatiekanaal.
- Simple Injector-registraties en lifetimes controleren in een composition test.
- Adaptertests met geschoonde fixtures en gesimuleerde HTTP-responses:
  paginering, 401/403, 404, 429, timeouts en afwijkende/onvolledige responses.
- Windows-integratietests voor DPAPI-opslag met tijdelijke, synthetische
  testcredentials: opslaan/lezen, vervangen/verwijderen en fouten bij beschadigde
  ciphertext. Opslagfouten en het uitblijven van plaintext-fallback gericht testen.
- Handmatige smoketests voor echte browserlinks, thema's, transparantie, tray,
  hotkeyconflicten, DPI, meerdere monitoren, slaapstand en herstart.
- Opacity-slider en herstel via Preferences testen. Beide notificatiekanalen
  vanuit portable en .NET-tooldistributie testen, inclusief klikken op meldingen
  en benodigde Windows-appregistratie. Geen adminrechten als uitgangspunt.
- Indien push beschikbaar is: reconnect, dubbele/verloren events, ontbrekende
  stage-/approvalevents en zichtbare terugval naar polling testen.
- Live DevOps-verificatie pas met een door de gebruiker lokaal geconfigureerde PAT.
  Geen PAT in chat of testbestanden.
- Meet notificatielatency ten opzichte van beschikbaarheid in de API.
  Streef bij gezonde verbinding naar detectie binnen het ingestelde pollinterval plus
  requestduur; rate limiting en netwerkproblemen zijn zichtbaar uitgezonderd.

## Latere MCP-uitbreiding

Nog geen MCP-server implementeren. Houd monitoring en logtoegang onafhankelijk
van WPF zodat later een lokale read-only MCP-interface mogelijk is voor runstatus,
mislukte jobs en begrensde foutlogs. Dan expliciet transport, lifecycle,
toegangscontrole, pipeline-autorisatie en redactie van gevoelige loginhoud ontwerpen.
Remote toegang en pipelineacties vallen buiten dit voorstel.

## Resterende verduidelijkingen en defaults

De oorspronkelijke vragen over paden, YAML, aantallen, toevoegen, popupkeuze,
opacity, Windows, taal, portable distributie en sneltoets zijn verwerkt.
Goedkeuren vanuit de app is geen onderdeel van de monitor.

- Cloud of eigen DevOps Server is nog onbekend; vooralsnog cloud.
- Welke YAML-approvalvormen voorkomen, bepalen aan de hand van een representatieve
  pipeline; alle beschikbare approvalinformatie tonen zonder schrijfacties.
- Branch-/PR-filters: voorlopig alle branches, per pipeline instelbaar.
- Geluid voorlopig uit. Catch-upbeleid nog uitwerken; geen historische
  meldingenstorm bij de eerste synchronisatie.
- Extra push-infrastructuur alleen na expliciete instemming, indien nodig.
- .NET 10 blijft het technische voorstel; de controlbibliotheek volgt uit de proef.

## Geraadpleegde bronnen

- [Build Timeline API](https://learn.microsoft.com/en-us/rest/api/azure/devops/build/timeline/get?view=azure-devops-rest-7.1)
- [Approvals Query API](https://learn.microsoft.com/en-us/rest/api/azure/devops/approvalsandchecks/approvals/query?view=azure-devops-rest-7.1)
- [.NET supportbeleid](https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core)
- [Azure DevOps Service Hooks](https://learn.microsoft.com/en-us/azure/devops/service-hooks/overview?view=azure-devops)
- [RepoM codingstijl](../RepoM.worktrees/main%20feature_support-worktrees/.editorconfig)
- [RepoM Simple Injector-bootstrapper](../RepoM.worktrees/main%20feature_support-worktrees/src/RepoM.App/Bootstrapper.cs)
- [RepoM viewmodel](../RepoM.worktrees/main%20feature_support-worktrees/src/RepoM.UI/ViewModels/MainWindowViewModel.cs)
- [RepoM hotkeyservice](../RepoM.worktrees/main%20feature_support-worktrees/src/RepoM.UI/Services/HotKey/HotKeyService.cs)
- [RepoM viewmodeltests](../RepoM.worktrees/main%20feature_support-worktrees/tests/RepoM.App.Tests/ViewModels/MainWindowViewModelTests.cs)
- [RepoM testdependencies](../RepoM.worktrees/main%20feature_support-worktrees/tests/RepoM.App.Tests/RepoM.App.Tests.csproj)
- [BuildMonitor DevOps-provider](../../public/BuildMonitor/src/BuildMonitor.Core/Providers/AzureDevOps/AzureDevOpsProvider.cs)
- [BuildMonitor DPAPI-opslag](../../public/BuildMonitor/src/BuildMonitor.Core/Auth/DpapiFileSecretStore.cs)
- [BuildMonitor toolpackaging](../../public/BuildMonitor/src/BuildMonitor/BuildMonitor.csproj)

De API-documentatie bevestigt beschikbare endpoints, maar vervangt niet de
technische proef voor stage/approvalcorrelatie en de gebruikte pipelinevarianten.
