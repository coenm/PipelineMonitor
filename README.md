<div align="center">
  <img src="src/PipelineMonitor.Desktop/Assets/PipelineMonitor.png" alt="PipelineMonitor" width="72" />
  <h1>PipelineMonitor</h1>
  <p><strong>Je pipelines in beeld. Je aandacht bij je werk.</strong></p>
  <p>Een compacte Windows-desktopapp voor de Azure DevOps-pipelines die jij wilt volgen.</p>
  <p>Windows &nbsp; | &nbsp; .NET 10 &nbsp; | &nbsp; WPF &nbsp; | &nbsp; xUnit v3</p>
  <p>
    <a href="#snel-starten">Snel starten</a> &nbsp; &middot; &nbsp;
    <a href="#screenshots">Screenshots</a> &nbsp; &middot; &nbsp;
    <a href="#verbinden-met-azure-devops">Azure DevOps verbinden</a> &nbsp; &middot; &nbsp;
    <a href="#ontwikkelen">Ontwikkelen</a>
  </p>
</div>

![PipelineMonitor in dark mode met pipelinegroepen, status, timers en stagevoortgang](docs/screenshots/overview-dark.png)

Geen dashboard met alle pipelines van je organisatie, maar een rustig overzicht
van jouw selectie. Volg een hele pipeline of zet een specifieke run vast. Zie
welke stage bezig is, waar een approval nodig is en wanneer een run klaar is.

> **Status:** in ontwikkeling. Azure DevOps Services-monitoring is beschikbaar;
> een installer en andere buildproviders zijn nog niet beschikbaar.

## Wat kun je ermee?

| | |
| :--- | :--- |
| **Volg alleen wat relevant is** | Voeg pipelines toe via zoeken, een geplakte URL of slepen vanuit je browser. |
| **Overzicht per branch** | Nieuwe runs verschijnen automatisch bij gevolgde pipelines. Stel per pipeline in welke oudere runs verborgen worden. |
| **Zie de voortgang** | Gekleurde stagebolletjes, bewegende golven, jobvoortgang, looptijden en approvalstatus. |
| **Krijg een seintje** | Meldingen bij geslaagde en mislukte runs, stagefouten en nieuwe approvals. Kies Windows-notificaties of in-app meldingen. |
| **Werk met een overlay** | Always-on-top, instelbare transparantie en een passieve weergave waar je doorheen kunt klikken. |
| **Maak het jouw monitor** | Dark/light mode, zoeken en filteren in de titelbalk, systeemtray en een optionele taakbalkknop. |
| **Beheer je selectie** | Pauzeer monitoring, wijzig branchfilters of verwijder selecties zonder iets in Azure DevOps te verwijderen. |
| **Houd je PAT lokaal** | Versleutelde opslag met Windows DPAPI, gekoppeld aan je Windows-account. |

## Screenshots

De screenshots tonen de echte WPF-interface met synthetische testdata, zonder
echte projectgegevens of credentials. De golven in actieve stages bewegen in de app.

### Licht of donker, met details wanneer je ze nodig hebt

| Light mode | Stagedetails |
| :---: | :---: |
| <img src="docs/screenshots/overview-light.png" alt="Light mode met status en stagebolletjes per run" width="440" /> | <img src="docs/screenshots/stage-details.png" alt="Detailpaneel voor een mislukte stage met jobs en foutcontext" width="440" /> |
| Een helder overzicht van je gevolgde pipelines. | Klik op een bolletje voor jobs en beschikbare foutinformatie. |

### Compact overzicht en pipelinebeheer

| Compact: 360 x 240 | Beheer je selectie |
| :---: | :---: |
| <img src="docs/screenshots/compact.png" alt="Compact venster met statuslabels in plaats van stagebolletjes" width="360" /> | <img src="docs/screenshots/manage-pipelines.png" alt="Pipelinebeheer met pauzeren, branchfilter en verwijderen" width="440" /> |
| Onder 600 pixels breed maken bolletjes plaats voor statuslabels. Alleen de hoogte aanpassen verandert dit niet. | Beheer pipelines en losse runs, onafhankelijk van de filters in het overzicht. |

## Snel starten

### Vereisten

- Windows 10 versie 2004 of nieuwer, of Windows 11.
- De [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), inclusief
  de .NET Desktop Runtime, of een compatibele nieuwere SDK met die runtime.
- Voor live monitoring: een Azure DevOps Services-account en een PAT met
  **Build (Read)** en toegang tot de gewenste projecten en pipelines.
