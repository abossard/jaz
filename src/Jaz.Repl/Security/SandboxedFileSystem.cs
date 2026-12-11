using System.Collections;

namespace Jaz.Repl.Security;

internal sealed class SandboxedFileSystem
{
    private readonly GlobAllowlist _read;
    private readonly GlobAllowlist _write;

    public SandboxedFileSystem(
        IEnumerable<string> readPatterns,
        IEnumerable<string> writePatterns,
        string baseDirectory)
    {
        _read = new GlobAllowlist(readPatterns, baseDirectory);
        _write = new GlobAllowlist(writePatterns, baseDirectory);
    }

    public string ReadAllText(string path) =>
        File.ReadAllText(_read.ResolveAndRequire(path, FileAccess.Read));

    public IReadOnlyList<string> ReadAllLines(string path) =>
        File.ReadAllLines(_read.ResolveAndRequire(path, FileAccess.Read));

    public byte[] ReadAllBytes(string path) =>
        File.ReadAllBytes(_read.ResolveAndRequire(path, FileAccess.Read));

    public void WriteAllText(string path, string? content)
    {
        string target = _write.ResolveAndRequire(path, FileAccess.Write);
        File.WriteAllText(target, content);
    }

    public void WriteAllLines(string path, object? content)
    {
        string target = _write.ResolveAndRequire(path, FileAccess.Write);
        File.WriteAllLines(
            target,
            EnumerateStrings(content).Select(static line => line ?? string.Empty));
    }

    public void WriteAllBytes(string path, byte[] content)
    {
        string target = _write.ResolveAndRequire(path, FileAccess.Write);
        File.WriteAllBytes(target, content);
    }

    public void AppendAllText(string path, string? content)
    {
        string target = _write.ResolveAndRequire(path, FileAccess.Write);
        File.AppendAllText(target, content);
    }

    public bool FileExists(string path) =>
        File.Exists(_read.ResolveAndRequire(path, FileAccess.Read));

    public void DeleteFile(string path) =>
        File.Delete(_write.ResolveAndRequire(path, FileAccess.Write));

    public void CopyFile(string source, string destination, bool overwrite = false)
    {
        string readPath = _read.ResolveAndRequire(source, FileAccess.Read);
        string writePath = _write.ResolveAndRequire(destination, FileAccess.Write);
        File.Copy(readPath, writePath, overwrite);
    }

    public void MoveFile(string source, string destination, bool overwrite = false)
    {
        string readPath = _read.ResolveAndRequire(source, FileAccess.Read);
        string writePath = _write.ResolveAndRequire(destination, FileAccess.Write);
        RequireWrite(readPath);
        File.Move(readPath, writePath, overwrite);
    }

    public bool DirectoryExists(string path) =>
        Directory.Exists(_read.ResolveAndRequire(path, FileAccess.Read));

    public string CreateDirectory(string path)
    {
        string target = _write.ResolveAndRequire(path, FileAccess.Write);
        return Directory.CreateDirectory(target).FullName;
    }

    public void DeleteDirectory(string path, bool recursive = false)
    {
        string target = _write.ResolveAndRequire(path, FileAccess.Write);
        if (recursive && Directory.Exists(target))
        {
            RequireWriteTree(target);
        }

        Directory.Delete(target, recursive);
    }

    public IReadOnlyList<string> EnumerateFiles(
        string path,
        string pattern = "*",
        SearchOption searchOption = SearchOption.TopDirectoryOnly)
    {
        string root = _read.ResolveAndRequire(path, FileAccess.Read);
        List<string> result = [];
        foreach (string entry in EnumerateFilesCore(root, pattern, searchOption))
        {
            if (_read.TryResolveAllowed(entry, FileAccess.Read, out string resolved))
            {
                result.Add(resolved);
            }
        }

        return result;
    }

