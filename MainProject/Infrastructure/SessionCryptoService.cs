using System.Security.Cryptography;
using System.Text;
using MyCoolHarness.MainProject.DataModels;

namespace MyCoolHarness.MainProject.Infrastructure;

/// <summary>
/// Encrypts and decrypts persisted session payloads and DPAPI secrets, holding any unlocked vault password in zeroable byte memory.
/// </summary>
public sealed class SessionCryptoService
{
    const bool IsLogEnabled = true;
    const int SaltByteLength = 16;
    const int NonceByteLength = 12;
    const int TagByteLength = 16;
    const int DerivedKeyByteLength = 32;
    const int MinimumAesGcmPayloadLength = SaltByteLength + NonceByteLength + TagByteLength;
    const string SessionFilePattern = "*.mch";
    const string TempFileExtension = ".tmp";

    /// <summary>PBKDF2-SHA512 iteration count used for password-derived AES-256-GCM session keys.</summary>
    public const int Pbkdf2Iterations = 210_000;

    /// <summary>Shared process-wide session cryptography service instance.</summary>
    public static readonly SessionCryptoService Shared = new();

    readonly object _vaultLock = new();
    byte[]? _unlockedPasswordBytes;

    /// <summary>Gets whether a user password is currently unlocked in memory for <see cref="SessionEncryptionMode.UserPassword"/> operations.</summary>
    public bool IsPasswordVaultUnlocked
    {
        get
        {
            lock (_vaultLock)
            {
                return _unlockedPasswordBytes is { Length: > 0 };
            }
        }
    }

    /// <summary>Gets the configured encryption mode parsed from <see cref="Settings.SessionEncryptionMode"/>.</summary>
    public SessionEncryptionMode ActiveMode =>
        Enum.TryParse(Settings.SessionEncryptionMode.Value, ignoreCase: true, out SessionEncryptionMode mode)
            ? mode
            : SessionEncryptionMode.WindowsDpapi;

    /// <summary>
    /// Validates and stores <paramref name="password"/> as UTF-8 bytes in memory for decrypting and encrypting password-protected sessions.
    /// When password-encrypted session files already exist, the password is verified against the first one before unlocking.
    /// </summary>
    /// <param name="password">User-supplied vault password.</param>
    /// <returns>True when the vault is unlocked; false when the password is empty or fails verification.</returns>
    public bool UnlockWithPassword(string password)
    {
        if (string.IsNullOrEmpty(password))
        {
            return false;
        }

        byte[] candidateBytes = Encoding.UTF8.GetBytes(password);
        try
        {
            string? sampleEnvelope = FindFirstPasswordSessionEnvelope();
            if (sampleEnvelope is not null && !TryDecryptAesGcm(sampleEnvelope, candidateBytes, out _))
            {
                Log("[WARN] Vault unlock rejected because the supplied password failed AES-GCM verification.", isRun: IsLogEnabled);
                CryptographicOperations.ZeroMemory(candidateBytes);
                return false;
            }

            lock (_vaultLock)
            {
                ZeroUnlockedPasswordBufferLocked();
                _unlockedPasswordBytes = candidateBytes;
                candidateBytes = [];
            }

            Log("[INFO] Password vault unlocked in memory.", isRun: IsLogEnabled);
            return true;
        }
        finally
        {
            if (candidateBytes.Length > 0)
            {
                CryptographicOperations.ZeroMemory(candidateBytes);
            }
        }
    }

    /// <summary>Zeros and discards any unlocked vault password bytes held in memory.</summary>
    public void LockVault()
    {
        lock (_vaultLock)
        {
            ZeroUnlockedPasswordBufferLocked();
        }

        Log("[INFO] Password vault locked and memory cleared.", isRun: IsLogEnabled);
    }

    /// <summary>Checks whether any persisted <c>.mch</c> session file starts with the password AES-GCM envelope prefix.</summary>
    /// <returns>True if at least one password-encrypted session file exists on disk; otherwise false.</returns>
    public bool HasPasswordSessionFiles() => FindFirstPasswordSessionEnvelope() is not null;

    /// <summary>Encrypts a single UTF-8 secret string using current-user Windows DPAPI.</summary>
    /// <param name="plainText">Secret string such as an API key.</param>
    /// <returns>A prefixed Base64 DPAPI envelope, or an empty string when <paramref name="plainText"/> is empty.</returns>
    public string ProtectDpapiString(string plainText)
    {
        if (string.IsNullOrEmpty(plainText))
        {
            return string.Empty;
        }

        byte[] plainBytes = Encoding.UTF8.GetBytes(plainText);
        try
        {
            byte[] cipherBytes = ProtectDpapi(plainBytes);
            return AppConstants.SessionEncryptionPrefixDpapi + Convert.ToBase64String(cipherBytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plainBytes);
        }
    }

