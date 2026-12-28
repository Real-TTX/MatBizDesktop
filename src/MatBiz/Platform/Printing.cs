using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Media.Imaging;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;
using MatBiz.Domain.Documents;

namespace MatBiz.Platform;

/// <summary>What goes to a printer. On Windows it is the pictures of the pages, on macOS the PDF itself: its printing system reads that.</summary>
/// <param name="Printer">The printer.</param>
/// <param name="Title">What stands in the queue of the printer (the number of the document).</param>
/// <param name="Pages">A picture for each page; empty when there is a <paramref name="Pdf"/>.</param>
/// <param name="Pdf">The PDF; null: the pictures count.</param>
internal sealed record PrintJob(string Printer, string Title, IReadOnlyList<byte[]> Pages, byte[]? Pdf)
{
    /// <summary>The paper source, as the printer calls it; null: the printer decides.</summary>
    public string? Source { get; init; }

    public int Copies { get; init; } = 1;

    /// <summary>The dots of the <see cref="Pages"/> for each inch: that is how big they are.</summary>
    public int Dpi { get; init; } = DocumentService.PrintDpi;

    /// <summary>The size of the paper; null: the one the printer has.</summary>
    public PaperSize? Paper { get; init; }
}

/// <summary>A size in millimetres.</summary>
internal sealed record PaperSize(double Width, double Height);

/// <summary>A tray of a printer.</summary>
/// <param name="Key">What the printer calls it.</param>
/// <param name="Name">What a person reads.</param>
internal sealed record PaperSource(string Key, string Name);

/// <summary>Where a document goes; null for the printer: the usual one.</summary>
internal sealed record PrintOptions(string? Printer = null, string? Source = null, int Copies = 1)
{
    /// <summary>What the settings say about a type of document.</summary>
    public static PrintOptions Of(string type) => PrintSettings.Of(type) is var known ? new PrintOptions(known.Printer, known.Source, known.Copies) : new PrintOptions();
}

/// <summary>The printers of the computer; the tests put another one in its place and nothing is ever printed there.</summary>
internal interface IPrintSystem
{
    /// <summary>The printer the person set as the usual one; null: there is none.</summary>
    string? DefaultPrinter { get; }

    /// <summary>It takes the PDF as it is.</summary>
    bool TakesPdf { get; }

    /// <summary>The names of all printers.</summary>
    IReadOnlyList<string> Printers();

    /// <summary>The trays of a printer; none when it does not tell.</summary>
    IReadOnlyList<PaperSource> SourcesOf(string printer);

    /// <summary>How many dots a printer makes on an inch; 0 when it does not tell.</summary>
    int DpiOf(string printer);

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
    public Exception? Fault { get; set; }

    /// <summary>The printers of the computer beside the usual one.</summary>
    public IReadOnlyList<string> Others { get; init; } = [];

    public IReadOnlyList<PaperSource> Sources { get; init; } = [];

    public int Dpi { get; init; } = 300;

    public IReadOnlyList<string> Printers() => name is null ? Others : [name, .. Others];

    public IReadOnlyList<PaperSource> SourcesOf(string printer) => Sources;

    public int DpiOf(string printer) => Dpi;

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

    /// <summary>So many letters has the name of a tray (DC_BINNAMES).</summary>
    internal const int BinName = 24;

    // where the wishes stand in a DEVMODEW, and the bits that say they are meant
    private const int Fields = 72;
    private const int PaperKind = 78;
    private const int PaperLength = 80;
    private const int PaperWidth = 82;
    private const int CopyCount = 86;
    private const int DefaultSource = 88;
    private const int Collate = 100;
    private const short OwnPaper = 256;

    /// <summary>The names in what EnumPrinters answers at level 4: for each printer the address of its name, the one of its server and a number.</summary>
    public static IReadOnlyList<string> NamesIn(nint room, int count) =>
        [.. Enumerable.Range(0, count).Select(printer => Marshal.PtrToStringUni(Marshal.ReadIntPtr(room, printer * 3 * IntPtr.Size))).OfType<string>().Where(name => name.Length > 0)];

