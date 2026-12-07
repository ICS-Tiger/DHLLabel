using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Printing;
using PDFtoImage;

// DhlLabelPrint – druckt nur den Versandlabel-Teil (obere Hälfte) einer DHL-Paketmarke (A4-PDF)
// auf ein 100x150-mm-Etikett (Zebra ZDesigner GX420d, 203 dpi). Seitenverhältnis bleibt erhalten.
//
// Aufruf:
//   DhlLabelPrint.exe <datei.pdf> [--printer "Name"] [--copies 1] [--preview out.png]
//                     [--calibrate] [--cut-offset mm] [--no-cut] [--driver] [--zpl out.zpl] [--verbose]
// PDF einfach per Drag&Drop auf die EXE ziehen funktioniert ebenfalls.
//
// Standard: das Label wird als ZPL-Grafik direkt (RAW) an den Zebra geschickt – ohne GDI-Treiber.
// Jeder Auftrag setzt Lückenerkennung (^MNW), Schneiden (^MMC) und 100x150 mm Etikettenlänge selbst,
// die Treiber-Einstellungen spielen dafür keine Rolle.
//   --calibrate     Medien vorher neu einmessen (~JC, zieht ein paar Etiketten durch)
//   --cut-offset mm Schneide-/Abreißposition verschieben (+ = später schneiden), Standard 0
//   --no-cut        Abreißmodus statt Schneiden
//   --driver        alter Weg über den Windows-Druckertreiber (GDI)
//   --zpl datei     ZPL nur in Datei schreiben, nicht drucken

const int PrinterDpi = 203;          // GX420d
const double LabelWidthMm = 100;
const double LabelHeightMm = 150;
const double MarginMm = 2;           // Sicherheitsrand rundum
const double UpperHalfFraction = 0.48; // oberer Seitenteil, unterhalb davon liegt die Schnittlinie/Sendungsinfo
const int RenderDpi = 600;
const byte Threshold = 160;

try
{
    return Run(args);
}
catch (Exception ex)
{
    Console.Error.WriteLine("Fehler: " + ex.Message);
    if (args.Contains("--verbose")) Console.Error.WriteLine(ex.ToString());
    Console.Error.WriteLine("Taste drücken zum Beenden...");
    if (!Console.IsInputRedirected) Console.ReadKey(true);
    return 1;
}

static int Run(string[] args)
{
    string? pdf = null, printer = null, preview = null, zplFile = null;
    int copies = 1;
    bool useDriver = false, calibrate = false, cut = true;
    double cutOffsetMm = 0;

    for (int i = 0; i < args.Length; i++)
    {
        switch (args[i])
        {
            case "--printer": printer = args[++i]; break;
            case "--copies": copies = int.Parse(args[++i]); break;
            case "--preview": preview = args[++i]; break;
            case "--driver": useDriver = true; break;
            case "--calibrate": calibrate = true; break;
            case "--no-cut": cut = false; break;
            case "--cut-offset": cutOffsetMm = double.Parse(args[++i].Replace(',', '.'), System.Globalization.CultureInfo.InvariantCulture); break;
            case "--zpl": zplFile = args[++i]; break;
            case "--verbose": break;
            default: pdf ??= args[i]; break;
        }
    }

    if (pdf is null || !File.Exists(pdf))
    {
        Console.WriteLine("Aufruf: DhlLabelPrint.exe <datei.pdf> [--printer \"Name\"] [--copies n] [--preview out.png]");
        return 2;
    }

    using Bitmap label = BuildLabelBitmap(pdf);

    if (preview is not null)
    {
        label.Save(preview, ImageFormat.Png);
        Console.WriteLine($"Vorschau gespeichert: {preview} ({label.Width}x{label.Height} Dots)");
        return 0;
    }

    if (useDriver)
    {
        Print(label, printer, copies);
        return 0;
    }

    string zpl = BuildZpl(label, copies, cut, cutOffsetMm, calibrate);
    if (zplFile is not null)
    {
        File.WriteAllText(zplFile, zpl, System.Text.Encoding.ASCII);
        Console.WriteLine($"ZPL gespeichert: {zplFile} ({zpl.Length / 1024} KB)");
        return 0;
    }

    string target = printer ?? FindZebraPrinter()
        ?? throw new InvalidOperationException("Kein Drucker mit 'GX420d' im Namen gefunden. Mit --printer \"Name\" angeben.");
    Console.WriteLine($"Drucke (ZPL direkt) auf '{target}', {copies}x{(cut ? ", schneiden" : "")}{(calibrate ? ", mit Kalibrierung" : "")} ...");
    RawPrinter.Send(target, "DHL Label", System.Text.Encoding.ASCII.GetBytes(zpl));
    Console.WriteLine("Fertig.");
    return 0;
}

