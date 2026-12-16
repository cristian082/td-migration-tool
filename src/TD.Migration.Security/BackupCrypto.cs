using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace TD.Migration.Security;

/// <summary>
/// Cifratura dei backup con le sole primitive della libreria standard .NET (CNG su Windows):
///  - chiave principale: PBKDF2-HMAC-SHA256 (600.000 iterazioni, sale casuale di 16 byte);
///  - chiave per file: HKDF-SHA256 con sale casuale di 32 byte per file;
///  - dati: AES-256-GCM a blocchi da 1 MiB, nonce = contatore del blocco, AAD = indice + flag di fine.
/// Il flag di fine autenticato impedisce troncamenti e riordini dei blocchi senza che vengano rilevati.
/// </summary>
public static class BackupCrypto
{
    public const int DefaultIterations = 600_000;
    public const int ChunkSize = 1 << 20;
    private const int TagSize = 16;
    private static ReadOnlySpan<byte> Magic => "TDE1"u8;
    private const byte FormatVersion = 1;
    private static readonly byte[] HkdfInfo = "td-migration-file-v1"u8.ToArray();
    private static readonly byte[] KeyCheckLabel = "td-migration-keycheck-v1"u8.ToArray();

    public static bool IsSupported => AesGcm.IsSupported;

    public static byte[] NewSalt(int length = 16) => RandomNumberGenerator.GetBytes(length);

    public static byte[] DeriveMasterKey(string password, byte[] salt, int iterations)
    {
        if (string.IsNullOrEmpty(password)) throw new ArgumentException("Password vuota.");
        var pwd = Encoding.UTF8.GetBytes(password);
        try { return Rfc2898DeriveBytes.Pbkdf2(pwd, salt, iterations, HashAlgorithmName.SHA256, 32); }
        finally { CryptographicOperations.ZeroMemory(pwd); }
    }

    public static byte[] ComputeKeyCheck(byte[] masterKey) => HMACSHA256.HashData(masterKey, KeyCheckLabel);

    public static bool VerifyKeyCheck(byte[] masterKey, byte[] expected) =>
        CryptographicOperations.FixedTimeEquals(ComputeKeyCheck(masterKey), expected);