    /// <summary>The trays with their names, each in a field of <see cref="BinName"/> letters.</summary>
    public static IReadOnlyList<PaperSource> SourcesIn(ushort[] numbers, ushort[] names) =>
        [.. numbers.Select((number, place) => new PaperSource(number.ToString(CultureInfo.InvariantCulture), NameAt(names, place)) is { Name.Length: > 0 } source ? source
            : new PaperSource(number.ToString(CultureInfo.InvariantCulture), number.ToString(CultureInfo.InvariantCulture)))];

    /// <summary>Writes the wishes of a job into the settings of a printer (DEVMODEW).</summary>
    public static void Wish(byte[] mode, string? source, int copies, PaperSize? paper)
    {
        ArgumentNullException.ThrowIfNull(mode);
        var fields = BitConverter.ToUInt32(mode, Fields);
        if (short.TryParse(source, NumberStyles.Integer, CultureInfo.InvariantCulture, out var bin) || (ushort.TryParse(source, NumberStyles.Integer, CultureInfo.InvariantCulture, out var high) && (bin = (short)high) != 0))
        {
            Write(DefaultSource, bin, 0x200);
        }

        if (copies > 1)
        {
            Write(CopyCount, (short)copies, 0x100);
            Write(Collate, 1, 0x8000); // a document as a whole, and then once more
        }

        if (paper is not null)
        {
            Write(PaperKind, OwnPaper, 0x2);
            Write(PaperLength, (short)Math.Round(paper.Height * 10), 0x4);
            Write(PaperWidth, (short)Math.Round(paper.Width * 10), 0x8);
        }

        BitConverter.TryWriteBytes(mode.AsSpan(Fields), fields);

        void Write(int place, short value, uint field)
        {
            BitConverter.TryWriteBytes(mode.AsSpan(place), value);
            fields |= field;
        }
    }

    private static string NameAt(ushort[] names, int place)
    {
        var letters = MemoryMarshal.Cast<ushort, char>(names.AsSpan(place * BinName, BinName));
        var end = letters.IndexOf('\0');
        return new string(end < 0 ? letters : letters[..end]).Trim();
    }

    /// <summary>The picture as rows of blue, green, red and one byte that means nothing to GDI.</summary>
    public static (byte[] Pixels, PixelSize Size) Decode(byte[] page)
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

/// <summary>
/// Prints a document as the server draws it, or pictures of labels, on a printer of the computer. Nobody is asked here: that does the page, when no printer is chosen in the settings.
/// </summary>
internal static class Printing
{
    private static IPrintSystem? _system;

    /// <summary>The usual printer; null: there is none.</summary>
    public static string? DefaultPrinter => Printers.DefaultPrinter;

    private static IPrintSystem Printers => _system ??= OperatingSystem.IsWindows() ? new WindowsPrinting() : new CupsPrinting();

    /// <summary>The labels are drawn finer than this on no printer.</summary>
    private const int FinestDpi = 600;

    /// <summary>The printers of labels with the fewest dots. Whatever is drawn for them other printers can print as well, only not the other way round.</summary>
    internal const int CoarsestDpi = 203;

    /// <summary>The names of the printers, in the order of the alphabet; none when the system does not tell.</summary>
    public static IReadOnlyList<string> Names() => Quietly(() => Printers.Printers(), "The printers") is { } names ? [.. names.Distinct().Order(StringComparer.CurrentCultureIgnoreCase)] : [];

    /// <summary>The trays of a printer; none when it does not tell.</summary>
    public static IReadOnlyList<PaperSource> SourcesOf(string printer) => Quietly(() => Printers.SourcesOf(printer), "The paper sources") ?? [];

    /// <summary>The dots for an inch the pictures for a printer are drawn with: its own, so that every bar ends where one of its dots does. One that does not tell is taken for the coarsest there is.</summary>
    public static int DpiOf(string printer)
    {
        var own = Quietly(() => (int?)Printers.DpiOf(printer), "The dots of a printer") is { } dpi and >= 100 ? dpi : CoarsestDpi;
        var share = 1;
        while (own / share > FinestDpi)
        {
            share++;
        }

        return own / share;
    }

