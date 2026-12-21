using System.Text.RegularExpressions;

namespace HazeRun.Core;

public static class Diagnostics
{
    static readonly object Gate = new();
    public static void Record(string root, Exception error)
    {
        try
        {
            lock (Gate)
            {
                var entries = Entries(root).TakeLast(49).Append($"{DateTime.UtcNow:O} {Guid.NewGuid():N} {error.GetType().Name}").ToArray();
                File.WriteAllLines(Tools.Child(root, "events.log"), entries);
            }
        }
        catch { /* Diagnostics must never interfere with recovery. */ }
    }
    static IEnumerable<string> Entries(string root)
    {
        var file = Tools.Child(root, "events.log");
        if (new FileInfo(file) is not { Exists: true, Length: < 16384 }) return [];
        return File.ReadLines(file).Where(x => Regex.IsMatch(x, @"\A[\dT:Z.-]{28} [0-9a-f]{32} [A-Za-z]{1,60}Exception\z")).TakeLast(50);
    }
    public static string Report(string root) => string.Join("\n", Entries(root));
    public static string Message(Exception ex) => ex switch
    {
        UnauthorizedAccessException => "Access denied. Check folder or provider permissions.",
        HttpRequestException => "Could not reach the provider. Check your connection and retry.",
        TimeoutException => "The operation timed out. Check the target before retrying.",
        FileNotFoundException or DirectoryNotFoundException => "Required file missing. Check the configured folder and selected media.",
        _ when ex.Message.Length < 300 && !Regex.IsMatch(ex.Message, @"[\\/@]|https?:|[0-9a-fA-F]{32}") => ex.Message,
        _ => "Operation failed. Check the selected provider and files, then retry."
    };
}
