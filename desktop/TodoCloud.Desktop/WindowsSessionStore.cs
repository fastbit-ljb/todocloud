using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace TodoCloud.Desktop;

public sealed class WindowsSessionStore(string filePath)
{
    private static readonly byte[] Purpose = "TodoCloud.Desktop/session-v1"u8.ToArray();

    public static WindowsSessionStore ForCurrentUser() => new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TodoCloud", "session.dat"));

    internal TokenResponse? Load()
    {
        try
        {
            var encrypted = File.ReadAllBytes(filePath);
            var data = ProtectedData.Unprotect(encrypted, Purpose, DataProtectionScope.CurrentUser);
            try
            {
                return JsonSerializer.Deserialize<TokenResponse>(data) ?? throw new JsonException();
            }
            finally
            {
                CryptographicOperations.ZeroMemory(data);
            }
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        catch (Exception ex) when (ex is CryptographicException or JsonException)
        {
            TryClear();
            throw new CloudApiException("保存的登录信息已损坏，请重新登录。", ex);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new CloudApiException("无法读取本机登录信息，请检查文件权限或重新登录。", ex);
        }
    }

    internal bool TrySave(TokenResponse session)
    {
        try
        {
            var data = JsonSerializer.SerializeToUtf8Bytes(session);
            byte[] encrypted;
            try
            {
                encrypted = ProtectedData.Protect(data, Purpose, DataProtectionScope.CurrentUser);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(data);
            }

            // Keep the previous file intact until the new encrypted session is complete.
            Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
            var temporary = $"{filePath}.{Guid.NewGuid():N}.tmp";
            try
            {
                File.WriteAllBytes(temporary, encrypted);
                File.Move(temporary, filePath, overwrite: true);
            }
            finally
            {
                File.Delete(temporary);
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            return false;
        }
    }

    internal bool TryClear()
    {
        try
        {
            File.Delete(filePath);
            return true;
        }
        catch (DirectoryNotFoundException) { return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}
