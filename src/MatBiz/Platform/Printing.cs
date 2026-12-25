using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Media.Imaging;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;

namespace MatBiz.Platform;

/// <summary>What goes to a printer. On Windows it is the pictures of the pages, on macOS the PDF itself: its printing system reads that.</summary>
/// <param name="Printer">The printer.</param>
/// <param name="Title">What stands in the queue of the printer (the number of the document).</param>
/// <param name="Pages">A picture for each page; empty when there is a <paramref name="Pdf"/>.</param>
/// <param name="Pdf">The PDF; null: the pictures count.</param>
internal sealed record PrintJob(string Printer, string Title, IReadOnlyList<byte[]> Pages, byte[]? Pdf);

/// <summary>The printers of the computer; the tests put another one in its place and nothing is ever printed there.</summary>
internal interface IPrintSystem
{
    /// <summary>The printer the person set as the usual one; null: there is none.</summary>
    string? DefaultPrinter { get; }

    /// <summary>It takes the PDF as it is.</summary>
    bool TakesPdf { get; }

    void Print(PrintJob job);
}

/// <summary>A printer of paper nobody has to refill: it keeps the jobs. For the tests, the pictures and the self test.</summary>
/// <param name="name">Its name; null: the computer has none.</param>
internal sealed class MemoryPrinter(string? name) : IPrintSystem
{
    public List<PrintJob> Jobs { get; } = [];

    public string? DefaultPrinter => name;

    public bool TakesPdf { get; init; }

    /// <summary>What goes wrong when it is given a job; null: nothing.</summary>
    public Exception? Fault { get; init; }

    public void Print(PrintJob job)
    {
        if (Fault is { } fault)
        {
            throw fault;
        }

        Jobs.Add(job);
    }
}

/// <summary>What a page is to a printer, worked out without one: which way it lies on the sheet, and what a step that failed means.</summary>
internal static class PrintPages
{
    /// <summary>ERROR_CANCELLED: the printer asked for something (a PDF printer: where the file goes), and the person closed that window.</summary>
    internal const int Cancelled = 1223;

    /// <summary>What to throw for a step the printing system refused: the end of the work when the person ended it, else a mistake.</summary>
    public static Exception FaultOf(string step, int error) => error == Cancelled ? new OperationCanceledException($"{step} was cancelled") : new InvalidOperationException($"{step} failed (error {error})");

    /// <summary>
    /// The page lies across and the sheet stands, or the other way round: it is turned then, as every program does it, and not made small enough to fit in its width. All four in one measure. A square
    /// one lies the same either way.
    /// </summary>
    public static bool NeedsTurn(double sheetWidth, double sheetHeight, double pageWidth, double pageHeight) =>
        sheetWidth > 0 && sheetHeight > 0 && ((pageWidth > pageHeight && sheetWidth < sheetHeight) || (pageWidth < pageHeight && sheetWidth > sheetHeight));

    /// <summary>The picture turned by a quarter to the right: its left edge is the upper one then. Four bytes a point, row by row.</summary>
    public static (byte[] Pixels, PixelSize Size) Turn(byte[] pixels, PixelSize size)
    {
        ArgumentNullException.ThrowIfNull(pixels);
        var from = MemoryMarshal.Cast<byte, int>(pixels);
        var turned = new byte[pixels.Length];
        var to = MemoryMarshal.Cast<byte, int>(turned.AsSpan());
        for (var row = 0; row < size.Height; row++)
        {
            for (var column = 0; column < size.Width; column++)
            {
                to[(column * size.Height) + size.Height - 1 - row] = from[(row * size.Width) + column];
            }
        }

        return (turned, new PixelSize(size.Height, size.Width));
    }
}

/// <summary>Prints a document as the server draws it on the usual printer of the computer. Nobody is asked here: the page does that before, and names the printer.</summary>
internal static class Printing
{
    private static IPrintSystem? _system;

    /// <summary>The usual printer; null: there is none.</summary>
    public static string? DefaultPrinter => Printers.DefaultPrinter;

    private static IPrintSystem Printers => _system ??= OperatingSystem.IsWindows() ? new WindowsPrinting() : new CupsPrinting();

