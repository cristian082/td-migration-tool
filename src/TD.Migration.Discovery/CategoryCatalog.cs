using TD.Migration.Core;

namespace TD.Migration.Discovery;

/// <summary>
/// Catalogo delle categorie di dati per profilo utente: definisce cosa migrare, cosa escludere e quali
/// interventi manuali segnalare. È il punto in cui aggiungere nuovi adattatori per applicazioni specifiche.
/// </summary>
public static class CategoryCatalog
{
    /// <summary>Esclusioni globali applicate a tutti gli elementi (cache, temporanei, file di blocco).</summary>
    public static readonly string[] GlobalExcludes =
    [
        "desktop.ini", "Thumbs.db", "ehthumbs.db", "~$*", "*.tmp", "*.temp", "$RECYCLE.BIN",
        "System Volume Information", ".~lock.*#", "*.crdownload", "*.partial", "*.tdpart"
    ];

    /// <summary>Cartelle note: chiave canonica → (percorso predefinito nel profilo, nome visualizzato, categoria).</summary>
    public static readonly (string Key, string[] DefaultPath, string Display, DataCategory Category)[] KnownFolders =
    [
        ("Desktop", ["Desktop"], "Desktop", DataCategory.Desktop),
        ("Documents", ["Documents"], "Documenti", DataCategory.Documents),
        ("Downloads", ["Downloads"], "Download", DataCategory.Downloads),
        ("Pictures", ["Pictures"], "Immagini", DataCategory.Pictures),
        ("Videos", ["Videos"], "Video", DataCategory.Videos),
        ("Music", ["Music"], "Musica", DataCategory.Music),
        ("Favorites", ["Favorites"], "Preferiti (Internet Explorer/Esplora risorse)", DataCategory.Favorites),
        ("Links", ["Links"], "Collegamenti", DataCategory.Links),
        ("Contacts", ["Contacts"], "Contatti", DataCategory.Contacts),
        ("SavedGames", ["Saved Games"], "Partite salvate", DataCategory.SavedGames),
    ];

    private static readonly string[] MozillaExcludes =
    [
        "crashes", "minidumps", "datareporting", "saved-telemetry-pings", "cache2", "startupCache",
        "logins.json", "logins-backup.json", "key4.db", "key3.db", "signons.sqlite",
        "cookies.sqlite", "cookies.sqlite-wal", "cookies.sqlite-shm", "parent.lock", "lock", "*.lock"
    ];

    private const string MozillaPasswordsNote =
        "Password salvate e cookie di accesso non vengono copiati per sicurezza: andranno reinseriti.";