    /// <summary>This computer can print this type: Windows gets the pictures of the pages, and the server draws none of a delivery note.</summary>
    public static bool CanPrint(string type) => Printers.TakesPdf || DocumentKinds.Find(type) is { HasPrices: true };

    /// <summary>
    /// A document as a job for the <see cref="PrintQueue"/>. It belongs to the company that is open now: once another one is, it is not printed.
    /// </summary>
    /// <param name="id">The document.</param>
    /// <param name="options">Where somebody just sent it; null: where the settings say when it is its turn, so one that is printed again goes to the printer that was chosen meanwhile.</param>
    public static PrintTask TaskOf(Guid id, PrintOptions? options = null)
    {
        var (type, connection, company) = (DocumentService.RowOf(id)?.TypeId, Session.ConnectionId, Session.Company?.Id);
        return TaskOf(id, type, connection, company, options, type is not null && connection is { } known && company is { } open ? new PrintNote(known, open, type, id) : null);
    }

    /// <summary>What was not printed when the program ended the last time stands above the pages again. A connection that is gone takes its documents with it.</summary>
    public static void Restore() => PrintQueue.Restore(note => ConnectionService.Find(note.Connection) is null ? null : TaskOf(note.Document, note.Type, note.Connection, note.Company, null, note));

    private static PrintTask TaskOf(Guid id, string? type, Guid? connection, Guid? company, PrintOptions? options, PrintNote? note)
    {
        var title = DocumentService.RowOf(id) is null && type is not null ? DocumentService.NameOf(type, DocumentKind.Regular) : TitleOf(id); // its number is known only in its company
        return new PrintTask(title, id, PrintAsync) { Note = note, TitleNow = () => DocumentService.RowOf(id) is { } row ? DocumentService.TitleOf(row) : title };

        Task PrintAsync(CancellationToken ct) => Session.Company is null ? throw NotHere(AnswerState.NotReached)
            : (Session.ConnectionId, Session.Company?.Id) != (connection, company) ? throw new BusinessException(T("Der Beleg gehört zu einer anderen Firma.", "The document belongs to another company."))
            : PrintDocumentAsync(id, options ?? (type is null ? null : PrintOptions.Of(type)), ct);
    }

    /// <summary>
    /// "Beim Ausstellen drucken": hands a document that was just issued to the queue, when the settings say so. Nothing that goes wrong there changes the document. The page and <see cref="IssueWatch"/>
    /// may both hear the yes to the same attempt: only the first one prints. The job belongs to the company the attempt was made for, whatever is open by now.
    /// </summary>
    public static void AfterIssue(string type, Guid id, WriteAttempt attempt)
    {
        ArgumentNullException.ThrowIfNull(attempt);
        if (attempt.Claim() && attempt.Home is var (connection, company) && PrintSettings.Of(type) is { WhenIssued: true, Printer: not null } && CanPrint(type))
        {
            PrintQueue.Enqueue(TaskOf(id, type, connection, company, null, new PrintNote(connection, company, type, id)));
        }
    }

    /// <summary>Sends the document to a printer; its name is the answer.</summary>
    /// <exception cref="BusinessException">There is no printer, the server did not give the pages, or the printer did not take them.</exception>
    public static async Task<string> PrintDocumentAsync(Guid id, PrintOptions? options = null, CancellationToken ct = default)
    {
        var system = Printers;
        var printer = options?.Printer ?? await Task.Run(() => system.DefaultPrinter, ct) ?? throw new BusinessException(NoPrinter);
        var title = TitleOf(id);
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

        await SendAsync(system, job with { Source = options?.Source, Copies = Math.Max(1, options?.Copies ?? 1) }, ct);
        return printer;
    }

    /// <summary>Sends pictures to a printer, each on a sheet of its own size.</summary>
    /// <param name="title">What stands in the queue of the printer.</param>
    /// <param name="images">The pictures (PNG).</param>
    /// <param name="printer">The printer.</param>
    /// <param name="size">The size of a sheet.</param>
    /// <param name="dpi">The dots of the pictures for each inch.</param>
    /// <param name="ct">Ends the waiting.</param>
    /// <exception cref="BusinessException">The printer did not take them.</exception>
    public static Task PrintImagesAsync(string title, IReadOnlyList<byte[]> images, string printer, PaperSize size, int dpi, CancellationToken ct = default) =>
        SendAsync(Printers, new PrintJob(printer, title, images, null) { Paper = size, Dpi = dpi }, ct);

