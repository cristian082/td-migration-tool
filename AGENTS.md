# Istruzioni per agenti e collaboratori

- Lingua: interfaccia, messaggi, documentazione e commenti in **italiano**; identificatori del codice in inglese.
- Prima di ogni commit: `dotnet run --project tests/TD.Migration.Tests` deve dare 0 falliti; aggiornare `CHANGELOG.md` e `ROADMAP.md`.
- Commit piccoli e descrittivi in italiano.
- **Vietato**: operazioni distruttive sui dati (cancellazioni, mirror, sovrascritture senza conservare l'originale); disattivare antivirus/firewall/BitLocker; estrarre password, cookie, token o dati DPAPI; copiare Program Files, servizi, driver o rami di registro; aggiungere telemetria.
- Ogni percorso proveniente da un backup è un dato non fidato: passare sempre da `PathSafety.CombineUnder`.
- Scrittura file: sempre `.tdpart` + flush + rinomina; verifica SHA-256.
- Nuove dipendenze NuGet solo con motivazione in `docs/adr/DECISIONI.md` e voce in `THIRD_PARTY_NOTICES.md` (licenza compatibile con software proprietario: no GPL/AGPL).
- Nuove categorie di dati: `CategoryCatalog` (Discovery) + test con dati sintetici.
- Funzioni non ancora implementate: indicarle esplicitamente come future nell'interfaccia, mai simularle.
- Formato del backup: modifiche incompatibili → incrementare `AppInfo.BackupFormatVersion` e documentare in `docs/BACKUP_FORMAT.md`.
