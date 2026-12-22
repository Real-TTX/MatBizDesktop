# MatBiz – Symbol

Das Symbol gehört dem Haupt-Repo [MatBiz](https://github.com/Real-TTX/MatBiz) (`branding/icon.svg`): vier Module im Raster, das vierte
wird gerade eingesteckt, auf einer Kachel in der Hauptfarbe **#17B0A7**. Der Client zeichnet kein eigenes. Ändert es sich dort, kommen
`icon.svg` und `icon-bleed.svg` von dort und werden neu gerendert.

| Datei | Wofür |
|---|---|
| `icon.svg` | die Kachel: Programmsymbol, Fenster, Dock, Setup, Infobereich |
| `icon-bleed.svg` | dieselbe ohne runde Ecken |
| `logo-tray.svg` | die vier Module einfarbig für die Menüleiste von macOS, von `tools/logo.js` aus `icon.svg` abgeleitet |

Wortmarke: „Mat“ in der Textfarbe, „Biz“ im Akzent.

`tools/render-icons.js` rendert alle Größen nach `png/` (die macOS-Varianten mit Apples Rand) und die Programmsymbole nach
`src/MatBiz/Assets` (`matbiz.ico`, `logo-256.png`, `logo-64.png`, `tray-windows.ico`, `tray-macos.png`).

```powershell
cd tools; npm install; npm run icons
```
