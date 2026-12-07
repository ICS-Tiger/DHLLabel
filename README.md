# DhlLabelPrint

Druckt den Versandlabel-Teil einer DHL-Paketmarke (A4-PDF aus der DHL Online Frankierung) auf ein
100 × 150 mm Etikett eines Zebra GX420d (203 dpi). Das Label wird als ZPL-Grafik direkt (RAW) an den
Drucker geschickt; Lückenerkennung, Schneiden und Etikettenlänge werden mit jedem Auftrag gesetzt.

## Verwendung

PDF per Drag & Drop auf `DhlLabelPrint.exe` (bzw. die Desktop-Verknüpfung) ziehen, oder:

```
DhlLabelPrint.exe <datei.pdf> [Optionen]
```

| Option | Wirkung |
|---|---|
| `--printer "Name"` | Drucker angeben (Standard: erster Drucker mit „GX420d“ im Namen) |
| `--copies n` | Anzahl Etiketten |
| `--calibrate` | Medien vorher neu einmessen (z. B. nach Rollenwechsel) |
| `--cut-offset mm` | Schneideposition verschieben (+ = später, − = früher) |
| `--no-cut` | Abreißen statt Schneiden |
| `--driver` | Druck über den Windows-Druckertreiber (GDI) statt ZPL |
| `--preview out.png` | Nur Vorschau-Bild erzeugen |
| `--zpl out.zpl` | Nur ZPL in Datei schreiben |
| `--verbose` | Ausführliche Fehlerausgabe |

## Build

```
dotnet build -c Release
```

Benötigt .NET 10 (Windows).
