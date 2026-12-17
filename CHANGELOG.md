# Changelog

Formato: [Keep a Changelog](https://keepachangelog.com/it/1.1.0/) · versionamento semantico.

## [Non rilasciato]
### Modificato
- Identità visiva ufficiale Tecnico Digitale: icona dell'app dal simbolo del marchio con distintivo di migrazione, simbolo nell'intestazione, logo completo nei report HTML, colori dei temi allineati alla palette del marchio.

### Corretto
- Ogni compilazione riuscita su main pubblica la release «Ultima versione» con ZIP e checksum (download stabile, non soggetto alla scadenza degli artifact).
- Test di scollegamento del disco reso affidabile su Windows (la destinazione sparita viene simulata senza spostare cartelle con file aperti).
- GitHub Actions aggiornate (checkout/setup-dotnet v5).

## [0.2.0-alpha] – 2026-12-16
### Aggiunto
- Motore di analisi: profili Windows (ProfileList/SID, account locali, dominio, Entra ID), cartelle note anche reindirizzate, catalogo categorie (Outlook PST e firme, Office, Thunderbird, Firefox, preferiti Chrome/Edge/Brave, Sticky Notes, sfondo, cartelle pubbliche, dischi secondari, cartelle personalizzate), esclusioni di cache e credenziali, gestione junction/symlink e segnaposto OneDrive.
- Recupero da disco offline (rilevamento installazioni Windows e profili, sola lettura).
- Backup portatile su disco esterno/NAS con SHA-256 per file, copia parallela controllata, tentativi automatici, file temporanei `.tdpart`, giornale e ripresa, verifica finale.
- Cifratura opzionale AES-256-GCM con PBKDF2-SHA256.
- Ripristino con associazione utenti, verifica d'integrità, politiche dei conflitti senza eliminazioni, protezione da path traversal e symlink, modalità simulazione/anteprima.
- Report HTML/JSON con marchio Tecnico Digitale, cronologia, registri.
- Inventario programmi installati con indicazioni di reinstallazione.
- Interfaccia WPF in italiano: schermata principale a 8 voci, procedure guidate di backup e ripristino, analisi, cronologia, impostazioni (tema chiaro/scuro, modalità avanzata).
- Riga di comando `td-migrate` (analyze, backup, resume, verify, info, restore).
- 23 test automatici con dati sintetici; script di build, GitHub Actions, pacchetto ZIP con checksum.
- Documentazione: analisi concorrenti, architettura, decisioni, formato backup, test, guida utente, limitazioni.
