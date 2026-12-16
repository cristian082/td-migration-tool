# Sicurezza

## Principi
- Nessuna cancellazione dei dati originali; nessuna operazione mirror/purge/move.
- Nessuna disattivazione di antivirus, firewall o BitLocker.
- Nessun aggiramento di DPAPI, Windows Hello, protezioni dei browser, DRM o sistemi di attivazione: password, cookie e token non vengono trasferiti.
- Privilegi di amministratore richiesti solo quando servono.
- Nessuna telemetria e nessuna comunicazione verso Internet.

## Misure implementate
| Rischio | Misura |
|---|---|
| Lettura di backup da parte di estranei | Cifratura AES-256-GCM a blocchi autenticati, chiave da PBKDF2-SHA256 (600.000 iterazioni), chiave per file HKDF, nomi dei file opachi, intestazione senza dati personali |
| Backup alterato o corrotto | SHA-256 per file nel manifest; verifica dopo il backup e durante il ripristino; GCM rileva alterazioni, troncamenti e riordini |
| Manifest malevolo (path traversal) | Validazione di ogni percorso: niente assoluti, `..`, `:`/flussi NTFS, caratteri di controllo, nomi riservati; confinamento nella radice di destinazione |
| Collegamenti simbolici/junction | Non seguiti in lettura; in scrittura il ripristino rifiuta destinazioni che attraversano collegamenti |
| File parziali scambiati per validi | Scrittura su `.tdpart`, flush, rinomina atomica solo dopo la verifica |
| Sovrascrittura di dati presenti sul nuovo PC | Confronto per hash; conflitti risolti per rinomina; profili di programma esistenti mai sovrascritti |
| Credenziali NAS | Solo in memoria, connessione temporanea (`CONNECT_TEMPORARY`), mai su disco o nei registri |
| Password del backup | Mai passata come argomento della CLI (variabile d'ambiente o richiesta a video); chiavi azzerate in memoria dopo l'uso; mai nei report o nei registri (verificato da test) |
| Report con contenuti ostili | Codifica HTML di tutti i testi |

## Segnalazioni
Segnalare vulnerabilità direttamente a Tecnico Digitale tramite i contatti su https://tecnicodigitale.it, non in issue pubbliche.

## Da fare
- Firma digitale degli eseguibili (richiede certificato di firma del codice).
- Valutare Argon2id per la derivazione della chiave (richiede libreria esterna).
- Analisi statica e revisione di sicurezza indipendente prima della 1.0.
