# Architettura

## Progetti

| Progetto | Ruolo | Dipende da |
|---|---|---|
| `TD.Migration.Core` | Modelli (elementi, file, manifest), opzioni, sicurezza dei percorsi, registro, avanzamento | — |
| `TD.Migration.Security` | Cifratura AES-256-GCM a blocchi, derivazione chiavi, SHA-256 | Core |
| `TD.Migration.Discovery` | Profili utente (registro ProfileList, SID), cartelle note (SHGetKnownFolderPath / User Shell Folders), catalogo categorie, dischi offline, dischi secondari | Core |
| `TD.Migration.Engine` | Analisi (Scanner), backup (BackupWriter), lettura (BackupReader), verifica, ripristino (Restorer) | Core, Security |
| `TD.Migration.Applications` | Inventario programmi installati (chiavi Uninstall 32/64 bit e utente) con indicazioni di reinstallazione | Core |
| `TD.Migration.Network` | Connessione a NAS/condivisioni SMB con credenziali in sola memoria | Core |
| `TD.Migration.Reporting` | Report HTML/JSON, cronologia | Core, Engine |
| `TD.Migration.Services` | Orchestrazione dei flussi completi, usata da interfaccia e CLI | tutti i precedenti |
| `TD.Migration.App` | Interfaccia WPF in italiano (procedure guidate) | Services |
| `TD.Migration.Cli` | `td-migrate`, riga di comando per tecnici e automazioni | Services |
| `TD.Migration.Tests` | Test automatici con dati sintetici (runner interno) | Services |

Le librerie puntano a `net10.0` (non `-windows`): il motore è testabile anche su Linux in CI; le API Windows (registro, shell32, mpr) sono isolate e protette da `OperatingSystem.IsWindows()`.

## Flusso di backup

```
Discovery ──► Scanner ──► BackupWriter ──► BackupVerifier ──► Report
 (utenti,      (manifest:   (copia con hash,    (rilettura e      (HTML/JSON
  categorie)    file, esclusi) .tdpart → rename,  SHA-256)          + cronologia)
                               giornale, cifratura)
```

1. **Discovery** costruisce gli elementi migrabili per ogni profilo dal `CategoryCatalog` (cartelle note, Outlook, Office, browser, Thunderbird, Sticky Notes, sfondo…), più cartelle pubbliche e cartelle dei dischi secondari.
2. **Scanner** percorre solo gli elementi selezionati: non segue junction e collegamenti simbolici, salta i segnaposto cloud (attributi `RECALL_ON_DATA_ACCESS`, `RECALL_ON_OPEN`, `OFFLINE`), applica esclusioni globali e per elemento, assegna le sottocartelle condivise all'elemento più specifico (niente duplicati).
3. **BackupWriter** scrive l'intestazione e il manifest pianificato, poi copia in parallelo controllato: per ogni file legge una sola volta, calcola lo SHA-256 mentre copia (o cifra), scrive `nome.tdpart`, fa `flush` su disco, rinomina. Ogni file completato viene annotato nel giornale (`journal.jsonl`) per la ripresa.
4. Al termine scrive il manifest definitivo, elimina piano e giornale e verifica l'intero backup rileggendolo.

## Flusso di ripristino

1. **BackupReader** valida l'intestazione, verifica la password (HMAC di controllo), decifra e **valida il manifest come dato non fidato** (percorsi relativi, nomi riservati, `..`, flussi alternativi NTFS, riferimenti a elementi inesistenti).
2. **Restorer** calcola la destinazione di ogni elemento (cartelle note reali dell'utente di destinazione, profilo, cartella pubblica, ripiego per altri dischi), applica l'associazione utenti e la modalità "solo se vuota" per i profili di programma.
3. Per ogni file: confronto con l'eventuale file esistente (identico per hash → saltato; diverso → politica conflitti, mai eliminazione), scrittura `.tdpart` con verifica SHA-256 dei dati letti dal backup, rinomina, ripristino di date e attributi. Le cartelle di destinazione vengono controllate per impedire scritture attraverso junction/symlink.

## Stato e cronologia

- Stato di un'operazione: dentro il backup stesso (`td-backup.json` con stato, `manifest.plan.json`, `journal.jsonl`). Così la ripresa funziona anche spostando il disco su un altro PC.
- Cronologia, impostazioni, registri e report locali: `%LOCALAPPDATA%\TecnicoDigitale\TDMigration`.

## Estendibilità

- **Nuove categorie / adattatori applicazione**: aggiungere una voce in `CategoryCatalog.BuildProfileItems` con percorso sorgente, filtri, destinazione, modalità di ripristino e intervento manuale. Il resto del motore non cambia.
- **Indicazioni sui programmi**: tabella `AppInventory.Hints`; dalla v0.6 associazione ID Winget e reinstallazione.
- **Trasporto LAN (v0.3)**: il motore lavora su "sorgente file → destinazione file"; il trasporto di rete sarà un nuovo writer/reader sullo stesso formato di manifest.