    public static string DefaultKnownFolderPath(string profilePath, string key)
    {
        var def = KnownFolders.FirstOrDefault(k => k.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
        if (def.Key is null) throw new ArgumentException($"Cartella nota sconosciuta: {key}");
        return Path.Combine([profilePath, .. def.DefaultPath]);
    }

    /// <summary>Crea gli elementi migrabili di un profilo.</summary>
    /// <param name="knownFolders">Percorsi reali delle cartelle note (se assenti si usano quelli predefiniti).</param>
    public static List<MigrationItem> BuildProfileItems(string userName, string profilePath,
        IReadOnlyDictionary<string, string> knownFolders, int userIndex)
    {
        var items = new List<MigrationItem>();
        string Id(string suffix) => $"u{userIndex:00}-{suffix}";
        string P(params string[] parts) => Path.Combine([profilePath, .. parts]);

        foreach (var kf in KnownFolders)
        {
            var path = knownFolders.TryGetValue(kf.Key, out var real) && !string.IsNullOrWhiteSpace(real)
                ? real : P(kf.DefaultPath);
            items.Add(new MigrationItem
            {
                Id = Id(kf.Key.ToLowerInvariant()), Category = kf.Category, DisplayName = kf.Display,
                OwnerUser = userName, SourcePath = path, TargetKind = TargetKind.KnownFolder, TargetName = kf.Key,
                Note = IsInsideOneDrive(path, profilePath) ? "Cartella reindirizzata su OneDrive: vengono copiati solo i file disponibili in locale." : null,
            });
        }

        // OneDrive: i file sono già nel cloud. Non selezionato per evitare duplicati dopo l'accesso sul nuovo PC.
        if (Directory.Exists(profilePath))
        {
            int n = 0;
            foreach (var dir in SafeDirectories(profilePath).Where(d => Path.GetFileName(d).StartsWith("OneDrive", StringComparison.OrdinalIgnoreCase)))
            {
                items.Add(new MigrationItem
                {
                    Id = Id($"onedrive{(n++ == 0 ? "" : n.ToString())}"), Category = DataCategory.OneDrive,
                    DisplayName = Path.GetFileName(dir), OwnerUser = userName, SourcePath = dir,
                    TargetKind = TargetKind.ProfileRelative, TargetName = Path.GetFileName(dir) + " (copia migrata)",
                    Selected = false,
                    Note = "I file solo-cloud (segnaposto) non vengono scaricati. Di norma basta accedere a OneDrive sul nuovo PC.",
                    ManualAction = "Accedere a OneDrive sul nuovo PC con l'account del cliente e attendere la sincronizzazione.",
                });
            }
        }

        items.Add(new MigrationItem
        {
            Id = Id("outlook-pst"), Category = DataCategory.OutlookPst, DisplayName = "Archivi Outlook (PST)",
            OwnerUser = userName, SourcePath = P("AppData", "Local", "Microsoft", "Outlook"),
            IncludeFilePatterns = ["*.pst"], TargetKind = TargetKind.KnownFolder, TargetName = "Documents/File di Outlook",
            Note = "I file OST non vengono copiati: si rigenerano dal server di posta. Chiudere Outlook prima del backup.",
            ManualAction = "In Outlook classico: File > Apri ed esporta > Apri file di dati di Outlook, e collegare i PST ripristinati.",
        });
        items.Add(new MigrationItem
        {
            Id = Id("outlook-signatures"), Category = DataCategory.OutlookSignatures, DisplayName = "Firme di Outlook",
            OwnerUser = userName, SourcePath = P("AppData", "Roaming", "Microsoft", "Signatures"),
            TargetKind = TargetKind.ProfileRelative, TargetName = "AppData/Roaming/Microsoft/Signatures",
            ManualAction = "Verificare la firma predefinita in Outlook (File > Opzioni > Posta > Firme). Il nuovo Outlook usa firme salvate nel cloud.",
        });
        items.Add(new MigrationItem
        {
            Id = Id("office-templates"), Category = DataCategory.OfficeTemplates, DisplayName = "Modelli di Office",
            OwnerUser = userName, SourcePath = P("AppData", "Roaming", "Microsoft", "Templates"),
            TargetKind = TargetKind.ProfileRelative, TargetName = "AppData/Roaming/Microsoft/Templates",
        });
        items.Add(new MigrationItem
        {
            Id = Id("office-dictionaries"), Category = DataCategory.CustomDictionaries, DisplayName = "Dizionari personalizzati di Office",
            OwnerUser = userName, SourcePath = P("AppData", "Roaming", "Microsoft", "UProof"),
            TargetKind = TargetKind.ProfileRelative, TargetName = "AppData/Roaming/Microsoft/UProof",
        });
        items.Add(new MigrationItem
        {
            Id = Id("sticky-notes"), Category = DataCategory.StickyNotes, DisplayName = "Note adesive (Sticky Notes)",
            OwnerUser = userName,
            SourcePath = P("AppData", "Local", "Packages", "Microsoft.MicrosoftStickyNotes_8wekyb3d8bbwe", "LocalState"),
            TargetKind = TargetKind.ProfileRelative,
            TargetName = "AppData/Local/Packages/Microsoft.MicrosoftStickyNotes_8wekyb3d8bbwe/LocalState",
            RestoreMode = RestoreMode.OnlyIfTargetMissing,
            ManualAction = "Se le note non compaiono: installare/aprire Sticky Notes, chiuderlo e ripetere il ripristino di questo elemento. Con account Microsoft le note si sincronizzano dal cloud.",
        });
        items.Add(new MigrationItem
        {
            Id = Id("thunderbird"), Category = DataCategory.Thunderbird, DisplayName = "Profili Thunderbird",
            OwnerUser = userName, SourcePath = P("AppData", "Roaming", "Thunderbird"),
            ExcludePatterns = [.. MozillaExcludes], TargetKind = TargetKind.ProfileRelative,
            TargetName = "AppData/Roaming/Thunderbird", RestoreMode = RestoreMode.OnlyIfTargetMissing,
            Note = "Chiudere Thunderbird prima del backup. " + MozillaPasswordsNote,
            ManualAction = "Installare Thunderbird sul nuovo PC prima di avviarlo per la prima volta, poi reinserire le password degli account.",
        });
        items.Add(new MigrationItem
        {
            Id = Id("firefox"), Category = DataCategory.Firefox, DisplayName = "Profili Firefox",
            OwnerUser = userName, SourcePath = P("AppData", "Roaming", "Mozilla", "Firefox"),
            ExcludePatterns = [.. MozillaExcludes], TargetKind = TargetKind.ProfileRelative,
            TargetName = "AppData/Roaming/Mozilla/Firefox", RestoreMode = RestoreMode.OnlyIfTargetMissing,
            Note = "Chiudere Firefox prima del backup. " + MozillaPasswordsNote,
            ManualAction = "Installare Firefox e avviarlo: segnalibri, cronologia ed estensioni vengono ripresi dal profilo. Reinserire le password o usare Firefox Sync.",
        });
        AddChromium(items, Id("chrome"), DataCategory.ChromeBookmarks, "Preferiti Google Chrome", userName,
            P("AppData", "Local", "Google", "Chrome", "User Data"), "AppData/Local/Google/Chrome/User Data");
        AddChromium(items, Id("edge"), DataCategory.EdgeBookmarks, "Preferiti Microsoft Edge", userName,
            P("AppData", "Local", "Microsoft", "Edge", "User Data"), "AppData/Local/Microsoft/Edge/User Data");
        AddChromium(items, Id("brave"), DataCategory.BraveBookmarks, "Preferiti Brave", userName,
            P("AppData", "Local", "BraveSoftware", "Brave-Browser", "User Data"), "AppData/Local/BraveSoftware/Brave-Browser/User Data");
        items.Add(new MigrationItem
        {
            Id = Id("wallpaper"), Category = DataCategory.Wallpaper, DisplayName = "Sfondo del desktop",
            OwnerUser = userName, SourcePath = P("AppData", "Roaming", "Microsoft", "Windows", "Themes"),
            IncludeFilePatterns = ["TranscodedWallpaper", "*.jpg", "*.png"], MaxDepth = 0,
            TargetKind = TargetKind.KnownFolder, TargetName = "Pictures/Sfondo precedente",
            ManualAction = "Lo sfondo è stato copiato in Immagini\\Sfondo precedente: impostarlo dalle Impostazioni (il file TranscodedWallpaper è un'immagine JPEG).",
        });
        return items;
    }

    private static void AddChromium(List<MigrationItem> items, string id, DataCategory cat, string display,
        string user, string source, string target)
    {
        items.Add(new MigrationItem
        {
            Id = id, Category = cat, DisplayName = display, OwnerUser = user, SourcePath = source,
            IncludeFilePatterns = ["Bookmarks", "Bookmarks.bak", "Custom Dictionary.txt"], MaxDepth = 1,
            ExcludePatterns = ["Cache", "Code Cache", "GPUCache", "Service Worker", "IndexedDB", "Extensions", "Crashpad"],
            TargetKind = TargetKind.ProfileRelative, TargetName = target, RestoreMode = RestoreMode.OnlyIfTargetMissing,
            Note = "Vengono copiati solo preferiti e dizionario: password e cookie sono protetti da DPAPI e non sono trasferibili.",
            ManualAction = "Accedere al browser con l'account del cliente (sincronizzazione) oppure, se i preferiti sono in \"Da verificare\", importarli dal browser.",
        });
    }

    public static MigrationItem PublicFoldersItem(string publicPath) => new()
    {
        Id = "public", Category = DataCategory.PublicFolders, DisplayName = "Cartelle pubbliche",
        SourcePath = publicPath, TargetKind = TargetKind.PublicRelative, TargetName = "",
        ExcludePatterns = ["Libraries", "AccountPictures", "Roaming", "Desktop/*.lnk"],
        Note = "Esclusi i collegamenti del desktop pubblico, che puntano a programmi del vecchio PC.",
    };

    public static MigrationItem CustomFolderItem(string path, int index) => new()
    {
        Id = $"custom-{index:000}", Category = DataCategory.CustomFolder,
        DisplayName = $"Cartella personalizzata: {path}", SourcePath = path,
        TargetKind = TargetKind.AbsoluteOrFallback, TargetName = path,
    };

    public static bool IsInsideOneDrive(string path, string profilePath)
    {
        try
        {
            var rel = Path.GetRelativePath(profilePath, path);
            return rel.StartsWith("OneDrive", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    internal static IEnumerable<string> SafeDirectories(string path)
    {
        try { return Directory.GetDirectories(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }
}
