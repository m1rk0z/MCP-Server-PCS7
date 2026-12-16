# Server MCP PCS 7 V10 SP1 (pcs7-mcp)

Server MCP sviluppato su misura per far lavorare Claude Code con SIMATIC PCS 7 V10.0 SP1
installato su questa macchina (non esiste un server MCP pubblico per PCS 7).

## Installazione

| Voce | Valore |
|---|---|
| Eseguibile | `C:\Tools\pcs7-mcp\bin\Pcs7McpServer.exe` (.NET 8, **x86**, self-contained) |
| Sorgenti | `C:\Tools\pcs7-mcp\src\Pcs7Mcp` |
| Registrazione | `%USERPROFILE%\.claude.json` → `mcpServers.pcs7` (livello utente) |
| Modalità | `--access-mode read-write` |
| Cartella export/log | `<workdir>` (sottocartella per progetto, `_logs`, `_opcua_pki`) |
| Prerequisito build | .NET 8 SDK (installato con winget, `Microsoft.DotNet.SDK.8`) |

Ricompilare e ripubblicare:

```
cd C:\Tools\pcs7-mcp\src\Pcs7Mcp
dotnet publish -c Release -o C:\Tools\pcs7-mcp\bin
```

(chiudere prima la sessione di Claude Code che usa il server, altrimenti l'exe è bloccato)

### Argomenti / variabili d'ambiente

| Argomento | Variabile | Default |
|---|---|---|
| `--access-mode read-only\|read-write` | `PCS7_MCP_ACCESS_MODE` | read-only |
| `--workdir <dir>` | `PCS7_MCP_WORKDIR` | `<workdir>` |
| `--opcua-endpoint <url>` | `PCS7_MCP_OPCUA_ENDPOINT` | `opc.tcp://localhost:4863` |
| – | `PCS7_MCP_OPCUA_USER` / `PCS7_MCP_OPCUA_PASSWORD` | anonimo |
| – | `PCS7_MCP_OPCUA_SECURITY=none` | tenta prima un endpoint sicuro |

## Architettura

- **Engineering** → interfaccia di comando COM di SIMATIC Manager `Simatic.Simatic`
  (`S7ABATCX.DLL`, in-proc 32 bit → per questo il processo è x86).
  Tutte le chiamate COM passano da un unico thread STA.
  `UnattendedServerMode = true` (nessuna finestra di dialogo) e `VerbLogFile` impostato
  (i messaggi di compilazione finiscono nel log invece che in popup).
- **Hardware** → interfacce `S7HCOM_X` (stazioni, rack, moduli, indirizzi, export/import .cfg).
- **CFC/SFC** → tramite SIMATIC Manager (cartella Charts: elenco, proprietà, compilazione).
  Il modello a oggetti interno del CFC (`CFC-Plan`, `S7JCFCAX.EXE`) **non è istanziabile
  dall'esterno** (CO_E_SERVER_EXEC_FAILURE) e l'Automation Interface .NET del CFC è un
  framework interno non documentato: blocchi/interconnessioni dei chart non sono modificabili.
- **Runtime** → client OPC UA verso il server OpenPCS 7 (`OpcUaServerOpenPCS7`, porta 4863).

Enumerazione collezioni: si usa `_NewEnum` (IEnumVARIANT). `Item(indice)` sulla collezione
progetti costa ~2 s per chiamata (misurato), l'enumeratore ~4 s per un centinaio di progetti.
L'elenco progetti è in cache per 10 minuti.

## Strumenti

### Lettura (sempre disponibili)

| Tool | Cosa fa |
|---|---|
| `s7_list_projects` | Progetti/multiprogetti (librerie opzionali), filtro testo, `details` per autore/commento/data |
| `s7_project_structure` | Stazioni e programmi S7 con cartelle blocchi/sorgenti/chart e conteggi |
| `s7_list_objects` | Blocchi, sorgenti o chart CFC/SFC di un programma (paginato, filtro) |
| `s7_object_details` | Proprietà di un blocco/sorgente/chart |
| `s7_read_block_code` | Codice dei blocchi offline via `GenerateSource` (file AWL su disco, progetto non modificato) |
| `s7_export_source` | Export sorgente AWL/SCL/GRAPH |
| `s7_export_symbols` | Export tabella simboli (sdf/asc/dif/seq) |
| `s7_station_hardware` | Rack, moduli, MLFB, firmware, indirizzi I/O |
| `s7_export_station` | Export configurazione HW in .cfg |
| `s7_export_program_structure` | Struttura di richiamo dei blocchi (DIF) |
| `s7_cpu_state` | Stato operativo CPU **online** (RUN/STOP) |
| `s7_export_texts` | Testi dei messaggi (e altri testi visualizzati) per istanza CFC e tipo FB, via export testi multilingue; sola lettura |
| `opc_status` / `opc_browse` / `opc_read` | Stato server, navigazione e lettura variabili di processo |
| `cfc_list_charts` | Chart CFC dal database CFC: nome, commento, numero e tipi di blocchi (filtro sul nome) |
| `cfc_read_charts` | Contenuto completo dei chart indicati: istanze (nome, tipo, FB/FC, commento), pin con direzione, tipo, valore, flag `changed`, collegamenti `from`/`to` (`chart\blocco.pin`) e `tag` (simbolo/indirizzo) |
| `sfc_read_charts` | Chart SFC (tutti o quelli indicati): sequenze, topologia in ordine (passi, transizioni, diramazioni alternative e simultanee, cicli, salti con il loro contenuto), azioni dei passi e condizioni delle transizioni in testo |
| `cfc_export_charts` | Stesso contenuto per tutti i chart (o filtrati) in un file JSON in `export\<progetto>\cfc\`; restituisce solo il riepilogo |
| `wincc_status` / `wincc_list_pictures` / `wincc_read_picture` | Progetto OS aperto in WinCC Explorer, elenco pagine `.pdl`, oggetti di una pagina con dinamiche (variabili, cicli, script). Solo agente PCS 7 V8 |
| `ph_read` | Gerarchia tecnologica: cartelle, chart e pagine assegnati, oggetti non assegnati (`includeUnassigned`). Solo agente PCS 7 V8, con SIMATIC Manager aperto sul progetto |

### Lettura dei chart CFC (aggiunta 17/09/2026)

Nessuna interfaccia ufficiale esporta il contenuto dei chart (XML di SIMATIC Manager = solo HW/tag/Plant View,
VXM senza export, Automation Interface "Comos PT"/"PCS7 ES" → `Error` fuori da SIMATIC Manager).
Soluzione: lettura diretta del database CFC con l'API C interna **`s7jdbmox.dll`** (non documentata, firme ricavate
per disassemblaggio su CFC V10.0 SP1). Dettagli in [cfc-db-api.md](cfc-db-api.md).

- Eseguibile separato `C:\Tools\pcs7-mcp\bin\cfcreader\Pcs7CfcReader.exe` (net48 x86, sorgenti `C:\Tools\pcs7-mcp\src\Pcs7CfcReader`),
  avviato dal server come processo figlio: un crash della DLL Siemens non ferma il server.
- **Sola lettura**: una transazione aperta e sempre annullata (`gl_TransactionAbort`), mai confermata.
- Database: `<cartella progetto>\ES_LOC\<n>` (uno per cartella chart). Tenere **chiuso l'editor CFC** del progetto durante la lettura.
- Uso diretto: `Pcs7CfcReader.exe export --project-dir <dir .s7p> [--charts a,b] [--filter txt] [--changed-only] [--no-sinks] --out file.json`
- Verificato su un progetto di prova con alcune centinaia di chart e alcune migliaia di blocchi (export completo in meno di un minuto); il contenuto di un chart campione coincide con quanto ricavato da DB di istanza e riferimenti incrociati.
- Limiti noti: posizione grafica/fogli, run sequence e interfaccia dei chart (I/O del chart) non ancora letti; i tipi strutturati APL sono indicati come `codeNN` (es. `code43`).

### Scrittura (solo `read-write`, sempre anteprima → `confirm=true`)

| Tool | Cosa fa |
|---|---|
| `s7_import_source` | Importa file .awl/.scl nella cartella Sorgenti (`overwrite`, `keepSafe`) |
| `s7_compile_source` | Compila una sorgente: crea i blocchi dichiarati; quelli esistenti solo con `overwrite=true` (`keepSafe`) |
| `s7_compile_charts` | Compila tutti i chart CFC/SFC del programma; restituisce i protocolli CFC della compilazione (`GS7PROT.OUT` con conteggio errori/avvisi, `S7MODLOG.OUT` del driver dei moduli) |
| `s7_compile_station` | Controllo consistenza o compilazione HW |
| `s7_import_symbols` | Importa simboli (insert / overwrite-name / overwrite-operand), con confronto per i file `.sdf` (`keepSafe`) |
| `s7_import_station` | Importa stazione da .cfg |
| `s7_set_object_properties` | Commento/autore/famiglia di un oggetto |
| `s7_save` | Salva le modifiche fatte via interfaccia di comando |
| `s7_import_texts` | Sostituisce testi visualizzati (testi dei messaggi di istanze e tipi FB) con l'import dei testi multilingue. **Sostituzione globale per testo**: cambia ovunque il testo è usato, tipi FB compresi. L'anteprima (eseguita sulla macchina PCS 7) dice chi usa ogni testo; dopo l'import riesporta e verifica |
| `opc_write` | Scrive un valore nel **processo in esercizio** |

### Scrittura su chart, pagine e gerarchia (solo `read-write`, solo agente PCS 7 V8)

Per questi strumenti l'anteprima (`confirm=false`) la esegue l'agente sulla macchina PCS 7, perché serve il
progetto vero: il server le passa `confirm` così com'è.

| Tool | Cosa fa |
|---|---|
| `cfc_apply_changes` | Modifiche ai chart CFC/SFC direttamente nel database CFC, in una sola transazione: valori, collegamenti, blocchi nuovi (con posizione automatica e archiviazione copiata dalle altre istanze del tipo), cancellazione di blocchi, posizioni, pin visibili, attributi OS (S7_m_c, icona, archiviazione), chart nel chart, I/O di chart, commenti, rinomina dei blocchi, collegamenti a simboli, numero di ingressi, SFC (passi, diramazioni alternative, salti, nomi, azioni, condizioni). L'anteprima esegue tutto e annulla la transazione. Su CFC V9/V10 sono disponibili le operazioni verificate su V9 (le altre sono rifiutate con la spiegazione) |
| `wincc_apply_changes` | Pagine WinCC via Graphics Designer: pagine e oggetti nuovi, proprietà, collegamenti alle variabili, posizioni, copia di oggetti (icone di blocco). L'anteprima applica e chiude senza salvare. Nessuna cancellazione |
| `ph_apply_changes` | Gerarchia tecnologica: crea e rinomina cartelle, sposta chart e pagine (comandi di SIMATIC Manager, senza annullamento) |
| `ph_update_block_icons` | "Crea/aggiorna icone di blocco" su una cartella della gerarchia |
| `ph_check_consistency` | "Verifica consistenza" della gerarchia; scrive solo il proprio log |
| `os_compile` | Compilazione OS con la procedura guidata (mai download nell'OS) |

### Cosa viene sovrascritto: controlli prima della scrittura

Compilare una sorgente e importare simboli sovrascrivono senza chiedere. Per questo il server legge
prima cosa cambierebbe, sia nell'anteprima (`confirm=false`, campo `wouldDo`) sia di nuovo subito
prima della scrittura: l'anteprima informa, non autorizza.

- **`s7_compile_source`**: la sorgente viene esportata e se ne leggono le dichiarazioni
  (`FUNCTION_BLOCK`, `FUNCTION`, `DATA_BLOCK`, `ORGANIZATION_BLOCK`, `TYPE`, con nome assoluto come
  `FC 990` o simbolico). Ogni blocco dichiarato viene cercato nella cartella Blocchi per nome e per
  simbolo. La compilazione è rifiutata se un blocco esiste e `overwrite` è `false` (default), se è
  protetto da know-how, o se è in `keepSafe`. Una sorgente senza dichiarazioni leggibili (SCL
  cifrato, GRAPH) si compila solo con `overwrite=true`, e mai se è indicato `keepSafe`.
  La risposta riporta `declares`, `replaced`, `created`.
- **`s7_import_symbols`**: per i file `.sdf` la tabella corrente viene esportata
  (`<workdir>\<progetto>\symbols\<programma>_before_import.sdf`, che è anche la copia di riserva) e
  confrontata con il file: simboli nuovi, invariati e conflitti per nome o per operando. Con
  `overwrite-name` / `overwrite-operand` l'import è rifiutato se un conflitto riguarda un nome o un
  operando in `keepSafe`. Per `.asc/.dif/.seq` il confronto non è disponibile.
- **`s7_import_source`**: una sorgente esistente elencata in `keepSafe` non viene sostituita nemmeno
  con `overwrite=true`; l'anteprima dice quali blocchi il file dichiara.

Dalla versione 1.2.0 `s7_compile_source` **non sovrascrive più** un blocco esistente senza
`overwrite=true`: prima lo faceva sempre.

Non c'è un rifiuto "con CPU online": in STEP 7 V5 il progetto offline non ha uno stato online come
in TIA Portal.

### Escluso volutamente

Download/caricamento nel PLC, avvio/arresto CPU, cancellazione di oggetti (unica eccezione: `deleteBlock` di
`cfc_apply_changes`, un blocco in un chart con i suoi collegamenti, con anteprima), memory card,
comandi H-System: operazioni ad alto rischio su impianto, da fare da SIMATIC Manager.

## Note operative

- Nei progetti PCS 7 ci sono molti "programmi" (slave DP, CP…). Il programma AS vero di solito
  è quello con la cartella Charts (es. `<programma AS>` in `<progetto PCS 7>`).
- I nomi progetto non sono univoci (possono esistere due progetti con lo stesso nome): in quel caso usare il percorso.
- Le cartelle hanno nomi localizzati (Blocks/Blocchi/Bausteine): i tool usano il tipo
  (`blocks`, `sources`, `charts`), non il nome.
- La compilazione di una sorgente avvia l'editor AWL/SCL (`S7kafapx.exe`), che ha bisogno di un desktop:
  da una sessione senza desktop (SSH, servizio) `s7_compile_source` resta in attesa senza errore. Il server va
  avviato nella sessione interattiva dell'utente, come fa Pcs7Agent. Lettura, anteprime e import funzionano
  anche senza desktop (verificato il 23/11/2026).
- OPC UA: serve il runtime OS attivo (oggi il servizio `OpcUaServerOpenPCS7` è in pausa).

## Test eseguiti (16/09/2026)

| Tool | Esito |
|---|---|
| `s7_list_projects` | OK, 5 s (prima 187 s con `Item(indice)`) |
| `s7_project_structure` | OK (progetto di prova: stazioni, programmi e cartelle con il numero di oggetti) |
| `s7_list_objects` (chart) | OK, 4 s |
| `s7_read_block_code` | OK (esempio Siemens ZDt01_01, FC1) |
| `s7_export_symbols` | OK (file .sdf del programma AS) |
| `s7_station_hardware` / `s7_export_station` | OK. Nella stazione di prova la CPU non compariva nella configurazione HW del progetto (confermato anche dal .cfg) |
| `opc_status` | connessione rifiutata: runtime OS / `OpcUaServerOpenPCS7` non attivo |

### Test di scrittura sul programma `Prove` di `<progetto PCS 7>` (autorizzati dall'utente)

File di test: `<workdir>\test\` (`MCP_Test_FC990.awl`, `MCP_Test.sdf`)

| Tool | Esito |
|---|---|
| `s7_import_source` (anteprima) | OK, nessuna modifica |
| `s7_import_source` (confirm) | OK, sorgente `MCP_Test_FC990` creata |
| `s7_import_source` (secondo import senza overwrite) | bloccato correttamente |
| `s7_compile_source` | OK, `0 Error(s), 0 Warning(s)` → creato **FC990** |
| `s7_import_symbols` (insert) | OK, simbolo `MCP_Test_FC` = FC 990 |
| `s7_set_object_properties` | OK, commento della sorgente modificato |
| `s7_compile_charts` su `Prove` | errore gestito: il programma non ha cartella Charts |
| `s7_save` | OK; verificato con una nuova istanza del server (FC990, simbolo e codice presenti) |
| `s7_compile_station`, `s7_import_station`, `opc_write` | non eseguiti |

**Pulizia (16/09/2026, su richiesta dell'utente):** blocco `FC990` e sorgente `MCP_Test_FC990`
rimossi via interfaccia di comando e salvati (`Prove` riportato allo stato iniziale, nessuna sorgente).
Il simbolo `MCP_Test_FC` (FC 990) **resta** nella tabella simboli di `Prove`: l'interfaccia di comando
non permette di cancellare un singolo simbolo (solo l'intera tabella). Da eliminare a mano nell'editor simboli.

## Analisi API (file di appoggio)

Dump delle typelib generati durante lo sviluppo: `docs/`.


