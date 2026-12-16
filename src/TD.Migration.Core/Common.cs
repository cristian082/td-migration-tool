using System.Reflection;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TD.Migration.Core;

public static class AppInfo
{
    public const string ProductName = "TD Migration Tool";
    public const string Manufacturer = "Tecnico Digitale";
    public const string Website = "https://tecnicodigitale.it";
    /// <summary>Versione del formato di backup. Incrementare solo con modifiche incompatibili.</summary>
    public const int BackupFormatVersion = 1;

    public static string Version { get; } =
        typeof(AppInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion?.Split('+')[0]
        ?? "0.0.0";
}

public static class Json
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static readonly JsonSerializerOptions Compact = new(Options) { WriteIndented = false };

    public static byte[] Serialize<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value, Options);
    public static T Deserialize<T>(ReadOnlySpan<byte> data) =>
        JsonSerializer.Deserialize<T>(data, Options) ?? throw new InvalidDataException("JSON non valido.");
}

/// <summary>Eccezione con messaggio già pronto per l'utente (in italiano).</summary>
public class MigrationException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Il disco o la condivisione di destinazione non è più raggiungibile.</summary>
public sealed class DestinationUnavailableException(string message, Exception? inner = null) : MigrationException(message, inner);

/// <summary>Password del backup errata.</summary>
public sealed class WrongPasswordException() : MigrationException("La password non è corretta per questo backup.");

/// <summary>Controlli di sicurezza sui percorsi: protezione da path traversal e nomi non validi.</summary>
public static class PathSafety
{
    private static readonly char[] Forbidden = ['<', '>', ':', '"', '|', '?', '*', '\0'];
    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON","PRN","AUX","NUL","COM1","COM2","COM3","COM4","COM5","COM6","COM7","COM8","COM9",
        "LPT1","LPT2","LPT3","LPT4","LPT5","LPT6","LPT7","LPT8","LPT9"
    };

    public static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>
    /// Valida un percorso relativo proveniente da un manifest (dato non fidato) e lo restituisce normalizzato con "/".
    /// Rifiuta percorsi assoluti, "..", flussi alternativi NTFS, caratteri di controllo e nomi riservati.
    /// </summary>
    public static string ValidateRelative(string relative)
    {
        if (string.IsNullOrWhiteSpace(relative)) throw new InvalidDataException("Percorso relativo vuoto.");
        var normalized = relative.Replace('\\', '/');
        if (normalized.StartsWith('/') || Path.IsPathRooted(relative))
            throw new InvalidDataException($"Percorso assoluto non ammesso: {relative}");
        var parts = normalized.Split('/');
        foreach (var part in parts)
        {
            if (part.Length == 0 || part == "." || part == "..")
                throw new InvalidDataException($"Percorso non sicuro: {relative}");
            if (part.IndexOfAny(Forbidden) >= 0 || part.Any(c => c < 32))
                throw new InvalidDataException($"Carattere non ammesso nel percorso: {relative}");
            var stem = part.Split('.')[0].TrimEnd();
            if (ReservedNames.Contains(stem))
                throw new InvalidDataException($"Nome riservato di Windows nel percorso: {relative}");
        }
        return string.Join('/', parts);
    }

    /// <summary>Combina radice e percorso relativo garantendo che il risultato resti dentro la radice.</summary>
    public static string CombineUnder(string root, string relative)
    {
        var safe = ValidateRelative(relative);
        var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var combined = Path.GetFullPath(Path.Combine(fullRoot, safe.Replace('/', Path.DirectorySeparatorChar)));
        if (!combined.StartsWith(fullRoot + Path.DirectorySeparatorChar, PathComparison))
            throw new InvalidDataException($"Il percorso esce dalla cartella consentita: {relative}");
        return combined;
    }

    public static bool IsSameOrInside(string path, string parent)
    {
        var p = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var r = Path.TrimEndingDirectorySeparator(Path.GetFullPath(parent));
        return p.Equals(r, PathComparison) || p.StartsWith(r + Path.DirectorySeparatorChar, PathComparison);
    }

    /// <summary>Rende un testo utilizzabile come nome di cartella.</summary>
    public static string ToSafeName(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var c in text)
            sb.Append(c < 32 || Forbidden.Contains(c) || c == '/' || c == '\\' ? '_' : c);
        var s = sb.ToString().Trim().TrimEnd('.');
        return s.Length == 0 ? "_" : s;
    }
}

public static class ByteFormat
{
    public static string Format(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double v = bytes; int u = 0;
        while (v >= 1024 && u < units.Length - 1) { v /= 1024; u++; }
        return u == 0 ? $"{bytes} B" : $"{v:0.##} {units[u]}";
    }
}
