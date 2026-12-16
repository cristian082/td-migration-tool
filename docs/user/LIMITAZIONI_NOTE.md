# Limitazioni note — versione 0.2.0-alpha

Stato: **alpha**. Il motore è coperto da test automatici; l'interfaccia grafica e il comportamento su Windows reale devono ancora superare il collaudo sul campo (vedi docs/TESTING.md). Usare sempre con un backup e conservare il vecchio disco finché il cliente non ha verificato i dati.

## Non ancora disponibile (funzionalità future, indicate come tali nel programma)
- Trasferimento diretto PC→PC in rete locale (v0.3): oggi si passa da disco esterno o NAS.
- Lettura degli hive del registro di un disco offline (v0.4): sul disco offline le cartelle note sono dedotte dalla struttura (riconosce il reindirizzamento su OneDrive, non percorsi personalizzati tipo `D:\Documenti`; aggiungerli come cartella personalizzata).
- Stampanti, profili Wi-Fi, VPN, condivisioni di rete, font, preferenze di Windows (v0.5).
- Reinstallazione automatica dei programmi con Winget e inventario Microsoft Store (v0.6): oggi c'è solo l'elenco dei programmi con indicazioni.
- Report PDF (si può stampare l'HTML in PDF dal browser).
- Backup incrementale rispetto a un backup precedente: oggi esiste la ripresa di un backup interrotto, non l'incrementale.
- Shadow copy (VSS) per i file aperti: i file bloccati vengono riprovati e, se ancora bloccati, segnalati nel report. Chiudere i programmi prima del backup.

## Comportamenti da conoscere
- Password, cookie e token dei browser e della posta **non** vengono trasferiti (protezioni DPAPI/Windows Hello): vanno reinseriti o sincronizzati con l'account.
- I file OneDrive "solo online" non vengono scaricati; l'elemento OneDrive è deselezionato per evitare duplicati.
- I permessi NTFS non vengono copiati: i file ripristinati ereditano i permessi della cartella di destinazione (è il comportamento corretto quando cambia l'account).
- Profili di programma (Thunderbird, Firefox, Sticky Notes, preferiti dei browser): se sul nuovo PC esistono già, il contenuto viene messo in `Documenti\TD Migration\Da verificare` invece di sovrascrivere.
- Gli archivi PST vengono messi in `Documenti\File di Outlook` e vanno collegati in Outlook a mano.
- L'eseguibile **non è firmato digitalmente**: Windows SmartScreen può mostrare un avviso («Ulteriori informazioni» → «Esegui comunque»). Verificare il checksum SHA-256 pubblicato con la release.
- Il tema scuro non si applica ad alcuni controlli standard (elenchi a discesa, tabella della cronologia).
- Unità di rete mappate con lettera: per un NAS è preferibile il percorso UNC `\\server\cartella`.
