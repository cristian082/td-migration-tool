using System.Runtime.InteropServices;
using TD.Migration.Core;

namespace TD.Migration.Engine;

/// <summary>Spazio libero di un percorso (anche UNC). Iniettabile nei test per simulare il disco pieno.</summary>
public interface IFreeSpaceProvider
{
    long? GetFreeBytes(string path);
}

public sealed class SystemFreeSpaceProvider : IFreeSpaceProvider
{
    public static readonly SystemFreeSpaceProvider Instance = new();

    public long? GetFreeBytes(string path)
    {
        try
        {
            var existing = path;
            while (!Directory.Exists(existing))
            {
                var parent = Path.GetDirectoryName(existing);
                if (string.IsNullOrEmpty(parent)) return null;
                existing = parent;
            }
            if (OperatingSystem.IsWindows())
                return GetDiskFreeSpaceEx(existing, out var avail, out _, out _) ? (long)avail : null;
            return new DriveInfo(existing).AvailableFreeSpace;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetDiskFreeSpaceEx(string directory, out ulong freeAvailable, out ulong total, out ulong totalFree);
}

internal static class IoErrors
{
    private const int ErrorSharingViolation = 32, ErrorLockViolation = 33, ErrorDiskFull = 112, ErrorHandleDiskFull = 39;

    public static bool IsLocked(IOException e) => (e.HResult & 0xFFFF) is ErrorSharingViolation or ErrorLockViolation;
    public static bool IsDiskFull(IOException e) => (e.HResult & 0xFFFF) is ErrorDiskFull or ErrorHandleDiskFull
        || e.Message.Contains("No space left", StringComparison.OrdinalIgnoreCase);

    public static string Describe(Exception e) => e switch
    {
        FileNotFoundException or DirectoryNotFoundException => "File non trovato (eliminato o spostato durante l'operazione).",
        UnauthorizedAccessException => "Accesso negato.",
        PathTooLongException => "Percorso troppo lungo.",
        IOException io when IsLocked(io) => "File in uso da un altro programma (bloccato). Chiudere il programma e riprendere.",
        IOException io when IsDiskFull(io) => "Spazio su disco esaurito.",
        System.Security.Cryptography.CryptographicException => "Dati cifrati alterati o danneggiati.",
        _ => e.Message,
    };
}

internal static class FileTimes
{
    public static void Apply(string path, FileRecord rec, bool attributes = true)
    {
        try
        {
            File.SetCreationTimeUtc(path, rec.CreationUtc);
            File.SetLastWriteTimeUtc(path, rec.LastWriteUtc);
            var attrs = rec.Attributes & (FileAttributes.Hidden | FileAttributes.ReadOnly | FileAttributes.Archive);
            if (attributes && OperatingSystem.IsWindows() && attrs != 0) File.SetAttributes(path, attrs);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentOutOfRangeException) { }
    }
}