    /// <summary>Cifra <paramref name="source"/> in <paramref name="destination"/>. Restituisce i byte in chiaro letti.</summary>
    public static long Encrypt(Stream source, Stream destination, byte[] masterKey,
        IncrementalHash? plainHash = null, Action<long>? onBytes = null, CancellationToken ct = default)
    {
        var salt = RandomNumberGenerator.GetBytes(32);
        var fileKey = HKDF.DeriveKey(HashAlgorithmName.SHA256, masterKey, 32, salt, HkdfInfo);
        try
        {
            destination.Write(Magic);
            destination.WriteByte(FormatVersion);
            destination.Write(salt);
            Span<byte> cs = stackalloc byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(cs, ChunkSize);
            destination.Write(cs);

            using var gcm = new AesGcm(fileKey, TagSize);
            var buf = new byte[ChunkSize];
            var next = new byte[ChunkSize];
            var cipher = new byte[ChunkSize];
            var tag = new byte[TagSize];
            long total = 0, index = 0;
            Span<byte> nonce = stackalloc byte[12];
            Span<byte> aad = stackalloc byte[9];
            Span<byte> head = stackalloc byte[5];
            int n = ReadFull(source, buf);
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                int m = n == ChunkSize ? ReadFull(source, next) : 0;
                bool final = m == 0;
                plainHash?.AppendData(buf, 0, n);
                BuildNonceAndAad(index, final, nonce, aad);
                gcm.Encrypt(nonce, buf.AsSpan(0, n), cipher.AsSpan(0, n), tag, aad);
                head[0] = final ? (byte)1 : (byte)0;
                BinaryPrimitives.WriteInt32LittleEndian(head[1..], n);
                destination.Write(head);
                destination.Write(cipher, 0, n);
                destination.Write(tag);
                total += n;
                onBytes?.Invoke(n);
                if (final) break;
                (buf, next) = (next, buf);
                n = m;
                index++;
            }
            CryptographicOperations.ZeroMemory(buf);
            CryptographicOperations.ZeroMemory(next);
            return total;
        }
        finally { CryptographicOperations.ZeroMemory(fileKey); }
    }

    /// <summary>Decifra e autentica. Lancia <see cref="CryptographicException"/> se i dati sono alterati o la chiave è errata.</summary>
    public static long Decrypt(Stream source, Stream? destination, byte[] masterKey,
        IncrementalHash? plainHash = null, Action<long>? onBytes = null, CancellationToken ct = default)
    {
        Span<byte> header = stackalloc byte[4 + 1 + 32 + 4];
        if (ReadFull(source, header) != header.Length || !header[..4].SequenceEqual(Magic))
            throw new CryptographicException("File cifrato non riconosciuto o danneggiato.");
        if (header[4] != FormatVersion)
            throw new CryptographicException($"Versione di cifratura non supportata: {header[4]}.");
        var salt = header.Slice(5, 32).ToArray();
        int chunkSize = BinaryPrimitives.ReadInt32LittleEndian(header[37..]);
        if (chunkSize <= 0 || chunkSize > 16 * ChunkSize)
            throw new CryptographicException("Dimensione dei blocchi non valida.");

        var fileKey = HKDF.DeriveKey(HashAlgorithmName.SHA256, masterKey, 32, salt, HkdfInfo);
        try
        {
            using var gcm = new AesGcm(fileKey, TagSize);
            var cipher = new byte[chunkSize];
            var plain = new byte[chunkSize];
            var tag = new byte[TagSize];
            Span<byte> head = stackalloc byte[5];
            Span<byte> nonce = stackalloc byte[12];
            Span<byte> aad = stackalloc byte[9];
            long total = 0, index = 0;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                if (ReadFull(source, head) != 5) throw new CryptographicException("Backup troncato: blocco finale mancante.");
                bool final = head[0] == 1;
                if (head[0] > 1) throw new CryptographicException("Intestazione di blocco non valida.");
                int len = BinaryPrimitives.ReadInt32LittleEndian(head[1..]);
                if (len < 0 || len > chunkSize) throw new CryptographicException("Lunghezza di blocco non valida.");
                if (ReadFull(source, cipher.AsSpan(0, len)) != len || ReadFull(source, tag) != TagSize)
                    throw new CryptographicException("Backup troncato.");
                BuildNonceAndAad(index, final, nonce, aad);
                gcm.Decrypt(nonce, cipher.AsSpan(0, len), tag, plain.AsSpan(0, len), aad);
                plainHash?.AppendData(plain, 0, len);
                destination?.Write(plain, 0, len);
                total += len;
                onBytes?.Invoke(len);
                if (final) break;
                index++;
            }
            if (source.ReadByte() != -1) throw new CryptographicException("Dati inattesi dopo il blocco finale.");
            CryptographicOperations.ZeroMemory(plain);
            return total;
        }
        finally { CryptographicOperations.ZeroMemory(fileKey); }
    }

    public static byte[] EncryptBytes(byte[] plain, byte[] masterKey)
    {
        using var input = new MemoryStream(plain);
        using var output = new MemoryStream();
        Encrypt(input, output, masterKey);
        return output.ToArray();
    }

    public static byte[] DecryptBytes(byte[] data, byte[] masterKey)
    {
        using var input = new MemoryStream(data);
        using var output = new MemoryStream();
        Decrypt(input, output, masterKey);
        return output.ToArray();
    }

    private static void BuildNonceAndAad(long index, bool final, Span<byte> nonce, Span<byte> aad)
    {
        nonce.Clear();
        BinaryPrimitives.WriteInt64BigEndian(nonce[4..], index);
        BinaryPrimitives.WriteInt64BigEndian(aad, index);
        aad[8] = final ? (byte)1 : (byte)0;
    }

    private static int ReadFull(Stream s, Span<byte> buffer)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            int r = s.Read(buffer[total..]);
            if (r == 0) break;
            total += r;
        }
        return total;
    }
}

public static class Hashing
{
    public static string ToHex(byte[] hash) => Convert.ToHexStringLower(hash);

    public static string Sha256File(string path, CancellationToken ct = default)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20, FileOptions.SequentialScan);
        using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buf = new byte[1 << 20];
        int r;
        while ((r = fs.Read(buf)) > 0) { ct.ThrowIfCancellationRequested(); h.AppendData(buf, 0, r); }
        return ToHex(h.GetHashAndReset());
    }
}
