# TD Migration Tool

Strumento professionale e gratuito per la migrazione di dati, profili e configurazioni tra computer Windows 10/11, sviluppato da **Tecnico Digitale** ([tecnicodigitale.it](https://tecnicodigitale.it)).

Portatile (file singolo, nessuna installazione), interamente in italiano, senza account, abbonamenti, cloud o telemetria.

> **Stato: 0.2.0-alpha.** Motore di backup/ripristino completo e testato con dati sintetici; interfaccia grafica da collaudare su Windows reale. Leggere [Limitazioni note](docs/user/LIMITAZIONI_NOTE.md).

## Cosa fa oggi
- Rileva utenti, cartelle note (anche reindirizzate su OneDrive), Outlook (PST, firme), modelli e dizionari Office, Thunderbird, Firefox, preferiti Chrome/Edge/Brave, note adesive, sfondo, cartelle pubbliche, dati su dischi secondari, cartelle personalizzate.
- Backup portatile su HDD/SSD esterno, NAS o cartella condivisa (SMB/UNC), facoltativamente **cifrato AES-256-GCM**.
- Recupero da **vecchio disco offline** collegato via USB, in sola lettura.
- **SHA-256 di ogni file** calcolato in copia, verificato sul backup e di nuovo al ripristino.
- Ripresa dopo interruzione o scollegamento del disco; file parziali mai scambiati per validi.
- Associazione utenti vecchio → nuovo PC, gestione conflitti **senza mai eliminare file**.
- Modalità simulazione; report HTML/JSON con marchio Tecnico Digitale; cronologia; inventario programmi installati.
- Interfaccia WPF con procedure guidate (modalità semplice e avanzata, tema chiaro/scuro) e riga di comando `td-migrate`.

## Struttura
```
src/TD.Migration.Core          modelli, sicurezza percorsi, registro
src/TD.Migration.Security      cifratura e hash
src/TD.Migration.Discovery     profili, cartelle note, categorie, dischi offline
src/TD.Migration.Engine        analisi, backup, verifica, ripristino
src/TD.Migration.Applications  inventario programmi
src/TD.Migration.Network       NAS/SMB
src/TD.Migration.Reporting     report e cronologia
src/TD.Migration.Services      flussi completi (GUI + CLI)
src/TD.Migration.App           interfaccia WPF
src/TD.Migration.Cli           riga di comando td-migrate
tests/TD.Migration.Tests       test automatici con dati sintetici
docs/                          architettura, decisioni, formato backup, test, guide
```

## Compilazione
Requisiti: .NET SDK 10.0 (Windows per l'interfaccia WPF).

```powershell
./build/build.ps1                 # build, test, pubblicazione file singolo, ZIP + SHA256SUMS in .\artifacts
dotnet run --project tests/TD.Migration.Tests
```
Su Linux/macOS `./build/build.sh` compila e testa motore e CLI. GitHub Actions (`.github/workflows/build.yml`) esegue test su Linux e Windows, produce lo ZIP e, sui tag `v*`, una release. Firma del codice: `build.ps1 -Sign -CertPath …` (richiede un certificato valido; oggi gli eseguibili **non sono firmati**).

## Documentazione
- [Guida utente](docs/user/GUIDA_UTENTE.md) · [Limitazioni note](docs/user/LIMITAZIONI_NOTE.md)
- [Architettura](docs/ARCHITECTURE.md) · [Decisioni](docs/adr/DECISIONI.md) · [Formato del backup](docs/BACKUP_FORMAT.md)
- [Analisi concorrenti](docs/COMPETITOR_ANALYSIS.md) · [Test e collaudo](docs/TESTING.md)
- [Roadmap](ROADMAP.md) · [Changelog](CHANGELOG.md) · [Sicurezza](SECURITY.md)

## Licenza
Software proprietario © 2026 Tecnico Digitale – CRISOFT di Cristiano Salidu. Tutti i diritti riservati. Vedi [LICENSE.txt](LICENSE.txt). Nessun componente di terze parti incluso oltre al runtime .NET (vedi [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)).
