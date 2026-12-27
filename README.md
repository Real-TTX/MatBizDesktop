<p align="center"><img src="branding/png/matbiz-256.png" alt="MatBiz" width="128"></p>

# MatBiz für Windows und macOS

Der Desktop-Client von **[MatBiz](https://github.com/Real-TTX/MatBiz)**, dem modularen ERP. Der Server und die Web-App liegen im
Haupt-Repo [Real-TTX/MatBiz](https://github.com/Real-TTX/MatBiz); hier liegt nur das Programm für den Computer.

![Heute](docs/images/main-today-light.png)

## Stand

Das Programm ist im Aufbau. Es installiert und aktualisiert sich selbst, meldet sich im Browser an einem MatBiz-Server an und zeigt das
Menü der Firma, „Heute“ und die Suche. Mit MatCloud verbunden, schlägt es auf jedem Computer die Server der anderen vor; Schlüssel und
Daten bleiben dabei, wo sie sind. Die Seiten der Module öffnen sich noch im Browser.

| | |
|---|---|
| ![Einstellungen](docs/images/settings-general-light.png) | ![Updates](docs/images/settings-updates-dark.png) |
| ![Über MatBiz](docs/images/about-light.png) | ![Setup](docs/images/setup-options-light.png) |

## Installieren

Es gibt noch kein Release. Sobald es eins gibt, liegt es unter [Releases](https://github.com/Real-TTX/MatBizDesktop/releases):

- **Windows**: `MatBizSetup.exe` starten. Das Programm ist sein eigenes Setup, pro Benutzer, ohne Administratorrechte.
- **macOS** (ab 13): `MatBiz-macOS-arm64.dmg` (Apple Silicon) oder `-x64.dmg` (Intel) öffnen und MatBiz in „Programme“ ziehen.

Beide Pakete sind nicht von Microsoft oder Apple beglaubigt, der erste Start fragt deshalb nach.

Kanäle: **Release** (`main`, `0.1.<Build>-<Datum>`) und **Nightly** (`dev`, `nightly-<Build>-<Datum>`); lokale Builds heißen `local-<Datum>`.

## Entwickeln

```powershell
dotnet build MatBiz.slnx
dotnet test MatBiz.slnx
dotnet run --project src/MatBiz
dotnet run --project src/MatBiz -- --snapshot docs/images     # alle Fenster als Bilder (hell, dunkel)
```

.NET 10, Avalonia 11.3 mit MatDesktop, SQLite. Die Pakete `MatBiz.Domain` und `MatBiz.Contracts` kommen aus GitHub Packages; dafür braucht
`NUGET_AUTH_TOKEN` ein Token mit `read:packages`. Hinweise zum Code: [CLAUDE.md](CLAUDE.md).

© Matthias Schmoldt
