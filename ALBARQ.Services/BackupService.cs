using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using ALBARQ.Core.Interfaces;
using Microsoft.Extensions.Logging;

namespace ALBARQ.Services;

/// <summary>
/// Backup & restore service — FR-SEC-003/004/005.
/// .abk format: ZIP containing:
///   - database.sqlite.enc (AES-256-GCM encrypted SQLite blob)
///   - manifest.txt (metadata + KDF salt + GCM nonce)
///   - checksum.txt (SHA-256 of the plaintext DB)
///
/// v1.1: PBKDF2-SHA256 (200k iterations) derives the AES key from a user-supplied
/// passphrase + the per-backup salt. AES-GCM provides confidentiality + integrity.
/// The ZIP itself is unencrypted so the manifest is inspectable.
///
/// Q-locked: backup must run automatically (daily 23:00 + on app close) AND
/// copy to USB if drive labeled ALBARQ-BKP is inserted.
/// </summary>
public class BackupService : IBackupService
{
    private const int KdfIterations = 200_000;
    private const int KeyBytes = 32;        // AES-256
    private const int SaltBytes = 16;
    private const int NonceBytes = 12;      // GCM standard
    private const int TagBytes = 16;        // GCM standard
    private const string EncryptedEntryName = "database.sqlite.enc";

    private readonly string _dbPath;
    private readonly ILogger<BackupService> _log;
    private readonly string _usbLabel;

    public BackupService(string dbPath, string usbLabel, ILogger<BackupService> log)
    {
        _dbPath = dbPath;
        _usbLabel = usbLabel;
        _log = log;
    }

    /// <summary>FR-SEC-005: create an encrypted .abk backup.</summary>
    /// <param name="targetPath">output .abk file path</param>
    /// <param name="passphrase">passphrase used to derive the AES key. If null/empty, a
    /// machine-bound random key is used and the blob cannot be restored on another machine —
    /// suitable for fast local backup but not portable.</param>
    public void BackupNow(string targetPath, string? passphrase = null)
    {
        try
        {
            var dir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            if (!File.Exists(_dbPath)) throw new FileNotFoundException("Database not found", _dbPath);

            // Read the plaintext db into memory (it's small — ~5 MB max)
            var plaintext = File.ReadAllBytes(_dbPath);

            // Derive key (PBKDF2 if passphrase, else machine-bound random)
            byte[] salt = RandomNumberGenerator.GetBytes(SaltBytes);
            byte[] rawKey;     // the actual 32-byte AES key
            byte[]? dpapiSeal = null;  // DPAPI-wrapped rawKey, written to manifest if machine-bound
            bool machineOnly = string.IsNullOrEmpty(passphrase);
            if (machineOnly)
            {
                rawKey = RandomNumberGenerator.GetBytes(KeyBytes);
                try
                {
                    dpapiSeal = ProtectedData.Protect(rawKey, null, DataProtectionScope.CurrentUser);
                }
                catch
                {
                    // No DPAPI — backup will only be restorable in this process until restart.
                    _log.LogWarning("DPAPI unavailable — machine-bound backup is not durable across restarts on this machine.");
                }
            }
            else
            {
                rawKey = Rfc2898DeriveBytes.Pbkdf2(
                    Encoding.UTF8.GetBytes(passphrase),
                    salt,
                    KdfIterations,
                    HashAlgorithmName.SHA256,
                    KeyBytes);
            }

            // Encrypt with AES-256-GCM
            byte[] nonce = RandomNumberGenerator.GetBytes(NonceBytes);
            byte[] ciphertext;
            byte[] tag;
            using (var aes = new AesGcm(rawKey))
            {
                ciphertext = new byte[plaintext.Length];
                tag = new byte[TagBytes];
                aes.Encrypt(nonce, plaintext, ciphertext, tag);
            }

            // Write .abk
            using var zip = ZipFile.Open(targetPath, ZipArchiveMode.Create);
            // Encrypted DB entry: nonce(12) || tag(16) || ciphertext
            var encEntry = zip.CreateEntry(EncryptedEntryName, CompressionLevel.Optimal);
            using (var es = encEntry.Open())
            {
                es.Write(nonce, 0, nonce.Length);
                es.Write(tag, 0, tag.Length);
                es.Write(ciphertext, 0, ciphertext.Length);
            }

            // Manifest
            var manifest = new StringBuilder();
            manifest.AppendLine($"CreatedAt: {DateTime.UtcNow:o}");
            manifest.AppendLine($"AppVersion: 1.0.0");
            manifest.AppendLine($"DbPath: {_dbPath}");
            manifest.AppendLine($"Encryption: AES-256-GCM");
            manifest.AppendLine($"MachineBound: {(machineOnly ? "true" : "false")}");
            if (!machineOnly)
            {
                manifest.AppendLine($"Kdf: PBKDF2-SHA256");
                manifest.AppendLine($"KdfIterations: {KdfIterations}");
                manifest.AppendLine($"Salt: {Convert.ToBase64String(salt)}");
            }
            else if (dpapiSeal != null)
            {
                // Seal the raw key with DPAPI so only the same Windows user can unwrap it
                manifest.AppendLine($"KeySeal: {Convert.ToBase64String(dpapiSeal)}");
            }
            var manifestEntry = zip.CreateEntry("manifest.txt");
            using (var sw = new StreamWriter(manifestEntry.Open()))
                sw.Write(manifest.ToString());

            // Plaintext checksum (lets the user verify before restore)
            var checksum = ComputeChecksumBytes(plaintext);
            var checksumEntry = zip.CreateEntry("checksum.txt");
            using (var sw = new StreamWriter(checksumEntry.Open()))
                sw.Write(checksum);

            _log.LogInformation("Encrypted backup created: {Path} ({Mode})", targetPath, machineOnly ? "machine-bound" : "passphrase");
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Backup failed: {Path}", targetPath);
            throw;
        }
    }