- Voor het herkennen van verwijderde branches in Azure Repos heeft de PAT ook
  **Code (Read)** en leestoegang tot de repository nodig.

Voer vanuit de repository uit:

```powershell
dotnet run --project .\src\PipelineMonitor.Desktop\PipelineMonitor.Desktop.csproj
```

De app start met echte monitoring en een lege selectie. Eerst rondkijken zonder
Azure DevOps-account? Start de afzonderlijke demomodus:

```powershell
dotnet run --project .\src\PipelineMonitor.Desktop\PipelineMonitor.Desktop.csproj -- --demo
```

De demo doet geen DevOps-aanvragen en wijzigt je opgeslagen monitoringinstellingen niet.

## Verbinden met Azure DevOps

1. Open **Preferences** via het tandwiel in de titelbalk.
2. Vul onder **Azure DevOps connection** de organisatienaam, het project en je PAT in.
   Gebruik voor de organisatie alleen de naam, niet de volledige URL.
3. Kies **Validate and save PAT**. De app controleert de toegang voordat de PAT
   versleuteld wordt opgeslagen.
4. Kies **Add pipeline** in de statusbalk. Zoek een pipeline, plak een link of
   sleep een pipeline-/runlink vanuit je browser naar het hoofdvenster.
5. Kies of je de pipeline en toekomstige runs volgt, of alleen een specifieke run.
   Stel eventueel een exact branchfilter in, bijvoorbeeld `main` of `refs/heads/main`.
   **Add to monitor** sluit het venster. Tijdens de eerste synchronisatie toont
   de statusbalk van het hoofdvenster een kleine voortgangsbalk.
6. Kies in Preferences je notificatiekanaal en pollingintervallen en bewaar met
   **Save / Done**. Standaard wordt elke 15 seconden actief en elke 60 seconden
   inactief gepolld.

De eerste synchronisatie vormt een stille uitgangssituatie: bestaande resultaten
leveren geen reeks historische meldingen op. Windows bepaalt of notificatiebanners
zichtbaar zijn; controleer ook de notificatie-instellingen en Niet storen.

### Nieuwe runs en opruimregels

- Bij nieuw ontdekte runs pulseren de achtergrond en rand 10 seconden in de accentkleur.
  Als Windows-animaties uitstaan, verschijnt de run zonder animatie.

- Klik bij een gevolgde pipeline op **All runs** (of **Latest N**) in de
  groepskop om alleen de N nieuwste runs te tonen die door de opruimregels
  komen. Laat het veld leeg voor geen maximum. Los vastgezette runs kunnen
  ook buiten die selectie zichtbaar blijven.

- In **Manage → Run cleanup** stel je per gevolgde pipeline een runstatus in
  en/of eis je dat een nieuwere run is gestart op dezelfde branch of op een
  willekeurige branch van die pipeline. Als je beide instelt, moeten beide
  kloppen. Standaard verdwijnt een geslaagde run zodra een nieuwere run op
  dezelfde branch is gestart.
- De optie **Hide runs of deleted Git branches** verbergt alleen runs van een
  aantoonbaar verwijderde Azure Repos-branch. De pipeline blijft gevolgd. Zonder
  bevestiging wordt een branch niet als verwijderd behandeld.
- Alle runs verdwijnen uit het overzicht zodra ze ouder zijn dan 30 dagen
  sinds het in de wachtrij plaatsen, ook actieve en losse runs. De monitor
  verwijdert niets uit Azure DevOps.
- Bij een losse run toont **N new** welke nieuwere runs op dezelfde branch
  zijn gestart. Kies een run en gebruik **Add run** of **Replace current run**.

## Bediening

| Actie | Resultaat |
| :--- | :--- |
| Zoekveld en statusfilter in de titelbalk | Filter het lokale overzicht. |
| Klik op een pipelinekop | Klap de groep in of uit. |
| Klik op een stagebolletje | Open het stagedetailpaneel. |
| Dubbelklik op een run | Open die run in je standaardbrowser. |
| Prullenbak tussen de status en de stagebolletjes | Verwijder een geslaagde (ook met waarschuwingen), mislukte of geannuleerde run uit de monitor. Bij actieve runs is het icoon uitgeschakeld. De pipeline blijft gevolgd en in Azure DevOps wordt niets verwijderd. |
| Dubbelklik op een stagebolletje | Open de logsweergave van die stage in Azure DevOps. |
| **Manage** in de statusbalk | Voeg toe, pauzeer, wijzig branchfilters of verwijder een selectie. |
| Sluitknop | Verberg het venster naar de systeemtray; monitoring loopt door. |
| Klik op het trayicoon | Toon de monitor opnieuw. |
| **Exit Pipeline Monitor** in het traymenu | Sluit de applicatie volledig af. |

