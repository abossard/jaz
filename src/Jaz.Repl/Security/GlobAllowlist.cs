using System.Text;

namespace Jaz.Repl.Security;

internal sealed class GlobAllowlist
{
    private readonly StringComparer _comparer =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;

    private readonly IReadOnlyList<GlobRule> _rules;
    private readonly string _baseDirectory;
    private readonly string _homeDirectory;
    private readonly char _separator = Path.DirectorySeparatorChar;

    public GlobAllowlist(IEnumerable<string>? patterns, string baseDirectory)
    {
        string requestedBase = Path.GetFullPath(
            baseDirectory ?? throw new ArgumentNullException(nameof(baseDirectory)));
        _baseDirectory = ResolveLinks(requestedBase);
        _homeDirectory = Path.GetFullPath(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        _rules = (patterns ?? []).Select(BuildRule).ToArray();
    }

    public bool IsAllowed(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string canonical = ResolvePath(path, _baseDirectory);
        bool? allowed = null;
        foreach (GlobRule rule in _rules)
        {
            if (rule.Matches(canonical))
            {
                allowed = !rule.Negated;
            }
        }

        return allowed == true;
    }

    public string ResolveAndRequire(string path, FileAccess access)
    {
        string canonical = ResolvePath(path, _baseDirectory);
        if (!IsAllowed(canonical))
        {
            string operation = access == FileAccess.Read ? "read" : "write";
            throw new FileAccessDeniedException($"The REPL cannot {operation} path '{canonical}'.");
        }

        return canonical;
    }

    public bool TryResolveAllowed(string path, FileAccess access, out string canonical)
    {
        try
        {
            canonical = ResolveAndRequire(path, access);
            return true;
        }
        catch (FileAccessDeniedException)
        {
            canonical = string.Empty;
            return false;
        }
    }

    public string ResolvePath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return ResolvePath(path, _baseDirectory);
    }

    private GlobRule BuildRule(string value)
    {
        if (value is null)
        {
            throw new ArgumentNullException(nameof(value));
        }

        string pattern = value.Trim().Replace('\\', '/');
        bool negated = pattern.StartsWith('!');
        if (negated)
        {
            pattern = pattern[1..];
        }

        if (pattern.Length == 0)
        {
            throw new ArgumentException("A glob pattern cannot be empty.", nameof(value));
        }

        string normalized;
        if (pattern.StartsWith("//", StringComparison.Ordinal))
        {
            string root = Path.GetPathRoot(_baseDirectory) ?? _separator.ToString();
            normalized = Normalize(root + pattern[2..]);
        }
        else if (pattern.StartsWith("~/", StringComparison.Ordinal))
        {
            normalized = Normalize(Path.Combine(_homeDirectory, pattern[2..]));
        }
        else if (pattern.StartsWith("./", StringComparison.Ordinal))
        {
            normalized = Normalize(Path.Combine(_baseDirectory, pattern[2..]));
        }
        else if (pattern.StartsWith("/", StringComparison.Ordinal))
        {
            normalized = Normalize(Path.Combine(_baseDirectory, pattern[1..]));
        }
        else if (Path.IsPathRooted(pattern))
        {
            normalized = Normalize(pattern);
        }
        else
        {
            normalized = Normalize(Path.Combine(_baseDirectory, pattern));
        }

        bool anchored = pattern.Contains('/', StringComparison.Ordinal);
        return new GlobRule(
            normalized,
            negated,
            anchored,
            pattern.EndsWith('/', StringComparison.Ordinal),
            _comparer);
    }

    private static string ResolvePath(string path, string baseDirectory)
    {
        string full = Path.IsPathRooted(path)
            ? Path.GetFullPath(path)
            : Path.GetFullPath(path, baseDirectory);
        return ResolveLinks(full);
    }

    private static string ResolveLinks(string fullPath)
    {
        string root = Path.GetPathRoot(fullPath) ?? Path.DirectorySeparatorChar.ToString();
        string current = root;
        string relative = Path.GetRelativePath(root, fullPath);
        if (relative == ".")
        {
            return Path.GetFullPath(root);
        }

        string[] parts = relative.Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);
        for (int index = 0; index < parts.Length; index++)
        {
            string candidate = Path.Combine(current, parts[index]);
            FileSystemInfo? info = ExistingInfo(candidate);
            if (info is null)
            {
                for (int remaining = index; remaining < parts.Length; remaining++)
                {
                    current = Path.Combine(current, parts[remaining]);
                }

                break;
            }

            FileSystemInfo? target = info.ResolveLinkTarget(returnFinalTarget: true);
            if (info.LinkTarget is not null && target is null)
            {
                throw new FileAccessDeniedException(
                    $"The symbolic link '{candidate}' cannot be resolved safely.");
            }

            current = target?.FullName ?? info.FullName;
        }