static string? FindZebraPrinter()
{
    foreach (string p in PrinterSettings.InstalledPrinters)
        if (p.Contains("GX420d", StringComparison.OrdinalIgnoreCase)) return p;
    return null;
}

// Label-Bitmap (bereits 203 dpi, schwarz/weiß) -> ZPL mit ^GFA-Grafik
static string BuildZpl(Bitmap label, int copies, bool cut, double cutOffsetMm, bool calibrate)
{
    int w = label.Width, h = label.Height;
    int bytesPerRow = (w + 7) / 8;
    var sb = new System.Text.StringBuilder(bytesPerRow * h * 2 + 512);

    if (calibrate) sb.Append("~JC\n");                           // Medien einmessen
    int offsetDots = Math.Clamp((int)Math.Round(cutOffsetMm / 25.4 * PrinterDpi), -120, 120);
    sb.Append($"~TA{(offsetDots < 0 ? "-" : "")}{Math.Abs(offsetDots):000}\n"); // Abreiß-/Schneideposition

    sb.Append("^XA\n");
    sb.Append("^MNW\n");                                         // Etiketten mit Lücke (Web sensing)
    sb.Append(cut ? "^MMC\n" : "^MMT\n");                        // Schneiden bzw. Abreißen
    sb.Append($"^PW{MmToDots(LabelWidthMm)}\n");                 // Druckbreite
    sb.Append($"^LL{MmToDots(LabelHeightMm)}\n");                // Etikettenlänge
    sb.Append("^LH0,0^LT0^PON^CI28\n");
    sb.Append($"^FO0,0^GFA,{bytesPerRow * h},{bytesPerRow * h},{bytesPerRow},");

    var bd = label.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
    try
    {
        var row = new byte[Math.Abs(bd.Stride)];
        var bits = new byte[bytesPerRow];
        for (int y = 0; y < h; y++)
        {
            System.Runtime.InteropServices.Marshal.Copy(bd.Scan0 + y * bd.Stride, row, 0, row.Length);
            Array.Clear(bits);
            for (int x = 0; x < w; x++)
                if (row[x * 3] < 128) bits[x >> 3] |= (byte)(0x80 >> (x & 7));   // 1 = schwarz
            sb.Append(Convert.ToHexString(bits));
        }
    }
    finally { label.UnlockBits(bd); }

    sb.Append("^FS\n");
    sb.Append($"^PQ{Math.Max(1, copies)},0,1,Y\n");              // Anzahl, Schnitt nach jedem Etikett
    sb.Append("^XZ\n");
    return sb.ToString();
}

static Bitmap BuildLabelBitmap(string pdfPath)
{
    // 1) PDF-Seite hochauflösend rendern
    using var fs = File.OpenRead(pdfPath);
    using var skBmp = Conversion.ToImage(fs, page: 0, options: new RenderOptions(Dpi: RenderDpi));
    using var data = skBmp.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
    using var ms = new MemoryStream(data.ToArray());
    using var page = new Bitmap(ms);

    // 2) Obere Hälfte nehmen und Bounding-Box des Inhalts bestimmen
    var upper = new Rectangle(0, 0, page.Width, (int)(page.Height * UpperHalfFraction));
    var box = FindContentBounds(page, upper, 200);
    using var cropped = page.Clone(box, PixelFormat.Format24bppRgb);

    // 3) 90° im Uhrzeigersinn drehen (Label ist im PDF quer gedruckt)
    cropped.RotateFlip(RotateFlipType.Rotate90FlipNone);

    // 4) Unverzerrt in 100x150 mm (abzgl. Rand) einpassen, auf Druckerauflösung skalieren
    int labelW = MmToDots(LabelWidthMm), labelH = MmToDots(LabelHeightMm);
    int margin = MmToDots(MarginMm);
    double scale = Math.Min((double)(labelW - 2 * margin) / cropped.Width,
                            (double)(labelH - 2 * margin) / cropped.Height);
    int w = (int)Math.Round(cropped.Width * scale);
    int h = (int)Math.Round(cropped.Height * scale);

    var result = new Bitmap(labelW, labelH, PixelFormat.Format24bppRgb);
    using (var g = Graphics.FromImage(result))
    {
        g.Clear(Color.White);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.DrawImage(cropped, (labelW - w) / 2, (labelH - h) / 2, w, h);
    }

    // 5) Hart auf Schwarz/Weiß schwellen -> Treiber dithert nicht, Barcodes bleiben scharf
    Binarize(result, Threshold);
    result.SetResolution(PrinterDpi, PrinterDpi);
    return result;
}