    /// <summary>Sends the document to the usual printer; its name is the answer.</summary>
    /// <exception cref="BusinessException">There is no printer, the server did not give the pages, or the printer did not take them.</exception>
    public static async Task<string> PrintDocumentAsync(Guid id, CancellationToken ct = default)
    {
        var system = Printers;
        var printer = await Task.Run(() => system.DefaultPrinter, ct) ?? throw new BusinessException(NoPrinter);
        var title = DocumentService.RowOf(id) is { } row ? DocumentService.TitleOf(row) : T("Beleg", "Document");
        PrintJob job;
        if (system.TakesPdf)
        {
            var pdf = await DocumentService.PdfAsync(id, ct);
            job = new PrintJob(printer, title, [], pdf.Value?.Content ?? throw NotHere(pdf.State));
        }
        else
        {
            var pages = await DocumentService.PrintPagesAsync(id, ct);
            job = new PrintJob(printer, title, pages.Value?.Images ?? throw NotHere(pages.State), null);
        }

        try
        {
            await Task.Run(() => system.Print(job), ct);
        }
        catch (Exception exception) when (exception is not (BusinessException or OperationCanceledException))
        {
            Log.Error("A document was not printed", exception);
            throw new BusinessException(F("„{0}“ hat den Auftrag nicht angenommen.", "“{0}” did not take the job.", printer));
        }

        return printer;
    }

    /// <summary>What a page says when the computer has no usual printer.</summary>
    public static string NoPrinter => T("Auf diesem Computer ist kein Standarddrucker eingerichtet.", "This computer has no default printer.");

    /// <summary>Another printing system for the tests, the pictures and the self test; null: the one of the computer again.</summary>
    internal static void UseForTests(IPrintSystem? system) => _system = system;

    /// <summary>Whether the way to the printer works in this program (nothing of it was trimmed away), without one: a page is drawn into memory, or the program that prints is asked for. Prints nothing.</summary>
    internal static string Probe(byte[] page)
    {
        if (OperatingSystem.IsWindows())
        {
            return WindowsPrinting.Probe(page);
        }

        return File.Exists(CupsPrinting.Program) ? CupsPrinting.Program : throw new InvalidOperationException($"{CupsPrinting.Program} is not there");
    }

    private static BusinessException NotHere(AnswerState state) => new(state == AnswerState.Missing ? T("Der Server hat zu diesem Beleg nichts zu drucken.", "The server has nothing to print for this document.")
        : T("Zum Drucken braucht es den Server.", "Printing needs the server."));
}

