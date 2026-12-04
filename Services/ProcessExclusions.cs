using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using Borderus.Native;

namespace Borderus.Services;

internal enum ExclusionKind { Process, File, Folder }

internal readonly record struct ProcessInfo(string Name, string Path);

internal sealed class ExclusionFilter
{
    private readonly HashSet<string> _names = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _folders = new();
    private readonly HashSet<string> _files = new(StringComparer.OrdinalIgnoreCase);

    public static ExclusionFilter Empty { get; } = new();

    public bool IsEmpty => _names.Count == 0 && _folders.Count == 0 && _files.Count == 0;

    public void AddName(string name) { if (name.Length > 0) _names.Add(name); }
    public void AddFolder(string folder) { if (folder.Length > 0) _folders.Add(folder); }
    public void AddFile(string file) { if (file.Length > 0) _files.Add(file); }

    public bool IsWindowExcluded(nint window)
    {
        if (IsEmpty || window == 0) return false;
        NativeMethods.GetWindowThreadProcessId(window, out uint processId);
        return IsExcluded(processId);
    }

    public bool IsExcluded(uint processId)
    {
        if (IsEmpty || processId == 0) return false;
        ProcessInfo info = ProcessExclusions.Resolve(processId);
        if (info.Name.Length > 0 && _names.Contains(info.Name)) return true;
        if (info.Path.Length == 0) return false;
        if (_files.Contains(info.Path)) return true;
        foreach (string folder in _folders)
            if (info.Path.StartsWith(folder, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }
}

internal static class ProcessExclusions
{
    private static readonly ConcurrentDictionary<uint, ProcessInfo> Cache = new();

    public static ExclusionFilter Build(IEnumerable<string>? entries, bool enabled)
    {
        var filter = new ExclusionFilter();
        if (!enabled || entries is null) return filter;
        foreach (string entry in entries)
        {
            string value = Normalize(entry);
            if (value.Length == 0) continue;
            switch (Classify(value))
            {
                case ExclusionKind.Folder: filter.AddFolder(value); break;
                case ExclusionKind.File: filter.AddFile(value); break;
                default: filter.AddName(value); break;
            }
        }
        return filter;
    }

    public static ExclusionKind Classify(string value)
    {
        if (value.IndexOfAny(['\\', '/', ':']) < 0) return ExclusionKind.Process;
        return value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? ExclusionKind.File : ExclusionKind.Folder;
    }

    public static string Normalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        string value = Environment.ExpandEnvironmentVariables(raw.Trim().Trim('"'));
        ExclusionKind kind = Classify(value);
        if (kind == ExclusionKind.Process)
        {
            if (value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) value = value[..^4];
            return value.Trim().ToLowerInvariant();
        }
        try { value = Path.GetFullPath(value); }
        catch (ArgumentException) { }
        if (kind == ExclusionKind.Folder && !value.EndsWith('\\')) value += '\\';
        return value.ToLowerInvariant();
    }

    public static bool Resolves(string? raw)
    {
        string value = Normalize(raw);
        if (value.Length == 0) return false;
        return Classify(value) switch
        {
            ExclusionKind.File => File.Exists(value),
            ExclusionKind.Folder => Directory.Exists(value),
            _ => ProcessNameExists(value)
        };
    }

    private static bool ProcessNameExists(string name)
    {
        try { return Process.GetProcessesByName(name).Length > 0; }
        catch (InvalidOperationException) { return false; }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }

    public static ProcessInfo Resolve(uint processId) => Cache.GetOrAdd(processId, Load);

    private static ProcessInfo Load(uint processId)
    {
        try
        {
            using Process process = Process.GetProcessById((int)processId);
            string name = process.ProcessName.ToLowerInvariant();
            string path = string.Empty;
            try { path = process.MainModule?.FileName ?? string.Empty; }
            catch (System.ComponentModel.Win32Exception) { }
            catch (InvalidOperationException) { }
            return new ProcessInfo(name, path.ToLowerInvariant());
        }
        catch (ArgumentException) { return new ProcessInfo(string.Empty, string.Empty); }
        catch (InvalidOperationException) { return new ProcessInfo(string.Empty, string.Empty); }
        catch (System.ComponentModel.Win32Exception) { return new ProcessInfo(string.Empty, string.Empty); }
    }
}