    public bool Restore(string backupPath, string passphrase)
    {
        if (!File.Exists(backupPath)) throw new FileNotFoundException(backupPath);

        var tempDir = Path.Combine(Path.GetTempPath(), "albarq_restore_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            ZipFile.ExtractToDirectory(backupPath, tempDir);

            var encPath = Path.Combine(tempDir, EncryptedEntryName);
            if (!File.Exists(encPath)) throw new InvalidOperationException($"Backup missing {EncryptedEntryName}");
            var manifestPath = Path.Combine(tempDir, "manifest.txt");
            if (!File.Exists(manifestPath)) throw new InvalidOperationException("Backup missing manifest.txt");

            // Parse manifest
            var machineBound = false;
            int kdfIterations = KdfIterations;
            byte[]? salt = null;
            byte[]? keySeal = null;
            foreach (var line in File.ReadAllLines(manifestPath))
            {
                if (line.StartsWith("MachineBound:", StringComparison.OrdinalIgnoreCase))
                    machineBound = line.Substring(13).Trim().Equals("true", StringComparison.OrdinalIgnoreCase);
                else if (line.StartsWith("KdfIterations:", StringComparison.OrdinalIgnoreCase))
                    int.TryParse(line.Substring(14).Trim(), out kdfIterations);
                else if (line.StartsWith("Salt:", StringComparison.OrdinalIgnoreCase))
                    salt = Convert.FromBase64String(line.Substring(5).Trim());
                else if (line.StartsWith("KeySeal:", StringComparison.OrdinalIgnoreCase))
                    keySeal = Convert.FromBase64String(line.Substring(8).Trim());
            }

            // Read encrypted blob: nonce(12) || tag(16) || ciphertext
            var encBytes = File.ReadAllBytes(encPath);
            if (encBytes.Length < NonceBytes + TagBytes)
                throw new InvalidOperationException("Encrypted backup is truncated.");
            var nonce = new byte[NonceBytes];
            var tag = new byte[TagBytes];
            var ciphertext = new byte[encBytes.Length - NonceBytes - TagBytes];
            Buffer.BlockCopy(encBytes, 0, nonce, 0, NonceBytes);
            Buffer.BlockCopy(encBytes, NonceBytes, tag, 0, TagBytes);
            Buffer.BlockCopy(encBytes, NonceBytes + TagBytes, ciphertext, 0, ciphertext.Length);

            // Derive / unwrap key
            byte[] rawKey;
            if (machineBound)
            {
                if (keySeal == null)
                    throw new InvalidOperationException("Machine-bound backup missing KeySeal — cannot restore.");
                try
                {
                    rawKey = ProtectedData.Unprotect(keySeal, null, DataProtectionScope.CurrentUser);
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException(
                        "Cannot decrypt machine-bound backup on this Windows user account. " +
                        "Either the user account changed or the backup was created on another machine. " +
                        "Use a passphrase-encrypted backup for portability. " + ex.Message);
                }
                if (rawKey.Length != KeyBytes)
                    throw new InvalidOperationException("KeySeal unwrap produced wrong-length key — backup is corrupted.");
            }
            else
            {
                if (salt == null) throw new InvalidOperationException("Manifest missing salt for passphrase-encrypted backup.");
                rawKey = Rfc2898DeriveBytes.Pbkdf2(
                    Encoding.UTF8.GetBytes(passphrase),
                    salt,
                    kdfIterations,
                    HashAlgorithmName.SHA256,
                    KeyBytes);
            }

            // Decrypt
            byte[] plaintext;
            using (var aes = new AesGcm(rawKey))
            {
                plaintext = new byte[ciphertext.Length];
                aes.Decrypt(nonce, ciphertext, tag, plaintext);
            }

            // Verify checksum
            var expectedChecksum = File.ReadAllText(Path.Combine(tempDir, "checksum.txt")).Trim();
            var actualChecksum = ComputeChecksumBytes(plaintext);
            if (expectedChecksum != actualChecksum)
                throw new InvalidOperationException("Backup checksum mismatch — file may be corrupted or wrong passphrase.");

            // Safety backup of current db before restore
            if (File.Exists(_dbPath))
            {
                var safety = _dbPath + ".safety-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss");
                File.Copy(_dbPath, safety, true);
                _log.LogWarning("Safety backup created at {Path} before restore", safety);
            }

            File.WriteAllBytes(_dbPath, plaintext);
            _log.LogInformation("Encrypted restore complete from {Path}", backupPath);
            return true;
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* ignore */ }
        }
    }

    public IEnumerable<BackupFile> ListBackups(string directory)
    {
        if (!Directory.Exists(directory)) return new List<BackupFile>();
        return Directory.GetFiles(directory, "*.abk")
            .Select(f => new FileInfo(f))
            .OrderByDescending(fi => fi.CreationTime)
            .Select(fi => new BackupFile
            {
                Path = fi.FullName,
                Filename = fi.Name,
                CreatedAt = fi.CreationTime,
                SizeBytes = fi.Length
            });
    }

    /// <summary>
    /// FR-SEC-004: USB drive auto-detect. Returns the first removable drive with the configured label.
    /// </summary>
    public string? FindUsbDrive()
    {
        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                if (drive.DriveType == DriveType.Removable && drive.IsReady)
                {
                    if (string.Equals(drive.VolumeLabel, _usbLabel, StringComparison.OrdinalIgnoreCase))
                        return drive.RootDirectory.FullName;
                }
            }
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "USB drive scan failed");
        }
        return null;
    }

    private string ComputeChecksumBytes(byte[] data)
    {
        using var sha = SHA256.Create();
        var hash = sha.ComputeHash(data);
        return Convert.ToHexString(hash);
    }
}
