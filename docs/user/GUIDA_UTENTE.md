# TD Migration Tool — Guida rapida

Programma portatile: non si installa. Copiare `TDMigrationTool.exe` su una chiavetta o sul disco di backup e avviarlo su entrambi i computer. Nessun account, nessuna connessione Internet richiesta.

## Prima di iniziare (vecchio PC)
1. Chiudere Outlook, Thunderbird, browser e programmi gestionali (i file aperti potrebbero risultare "bloccati").
2. Collegare un disco esterno con spazio sufficiente (il programma lo verifica prima di iniziare) oppure tenere a portata il percorso del NAS (`\\nas\backup`).
3. Per copiare più utenti avviare il programma **come amministratore** (pulsante «Riavvia come amministratore»).

## 1. Sul vecchio computer — «Trasferisci da questo PC»
1. **Sorgente**: «Questo computer».
2. **Analisi**: automatica; mostra utenti e dimensioni.
3. **Selezione**: gli elementi consigliati sono già spuntati (Desktop, Documenti, Immagini, Download, Video, Musica, Preferiti, archivi PST, firme Outlook, modelli Office, Thunderbird, Firefox, preferiti Chrome/Edge/Brave, note adesive, cartelle pubbliche). I dati sui dischi secondari (es. `D:\Dati`) vanno spuntati a mano. OneDrive è escluso perché i file sono già nel cloud.
4. **Destinazione**: scegliere il disco esterno o il NAS; nome del backup (es. cognome del cliente); facoltativamente **cifratura con password**.
5. **Verifica**: controlla spazio, cosa verrà copiato, cosa escluso e gli interventi manuali previsti.
6. **Trasferimento**: copia con verifica SHA-256 di ogni file. Si può interrompere: il backup si riprende senza ricopiare i file già fatti.
7. **Report**: salvato anche dentro il backup (`report\report-backup.html`).

## 2. Sul nuovo computer — «Ricevi dati su questo PC»
1. Accedere a Windows **con l'account del cliente** (almeno un primo accesso, così il profilo esiste). Se OneDrive è attivo, i Documenti potrebbero essere in OneDrive: il programma usa automaticamente le cartelle reali.
2. Collegare il disco: il backup viene trovato da solo. Inserire la password se cifrato.
3. **Contenuto**: scegliere cosa ripristinare.
4. **Utenti**: associare gli utenti del vecchio PC a quelli del nuovo (anche con nomi diversi).
5. **Anteprima**: destinazioni, conflitti e operazioni manuali, senza scrivere nulla.
6. **Ripristino**: ogni file viene verificato con SHA-256 prima di essere messo al suo posto. Se un file esiste già: viene mantenuto e il nuovo salvato come «nome (migrato)» (impostazione predefinita). **Nessun file viene mai eliminato.**
7. **Report**: salvato in `Documenti\TD Migration\Report`; contiene le operazioni ancora da fare (es. collegare i PST in Outlook, reinserire password, reinstallare programmi).

## Recupero da un vecchio disco
«Recupera dati da un vecchio disco»: collegare il disco del PC guasto con un adattatore USB; il programma trova l'installazione di Windows e i profili. Il disco viene solo letto. Dischi BitLocker: sbloccarli prima da Esplora file con la chiave di ripristino del cliente.

## Riga di comando (tecnici)
```
td-migrate analyze
td-migrate backup --dest E:\ --label "Rossi" --encrypt
td-migrate backup --offline F:\ --dest E:\ --include-drives
td-migrate verify --backup E:\TD-Backup_Rossi_20261216_101500
td-migrate restore --backup E:\TD-Backup_Rossi_... --map "Mario=mrossi" --simulate
td-migrate restore --backup E:\TD-Backup_Rossi_...
```
Password: richiesta a video o tramite variabile d'ambiente `TD_BACKUP_PASSWORD` (mai come argomento).

## Dove sono i file del programma
`%LOCALAPPDATA%\TecnicoDigitale\TDMigration`: impostazioni, cronologia, report e registri delle operazioni.