static int MmToDots(double mm) => (int)Math.Round(mm / 25.4 * PrinterDpi);

static Rectangle FindContentBounds(Bitmap bmp, Rectangle area, byte darkBelow)
{
    var bd = bmp.LockBits(area, ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
    int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;
    try
    {
        var row = new byte[Math.Abs(bd.Stride)];
        for (int y = 0; y < area.Height; y++)
        {
            System.Runtime.InteropServices.Marshal.Copy(bd.Scan0 + y * bd.Stride, row, 0, row.Length);
            for (int x = 0; x < area.Width; x++)
            {
                // Grauwert grob aus G-Kanal
                if (row[x * 3 + 1] < darkBelow)
                {
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
            }
        }
    }
    finally { bmp.UnlockBits(bd); }

    if (maxX < 0) throw new InvalidOperationException("Kein Label-Inhalt im oberen Seitenbereich gefunden.");
    return Rectangle.FromLTRB(area.X + minX, area.Y + minY, area.X + maxX + 1, area.Y + maxY + 1);
}

static void Binarize(Bitmap bmp, byte threshold)
{
    var bd = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadWrite, PixelFormat.Format24bppRgb);
    try
    {
        var row = new byte[Math.Abs(bd.Stride)];
        for (int y = 0; y < bmp.Height; y++)
        {
            IntPtr p = bd.Scan0 + y * bd.Stride;
            System.Runtime.InteropServices.Marshal.Copy(p, row, 0, row.Length);
            for (int x = 0; x < bmp.Width; x++)
            {
                int i = x * 3;
                int gray = (row[i] + row[i + 1] + row[i + 2]) / 3;
                byte v = gray > threshold ? (byte)255 : (byte)0;
                row[i] = row[i + 1] = row[i + 2] = v;
            }
            System.Runtime.InteropServices.Marshal.Copy(row, 0, p, row.Length);
        }
    }
    finally { bmp.UnlockBits(bd); }
}

static void Print(Bitmap label, string? printerName, int copies)
{
    var doc = new PrintDocument { DocumentName = "DHL Label" };

    if (printerName is not null)
    {
        doc.PrinterSettings.PrinterName = printerName;
    }
    else
    {
        // ersten Drucker nehmen, dessen Name "GX420d" enthält (auch Netzwerk-/Freigabe-Namen)
        foreach (string p in PrinterSettings.InstalledPrinters)
        {
            if (p.Contains("GX420d", StringComparison.OrdinalIgnoreCase))
            {
                doc.PrinterSettings.PrinterName = p;
                break;
            }
        }
    }

    if (!doc.PrinterSettings.IsValid)
        throw new InvalidOperationException($"Drucker nicht gefunden: '{doc.PrinterSettings.PrinterName}'. Mit --printer \"Name\" angeben.");

    doc.PrinterSettings.Copies = (short)copies;

    // Papierformat 100x150 mm (in 1/100 Zoll): vorhandenes im Treiber suchen, sonst eigenes anlegen
    int wHundredths = (int)Math.Round(LabelWidthMm / 25.4 * 100);
    int hHundredths = (int)Math.Round(LabelHeightMm / 25.4 * 100);
    PaperSize? paper = null;
    foreach (PaperSize ps in doc.PrinterSettings.PaperSizes)
    {
        if (Math.Abs(ps.Width - wHundredths) <= 3 && Math.Abs(ps.Height - hHundredths) <= 3) { paper = ps; break; }
    }
    paper ??= new PaperSize("Label 100x150", wHundredths, hHundredths);

    doc.DefaultPageSettings.PaperSize = paper;
    doc.DefaultPageSettings.Margins = new Margins(0, 0, 0, 0);
    doc.OriginAtMargins = false;
    doc.DefaultPageSettings.Landscape = false;

    bool pageRendered = false;
    doc.PrintPage += (_, e) =>
    {
        pageRendered = true;
        var g = e.Graphics!;
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        // PageBounds ist in 1/100 Zoll -> Bitmap füllt das ganze Label (Rand ist bereits im Bitmap enthalten)
        g.DrawImage(label, e.PageBounds);
        e.HasMorePages = false;
    };

    Console.WriteLine($"Drucke auf '{doc.PrinterSettings.PrinterName}' ({paper.PaperName}), {copies}x ...");

    // Netzwerkdrucker (\\SERVER\...) lehnen den ersten Auftrag gelegentlich ab, solange die
    // Verbindung "aufwacht". Wiederholen ist nur sicher, solange noch keine Seite gerendert wurde.
    const int maxAttempts = 3;
    for (int attempt = 1; ; attempt++)
    {
        pageRendered = false;
        try
        {
            doc.Print();
            Console.WriteLine("Fertig.");
            return;
        }
        catch (System.ComponentModel.Win32Exception ex) when (!pageRendered && attempt < maxAttempts)
        {
            Console.WriteLine($"  Drucker hat Auftrag abgelehnt (Win32-Code {ex.NativeErrorCode}), neuer Versuch {attempt + 1}/{maxAttempts} ...");
            Thread.Sleep(1500 * attempt);
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            string phase = pageRendered ? "nach dem Senden der Seite (bitte Drucker/Warteschlange prüfen, ggf. wurde trotzdem gedruckt)"
                                        : $"beim Start des Druckauftrags (nach {attempt} Versuchen)";
            throw new InvalidOperationException(
                $"Druck fehlgeschlagen {phase}. Win32-Code {ex.NativeErrorCode}: {ex.Message}", ex);
        }
    }
}

// Schickt Bytes unverändert (Datentyp RAW) an einen Windows-Drucker, auch an \\SERVER\Freigaben.
static class RawPrinter
{
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private struct DOC_INFO_1 { public string pDocName; public string? pOutputFile; public string pDatatype; }

    [System.Runtime.InteropServices.DllImport("winspool.drv", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    private static extern bool OpenPrinter(string name, out IntPtr hPrinter, IntPtr defaults);
    [System.Runtime.InteropServices.DllImport("winspool.drv", SetLastError = true)]
    private static extern bool ClosePrinter(IntPtr hPrinter);
    [System.Runtime.InteropServices.DllImport("winspool.drv", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    private static extern int StartDocPrinter(IntPtr hPrinter, int level, ref DOC_INFO_1 di);
    [System.Runtime.InteropServices.DllImport("winspool.drv", SetLastError = true)]
    private static extern bool EndDocPrinter(IntPtr hPrinter);
    [System.Runtime.InteropServices.DllImport("winspool.drv", SetLastError = true)]
    private static extern bool StartPagePrinter(IntPtr hPrinter);
    [System.Runtime.InteropServices.DllImport("winspool.drv", SetLastError = true)]
    private static extern bool EndPagePrinter(IntPtr hPrinter);
    [System.Runtime.InteropServices.DllImport("winspool.drv", SetLastError = true)]
    private static extern bool WritePrinter(IntPtr hPrinter, byte[] buf, int count, out int written);
    [System.Runtime.InteropServices.DllImport("winspool.drv", SetLastError = true)]
    private static extern bool AbortPrinter(IntPtr hPrinter);

    public static void Send(string printer, string docName, byte[] data)
    {
        if (!OpenPrinter(printer, out IntPtr h, IntPtr.Zero))
            throw Fail($"Drucker '{printer}' kann nicht geöffnet werden");
        try
        {
            var di = new DOC_INFO_1 { pDocName = docName, pDatatype = "RAW" };
            if (StartDocPrinter(h, 1, ref di) == 0) throw Fail("Druckauftrag konnte nicht gestartet werden");
            bool ok = false;
            try
            {
                if (!StartPagePrinter(h)) throw Fail("StartPagePrinter fehlgeschlagen");
                if (!WritePrinter(h, data, data.Length, out int written) || written != data.Length)
                    throw Fail($"Senden fehlgeschlagen ({written}/{data.Length} Bytes)");
                EndPagePrinter(h);
                ok = true;
            }
            finally
            {
                if (ok) { if (!EndDocPrinter(h)) throw Fail("EndDocPrinter fehlgeschlagen"); }
                else AbortPrinter(h);
            }
        }
        finally { ClosePrinter(h); }
    }

    private static Exception Fail(string what)
    {
        var w = new System.ComponentModel.Win32Exception(System.Runtime.InteropServices.Marshal.GetLastWin32Error());
        return new InvalidOperationException($"{what}: {w.Message} (Win32-Code {w.NativeErrorCode})", w);
    }
}