    /// <summary>Decrypts a prefixed Windows DPAPI secret string created by <see cref="ProtectDpapiString"/>.</summary>
    /// <param name="protectedText">Prefixed Base64 DPAPI envelope text.</param>
    /// <returns>The decrypted UTF-8 string, or an empty string when missing or invalid.</returns>
    public string UnprotectDpapiString(string protectedText)
    {
        if (string.IsNullOrWhiteSpace(protectedText) ||
            !protectedText.StartsWith(AppConstants.SessionEncryptionPrefixDpapi, StringComparison.Ordinal))
        {
            return string.Empty;
        }

        byte[]? plainBytes = null;
        try
        {
            byte[] cipherBytes = Convert.FromBase64String(protectedText[AppConstants.SessionEncryptionPrefixDpapi.Length..].Trim());
            plainBytes = UnprotectDpapi(cipherBytes);
            return Encoding.UTF8.GetString(plainBytes);
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            Log($"[WARN] Failed to unprotect DPAPI secret string ({ex.GetType().Name}).", isRun: IsLogEnabled);
            return string.Empty;
        }
        finally
        {
            if (plainBytes is not null)
            {
                CryptographicOperations.ZeroMemory(plainBytes);
            }
        }
    }

    /// <summary>Encrypts raw session JSON bytes into a prefixed <c>MCH1:DPAPI:</c> or <c>MCH1:AESGCM:</c> envelope.</summary>
    /// <param name="plainBytes">UTF-8 session payload bytes.</param>
    /// <param name="modeOverride">Optional target mode overriding <see cref="ActiveMode"/>.</param>
    /// <returns>Prefixed Base64 ciphertext envelope string.</returns>
    public string EncryptSessionBytes(byte[] plainBytes, SessionEncryptionMode? modeOverride = null)
    {
        ArgumentNullException.ThrowIfNull(plainBytes);
        SessionEncryptionMode mode = modeOverride ?? ActiveMode;

        if (mode == SessionEncryptionMode.WindowsDpapi)
        {
            byte[] cipherBytes = ProtectDpapi(plainBytes);
            return AppConstants.SessionEncryptionPrefixDpapi + Convert.ToBase64String(cipherBytes);
        }

        byte[]? passwordCopy = CopyUnlockedPasswordBytes();
        if (passwordCopy is null)
        {
            throw new InvalidOperationException("Password vault is locked. Unlock the vault before encrypting sessions with UserPassword mode.");
        }

        try
        {
            return EncryptAesGcm(plainBytes, passwordCopy);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(passwordCopy);
        }
    }

    /// <summary>Attempts to decrypt a session envelope using DPAPI or the currently unlocked password bytes.</summary>
    /// <param name="envelope">Raw file text containing an encrypted session envelope.</param>
    /// <param name="plainBytes">Decrypted UTF-8 payload bytes when decryption succeeds; otherwise empty.</param>
    /// <param name="isLockedByPassword">True when the envelope uses password AES-GCM and cannot be decrypted with current vault state.</param>
    /// <returns>True when decryption succeeded; otherwise false.</returns>
    public bool TryDecryptSessionBytes(string envelope, out byte[] plainBytes, out bool isLockedByPassword)
    {
        plainBytes = [];
        isLockedByPassword = false;

        if (string.IsNullOrWhiteSpace(envelope))
        {
            return false;
        }

        string trimmed = envelope.Trim();
        if (trimmed.StartsWith(AppConstants.SessionEncryptionPrefixDpapi, StringComparison.Ordinal))
        {
            try
            {
                byte[] cipherBytes = Convert.FromBase64String(trimmed[AppConstants.SessionEncryptionPrefixDpapi.Length..]);
                plainBytes = UnprotectDpapi(cipherBytes);
                return true;
            }
            catch (Exception ex) when (ex is FormatException or CryptographicException)
            {
                Log($"[WARN] Failed to decrypt DPAPI session envelope ({ex.GetType().Name}).", isRun: IsLogEnabled);
                return false;
            }
        }

        if (trimmed.StartsWith(AppConstants.SessionEncryptionPrefixAesGcm, StringComparison.Ordinal))
        {
            byte[]? passwordCopy = CopyUnlockedPasswordBytes();
            if (passwordCopy is null)
            {
                isLockedByPassword = true;
                return false;
            }

            try
            {
                if (TryDecryptAesGcm(trimmed, passwordCopy, out plainBytes))
                {
                    return true;
                }

                isLockedByPassword = true;
                return false;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(passwordCopy);
            }
        }

        return false;
    }

