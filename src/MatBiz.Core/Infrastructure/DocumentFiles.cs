using System.Globalization;

namespace MatBiz.Core.Infrastructure;

/// <summary>
/// The PDF files and the pictures of the pages of issued documents on this computer, for reading without the server. A name is the id and the revision of the document
/// (<c>&lt;id&gt;-&lt;revision&gt;.pdf</c>, <c>&lt;id&gt;-&lt;revision&gt;-p2of3.png</c>), so a newer state never shows an older file. The folder lies beside the cache of its company and goes with it. A
/// draft never comes here.
/// </summary>
internal static class DocumentFiles
{
    private static readonly Lock Gate = new();

    /// <summary>The PDF of a document in a state; null: it is not here. Without a revision the newest one there is.</summary>
    public static byte[]? Pdf(string? folder, Guid id, long? revision) => Read(Newest(folder, id, revision, "", ".pdf"));

    /// <summary>The picture of a page and the number of pages; null: it is not here.</summary>
    public static (byte[] Image, int Pages)? Page(string? folder, Guid id, long? revision, int page)
    {
        var path = Newest(folder, id, revision, string.Create(CultureInfo.InvariantCulture, $"-p{page}of*"), ".png");
        return path is not null && int.TryParse(Path.GetFileNameWithoutExtension(path).Split("of")[^1], out var pages) && Read(path) is { } image ? (image, pages) : null;
    }

    public static void KeepPdf(string? folder, Guid id, long revision, byte[] content) => Keep(folder, id, revision, "", ".pdf", content);

    public static void KeepPage(string? folder, Guid id, long revision, int page, int pages, byte[] content) =>
        Keep(folder, id, revision, string.Create(CultureInfo.InvariantCulture, $"-p{page}of{pages}"), ".png", content);

    /// <summary>A file for the program of the system that shows PDF files, under the name the server gave it. It is a copy: that program may keep it open or change it.</summary>
    public static string ForOpening(string fileName, byte[] content)
    {
        var folder = Path.Combine(OpenedDirectory, Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(folder);
        var name = string.Concat(Path.GetFileName(fileName).Split(Path.GetInvalidFileNameChars()));
        var path = Path.Combine(folder, name.Length == 0 ? "MatBiz.pdf" : name);
        File.WriteAllBytes(path, content);
        return path;
    }

    /// <summary>Deletes the files of every document that is not among the <paramref name="known"/> ones: the server has none of them any more, or does not show them to this person.</summary>
    public static void DeleteOthers(string? folder, IReadOnlySet<Guid> known)
    {
        try
        {
            lock (Gate)
            {
                foreach (var file in folder is not null && Directory.Exists(folder) ? Directory.EnumerateFiles(folder).ToList() : [])
                {
                    if (!Guid.TryParse(Path.GetFileName(file).AsSpan(0, Math.Min(36, Path.GetFileName(file).Length)), out var id) || !known.Contains(id))
                    {
                        File.Delete(file);
                    }
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Info($"A file of a document that is gone could not be deleted yet: {exception.GetType().Name}");
        }
    }

    /// <summary>Deletes what was handed to other programs: at the start what an earlier one left, and with a connection. One of them may still have it open, that one goes the next time.</summary>
    public static void DeleteOpened()
    {
        foreach (var folder in Folders())
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Log.Info($"A file that was opened could not be deleted yet: {exception.GetType().Name}");
            }
        }

        static IReadOnlyList<string> Folders()
        {
            try
            {
                return Directory.Exists(OpenedDirectory) ? Directory.GetDirectories(OpenedDirectory) : [];
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return [];
            }
        }
    }

    private static string OpenedDirectory => Path.Combine(AppPaths.DataDirectory, "opened");

    private static string? Newest(string? folder, Guid id, long? revision, string part, string extension)
    {
        try
        {
            var start = id.ToString("D") + "-";
            return folder is null || !Directory.Exists(folder)
                ? null
                : Directory.EnumerateFiles(folder, start + (revision?.ToString(CultureInfo.InvariantCulture) ?? "*") + part + extension)
                    .Select(path => (Path: path, Revision: long.TryParse(Path.GetFileNameWithoutExtension(path)[start.Length..].Split('-')[0], out var found) ? found : -1))
                    .Where(file => file.Revision >= 0 && (part.Length > 0 || !Path.GetFileNameWithoutExtension(file.Path)[start.Length..].Contains('-'))).OrderByDescending(file => file.Revision)
                    .Select(file => file.Path).FirstOrDefault();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static byte[]? Read(string? path)
    {
        try
        {
            return path is null ? null : File.ReadAllBytes(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null; // deleted meanwhile, or locked: the server has it
        }
    }

    /// <summary>Writes a file whole or not at all, and takes away the older states of it. When the disk does not take it, the document is only not here without the server.</summary>
    private static void Keep(string? folder, Guid id, long revision, string part, string extension, byte[] content)
    {
        if (folder is null)
        {
            return;
        }

        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(folder);
                var path = Path.Combine(folder, string.Create(CultureInfo.InvariantCulture, $"{id:D}-{revision}{part}{extension}"));
                File.WriteAllBytes(path + ".part", content);
                File.Move(path + ".part", path, overwrite: true);
                foreach (var old in Directory.EnumerateFiles(folder, $"{id:D}-*{extension}")
                             .Where(file => long.TryParse(Path.GetFileNameWithoutExtension(file)[37..].Split('-')[0], out var found) && found < revision).ToList())
                {
                    File.Delete(old);
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Info($"A document could not be kept for reading without the server: {exception.GetType().Name}");
        }
    }
}
