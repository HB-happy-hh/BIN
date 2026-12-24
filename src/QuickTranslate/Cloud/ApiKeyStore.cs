using System;
using System.IO;
using System.Security;
using System.Security.Cryptography;
using System.Text;

namespace QuickTranslate;

internal sealed class ApiKeyStore(string? path = null)
{
    private const int MaxKeyLength = 4096;
    // A domain separator, not a second secret. DPAPI binds protection to this Windows user.
    private static ReadOnlySpan<byte> Purpose => "QuickTranslate.DeepSeek.ApiKey.v1"u8;

    private string KeyPath()
    {
        if (path != null) return Path.GetFullPath(path);
        string data = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!Path.IsPathFullyQualified(data)) throw new IOException();
        return Path.Combine(data, "QuickTranslate", "deepseek-key.dpapi");
    }

    internal static string Validate(string value)
    {
        string? key = value?.Trim(' ');
        if (string.IsNullOrEmpty(key))
            throw new InvalidOperationException("请输入 DeepSeek API Key。");
        if (key.Length > MaxKeyLength || key.AsSpan().ContainsAnyExceptInRange('!', '~'))
            throw new InvalidOperationException("API Key 格式无效，请检查长度、空格、换行及非英文字符。");
        return key;
    }

    internal string? Read()
    {
        try
        {
            using var file = new FileStream(KeyPath(), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (file.Length == 0) return null;
            if (file.Length > 64 * 1024) throw new InvalidDataException();
            var encrypted = new byte[file.Length];
            file.ReadExactly(encrypted);
            byte[] plain = ProtectedData.Unprotect(encrypted, DataProtectionScope.CurrentUser, Purpose);
            try
            {
                if (plain.Length is 0 or > MaxKeyLength || plain.AsSpan().ContainsAnyExceptInRange((byte)'!', (byte)'~'))
                    throw new InvalidDataException();
                return Encoding.ASCII.GetString(plain);
            }
            finally { CryptographicOperations.ZeroMemory(plain); }
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
        catch (Exception ex) when (StorageError(ex))
        {
            throw new InvalidOperationException("无法读取此 Windows 账户保存的 API Key，请重新设置。");
        }
    }

    internal void Save(string value)
    {
        byte[] plain = Encoding.ASCII.GetBytes(Validate(value));
        try
        {
            byte[] encrypted = ProtectedData.Protect(plain, DataProtectionScope.CurrentUser, Purpose);
            string file = KeyPath();
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            Replace(file, encrypted);
        }
        catch (Exception ex) when (StorageError(ex))
        {
            throw new InvalidOperationException("无法加密保存 API Key，请检查 Windows 账户和目录写入权限。");
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    internal void Clear()
    {
        try
        {
            string file = KeyPath();
            _ = File.GetAttributes(file);
            Replace(file, ReadOnlySpan<byte>.Empty);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { }
        catch (Exception ex) when (StorageError(ex))
        {
            throw new InvalidOperationException("无法清空已保存的 API Key，请检查目录写入权限。");
        }
    }

    private static void Replace(string file, ReadOnlySpan<byte> encrypted)
    {
        // Publish only fully written ciphertext. On failure, truncate only the staging
        // file we created, using its open handle so the old key stays untouched.
        string stage = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        using var stream = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.Delete);
        try
        {
            stream.Write(encrypted);
            stream.Flush(flushToDisk: true);
            File.Move(stage, file, overwrite: true);
        }
        catch
        {
            stream.SetLength(0);
            throw;
        }
    }

    private static bool StorageError(Exception ex) => ex is IOException or InvalidDataException or SecurityException
        or UnauthorizedAccessException or CryptographicException or ArgumentException or NotSupportedException;
}
