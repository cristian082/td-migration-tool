# Roadmap

Legenda: ✅ fatto · 🟡 parziale · ⏳ da fare

## 0.1 – Fondamenta
✅ Analisi concorrenti · ✅ Architettura e decisioni · ✅ Repository locale (⏳ repository GitHub privato: serve autorizzazione) · ✅ Interfaccia iniziale (🟡 da collaudare su Windows) · ✅ Inventario computer e utenti · ✅ Analisi dei dati · ✅ Manifest · ✅ Modalità simulazione

## 0.2 – Prima versione utilizzabile (in corso: alpha)
✅ Esportazione su HDD/SSD/NAS · ✅ Importazione · ✅ Associazione utenti · ✅ Verifica integrità · ✅ Gestione conflitti · ✅ Ripresa trasferimenti · ✅ Report · 🟡 Eseguibile compilato (build automatica pronta in GitHub Actions/build.ps1, da eseguire su Windows) · ⏳ Collaudo reale (Dell OptiPlex 3060)

## 0.3 – Migrazione LAN
⏳ Rilevamento computer (broadcast UDP nella sola rete privata) · ⏳ Associazione con PIN temporaneo e verifica impronta del certificato · ⏳ TLS 1.3 con certificato effimero · ⏳ Ripresa dopo disconnessione · ⏳ Regola firewall temporanea limitata alla porta, rimossa a fine sessione

## 0.4 – Recupero offline avanzato
✅ Rilevamento installazioni Windows · ✅ Recupero profili · ✅ Recupero dati da dischi esterni · ⏳ Lettura hive offline (RegLoadAppKey) per cartelle note personalizzate, nomi utente e versione di Windows

## 0.5 – Configurazioni
🟡 Browser (preferiti; profili Mozilla) · 🟡 Thunderbird · 🟡 Outlook (PST, firme) · 🟡 Office (modelli, dizionari) · ⏳ Esportazione preferiti in HTML importabile · ⏳ Stampanti, condivisioni, Wi-Fi (con autorizzazione), VPN, font, preferenze Windows · ⏳ Adattatori per gestionali diffusi

## 0.6 – Applicazioni
🟡 Inventario software (32/64 bit, utente) · ⏳ Microsoft Store · ⏳ Associazione e installazione Winget · ⏳ Reinstallazione assistita · ⏳ Adattatori configurazioni applicazioni

## 0.9 – Beta professionale
⏳ Ottimizzazione prestazioni (VSS per file aperti) · ⏳ Revisione sicurezza · ⏳ Report PDF · ⏳ Firma del codice · ⏳ Test approfonditi su hardware reale · ⏳ Documentazione completa

## 1.0 – Stabile
Solo dopo collaudi reali soddisfacenti.
