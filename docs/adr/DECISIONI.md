# Decisioni architetturali (ADR)

## ADR-001 — C# / .NET 10 LTS e WPF
**Decisione:** .NET 10 LTS, WPF per l'interfaccia, pubblicazione self-contained a file singolo win-x64.
**Motivi:** accesso diretto alle API Windows (registro, cartelle note, SMB), supporto LTS, nessun runtime da installare sul PC del cliente, WPF maturo e completamente offline. Alternative valutate: WinUI 3 (pacchettizzazione più complessa, eseguibile portatile meno immediato), Avalonia (dipendenza esterna non necessaria su un prodotto solo Windows), Electron/Tauri (peso, runtime web, superficie d'attacco maggiore).

## ADR-002 — Motore di copia proprio invece di Robocopy
**Decisione:** copia gestita in .NET; Robocopy non viene invocato.
**Motivi:** serve calcolare lo SHA-256 durante la lettura (una sola passata), cifrare al volo, scrivere su file temporaneo e rinominare solo dopo il `flush`, mantenere un manifest per file e un giornale di ripresa. Con Robocopy servirebbe una seconda lettura per l'hash e il parsing dei log. Nessuna opzione distruttiva (/MIR, /PURGE, /MOVE) è presente nel codice.
**Conseguenze:** prestazioni da verificare su dischi reali (vedi TESTING.md); la parallelizzazione è configurabile (1–8).

## ADR-003 — Nessuna dipendenza NuGet; JSON al posto di SQLite
**Decisione:** solo libreria standard .NET. Stato delle operazioni nel backup stesso (JSON + JSON Lines), cronologia in `history.jsonl`.
**Motivi:** il backup deve essere autosufficiente e riprendibile da qualsiasi PC; SQLite richiederebbe una libreria nativa da estrarre nel file singolo e non porta vantaggi con i volumi attuali (decine/centinaia di migliaia di file). Inventario dipendenze vuoto → nessun problema di licenze.
**Rivalutare** se la cronologia diventa interrogabile (ricerca clienti, statistiche).

## ADR-004 — Cifratura AES-256-GCM a blocchi, PBKDF2-SHA256
**Decisione:** chiave principale da password con PBKDF2-HMAC-SHA256 (600.000 iterazioni, sale 16 byte); chiave per file con HKDF-SHA256 e sale casuale di 32 byte; blocchi da 1 MiB autenticati con indice e flag di fine nell'AAD; HMAC di controllo per riconoscere la password errata.
**Motivi:** primitive della libreria standard (CNG su Windows), nessuna crittografia "fatta in casa" a livello di algoritmo; la costruzione a blocchi permette file di qualsiasi dimensione con memoria costante e rileva troncamenti/riordini. Argon2id sarebbe preferibile per la derivazione ma richiede una libreria esterna (rivalutare in v0.9).

## ADR-005 — Formato del backup: cartella navigabile
**Decisione:** il backup è una cartella (`TD-Backup_<nome>_<data>`) con `data/<elemento>/<percorso>` in chiaro, oppure nomi opachi `data/xx/<indice>.tde` se cifrato. Nessun archivio unico.
**Motivi:** in caso di emergenza un tecnico recupera i file con Esplora file anche senza il programma; nessun limite di dimensione; ripresa per singolo file; compatibile con NAS Linux (Synology, QNAP, OMV). Versione del formato in `td-backup.json`; i formati futuri incrementano `formatVersion` e il lettore rifiuta versioni sconosciute con messaggio chiaro.

## ADR-006 — Struttura dei progetti
Rispetto alla struttura proposta: `Backup` è confluito in `Engine` (backup e ripristino condividono formato e pipeline), `Profiles` in `Discovery`; aggiunti `Services` (orchestrazione condivisa GUI/CLI) e `Cli`.

## ADR-007 — Test senza framework esterni
**Decisione:** runner di test interno (attributo `[Test]`, asserzioni minime).
**Motivi:** l'ambiente di sviluppo iniziale non aveva accesso a nuget.org; il runner gira ovunque senza pacchetti. Migrabile a xUnit/MSTest quando conveniente: i test sono metodi statici indipendenti.

## ADR-008 — Sicurezza delle credenziali
**Decisione:** non si trasferiscono password, cookie, token o dati protetti da DPAPI/Windows Hello (Chrome "Login Data", Edge, `logins.json`/`key4.db` di Mozilla, `cookies.sqlite`). Le credenziali NAS restano in memoria e la connessione è temporanea. Il report elenca cosa va riconfigurato.

## ADR-009 — Privilegi
**Decisione:** manifest `asInvoker`; l'elevazione viene chiesta solo quando serve (profili di altri utenti, scrittura in profili altrui) con il pulsante «Riavvia come amministratore».
