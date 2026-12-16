# Compilazione e rilascio

1. Installare .NET SDK 10.0 su Windows 10/11 x64.
2. `./build/build.ps1` → compila la soluzione, esegue i test, pubblica `TDMigrationTool.exe` e `td-migrate.exe` (self-contained, file singolo, win-x64) e crea in `artifacts\`:
   - `TD-Migration-Tool-<versione>-win-x64.zip` (eseguibili, guida, limitazioni, notice, changelog)
   - `SHA256SUMS.txt`
   - `test-results.txt`
3. Firma (facoltativa): `./build/build.ps1 -Sign -CertPath C:\percorso\cert.pfx` con `TD_SIGN_CERT_PASSWORD` impostata. Senza certificato il build segnala che gli eseguibili non sono firmati.
4. Rilascio: aggiornare `Version` in `Directory.Build.props` e `CHANGELOG.md`, creare il tag `vX.Y.Z` e fare push: GitHub Actions crea la release (prerelease) con ZIP e checksum.

In ambienti senza accesso a nuget.org impostare `TD_OFFLINE=1` per disattivare il controllo online delle vulnerabilità dei pacchetti (le librerie e la CLI non usano pacchetti esterni; l'interfaccia WPF richiede i pacchetti di riferimento Windows Desktop di Microsoft, scaricati dall'SDK).
