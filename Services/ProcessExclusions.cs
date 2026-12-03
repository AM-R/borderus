using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Borderus.Native;

namespace Borderus.Services;

internal static class ProcessExclusions
{
    private static readonly ConcurrentDictionary<uint, string> Names = new();

    public static HashSet<string> Build(IEnumerable<string>? processes, bool enabled)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!enabled || processes is null) return set;
        foreach (string process in processes)
        {
            string normalized = Normalize(process);
            if (normalized.Length > 0) set.Add(normalized);
        }
        return set;
    }

    public static string Normalize(string? process)
    {
        if (string.IsNullOrWhiteSpace(process)) return string.Empty;
        string value = process.Trim().Trim('"');
        try { value = Path.GetFileName(value); }
        catch (ArgumentException) { }
        if (value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            value = value[..^4];
        return value.Trim().ToLowerInvariant();
    }

    public static bool IsWindowExcluded(nint window, HashSet<string> excluded)
    {
        if (excluded.Count == 0 || window == 0) return false;
        NativeMethods.GetWindowThreadProcessId(window, out uint processId);
        return IsExcluded(processId, excluded);
    }

    public static bool IsExcluded(uint processId, HashSet<string> excluded)
    {
        if (excluded.Count == 0 || processId == 0) return false;
        string name = Names.GetOrAdd(processId, ResolveName);
        return name.Length > 0 && excluded.Contains(name);
    }

    private static string ResolveName(uint processId)
    {
        try { return Process.GetProcessById((int)processId).ProcessName.ToLowerInvariant(); }
        catch (ArgumentException) { return string.Empty; }
        catch (InvalidOperationException) { return string.Empty; }
        catch (System.ComponentModel.Win32Exception) { return string.Empty; }
    }
}