### Rustig aanwezig als overlay

Schakel de punaise in voor **Always on top** en stel in Preferences de
**Idle monitor opacity** in. Zonder focus gaat de monitor naar die transparantie.
In de passieve topmost-overlay verdwijnen de vensterachtergrond en bediening;
de belangrijkste informatie en de groene geselecteerde run blijven zichtbaar.
Klikken en tekstselectie gaan door naar het onderliggende venster.

Beweeg over het zwevende **Pipeline Monitor-icoon** om de monitor te onthullen.
Sleep het knopje naar een eigen plek op het scherm; de positie wordt opgeslagen.
De monitor blijft volledig zichtbaar zolang de muis boven het knopje of het
monitorvenster blijft, zonder door hover focus over te nemen. Je hebt twee
seconden om van het losse knopje naar de monitor te bewegen.

Met **Show floating Hover to interact button** in Preferences kun je het knopje
weglaten. Klik op het systeemtrayicoon, kies **Show monitor** in het traymenu of
gebruik de globale sneltoets **Ctrl+Alt+P** om de monitor te tonen en te activeren,
ook wanneer hij verborgen of geminimaliseerd is. Als een andere app de sneltoets
al gebruikt, verschijnt een fout in de monitorstatus; de systeemtray blijft werken.
Het knopje verschijnt alleen bij **Always on top**, zolang de monitor zichtbaar is.
In `monitor.json` zijn dit de voorkeuren `ShowHoverButton`, `HoverButtonLeft` en
`HoverButtonTop`; bestaande configuraties tonen het knopje standaard.

Het minimumformaat is **360 x 240**. Onder **600 pixels breed** verdwijnen
stagebolletjes en worden geopende details tijdelijk verborgen; statuslabels en
timers blijven staan. Bij verbreden keren bolletjes en details terug.

## Lokale opslag

Instellingen, gevolgde selecties en beperkte monitoringstatus staan onder
`%LOCALAPPDATA%\PipelineMonitor`.

- **PAT:** per organisatie versleuteld met DPAPI **CurrentUser**, nooit als
  platte tekst in de configuratie.
- **Configuratie:** `monitor.json` bevat voorkeuren, selecties en checkpoints,
  maar geen PAT. Het bestand kan wel project- en rungegevens bevatten.
- **Verwijderen:** een selectie verwijderen stopt alleen het lokaal volgen.
  Een PAT verwijderen doe je apart via **Delete PAT** in Preferences.

Deel geen PAT's in issues, screenshots of broncode.

## Ontwikkelen

```powershell
# Solution bouwen
dotnet build .\PipelineMonitor.slnx

# Tests uitvoeren met de xUnit v3 executable runner
dotnet run --project .\tests\PipelineMonitor.Desktop.Tests\PipelineMonitor.Desktop.Tests.csproj
```

De WPF-integratietests vereisen een interactieve Windows-desktop en bewegen
tijdens het testen de muis. DevOps-tests gebruiken lokale HTTP-testdoubles;
er is geen echte PAT nodig.

| Project | Verantwoordelijkheid |
| :--- | :--- |
| [PipelineMonitor.Core](src/PipelineMonitor.Core) | Monitoring, selectie, polling, status en providercontracten. |
| [PipelineMonitor.AzureDevOps](src/PipelineMonitor.AzureDevOps) | Azure DevOps-links en de REST-provider. |
| [PipelineMonitor.Desktop](src/PipelineMonitor.Desktop) | WPF-interface, viewmodels, DPAPI, notificaties en tray. |
| [PipelineMonitor.Desktop.Tests](tests/PipelineMonitor.Desktop.Tests) | xUnit v3-tests voor backend, viewmodels en WPF-gedrag. |

De providerscheiding maakt latere uitbreiding mogelijk; momenteel is alleen
Azure DevOps ondersteund. Simple Injector verzorgt de dependency injection.

## Huidige grenzen

- Alleen **Azure DevOps Services** en **YAML-pipelines**; geen on-premises Server of Classic-pipelines.
- Monitoring gebruikt polling, geen realtime push.
- Approvaldetectie hangt af van de beschikbare timelinerecords; goedkeuren gebeurt in Azure DevOps.
- Volledige logdownload, MCP, positieherstel van het hoofdvenster en een installer zijn nog vervolgwerk.

Meer achtergrond over gedrag, technische keuzes en vervolgwerk staat in het
[bouwplan](PLAN.md).