    public IReadOnlyList<string> EnumerateDirectories(
        string path,
        string pattern = "*",
        SearchOption searchOption = SearchOption.TopDirectoryOnly)
    {
        string root = _read.ResolveAndRequire(path, FileAccess.Read);
        List<string> result = [];
        foreach (string entry in EnumerateDirectoriesCore(root, pattern, searchOption))
        {
            if (_read.TryResolveAllowed(entry, FileAccess.Read, out string resolved))
            {
                result.Add(resolved);
            }
        }

        return result;
    }

    public IReadOnlyList<string> EnumerateFileSystemEntries(
        string path,
        string pattern = "*",
        SearchOption searchOption = SearchOption.TopDirectoryOnly)
    {
        string root = _read.ResolveAndRequire(path, FileAccess.Read);
        List<string> result = [];
        foreach (string entry in EnumerateEntriesCore(root, pattern, searchOption))
        {
            if (_read.TryResolveAllowed(entry, FileAccess.Read, out string resolved))
            {
                result.Add(resolved);
            }
        }

        return result;
    }

    private void RequireWrite(string path) => _write.ResolveAndRequire(path, FileAccess.Write);

    private IEnumerable<string> EnumerateFilesCore(
        string root,
        string pattern,
        SearchOption searchOption)
    {
        if (searchOption == SearchOption.TopDirectoryOnly)
        {
            return Directory.EnumerateFiles(root, pattern);
        }

        return EnumerateRecursively(root, pattern, includeFiles: true, includeDirectories: false);
    }

    private IEnumerable<string> EnumerateDirectoriesCore(
        string root,
        string pattern,
        SearchOption searchOption)
    {
        if (searchOption == SearchOption.TopDirectoryOnly)
        {
            return Directory.EnumerateDirectories(root, pattern);
        }

        return EnumerateRecursively(root, pattern, includeFiles: false, includeDirectories: true);
    }

    private IEnumerable<string> EnumerateEntriesCore(
        string root,
        string pattern,
        SearchOption searchOption)
    {
        if (searchOption == SearchOption.TopDirectoryOnly)
        {
            return Directory.EnumerateFileSystemEntries(root, pattern);
        }

        return EnumerateRecursively(root, pattern, includeFiles: true, includeDirectories: true);
    }

    private IEnumerable<string> EnumerateRecursively(
        string root,
        string pattern,
        bool includeFiles,
        bool includeDirectories)
    {
        Stack<string> pending = new();
        pending.Push(root);
        while (pending.Count > 0)
        {
            string current = pending.Pop();
            if (includeFiles)
            {
                foreach (string file in Directory.EnumerateFiles(current, pattern))
                {
                    yield return file;
                }
            }

            foreach (string directory in Directory.EnumerateDirectories(current))
            {
                FileAttributes attributes = File.GetAttributes(directory);
                bool isLink = attributes.HasFlag(FileAttributes.ReparsePoint);
                if (!_read.TryResolveAllowed(directory, FileAccess.Read, out _))
                {
                    continue;
                }

                if (includeDirectories &&
                    SearchOptionPatternMatches(directory, pattern))
                {
                    yield return directory;
                }

                if (!isLink)
                {
                    pending.Push(directory);
                }
            }
        }
    }

    private static bool SearchOptionPatternMatches(string path, string pattern) =>
        pattern == "*" ||
        Directory.EnumerateFileSystemEntries(
                Path.GetDirectoryName(path)!,
                pattern)
            .Contains(path, StringComparer.Ordinal);

    private void RequireWriteTree(string path)
    {
        foreach (string child in Directory.EnumerateFileSystemEntries(
                     path,
                     "*",
                     SearchOption.TopDirectoryOnly))
        {
            RequireWrite(child);
            FileAttributes attributes = File.GetAttributes(child);
            if (!attributes.HasFlag(FileAttributes.Directory) ||
                attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                continue;
            }

            RequireWriteTree(child);
        }
    }

    private static IEnumerable<string?> EnumerateStrings(object? values)
    {
        if (values is string text)
        {
            return [text];
        }

        if (values is IEnumerable enumerable)
        {
            List<string?> result = [];
            foreach (object? value in enumerable)
            {
                result.Add(value?.ToString());
            }

            return result;
        }

        return [values?.ToString()];
    }
}