    /// <summary>
    /// Re-encrypts all persisted <c>.mch</c> session files to <paramref name="targetMode"/> on a background thread
    /// and updates <see cref="Settings.SessionEncryptionMode"/> after all files succeed.
    /// </summary>
    /// <param name="targetMode">Destination encryption format for persisted sessions.</param>
    /// <param name="newPassword">Password required when migrating to <see cref="SessionEncryptionMode.UserPassword"/> while locked.</param>
    /// <returns>The number of session files rewritten.</returns>
    public Task<int> MigrateAllSessionsAsync(SessionEncryptionMode targetMode, string? newPassword = null) =>
        Task.Run(() => MigrateAllSessionsCore(targetMode, newPassword));

    int MigrateAllSessionsCore(SessionEncryptionMode targetMode, string? newPassword)
    {
        byte[]? targetPasswordBytes = ResolveTargetPasswordBytes(targetMode, newPassword);
        List<(string Path, byte[] PlainBytes)> decryptedSessions = [];

        try
        {
            if (Directory.Exists(AppPaths.SessionsDirectory))
            {
                foreach (string filePath in Directory.EnumerateFiles(AppPaths.SessionsDirectory, SessionFilePattern))
                {
                    string envelope = File.ReadAllText(filePath, Encoding.UTF8);
                    if (!TryDecryptSessionBytes(envelope, out byte[] plainBytes, out bool isLocked))
                    {
                        string reason = isLocked ? "password vault is locked or password does not match" : "envelope format is invalid";
                        throw new InvalidOperationException($"Cannot migrate session '{Path.GetFileName(filePath)}' because {reason}.");
                    }

                    decryptedSessions.Add((filePath, plainBytes));
                }

                foreach ((string filePath, byte[] plainBytes) in decryptedSessions)
                {
                    string reencrypted = targetMode == SessionEncryptionMode.WindowsDpapi
                        ? AppConstants.SessionEncryptionPrefixDpapi + Convert.ToBase64String(ProtectDpapi(plainBytes))
                        : EncryptAesGcm(plainBytes, targetPasswordBytes ?? throw new InvalidOperationException("Target password key is required for AES-GCM migration."));
                    WriteTextAtomic(filePath, reencrypted);
                }
            }

            UpdateVaultAfterMigration(targetMode, targetPasswordBytes);
            targetPasswordBytes = null;

            Settings.SessionEncryptionMode.Value = targetMode.ToString();
            SettingsManager.SaveSettings(AppPaths.ConfigFilePath);
            Log($"[INFO] Migrated {decryptedSessions.Count} session file(s) to {targetMode}.", isRun: IsLogEnabled);
            return decryptedSessions.Count;
        }
        finally
        {
            foreach ((_, byte[] plainBytes) in decryptedSessions)
            {
                CryptographicOperations.ZeroMemory(plainBytes);
            }

            if (targetPasswordBytes is not null)
            {
                CryptographicOperations.ZeroMemory(targetPasswordBytes);
            }
        }
    }

    byte[]? ResolveTargetPasswordBytes(SessionEncryptionMode targetMode, string? newPassword)
    {
        if (targetMode != SessionEncryptionMode.UserPassword)
        {
            return null;
        }

        if (!string.IsNullOrEmpty(newPassword))
        {
            return Encoding.UTF8.GetBytes(newPassword);
        }

        return CopyUnlockedPasswordBytes()
            ?? throw new InvalidOperationException("A password is required to migrate sessions to UserPassword mode.");
    }

    void UpdateVaultAfterMigration(SessionEncryptionMode targetMode, byte[]? targetPasswordBytes)
    {
        lock (_vaultLock)
        {
            ZeroUnlockedPasswordBufferLocked();
            if (targetMode == SessionEncryptionMode.UserPassword && targetPasswordBytes is not null)
            {
                _unlockedPasswordBytes = targetPasswordBytes;
            }
        }
    }

    byte[]? CopyUnlockedPasswordBytes()
    {
        lock (_vaultLock)
        {
            if (_unlockedPasswordBytes is null || _unlockedPasswordBytes.Length == 0)
            {
                return null;
            }

            byte[] copy = new byte[_unlockedPasswordBytes.Length];
            Buffer.BlockCopy(_unlockedPasswordBytes, 0, copy, 0, copy.Length);
            return copy;
        }
    }

    void ZeroUnlockedPasswordBufferLocked()
    {
        if (_unlockedPasswordBytes is null)
        {
            return;
        }

        CryptographicOperations.ZeroMemory(_unlockedPasswordBytes);
        _unlockedPasswordBytes = null;
    }