/// <summary>
/// Windows: the pages go to the printer through GDI. <c>System.Drawing.Printing</c> would need a package of its own (System.Drawing.Common) and care when the program is trimmed; these few functions
/// of the system are what it calls inside, and the self test runs them in the published program.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed partial class WindowsPrinting : IPrintSystem
{
    private const int HorzRes = 8;
    private const int VertRes = 10;
    private const int LogPixelsX = 88;
    private const int LogPixelsY = 90;
    private const int PhysicalWidth = 110;
    private const int PhysicalHeight = 111;
    private const int PhysicalOffsetX = 112;
    private const int PhysicalOffsetY = 113;
    private const int Halftone = 4;
    private const uint SrcCopy = 0x00CC0020;

    public string? DefaultPrinter
    {
        get
        {
            var length = 0;
            _ = GetDefaultPrinter(null, ref length); // says how long the name is
            if (length <= 1)
            {
                return null;
            }

            var name = new ushort[length];
            return GetDefaultPrinter(name, ref length) ? new string(MemoryMarshal.Cast<ushort, char>(name.AsSpan(0, Math.Max(0, length - 1)))) : null;
        }
    }

    public bool TakesPdf => false;

    public void Print(PrintJob job)
    {
        var printer = CreateDC(null, job.Printer, null, 0);
        if (printer == 0)
        {
            throw new InvalidOperationException($"No device context (error {Marshal.GetLastPInvokeError()})");
        }

        var title = Marshal.StringToHGlobalUni(job.Title);
        try
        {
            var info = new DocInfo { Size = Marshal.SizeOf<DocInfo>(), Name = title };
            Demand(StartDoc(printer, in info) > 0, "StartDoc");
            try
            {
                foreach (var page in job.Pages)
                {
                    Demand(StartPage(printer) > 0, "StartPage");
                    Draw(printer, page);
                    Demand(EndPage(printer) > 0, "EndPage");
                }
            }
            catch
            {
                _ = AbortDoc(printer); // half a document is no document
                throw;
            }

            Demand(EndDoc(printer) > 0, "EndDoc");
        }
        finally
        {
            Marshal.FreeHGlobal(title);
            _ = DeleteDC(printer);
        }
    }

    /// <summary>The same drawing into memory, with every function that needs no printer.</summary>
    internal static string Probe(byte[] page)
    {
        var printer = new WindowsPrinting().DefaultPrinter; // there may be none on a build machine
        var memory = CreateCompatibleDC(0);
        Demand(memory != 0, "CreateCompatibleDC");
        try
        {
            Draw(memory, page);
        }
        finally
        {
            _ = DeleteDC(memory);
        }

        return printer is null ? "no default printer" : "a default printer";
    }

    /// <summary>
    /// A page in its own size on the paper: the picture is one of the whole sheet, and a printer begins to draw where it can. On other paper than the document was made for it becomes smaller, never
    /// larger and never cut. A page that lies across is turned when the sheet stands.
    /// </summary>
    private static void Draw(nint device, byte[] page)
    {
        var (pixels, size) = Decode(page);
        var (sheetWidth, sheetHeight) = (GetDeviceCaps(device, PhysicalWidth), GetDeviceCaps(device, PhysicalHeight));
        var (left, top) = (-GetDeviceCaps(device, PhysicalOffsetX), -GetDeviceCaps(device, PhysicalOffsetY));
        if (sheetWidth <= 0 || sheetHeight <= 0)
        {
            (sheetWidth, sheetHeight, left, top) = (GetDeviceCaps(device, HorzRes), GetDeviceCaps(device, VertRes), 0, 0); // no paper but a screen or memory
        }

        var (dotsAcross, dotsDown) = (GetDeviceCaps(device, LogPixelsX), GetDeviceCaps(device, LogPixelsY)); // some printers have more of them in one direction
        if (PrintPages.NeedsTurn((double)sheetWidth / Math.Max(1, dotsAcross), (double)sheetHeight / Math.Max(1, dotsDown), size.Width, size.Height))
        {
            (pixels, size) = PrintPages.Turn(pixels, size);
        }

        var (width, height) = ((double)size.Width / DocumentService.PrintDpi * dotsAcross, (double)size.Height / DocumentService.PrintDpi * dotsDown);
        var scale = Math.Min(1, Math.Min((sheetWidth + 1) / width, (sheetHeight + 1) / height));
        var header = new BitmapInfoHeader { Size = Marshal.SizeOf<BitmapInfoHeader>(), Width = size.Width, Height = -size.Height, Planes = 1, BitCount = 32 }; // a negative height: the first row is the top
        _ = SetStretchBltMode(device, Halftone);
        _ = SetBrushOrgEx(device, 0, 0, 0);
        Demand(StretchDIBits(device, left, top, (int)Math.Round(width * scale), (int)Math.Round(height * scale), 0, 0, size.Width, size.Height, pixels, in header, 0, SrcCopy) != 0, "StretchDIBits");
    }

    /// <summary>The picture as rows of blue, green, red and one byte that means nothing to GDI.</summary>
    private static (byte[] Pixels, PixelSize Size) Decode(byte[] page)
    {
        using var stream = new MemoryStream(page);
        using var picture = WriteableBitmap.Decode(stream);
        using var frame = picture.Lock();
        if (frame.Format != Avalonia.Platform.PixelFormat.Bgra8888)
        {
            using var copy = new WriteableBitmap(picture.PixelSize, picture.Dpi, Avalonia.Platform.PixelFormat.Bgra8888, Avalonia.Platform.AlphaFormat.Premul);
            using var target = copy.Lock();
            picture.CopyPixels(target, Avalonia.Platform.AlphaFormat.Premul);
            return Rows(target);
        }

        return Rows(frame);

        static (byte[], PixelSize) Rows(Avalonia.Platform.ILockedFramebuffer frame)
        {
            var pixels = new byte[frame.Size.Width * 4 * frame.Size.Height];
            for (var row = 0; row < frame.Size.Height; row++)
            {
                Marshal.Copy(frame.Address + (row * frame.RowBytes), pixels, row * frame.Size.Width * 4, frame.Size.Width * 4);
            }

            return (pixels, frame.Size);
        }
    }

    private static void Demand(bool isDone, string step)
    {
        if (!isDone)
        {
            throw PrintPages.FaultOf(step, Marshal.GetLastPInvokeError());
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DocInfo
    {
        public int Size;
        public nint Name;
        public nint Output;
        public nint DataType;
        public int Type;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public int Size;
        public int Width;
        public int Height;
        public short Planes;
        public short BitCount;
        public int Compression;
        public int SizeImage;
        public int XPelsPerMeter;
        public int YPelsPerMeter;
        public int ClrUsed;
        public int ClrImportant;
    }

    [LibraryImport("winspool.drv", EntryPoint = "GetDefaultPrinterW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetDefaultPrinter([Out] ushort[]? name, ref int length);

    [LibraryImport("gdi32.dll", EntryPoint = "CreateDCW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateDC(string? driver, string device, string? port, nint mode);

    [LibraryImport("gdi32.dll", SetLastError = true)]
    private static partial nint CreateCompatibleDC(nint device);

    [LibraryImport("gdi32.dll")]
    private static partial int DeleteDC(nint device);

    [LibraryImport("gdi32.dll")]
    private static partial int GetDeviceCaps(nint device, int index);

    [LibraryImport("gdi32.dll", EntryPoint = "StartDocW", SetLastError = true)]
    private static partial int StartDoc(nint device, in DocInfo info);

    [LibraryImport("gdi32.dll", SetLastError = true)]
    private static partial int StartPage(nint device);

    [LibraryImport("gdi32.dll", SetLastError = true)]
    private static partial int EndPage(nint device);

    [LibraryImport("gdi32.dll", SetLastError = true)]
    private static partial int EndDoc(nint device);

    [LibraryImport("gdi32.dll", SetLastError = true)]
    private static partial int AbortDoc(nint device);

    [LibraryImport("gdi32.dll")]
    private static partial int SetStretchBltMode(nint device, int mode);

    [LibraryImport("gdi32.dll")]
    private static partial int SetBrushOrgEx(nint device, int x, int y, nint before);

    [LibraryImport("gdi32.dll", SetLastError = true)]
    private static partial int StretchDIBits(nint device, int left, int top, int width, int height, int sourceLeft, int sourceTop, int sourceWidth, int sourceHeight, [In] byte[] pixels, in BitmapInfoHeader info,
        uint usage, uint operation);
}

/// <summary>macOS: its own printing system takes the PDF from the program every Mac has for it.</summary>
internal sealed class CupsPrinting : IPrintSystem
{
    internal const string Program = "/usr/bin/lpr";

    /// <summary>"system default destination: Brother_HL_L2350DW"; without one it says so in other words.</summary>
    public string? DefaultPrinter
    {
        get
        {
            try
            {
                return Run("/usr/bin/lpstat", ["-d"]).Split(':', 2) is [_, var name] && name.Trim() is { Length: > 0 } printer ? printer : null;
            }
            catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                Log.Info($"The default printer is not known: {exception.GetType().Name}");
                return null;
            }
        }
    }

    public bool TakesPdf => true;

    public void Print(PrintJob job)
    {
        var file = Path.Combine(Path.GetTempPath(), $"matbiz-{Guid.NewGuid():N}.pdf");
        try
        {
            File.WriteAllBytes(file, job.Pdf ?? throw new InvalidOperationException("No PDF to print"));
            Run(Program, ["-P", job.Printer, "-T", job.Title, file]); // it has read the file when it ends
        }
        finally
        {
            File.Delete(file);
        }
    }

    private static string Run(string program, IReadOnlyList<string> arguments)
    {
        var start = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        start.Environment["LC_ALL"] = "C"; // its words in the language they are read in here
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException($"{program} did not start");
        var error = process.StandardError.ReadToEndAsync();
        var said = process.StandardOutput.ReadToEnd();
        if (!process.WaitForExit(TimeSpan.FromSeconds(30)))
        {
            process.Kill();
            throw new InvalidOperationException($"{program} did not end");
        }

        return process.ExitCode == 0 ? said : throw new InvalidOperationException($"{program} ended with {process.ExitCode}: {error.GetAwaiter().GetResult().Trim()}");
    }
}
