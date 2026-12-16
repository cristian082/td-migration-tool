using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using TD.Migration.Core;

namespace TD.Migration.Network;

/// <summary>
/// Connessione a NAS e cartelle condivise SMB (Synology, QNAP, OpenMediaVault, Windows).
/// Le credenziali restano solo in memoria e la connessione è temporanea (non viene ricordata da Windows).
/// Il trasferimento diretto in rete locale tra due PC è previsto nella v0.3.
/// </summary>
public static class NetworkShare
{
    public static bool IsUncPath(string path) => path.StartsWith(@"\\", StringComparison.Ordinal) && !path.StartsWith(@"\\?\", StringComparison.Ordinal);

    /// <summary>Estrae \\server\condivisione da un percorso UNC.</summary>
    public static string ShareRoot(string uncPath)
    {
        var parts = uncPath.TrimStart('\\').Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) throw new MigrationException("Percorso di rete non valido: usare il formato \\\\server\\condivisione.");
        return $@"\\{parts[0]}\{parts[1]}";
    }

    public static bool IsReachable(string path)
    {
        try { return Directory.Exists(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Apre una connessione autenticata alla condivisione. Restituisce un oggetto da rilasciare a fine lavoro.</summary>
    [SupportedOSPlatform("windows")]
    public static IDisposable Connect(string uncPath, string userName, string password)
    {
        var root = ShareRoot(uncPath);
        var res = new NetResource { Type = 1 /* RESOURCETYPE_DISK */, RemoteName = root };
        int err = WNetAddConnection2(ref res, password, userName, 0x4 /* CONNECT_TEMPORARY */);
        if (err == 1219) // ERROR_SESSION_CREDENTIAL_CONFLICT: già connessi con altre credenziali
            throw new MigrationException("Esiste già una connessione a questo server con credenziali diverse. Chiuderla (net use /delete) o usare quelle credenziali.");
        if (err is 86 or 1326) throw new MigrationException("Nome utente o password non corretti per la condivisione di rete.");
        if (err != 0) throw new MigrationException($"Connessione a {root} non riuscita: {new Win32Exception(err).Message}");
        return new Connection(root);
    }

    [SupportedOSPlatform("windows")]
    private sealed class Connection(string root) : IDisposable
    {
        private bool _closed;
        public void Dispose()
        {
            if (_closed) return;
            _closed = true;
            WNetCancelConnection2(root, 0, false);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NetResource
    {
        public int Scope;
        public int Type;
        public int DisplayType;
        public int Usage;
        public string? LocalName;
        public string? RemoteName;
        public string? Comment;
        public string? Provider;
    }

    [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
    private static extern int WNetAddConnection2(ref NetResource netResource, string password, string username, int flags);

    [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
    private static extern int WNetCancelConnection2(string name, int flags, bool force);
}
