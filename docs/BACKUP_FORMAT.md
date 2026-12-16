# Formato del backup (versione 1)

```
TD-Backup_<nome>_<aaaammgg_hhmmss>/
├── td-backup.json            intestazione in chiaro (nessun dato personale se cifrato)
├── manifest.json             manifest completo (oppure manifest.json.tde se cifrato)
├── data/
│   ├── u01-desktop/...       backup in chiaro: struttura navigabile
│   └── 3f/0000003f.tde       backup cifrato: nomi opachi
└── report/
    ├── report-backup.html
    └── report-backup.json
```

Durante la copia esistono anche `manifest.plan.json(.tde)` e `journal.jsonl` (ripresa) e file `*.tdpart` (in scrittura). Un backup è **completo** solo se `td-backup.json` ha `status` = `Completed` o `CompletedWithErrors` ed esiste il manifest definitivo.

## td-backup.json
`format` = `TD-MIGRATION-BACKUP`, `formatVersion`, `toolVersion`, `backupId`, `createdUtc`, `completedUtc`, `status`, `label`, `encrypted`, `kdf` (`algorithm`, `iterations`, `salt`), `keyCheck`, `fileCount`, `totalBytes`.

## manifest
`source` (computer), `users`, `items` (elementi con destinazione e intervento manuale), `files` (per file: `itemId`, `relativePath`, `size`, `lastWriteUtc`, `creationUtc`, `attributes`, `sha256` del contenuto in chiaro, `storedName`, `failed`, `failureReason`), `skipped` (esclusi con motivo), `warnings`, `applications` (inventario programmi).

## File cifrati (.tde)
```
"TDE1" | versione(1) | sale HKDF (32) | dimensione blocco int32 LE
ripetuto: flag fine(1) | lunghezza int32 LE | dati cifrati | tag GCM (16)
```
Nonce = 4 byte a zero + indice del blocco (big endian, 8 byte). AAD = indice (8) + flag di fine (1). Dopo il blocco finale non sono ammessi altri byte.

## Compatibilità
- Il lettore rifiuta `formatVersion` superiori a quella supportata.
- Nuovi campi JSON sono ignorati dalle versioni precedenti (aggiunte compatibili non richiedono nuova versione).