    private static async Task SendAsync(IPrintSystem system, PrintJob job, CancellationToken ct)
    {
        try
        {
            await Task.Run(() => system.Print(job), ct);
        }
        catch (Exception exception) when (exception is not (BusinessException or OperationCanceledException))
        {
            Log.Error("A job was not printed", exception);
            throw new BusinessException(F("„{0}“ hat den Auftrag nicht angenommen.", "“{0}” did not take the job.", job.Printer));
        }
    }

    private static string TitleOf(Guid id) => DocumentService.RowOf(id) is { } row ? DocumentService.TitleOf(row) : T("Beleg", "Document");

    /// <summary>What the printing system says about itself is good to know and nothing to fail at.</summary>
    private static TAnswer? Quietly<TAnswer>(Func<TAnswer> ask, string what)
    {
        try
        {
            return ask();
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Log.Info($"{what} are not known: {exception.GetType().Name}");
            return default;
        }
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
    private const int LocalPrinters = 2;
    private const int ConnectedPrinters = 4;
    private const ushort BinNumbers = 6;
    private const ushort BinNames = 12;
    private const ushort MostCopies = 18;
    private const int InBuffer = 8;
    private const int OutBuffer = 2;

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

    public IReadOnlyList<string> Printers()
    {
        _ = EnumPrinters(LocalPrinters | ConnectedPrinters, null, 4, 0, 0, out var size, out _); // says how much room the names need
        if (size <= 0)
        {
            return [];
        }

        var room = Marshal.AllocHGlobal(size); // the names stand behind the rows, and the rows point at them: nothing may move
        try
        {
            Demand(EnumPrinters(LocalPrinters | ConnectedPrinters, null, 4, room, size, out _, out var count), "EnumPrinters");
            return PrintPages.NamesIn(room, count);
        }
        finally
        {
            Marshal.FreeHGlobal(room);
        }
    }

    public IReadOnlyList<PaperSource> SourcesOf(string printer)
    {
        var count = DeviceCapabilities(printer, null, BinNumbers, null, 0);
        if (count <= 0)
        {
            return [];
        }

        var (numbers, names) = (new ushort[count], new ushort[count * PrintPages.BinName]);
        return DeviceCapabilities(printer, null, BinNumbers, numbers, 0) == count && DeviceCapabilities(printer, null, BinNames, names, 0) == count ? PrintPages.SourcesIn(numbers, names) : [];
    }

    public int DpiOf(string printer)
    {
        var device = CreateDC(null, printer, null, null);
        if (device == 0)
        {
            return 0;
        }

        try
        {
            return GetDeviceCaps(device, LogPixelsX);
        }
        finally
        {
            _ = DeleteDC(device);
        }
    }

    public void Print(PrintJob job)
    {
        // a printer that makes several copies by itself gets the document once
        var isCopying = job.Copies == 1 || DeviceCapabilities(job.Printer, null, MostCopies, null, 0) >= job.Copies;
        var wishes = WishesOf(job, isCopying ? job.Copies : 1);
        for (var copy = isCopying ? job.Copies : 1; copy <= job.Copies; copy++)
        {
            PrintOnce(job, wishes);
        }
    }

    /// <summary>The settings of the printer with the wishes of the job in them; null: it stays as it is set up.</summary>
    private static byte[]? WishesOf(PrintJob job, int copies)
    {
        if (job.Source is null && copies == 1 && job.Paper is null)
        {
            return null;
        }

        Demand(OpenPrinter(job.Printer, out var printer, 0), "OpenPrinter");
        try
        {
            var size = DocumentProperties(0, printer, job.Printer, null, null, 0);
            Demand(size > 0, "DocumentProperties");
            var mode = new byte[size];
            Demand(DocumentProperties(0, printer, job.Printer, mode, null, OutBuffer) >= 0, "DocumentProperties");
            PrintPages.Wish(mode, job.Source, copies, job.Paper);
            Demand(DocumentProperties(0, printer, job.Printer, mode, mode, InBuffer | OutBuffer) >= 0, "DocumentProperties"); // the driver takes what it can
            return mode;
        }
        finally
        {
            _ = ClosePrinter(printer);
        }
    }

    private static void PrintOnce(PrintJob job, byte[]? wishes)
    {
        var printer = CreateDC(null, job.Printer, null, wishes);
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
                    Draw(printer, page, job.Dpi);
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
            Draw(memory, page, DocumentService.PrintDpi);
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
    private static void Draw(nint device, byte[] page, int dpi)
    {
        var (pixels, size) = PrintPages.Decode(page);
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

        var (width, height) = ((double)size.Width / dpi * dotsAcross, (double)size.Height / dpi * dotsDown);
        var scale = Math.Min(1, Math.Min((sheetWidth + 1) / width, (sheetHeight + 1) / height));
        var header = new BitmapInfoHeader { Size = Marshal.SizeOf<BitmapInfoHeader>(), Width = size.Width, Height = -size.Height, Planes = 1, BitCount = 32 }; // a negative height: the first row is the top
        _ = SetStretchBltMode(device, Halftone);
        _ = SetBrushOrgEx(device, 0, 0, 0);
        Demand(StretchDIBits(device, left, top, (int)Math.Round(width * scale), (int)Math.Round(height * scale), 0, 0, size.Width, size.Height, pixels, in header, 0, SrcCopy) != 0, "StretchDIBits");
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

    [LibraryImport("winspool.drv", EntryPoint = "EnumPrintersW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EnumPrinters(int flags, string? name, int level, nint room, int size, out int needed, out int count);

    [LibraryImport("winspool.drv", EntryPoint = "DeviceCapabilitiesW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial int DeviceCapabilities(string device, string? port, ushort what, [Out] ushort[]? answer, nint mode);

    [LibraryImport("winspool.drv", EntryPoint = "OpenPrinterW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool OpenPrinter(string name, out nint printer, nint defaults);

    [LibraryImport("winspool.drv", SetLastError = true)]
    private static partial int ClosePrinter(nint printer);

    [LibraryImport("winspool.drv", EntryPoint = "DocumentPropertiesW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial int DocumentProperties(nint window, nint printer, string device, [In, Out] byte[]? output, [In] byte[]? input, int mode);

    [LibraryImport("gdi32.dll", EntryPoint = "CreateDCW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateDC(string? driver, string device, string? port, [In] byte[]? mode);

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

/// <summary>Pictures as a PDF, one to a page of its size: what the printing system of macOS reads. Grey, for a printer of labels has one colour.</summary>
internal static class PicturePdf
{
    /// <summary>Writes the pictures into a file. One after the other is unpacked, and one that comes several times (so many labels of an item) stands in it once.</summary>
    /// <param name="pictures">The pictures (PNG), one for each page; the same picture is the same array.</param>
    /// <param name="dpi">Their dots for each inch.</param>
    /// <param name="file">Where they go.</param>
    public static void Write(IReadOnlyList<byte[]> pictures, int dpi, Stream file)
    {
        ArgumentNullException.ThrowIfNull(pictures);
        ArgumentNullException.ThrowIfNull(file);
        var places = new List<long>();
        var start = file.Position;
        var drawn = new Dictionary<byte[], (int Place, int Content, string Width, string Height)>(ReferenceEqualityComparer.Instance);
        var kinds = pictures.Distinct(ReferenceEqualityComparer.Instance).Cast<byte[]>().ToList();
        var firstPage = 3 + (kinds.Count * 2);
        Write("%PDF-1.4\n");
        Begin("<< /Type /Catalog /Pages 2 0 R >>");
        Begin($"<< /Type /Pages /Count {pictures.Count} /Kids [{string.Join(' ', pictures.Select((_, page) => $"{firstPage + page} 0 R"))}] >>");
        foreach (var picture in kinds)
        {
            var (pixels, size) = PrintPages.Decode(picture);
            var (width, height) = (Points(size.Width), Points(size.Height));
            Stream($"/Type /XObject /Subtype /Image /Width {size.Width} /Height {size.Height} /ColorSpace /DeviceGray /BitsPerComponent 8 /Filter /FlateDecode ", Packed(pixels));
            Stream("", Encoding.ASCII.GetBytes($"{width} 0 0 {height} 0 0 cm /P Do"));
            drawn[picture] = (places.Count - 1, places.Count, width, height);
        }

        foreach (var picture in pictures)
        {
            var (place, content, width, height) = drawn[picture];
            Begin($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {width} {height}] /Contents {content} 0 R /Resources << /XObject << /P {place} 0 R >> >> >>");
        }

        var table = file.Position - start;
        Write($"xref\n0 {places.Count + 1}\n0000000000 65535 f \n");
        foreach (var place in places)
        {
            Write($"{place:0000000000} 00000 n \n");
        }

        Write($"trailer\n<< /Size {places.Count + 1} /Root 1 0 R >>\nstartxref\n{table}\n%%EOF\n");

        string Points(int dots) => (dots * 72d / dpi).ToString("0.###", CultureInfo.InvariantCulture);

        void Write(string text) => file.Write(Encoding.ASCII.GetBytes(text));

        void Begin(string content)
        {
            places.Add(file.Position - start);
            Write($"{places.Count} 0 obj\n{content}\nendobj\n");
        }

        void Stream(string head, byte[] content)
        {
            places.Add(file.Position - start);
            Write($"{places.Count} 0 obj\n<< {head}/Length {content.Length} >>\nstream\n");
            file.Write(content);
            Write("\nendstream\nendobj\n");
        }
    }

    private static byte[] Packed(byte[] pixels)
    {
        var grey = new byte[pixels.Length / 4];
        for (var dot = 0; dot < grey.Length; dot++)
        {
            grey[dot] = (byte)(((pixels[(dot * 4) + 2] * 299) + (pixels[(dot * 4) + 1] * 587) + (pixels[dot * 4] * 114)) / 1000);
        }

        using var packed = new MemoryStream();
        using (var way = new ZLibStream(packed, CompressionLevel.Optimal, leaveOpen: true))
        {
            way.Write(grey);
        }

        return packed.ToArray();
    }
}

/// <summary>macOS: its own printing system takes the PDF from the program every Mac has for it.</summary>
internal sealed class CupsPrinting : IPrintSystem
{
    internal const string Program = "/usr/bin/lpr";

    /// <summary>So long a question to the printing system may take: a page waits for it.</summary>
    private static readonly TimeSpan Asking = TimeSpan.FromSeconds(15);

    /// <summary>So long it may take to hand over a document: a print server far away reads a large file slowly, and one that is given up too early would be printed twice.</summary>
    private static readonly TimeSpan Sending = TimeSpan.FromMinutes(5);

    /// <summary>"system default destination: Brother_HL_L2350DW"; without one it says so in other words.</summary>
    public string? DefaultPrinter
    {
        get
        {
            try
            {
                return Run("/usr/bin/lpstat", ["-d"], Asking).Split(':', 2) is [_, var name] && name.Trim() is { Length: > 0 } printer ? printer : null;
            }
            catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                Log.Info($"The default printer is not known: {exception.GetType().Name}");
                return null;
            }
        }
    }

    public bool TakesPdf => true;

    public IReadOnlyList<string> Printers()
    {
        try
        {
            return NamesIn(Run("/usr/bin/lpstat", ["-a"], Asking));
        }
        catch (InvalidOperationException exception)
        {
            Log.Info($"No printer is known: {exception.GetType().Name}"); // without one it ends with an error
            return [];
        }
    }

    public IReadOnlyList<PaperSource> SourcesOf(string printer) => SourcesIn(Run("/usr/bin/lpoptions", ["-p", printer, "-l"], Asking));

    /// <summary>The system turns a PDF into dots itself, but a bar that ends between two of them is read badly: so the labels are drawn with the dots the printer has.</summary>
    public int DpiOf(string printer) => DpiIn(Run("/usr/bin/lpoptions", ["-p", printer, "-l"], Asking));

    public void Print(PrintJob job)
    {
        var file = Path.Combine(Path.GetTempPath(), $"matbiz-{Guid.NewGuid():N}.pdf");
        try
        {
            if (job.Pdf is { } pdf)
            {
                File.WriteAllBytes(file, pdf);
            }
            else
            {
                using var stream = File.Create(file);
                PicturePdf.Write(job.Pages, job.Dpi, stream);
            }

            Run(Program, [.. ArgumentsOf(job), file], Sending); // it has read the file when it ends
        }
        finally
        {
            File.Delete(file);
        }
    }

    /// <summary>"Brother_HL_L2350DW accepting requests since …", a line for each printer.</summary>
    internal static IReadOnlyList<string> NamesIn(string said) => [.. said.Split('\n').Select(line => line.Split(' ', 2)[0].Trim()).Where(name => name.Length > 0)];

    /// <summary>"InputSlot/Media Source: *Auto Tray1 Manual": the star stands before the usual one.</summary>
    internal static IReadOnlyList<PaperSource> SourcesIn(string said) => said.Split('\n').FirstOrDefault(line => line.StartsWith("InputSlot", StringComparison.Ordinal)) is { } line && line.Split(':', 2) is [_, var slots]
        ? [.. slots.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(slot => slot.Trim().TrimStart('*')).Where(slot => slot.Length > 0).Select(slot => new PaperSource(slot, slot))] : [];

    /// <summary>"Resolution/Output Resolution: 150dpi *203dpi 300x600dpi": the star stands before the one it prints with, and the first number is the one across. 0: it does not say.</summary>
    internal static int DpiIn(string said)
    {
        var line = said.Split('\n').FirstOrDefault(line => line.Split('/', ':')[0].Trim() is "Resolution" or "PrintResolution" or "HPResolution");
        var chosen = line?.Split(':', 2).ElementAtOrDefault(1)?.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(word => word.Trim()).FirstOrDefault(word => word.StartsWith('*'));
        var digits = chosen is null ? "" : string.Concat(chosen.Skip(1).TakeWhile(char.IsAsciiDigit));
        return chosen?.EndsWith("dpi", StringComparison.OrdinalIgnoreCase) == true && int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var dpi) ? dpi : 0;
    }

    internal static IReadOnlyList<string> ArgumentsOf(PrintJob job)
    {
        List<string> arguments = ["-P", job.Printer, "-T", job.Title];
        if (job.Copies > 1)
        {
            arguments.AddRange(["-#", job.Copies.ToString(CultureInfo.InvariantCulture), "-o", "collate=true"]);
        }

        if (job.Source is { } source)
        {
            arguments.AddRange(["-o", $"InputSlot={source}"]);
        }

        if (job.Paper is { } paper)
        {
            arguments.AddRange(["-o", string.Create(CultureInfo.InvariantCulture, $"media=Custom.{paper.Width:0.##}x{paper.Height:0.##}mm"), "-o", "print-scaling=none"]);
        }

        return arguments;
    }

    /// <summary>Runs a program to its end and returns what it said. One that does not end within <paramref name="limit"/> is ended: everything behind it in the queue waits for it.</summary>
    /// <exception cref="InvalidOperationException">It did not start, did not end in time or ended with an error.</exception>
    internal static string Run(string program, IReadOnlyList<string> arguments, TimeSpan limit)
    {
        var start = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        start.Environment["LC_ALL"] = "C"; // its words in the language they are read in here
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException($"{program} did not start");
        var (said, error) = (process.StandardOutput.ReadToEndAsync(), process.StandardError.ReadToEndAsync()); // both beside the waiting: one that hangs never closes them
        if (!process.WaitForExit(limit))
        {
            process.Kill(entireProcessTree: true);
            throw new InvalidOperationException($"{program} did not end");
        }

        return process.ExitCode == 0 ? said.GetAwaiter().GetResult() : throw new InvalidOperationException($"{program} ended with {process.ExitCode}: {error.GetAwaiter().GetResult().Trim()}");
    }
}
