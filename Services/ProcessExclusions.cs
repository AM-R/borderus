using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Borderus.Models;
using Borderus.Native;

namespace Borderus.Services;

internal enum ExclusionKind { ProcessName, FileName, Folder, FilePath, NameMask, PathMask, Title }

internal readonly record struct ProcessInfo(string Name, string Path);

internal sealed class ExclusionFilter
{
    private readonly List<CompiledRule> _rules = new();
    private bool _hasTitleRules;

    public static ExclusionFilter Empty { get; } = new();

    public bool IsEmpty => _rules.Count == 0;

    public void Add(string pattern)
    {
        CompiledRule? rule = CompiledRule.TryCreate(pattern);
        if (rule is null) return;
        _rules.Add(rule);
        _hasTitleRules |= rule.NeedsTitle;
    }

    public bool IsWindowExcluded(nint window)
    {
        if (IsEmpty || window == 0) return false;
        NativeMethods.GetWindowThreadProcessId(window, out uint processId);
        if (processId == 0) return false;
        string title = _hasTitleRules ? ProcessExclusions.WindowTitle(window) : string.Empty;
        return IsExcluded(processId, title);
    }

    public bool IsExcluded(uint processId) => IsExcluded(processId, string.Empty);

    private bool IsExcluded(uint processId, string title)
    {
        if (IsEmpty || processId == 0) return false;
        ProcessInfo info = ProcessExclusions.Resolve(processId);
        if (info.Name.Length == 0) return false;
        foreach (CompiledRule rule in _rules)
            if (rule.Matches(info, title)) return true;
        return false;
    }

    private sealed class CompiledRule
    {
        private ExclusionKind _kind;
        private string _value = string.Empty;
        private Regex? _mask;

        public bool NeedsTitle => _kind == ExclusionKind.Title;

        public static CompiledRule? TryCreate(string pattern)
        {
            string value = pattern.Trim();
            if (value.Length == 0) return null;
            ExclusionKind kind = ProcessExclusions.Classify(value);
            string normalized = ProcessExclusions.NormalizeForMatch(value, kind);
            if (normalized.Length == 0) return null;
            var rule = new CompiledRule { _kind = kind, _value = normalized };
            if (kind is ExclusionKind.NameMask or ExclusionKind.PathMask)
                rule._mask = ProcessExclusions.Glob(normalized);
            else if (kind == ExclusionKind.Title &&
                     (normalized.Contains('*') || normalized.Contains('?')))
                rule._mask = ProcessExclusions.Glob(normalized);
            return rule;
        }

        public bool Matches(ProcessInfo info, string title)
        {
            switch (_kind)
            {
                case ExclusionKind.ProcessName:
                    return info.Name.Equals(_value, StringComparison.OrdinalIgnoreCase);
                case ExclusionKind.FileName:
                    return (_value.Length > 4 && info.Name.Equals(_value[..^4], StringComparison.OrdinalIgnoreCase))
                        || Path.GetFileName(info.Path).Equals(_value, StringComparison.OrdinalIgnoreCase);
                case ExclusionKind.Folder:
                    return info.Path.Length > 0 &&
                        info.Path.StartsWith(_value, StringComparison.OrdinalIgnoreCase);
                case ExclusionKind.FilePath:
                    return info.Path.Equals(_value, StringComparison.OrdinalIgnoreCase);
                case ExclusionKind.NameMask:
                    return _mask!.IsMatch(info.Name) ||
                        (info.Path.Length > 0 && _mask.IsMatch(Path.GetFileName(info.Path)));
                case ExclusionKind.PathMask:
                    return info.Path.Length > 0 && _mask!.IsMatch(info.Path);
                case ExclusionKind.Title:
                    if (title.Length == 0) return false;
                    return _mask is not null
                        ? _mask.IsMatch(title)
                        : title.Contains(_value, StringComparison.OrdinalIgnoreCase);
                default:
                    return false;
            }
        }
    }
}

internal static class ProcessExclusions
{
    private const string TitlePrefixRu = "заголовок:";
    private const string TitlePrefixEn = "title:";

    private static readonly ConcurrentDictionary<uint, ProcessInfo> Cache = new();

    public static ExclusionFilter Build(IEnumerable<ExclusionRule>? rules, bool enabled)
    {
        var filter = new ExclusionFilter();
        if (!enabled || rules is null) return filter;
        foreach (ExclusionRule rule in rules)
            if (!string.IsNullOrWhiteSpace(rule.Pattern)) filter.Add(rule.Pattern);
        return filter;
    }

    public static ExclusionKind Classify(string pattern)
    {
        string value = pattern.Trim().Trim('"');
        if (HasTitlePrefix(value)) return ExclusionKind.Title;
        bool hasPath = value.IndexOfAny(['\\', '/', ':']) >= 0;
        bool hasMask = value.IndexOfAny(['*', '?']) >= 0;
        if (hasPath)
            return hasMask ? ExclusionKind.PathMask
                : value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                    ? ExclusionKind.FilePath
                    : ExclusionKind.Folder;
        if (hasMask) return ExclusionKind.NameMask;
        return value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? ExclusionKind.FileName
            : ExclusionKind.ProcessName;
    }

