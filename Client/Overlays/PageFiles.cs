using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace SatelliteOverlay.Client.Overlays;

/// <summary>
/// The files Satellite's page saves and opens in the flyout (Export and Import of its settings), kept in the player's
/// Downloads folder, where a browser puts them.
/// </summary>
/// <remarks>
/// <para>
/// In a browser, Export downloads <c>satellite-settings.json</c> and Import opens the browser's file picker. In the flyout
/// WebOverlay blocks a page's downloads, and a file picker would be a window of its own over the game, taking the
/// keyboard from it. So adapter-panel.js asks the mod over the flyout's requests instead: <c>save-file</c> (the name, a
/// newline, the text), <c>list-files</c> and <c>open-file</c> (a name), each answered in JSON, with <c>error</c> when it
/// failed. The same folder as a browser's means a file saved from Satellite in a browser opens in the flyout too, and
/// the other way around.
/// </para>
/// <para>
/// Only .json files of at most 4 MB, and only in that one folder: what the page sends is a name, never a path. No Unity
/// or BepInEx types, so the browser checks' test host compiles it too.
/// </para>
/// </remarks>
internal sealed class PageFiles
{
    private const long MaxBytes = 4L * 1024 * 1024;
    private const int MaxListed = 50;
    private static readonly Encoding Utf8 = new UTF8Encoding(false);

    // Windows' device names, which no file can have (CON.json is the console, also with an extension).
    private static readonly string[] Devices =
    {
        "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    private readonly string folder;
    private readonly Action<string> info;
    private readonly Action<string> warn;

    internal PageFiles(string folder, Action<string> info, Action<string> warn)
    {
        this.folder = folder;
        this.info = info;
        this.warn = warn;
    }

    /// <summary>The player's Downloads folder, also when they moved it.</summary>
    internal static string DownloadsFolder()
    {
        try
        {
            var downloads = new Guid("374DE290-123F-4565-9164-39C4925E467B");
            int result = SHGetKnownFolderPath(ref downloads, 0, IntPtr.Zero, out IntPtr path);
            try
            {
                if (result == 0 && path != IntPtr.Zero)
                    return Marshal.PtrToStringUni(path);
            }
            finally
            {
                // freed whether the call succeeded or not
                if (path != IntPtr.Zero)
                    Marshal.FreeCoTaskMem(path);
            }
        }
        catch (Exception)
        {
            // no shell32 to ask: the usual place
        }

        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }

    /// <summary><c>save-file</c>: "name\ntext". Never over a file already there: "name (1).json", as a browser does.</summary>
    internal string Save(string payload)
    {
        int newline = payload?.IndexOf('\n') ?? -1;
        if (newline < 0)
            return Error("nothing to save");
        string name = CleanName(payload.Substring(0, newline));
        if (name == null)
            return Error("only .json files can be saved");
        string text = payload.Substring(newline + 1);
        if (Utf8.GetByteCount(text) > MaxBytes)
            return Error("the file is over 4 MB");
        try
        {
            Directory.CreateDirectory(folder);
            string stem = Path.GetFileNameWithoutExtension(name);
            string extension = Path.GetExtension(name);
            for (int n = 0; n < 1000; n++)
            {
                string path = Path.Combine(folder, n == 0 ? name : $"{stem} ({n}){extension}");
                if (File.Exists(path))
                    continue;
                try
                {
                    // CreateNew: a file that appeared meanwhile is never written over
                    using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
                    using (var writer = new StreamWriter(stream, Utf8))
                        writer.Write(text);
                }
                catch (IOException) when (File.Exists(path))
                {
                    continue;
                }

                info("saved " + path);
                return "{\"path\":" + Json.String(path) + "}";
            }

            return Error("there are a thousand files of that name already");
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            return Error(ex.Message);
        }
    }

    /// <summary><c>list-files</c>: the folder and its .json files, newest first.</summary>
    internal string List()
    {
        var json = new StringBuilder("{\"folder\":").Append(Json.String(folder)).Append(",\"files\":[");
        try
        {
            if (Directory.Exists(folder))
            {
                bool first = true;
                foreach (
                    FileInfo file in new DirectoryInfo(folder)
                        .GetFiles("*.json")
                        // (the pattern alone also finds short 8.3 names' matches)
                        .Where(f => CleanName(f.Name) == f.Name)
                        .OrderByDescending(f => f.LastWriteTimeUtc)
                        .Take(MaxListed)
                )
                {
                    if (!first)
                        json.Append(',');
                    first = false;
                    json.Append("{\"name\":")
                        .Append(Json.String(file.Name))
                        .Append(",\"time\":")
                        .Append(new DateTimeOffset(file.LastWriteTimeUtc).ToUnixTimeMilliseconds())
                        .Append(",\"size\":")
                        .Append(file.Length)
                        .Append('}');
                }
            }
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            return Error(ex.Message);
        }

        return json.Append("]}").ToString();
    }

    /// <summary><c>open-file</c>: a name from the list; its text.</summary>
    internal string Open(string payload)
    {
        string name = CleanName(payload ?? "");
        if (name == null || name != payload)
            return Error("only .json files of the Downloads folder can be opened");
        string path = Path.Combine(folder, name);
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists)
                return Error("the file is gone");
            if (file.Length > MaxBytes)
                return Error("the file is over 4 MB");
            string text = File.ReadAllText(path, Utf8);
            info("opened " + path);
            return "{\"name\":" + Json.String(name) + ",\"text\":" + Json.String(text) + "}";
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            return Error(ex.Message);
        }
    }

    // A name the page sent, as a file name of the folder: no folders, no characters Windows refuses, .json, not a
    // device; null when it can't be one.
    private static string CleanName(string raw)
    {
        string name = raw.Trim();
        int slash = Math.Max(name.LastIndexOf('/'), name.LastIndexOf('\\'));
        if (slash >= 0)
            name = name.Substring(slash + 1);
        char[] refused = Path.GetInvalidFileNameChars();
        name = new string(name.Select(c => refused.Contains(c) || c < ' ' ? '_' : c).ToArray());
        if (!name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            return null;
        string stem = name.Substring(0, name.Length - ".json".Length).TrimEnd(' ', '.');
        if (stem.Length == 0 || Devices.Contains(stem.ToUpperInvariant()))
            return null;
        return name;
    }

    private string Error(string message)
    {
        warn("a file for Satellite's page: " + message);
        return "{\"error\":" + Json.String(message) + "}";
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);
}
