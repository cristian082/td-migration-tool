# Test e collaudo

## Test automatici
Eseguire: `dotnet run --project tests/TD.Migration.Tests` (oppure `build/build.ps1`, `build/build.sh`). Tutti i test usano **dati sintetici** generati al momento (utente fittizio "Mario Rossi"); nessun dato personale reale.

### Esito dell'ultima esecuzione (16/12/2026, Ubuntu 24.04, .NET 10.0.116)
22 superati · 0 falliti · 1 saltato (solo Windows).

| Area | Test | Stato |
|---|---|---|
| Sicurezza | Path traversal, percorsi assoluti, nomi riservati, flussi NTFS nel manifest | ✅ automatico |
| Sicurezza | Cifratura: round-trip ai bordi dei blocchi da 1 MiB, file vuoto | ✅ automatico |
| Sicurezza | Chiave errata, byte alterato, troncamento, blocco finale rimosso, dati in coda | ✅ automatico |
| Sicurezza | Report HTML con testo ostile codificato; password assente da report, registro e backup | ✅ automatico |
| Rilevamento | Disco offline: profili, esclusione Default/Public/cartelle di sistema | ✅ automatico |
| Rilevamento | Desktop/Documenti reindirizzati su OneDrive (anche nomi italiani) | ✅ automatico |
| Analisi | Esclusioni: cache, temporanei, OST, password Chrome/Mozilla, `desktop.ini`, `~$*` | ✅ automatico |
| Analisi | Collegamenti simbolici (cartella e file) non seguiti | ✅ automatico |
| Analisi | Cartella personalizzata dentro Documenti senza duplicati | ✅ automatico |
| Motore | Migliaia di piccoli file (3.000+), file grande (12 MB), percorsi > 260 caratteri, Unicode (giapponese, greco, accenti, €), file nascosti, date preservate | ✅ automatico |
| Motore | Backup cifrato: nomi non visibili, intestazione senza dati personali, password errata/mancante | ✅ automatico |
| Motore | Conflitti: identici saltati, mantieni entrambi, salta, sostituisci conservando il vecchio | ✅ automatico |
| Motore | Ripristino ripetuto senza duplicati | ✅ automatico |
| Motore | Modalità simulazione (backup e ripristino) non scrive nulla | ✅ automatico |
| Motore | Interruzione + ripresa; file modificato dopo l'interruzione viene ricopiato; nessun `.tdpart` lasciato | ✅ automatico |
| Motore | Backup corrotto: rilevato dalla verifica, file non ripristinato | ✅ automatico |
| Motore | Manifest manomesso con `../` rifiutato | ✅ automatico |
| Motore | Junction/symlink nella destinazione: nessuna scrittura fuori cartella | ✅ automatico |
| Motore | Disco pieno: blocco preventivo prima di scrivere | ✅ automatico |
| Motore | Disco di destinazione scollegato durante la copia → errore chiaro → ricollegato → ripresa completata | ✅ automatico |
| Motore | Ripristino parziale, utenti con nomi diversi, utente non associato | ✅ automatico |
| Motore | Contenuto già presente (Thunderbird) → "Da verificare", nessuna sovrascrittura | ✅ automatico |
| Motore | File bloccato da altro programma | ⏳ automatico, **solo su Windows** (eseguito in CI Windows) |

## Test manuali eseguiti
- CLI su disco offline sintetico (Linux): analisi, backup, ripristino con associazione utente, report HTML. ✅

## Da effettuare (non ancora eseguiti)
| Caso | Dove |
|---|---|
| Compilazione e avvio dell'interfaccia WPF | Windows 10/11 o GitHub Actions (nell'ambiente di sviluppo NuGet non era raggiungibile) |
| Rilevamento profili reali (ProfileList, SID, account Microsoft/Entra ID), cartelle note via API | Windows 10 e 11 |
| Permessi insufficienti (utente standard che legge altri profili) | Windows |
| Rimozione fisica del disco USB durante la copia | Hardware reale |
| Interruzione della rete verso NAS (Synology, QNAP, OpenMediaVault, condivisione Windows) | Rete reale |
| Prestazioni su HDD USB 3.0, SSD, NAS gigabit (scelta del parallelismo) | Hardware reale |
| Disco offline SATA/NVMe via adattatore, disco BitLocker sbloccato | Hardware reale |
| Migrazione Windows 10 → Windows 11 completa | **Collaudo Dell OptiPlex 3060 SFF** |

## Collaudo previsto: vecchio PC → Dell OptiPlex 3060 SFF
1. Sul vecchio PC: avviare come amministratore, «Analizza computer», salvare il report (fotografia dello stato iniziale).
2. «Trasferisci da questo PC» su disco esterno, **prima in simulazione**, poi reale; verificare `report-backup.html` (0 errori o errori motivati).
3. Sul Dell (Windows pulito, primo accesso con l'account del cliente già fatto): «Ricevi dati su questo PC», anteprima, ripristino.
4. Controlli a campione: 10 documenti aperti, foto, PST collegato in Outlook, firme, preferiti, profilo Thunderbird; confronto conteggi del report.
5. Verificare che sul vecchio PC e sul disco originale nulla sia cambiato.
6. Annotare tempi, velocità e problemi in `docs/COLLAUDI.md`.
