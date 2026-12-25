using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LeanSQL.Services;

/// <summary>
/// One of the files that LeanSQL keeps for the user. Each write is atomic (temp file, then rename). If the app cannot use the file, the
/// methods throw an exception, refer to <see cref="IsProblem"/>. Thus, the caller knows that it must not write.
/// </summary>
/// <param name="folder">Null: the folder of the app.</param>
public class AppFile(string name, string? folder = null)
{
    private const string DamagedCopy = ".bad";
    private const string Temp = ".tmp";

    private readonly string _path = Path.Combine(folder ?? DataLocation.Current.Folder, name);

    /// <summary>True for a file that is in use, that the app must not open, or that Windows cannot encrypt.</summary>
    public static bool IsProblem(Exception ex) => ex is IOException or UnauthorizedAccessException or CryptographicException;

    /// <summary>Null if there is no file.</summary>
    protected byte[]? Read() => File.Exists(_path) ? File.ReadAllBytes(_path) : null;

    /// <param name="toDisk">Waits until the disk has the content. Without this, a power cut can leave an empty file.</param>
    protected void Write(byte[] content, bool toDisk = false)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        using (var file = new FileStream(_path + Temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            file.Write(content);
            file.Flush(flushToDisk: toDisk);
        }
        File.Move(_path + Temp, _path, overwrite: true);
    }

    /// <summary>Deletes the file, and also its damaged copy and the temp file of a write that stopped.</summary>
    public void Delete()
    {
        foreach (var file in new[] { _path, _path + Temp, _path + DamagedCopy })
            if (File.Exists(file)) File.Delete(file);
    }

    protected void KeepDamagedCopy() => File.Copy(_path, _path + DamagedCopy, overwrite: true);
}

/// <summary>A JSON file that the user can read and edit.</summary>
public class JsonFile<T>(string name, string? folder = null) : AppFile(name, folder) where T : new()
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    /// <summary>
    /// If there is no file, the result is a new default value. If the file is not valid JSON, the method copies it to "name.bad" first, and
    /// the result is a default value too.
    /// </summary>
    public virtual (T Value, bool Damaged) Load()
    {
        if (Read() is not { } bytes) return (new T(), false);
        try
        {
            using var text = new StreamReader(new MemoryStream(bytes)); // a text editor can add a byte order mark
            return (JsonSerializer.Deserialize<T>(text.ReadToEnd(), Json) ?? new T(), false);
        }
        catch (JsonException)
        {
            KeepDamagedCopy();
            return (new T(), true);
        }
    }

    public virtual void Save(T value) => Write(JsonSerializer.SerializeToUtf8Bytes(value, Json));
}

/// <summary>A list that Windows encrypts for the current Windows account, the same as it encrypts saved passwords.</summary>
public sealed class EncryptedFile<T>(string name, string? folder = null) : AppFile(name, folder)
{
    /// <summary>Empty if there is no file. A file that is damaged, or from a different Windows account, is not readable again: also empty.</summary>
    public IReadOnlyList<T> Load()
    {
        if (Read() is not { } bytes) return Array.Empty<T>();
        try
        {
            return JsonSerializer.Deserialize<List<T>>(ProtectedData.Unprotect(bytes, null, DataProtectionScope.CurrentUser)) ?? new();
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException)
        {
            return Array.Empty<T>();
        }
    }

    /// <param name="toDisk">Waits until the disk has the content. This is slower, but a power cut then loses nothing.</param>
    public void Save(IReadOnlyList<T> items, bool toDisk = false) =>
        Write(ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(items), null, DataProtectionScope.CurrentUser), toDisk);
}
