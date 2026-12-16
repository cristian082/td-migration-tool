# Analisi dei concorrenti

Data: 16/12/2026. Fonti: siti ufficiali e documentazione dei produttori, schede di rivenditori, changelog pubblici, forum tecnici (Technibble). Prezzi e limiti sono indicativi e vanno riverificati prima di citarli a un cliente.

## Matrice comparativa

| Prodotto | Licenza / costo | Dati utente | Programmi | Profili/utenti | Trasferimento | Punti forti | Criticità |
|---|---|---|---|---|---|---|---|
| **Laplink PCmover Professional** | Commerciale, a licenza per uso (circa 60 $ per 1 trasferimento) | Sì, selettivo | Sì, trasferisce le applicazioni "pronte all'uso" (non tutte) | Più utenti, locali/AD/Entra ID | Rete, cavo Laplink, USB, immagine | La migrazione più completa del mercato; funzione "Undo"; assistenza inclusa | Licenza per singolo uso, costo ricorrente per un tecnico; le app copiate possono comportarsi male su Windows 11; installazione su entrambi i PC |
| **EaseUS Todo PCTrans** | Free limitata (oggi 2 GB e 5 programmi), Pro e Technician a pagamento/abbonamento | Sì | Sì (copia app "senza reinstallare") | Account utente solo nelle versioni a pagamento | PC-PC in rete, immagine, tra dischi locali; recupero da PC morto (Pro) | Interfaccia molto semplice a 3 modalità; individua i PC in rete | Edizioni con abbonamento annuale; la guida ufficiale chiede di disattivare antivirus e firewall per collegarsi |
| **Fab's AutoBackup 7 Pro** | Commerciale (licenza tecnico) | Sì, molto granulare | No (solo elenco, chiavi tramite ProduKey) | Tutti i profili, anche da disco offline | Cartella/disco/rete | Pensato per tecnici: Outlook, browser, firme, stampanti predefinite, file Office recenti, sorgente offline, verifica data/dimensione dopo la copia, riga di comando | Interfaccia densa; alcune funzioni usano script PowerShell che gli antivirus segnalano; licenza a pagamento |
| **ForensiT Transwiz** | Freeware (versione Pro a pagamento) | Profilo intero | No | Un profilo per volta; non supporta account Entra ID (Azure) | File archivio compresso e cifrato | Gratuito, eseguibile singolo, archivio cifrato, compatibile 32/64 bit | Copia il profilo in blocco (cache comprese); niente selezione per categoria; dubbi sull'uso commerciale della versione gratuita |
| **Zinstall WinWin** | Commerciale | Sì | Sì (tentativo di trasferimento delle applicazioni) | Sì | Rete, disco | Migrazione "tutto incluso" | Costo elevato per singolo uso; risultati sulle app variabili |
| **Microsoft USMT** (ScanState/LoadState) | Gratuito, incluso in Windows ADK | Sì, tramite regole XML | No (solo impostazioni) | Sì, anche dominio | Archivio .MIG su file/rete, hard-link per refresh sullo stesso PC | Ufficiale, scriptabile, gestisce profili offline e cifratura dell'archivio | Solo riga di comando, regole XML complesse, pensato per aziende con deployment |
| **Windows Easy Transfer** | Era gratuito | Sì | No | Sì | Cavo, rete, disco | Semplicità | Rimosso da Windows 10 in poi: non più utilizzabile |
| **FreeFileSync** | Open source (GPL), donazioni | Sincronizzazione cartelle | No | No | Cartelle locali/rete/SFTP | Confronto veloce, copia con file temporaneo, versioning | Non conosce profili, posta o browser; non è uno strumento di migrazione |
| **Robocopy** | Incluso in Windows | Copia cartelle | No | No | Locale/rete | Robusto, multithread (/MT), ripresa (/Z), log | Nessun manifest né hash; opzioni distruttive (/MIR, /PURGE, /MOVE) pericolose se usate male |
| **Clonezilla** | Open source (GPL) | Immagine disco | (sì, clonando tutto) | (sì) | Immagine/clonazione | Clonazione bit a bit affidabile | Clona anche il vecchio sistema: incompatibile con l'obiettivo di preservare l'installazione pulita di Windows sul nuovo PC |
| **Progetti GitHub** (script PowerShell di migrazione profili, wrapper USMT) | Varie (spesso MIT/GPL) | Parziale | No | Parziale | Varie | Idee su regole e cartelle note | Manutenzione discontinua; nessuna interfaccia completa; licenze GPL incompatibili con un prodotto proprietario se si copia il codice |

## Cosa prendiamo come ispirazione (senza copiare codice né grafica)

- **Fab's AutoBackup** → esigenze del tecnico: rilevamento di Outlook (PST, firme), browser, cartelle note reindirizzate, sorgente da disco offline, registro dettagliato, controllo dopo la copia, uso da riga di comando, eseguibile portatile.
- **PCmover** → completezza: più utenti, associazione utenti sorgente/destinazione, report di cosa è stato e non è stato trasferito, migrazione progressiva delle applicazioni (in TD Migration Tool tramite reinstallazione ufficiale con Winget, non copiando Program Files).
- **EaseUS Todo PCTrans** → semplicità: schermata principale con poche scelte chiare, procedura guidata a passaggi, rilevamento automatico.
- **USMT** → regole di inclusione/esclusione dichiarative per categoria, trattamento dei profili offline, archivio cifrato.
- **FreeFileSync/Robocopy** → copia con file temporaneo e rinomina finale, tentativi automatici, nessuna operazione distruttiva.

## Opportunità di miglioramento (dove TD Migration Tool si differenzia)

1. **Gratuito per il tecnico, senza abbonamenti né licenze per uso**, nessun account e nessuna telemetria.
2. **Verifica crittografica reale**: SHA-256 di ogni file calcolato durante la copia, verificato sul backup e di nuovo durante il ripristino (Fab's confronta data e dimensione; Robocopy nulla).
3. **Mai una cancellazione**: conflitti risolti per rinomina, file identici riconosciuti per hash, nessuna modalità mirror.
4. **Interruzione e ripresa sicure**: file parziali `.tdpart` mai scambiati per validi, giornale delle operazioni, ripresa dopo scollegamento del disco.
5. **Backup cifrato con primitive standard** (AES-256-GCM, PBKDF2) senza nomi di file in chiaro.
6. **Rispetto delle protezioni**: niente estrazione di password DPAPI, cookie o token; il report indica cosa va riconfigurato.
7. **Report professionale** con marchio Tecnico Digitale da consegnare al cliente.
8. **Backup navigabile** (se non cifrato): i file restano consultabili anche senza il programma.

## Rischi e scelte conseguenti

- La "migrazione delle applicazioni" dei prodotti commerciali copia file e registro: fragile su Windows 11 e problematica con licenze e DRM. → TD Migration Tool non copia Program Files né il registro; inventaria i programmi e (v0.6) li reinstalla con installer ufficiali.
- Disattivare firewall/antivirus (consigliato da alcuni concorrenti) è inaccettabile. → La modalità LAN (v0.3) userà una regola firewall limitata alla porta e al profilo di rete privato, rimossa a fine sessione.
