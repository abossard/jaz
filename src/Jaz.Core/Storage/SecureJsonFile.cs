using System.Text;
using System.Text.Json;

namespace Jaz;

internal static class SecureJsonFile
{
    public static string ResolveHomeFile(string fileName)
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrWhiteSpace(home))
        {
            throw new InvalidOperationException("The current user's home directory cannot be resolved.");
        }

        return Path.Combine(home, ".jaz", fileName);
    }

    public static byte[] Read(string path)
    {
        try
        {
            return File.ReadAllBytes(path);
        }
        catch (FileNotFoundException)
        {
            return [];
        }
        catch (DirectoryNotFoundException)
        {
            return [];
        }
        catch (Exception) when (OperatingSystem.IsWindows())
        {
            throw new JazStorageException(path, "The JAZ file could not be read.");
        }
        catch (UnauthorizedAccessException)
        {
            throw new JazStorageException(path, "The JAZ file is not accessible.");
        }
        catch (IOException)
        {
            throw new JazStorageException(path, "The JAZ file could not be read.");
        }
    }

    public static void WriteAtomic(
        string path,
        ReadOnlySpan<byte> bytes,
        bool ownerOnly)
    {
        string fullPath = Path.GetFullPath(path);
        string directory = Path.GetDirectoryName(fullPath)
            ?? throw new JazStorageException(fullPath, "The JAZ file has no parent directory.");
        string temporary = Path.Combine(directory, $".jaz-{Path.GetRandomFileName()}.tmp");

        try
        {
            Directory.CreateDirectory(directory);
            SetOwnerOnlyDirectory(directory);
            FileStreamOptions options = new()
            {
                Access = FileAccess.Write,
                Mode = FileMode.CreateNew,
                Share = FileShare.None,
                Options = FileOptions.WriteThrough
            };
            if (ownerOnly && !OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }

            using (FileStream stream = new(temporary, options))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }

            if (File.Exists(fullPath))
            {
                File.Replace(temporary, fullPath, destinationBackupFileName: null);
            }
            else
            {
                File.Move(temporary, fullPath);
            }

            if (ownerOnly && !OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(fullPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
        }
        catch (JazStorageException)
        {
            throw;
        }
        catch (Exception)
        {
            throw new JazStorageException(fullPath, "The JAZ file could not be written.");
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }

    public static bool HasSecretProperty(ReadOnlySpan<byte> json)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(json.ToArray());
            return ContainsSecretProperty(document.RootElement);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool ContainsSecretProperty(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty property in element.EnumerateObject())
            {
                string normalized = property.Name.Replace("-", string.Empty, StringComparison.Ordinal)
                    .Replace("_", string.Empty, StringComparison.Ordinal);
                if (normalized.Equals("apikey", StringComparison.OrdinalIgnoreCase) ||
                    normalized.Equals("token", StringComparison.OrdinalIgnoreCase) ||
                    normalized.Equals("secret", StringComparison.OrdinalIgnoreCase) ||
                    normalized.Equals("password", StringComparison.OrdinalIgnoreCase) ||
                    normalized.Equals("baseurl", StringComparison.OrdinalIgnoreCase) ||
                    normalized.EndsWith("endpoint", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                if (ContainsSecretProperty(property.Value))
                {
                    return true;
                }
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement child in element.EnumerateArray())
            {
                if (ContainsSecretProperty(child))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static void SetOwnerOnlyDirectory(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                path,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }
}