    static string? FindFirstPasswordSessionEnvelope()
    {
        if (!Directory.Exists(AppPaths.SessionsDirectory))
        {
            return null;
        }

        byte[] prefixBytes = Encoding.UTF8.GetBytes(AppConstants.SessionEncryptionPrefixAesGcm);
        byte[] buffer = new byte[prefixBytes.Length];

        foreach (string filePath in Directory.EnumerateFiles(AppPaths.SessionsDirectory, SessionFilePattern))
        {
            try
            {
                using FileStream stream = new(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                int read = stream.Read(buffer, 0, buffer.Length);
                if (read == prefixBytes.Length && buffer.AsSpan(0, read).SequenceEqual(prefixBytes))
                {
                    stream.Position = 0;
                    using StreamReader reader = new(stream, Encoding.UTF8);
                    return reader.ReadToEnd().Trim();
                }
            }
            catch (IOException ex)
            {
                Log($"[WARN] Could not inspect session header '{Path.GetFileName(filePath)}': {ex.Message}", isRun: IsLogEnabled);
            }
        }

        return null;
    }

    static string EncryptAesGcm(byte[] plainBytes, byte[] passwordBytes)
    {
        byte[] salt = RandomNumberGenerator.GetBytes(SaltByteLength);
        byte[] nonce = RandomNumberGenerator.GetBytes(NonceByteLength);
        byte[] derivedKey = Rfc2898DeriveBytes.Pbkdf2(passwordBytes, salt, Pbkdf2Iterations, HashAlgorithmName.SHA512, DerivedKeyByteLength);
        try
        {
            byte[] payload = new byte[MinimumAesGcmPayloadLength + plainBytes.Length];
            Buffer.BlockCopy(salt, 0, payload, 0, SaltByteLength);
            Buffer.BlockCopy(nonce, 0, payload, SaltByteLength, NonceByteLength);

            Span<byte> tagSpan = payload.AsSpan(SaltByteLength + NonceByteLength, TagByteLength);
            Span<byte> cipherSpan = payload.AsSpan(MinimumAesGcmPayloadLength, plainBytes.Length);

            using AesGcm aesGcm = new(derivedKey, TagByteLength);
            aesGcm.Encrypt(nonce, plainBytes, cipherSpan, tagSpan);
            return AppConstants.SessionEncryptionPrefixAesGcm + Convert.ToBase64String(payload);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(derivedKey);
        }
    }

    static bool TryDecryptAesGcm(string envelope, byte[] passwordBytes, out byte[] plainBytes)
    {
        plainBytes = [];
        if (!envelope.StartsWith(AppConstants.SessionEncryptionPrefixAesGcm, StringComparison.Ordinal))
        {
            return false;
        }

        byte[] payload;
        try
        {
            payload = Convert.FromBase64String(envelope[AppConstants.SessionEncryptionPrefixAesGcm.Length..].Trim());
        }
        catch (FormatException)
        {
            return false;
        }

        if (payload.Length < MinimumAesGcmPayloadLength)
        {
            return false;
        }

        ReadOnlySpan<byte> salt = payload.AsSpan(0, SaltByteLength);
        ReadOnlySpan<byte> nonce = payload.AsSpan(SaltByteLength, NonceByteLength);
        ReadOnlySpan<byte> tag = payload.AsSpan(SaltByteLength + NonceByteLength, TagByteLength);
        ReadOnlySpan<byte> cipher = payload.AsSpan(MinimumAesGcmPayloadLength);

        byte[] derivedKey = Rfc2898DeriveBytes.Pbkdf2(passwordBytes, salt, Pbkdf2Iterations, HashAlgorithmName.SHA512, DerivedKeyByteLength);
        byte[] output = new byte[cipher.Length];
        try
        {
            using AesGcm aesGcm = new(derivedKey, TagByteLength);
            aesGcm.Decrypt(nonce, cipher, tag, output);
            plainBytes = output;
            return true;
        }
        catch (CryptographicException)
        {
            CryptographicOperations.ZeroMemory(output);
            return false;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(derivedKey);
        }
    }

    static byte[] ProtectDpapi(byte[] plainBytes) =>
        OperatingSystem.IsWindows()
            ? ProtectedData.Protect(plainBytes, null, DataProtectionScope.CurrentUser)
            : throw new PlatformNotSupportedException("Windows DPAPI encryption is only supported on Windows.");

    static byte[] UnprotectDpapi(byte[] cipherBytes) =>
        OperatingSystem.IsWindows()
            ? ProtectedData.Unprotect(cipherBytes, null, DataProtectionScope.CurrentUser)
            : throw new PlatformNotSupportedException("Windows DPAPI decryption is only supported on Windows.");

    internal static void WriteTextAtomic(string targetPath, string content)
    {
        string tempPath = targetPath + TempFileExtension;
        byte[] utf8Bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(content);
        using (FileStream stream = new(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            stream.Write(utf8Bytes, 0, utf8Bytes.Length);
            stream.Flush(flushToDisk: true);
        }

        if (File.Exists(targetPath))
        {
            File.Replace(tempPath, targetPath, destinationBackupFileName: null);
        }
        else
        {
            File.Move(tempPath, targetPath);
        }
    }
}