    public static string NormalizePattern(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        string value = raw.Trim().Trim('"');
        ExclusionKind kind = Classify(value);
        if (kind == ExclusionKind.Title)
            return value[..value.IndexOf(':')] + ": " + StripTitlePrefix(value).Trim();
        if (kind is ExclusionKind.Folder or ExclusionKind.FilePath)
        {
            value = Expand(value);
            try { value = Path.GetFullPath(value); }
            catch (ArgumentException) { }
            catch (PathTooLongException) { }
            catch (NotSupportedException) { }
            if (kind == ExclusionKind.Folder && !value.EndsWith('\\')) value += '\\';
            return value;
        }
        if (kind == ExclusionKind.PathMask) return Expand(value).Replace('/', '\\');
        return value;
    }

    public static string NormalizeForMatch(string pattern, ExclusionKind kind)
    {
        string value = pattern.Trim().Trim('"');
        switch (kind)
        {
            case ExclusionKind.Title:
                return StripTitlePrefix(value).Trim().ToLowerInvariant();
            case ExclusionKind.ProcessName:
            case ExclusionKind.FileName:
            case ExclusionKind.NameMask:
                return value.ToLowerInvariant();
            case ExclusionKind.PathMask:
                return Expand(value).Replace('/', '\\').ToLowerInvariant();
            default:
                value = Expand(value);
                try { value = Path.GetFullPath(value); }
                catch (ArgumentException) { }
                catch (PathTooLongException) { }
                catch (NotSupportedException) { }
                if (kind == ExclusionKind.Folder && !value.EndsWith('\\')) value += '\\';
                return value.ToLowerInvariant();
        }
    }

    public static bool Resolves(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return false;
        string value = raw.Trim().Trim('"');
        ExclusionKind kind = Classify(value);
        if (kind == ExclusionKind.Title)
        {
            string needle = StripTitlePrefix(value).Trim().ToLowerInvariant();
            if (needle.Length == 0) return false;
            Regex? mask = needle.Contains('*') || needle.Contains('?') ? Glob(needle) : null;
            foreach (string title in WindowTitles())
                if (mask is not null ? mask.IsMatch(title)
                    : title.Contains(needle, StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }

        string normalized = NormalizeForMatch(value, kind);
        if (normalized.Length == 0) return false;
        return kind switch
        {
            ExclusionKind.FilePath => File.Exists(normalized),
            ExclusionKind.Folder => Directory.Exists(normalized.TrimEnd('\\')),
            _ => AnyProcessMatches(kind, normalized)
        };
    }

    public static string WindowTitle(nint window)
    {
        int length = NativeMethods.GetWindowTextLength(window);
        if (length <= 0) return string.Empty;
        var buffer = new StringBuilder(length + 1);
        NativeMethods.GetWindowText(window, buffer, buffer.Capacity);
        return buffer.ToString().ToLowerInvariant();
    }

    private static bool AnyProcessMatches(ExclusionKind kind, string normalized)
    {
        Regex? mask = kind is ExclusionKind.NameMask or ExclusionKind.PathMask ? Glob(normalized) : null;
        foreach (Process process in Process.GetProcesses())
        {
            try
            {
                string name = process.ProcessName.ToLowerInvariant();
                bool match;
                if (kind == ExclusionKind.ProcessName)
                {
                    match = name == normalized;
                }
                else if (kind == ExclusionKind.NameMask)
                {
                    match = mask!.IsMatch(name);
                }
                else
                {
                    string path = string.Empty;
                    try { path = (process.MainModule?.FileName ?? string.Empty).Replace('/', '\\').ToLowerInvariant(); }
                    catch (System.ComponentModel.Win32Exception) { }
                    catch (InvalidOperationException) { }
                    match = kind switch
                    {
                        ExclusionKind.FileName => name + ".exe" == normalized ||
                            Path.GetFileName(path) == normalized,
                        ExclusionKind.PathMask => path.Length > 0 && mask!.IsMatch(path),
                        _ => false
                    };
                }
                if (match) return true;
            }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
            finally { process.Dispose(); }
        }
        return false;
    }

    private static List<string> WindowTitles()
    {
        var titles = new List<string>();
        foreach (Process process in Process.GetProcesses())
        {
            try
            {
                string title = process.MainWindowTitle;
                if (title.Length > 0) titles.Add(title.ToLowerInvariant());
            }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
            finally { process.Dispose(); }
        }
        return titles;
    }

    private static bool HasTitlePrefix(string value) =>
        value.StartsWith(TitlePrefixRu, StringComparison.OrdinalIgnoreCase) ||
        value.StartsWith(TitlePrefixEn, StringComparison.OrdinalIgnoreCase);

    private static string StripTitlePrefix(string value)
    {
        if (value.StartsWith(TitlePrefixRu, StringComparison.OrdinalIgnoreCase))
            return value[TitlePrefixRu.Length..];
        if (value.StartsWith(TitlePrefixEn, StringComparison.OrdinalIgnoreCase))
            return value[TitlePrefixEn.Length..];
        return value;
    }

    private static string Expand(string value)
    {
        try { return Environment.ExpandEnvironmentVariables(value); }
        catch (ArgumentException) { return value; }
    }

    internal static Regex Glob(string pattern)
    {
        string escaped = Regex.Escape(pattern);
        string body = escaped.Replace("\\*", ".*").Replace("\\?", ".");
        return new Regex("^" + body + "$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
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
            return new ProcessInfo(name, path.Replace('/', '\\').ToLowerInvariant());
        }
        catch (ArgumentException) { return new ProcessInfo(string.Empty, string.Empty); }
        catch (InvalidOperationException) { return new ProcessInfo(string.Empty, string.Empty); }
        catch (System.ComponentModel.Win32Exception) { return new ProcessInfo(string.Empty, string.Empty); }
    }
}