        return Path.GetFullPath(current);
    }

    private static FileSystemInfo? ExistingInfo(string path)
    {
        DirectoryInfo directory = new(path);
        if (directory.Exists || directory.LinkTarget is not null)
        {
            return directory;
        }

        FileInfo file = new(path);
        if (file.Exists || file.LinkTarget is not null)
        {
            return file;
        }

        return null;
    }

    private static string Normalize(string path)
    {
        string normalized = Path.GetFullPath(path)
            .Replace(Path.DirectorySeparatorChar, '/')
            .Replace(Path.AltDirectorySeparatorChar, '/')
            .TrimEnd('/');
        return normalized.Length == 0
            ? "/"
            : normalized.EndsWith(':')
                ? normalized + "/"
                : normalized;
    }

    private sealed class GlobRule
    {
        private readonly StringComparer _comparer;
        private readonly string _pattern;
        private readonly bool _directoryPattern;
        private readonly bool _anchored;

        public GlobRule(
            string pattern,
            bool negated,
            bool anchored,
            bool directoryPattern,
            StringComparer comparer)
        {
            _pattern = pattern.TrimEnd('/');
            Negated = negated;
            _anchored = anchored;
            _directoryPattern = directoryPattern;
            _comparer = comparer;
        }

        public bool Negated { get; }

        public bool Matches(string path)
        {
            string candidate = Normalize(path);
            if (WildcardEquals(candidate, _pattern))
            {
                return true;
            }

            if (_directoryPattern ||
                WildcardEquals(candidate, _pattern + "/**"))
            {
                return true;
            }

            if (!_anchored)
            {
                string namePattern = Path.GetFileName(_pattern);
                string[] segments = candidate.Split('/', StringSplitOptions.RemoveEmptyEntries);
                return segments.Any(segment => WildcardEquals(segment, namePattern));
            }

            return false;
        }

        private bool WildcardEquals(string text, string pattern)
        {
            sbyte[,] state = new sbyte[pattern.Length + 1, text.Length + 1];
            bool Match(int patternIndex, int textIndex)
            {
                if (state[patternIndex, textIndex] != 0)
                {
                    return state[patternIndex, textIndex] > 0;
                }

                bool result;
                if (patternIndex == pattern.Length)
                {
                    result = textIndex == text.Length;
                }
                else if (pattern[patternIndex] == '*' &&
                         patternIndex + 1 < pattern.Length &&
                         pattern[patternIndex + 1] == '*')
                {
                    if (patternIndex + 2 < pattern.Length && pattern[patternIndex + 2] == '/')
                    {
                        result = Match(patternIndex + 3, textIndex) ||
                            (textIndex < text.Length && Match(patternIndex, textIndex + 1));
                    }
                    else
                    {
                        result = Match(patternIndex + 2, textIndex) ||
                            (textIndex < text.Length && Match(patternIndex, textIndex + 1));
                    }
                }
                else if (pattern[patternIndex] == '*')
                {
                    result = Match(patternIndex + 1, textIndex) ||
                        (textIndex < text.Length &&
                         text[textIndex] != '/' &&
                         Match(patternIndex, textIndex + 1));
                }
                else if (pattern[patternIndex] == '?')
                {
                    result = textIndex < text.Length &&
                        text[textIndex] != '/' &&
                        Match(patternIndex + 1, textIndex + 1);
                }
                else
                {
                    result = textIndex < text.Length &&
                        CharacterEquals(pattern[patternIndex], text[textIndex]) &&
                        Match(patternIndex + 1, textIndex + 1);
                }

                state[patternIndex, textIndex] = result ? (sbyte)1 : (sbyte)-1;
                return result;
            }

            return Match(0, 0);
        }

        private bool CharacterEquals(char left, char right) =>
            _comparer.Compare(left.ToString(), right.ToString()) == 0;
    }
}
