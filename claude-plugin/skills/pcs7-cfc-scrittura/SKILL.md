---
name: pcs7-cfc-scrittura
description: Modifica di chart CFC e SFC di un progetto PCS 7 tramite il server MCP pcs7 (cfc_apply_changes) - valori dei parametri, collegamenti tra pin e a simboli, nuovi blocchi, rinomina, numero di ingressi, pin visibili, pin dell'interfaccia del chart, commenti, chart annidati, passi/transizioni/diramazioni/salti/azioni/condizioni SFC. Usala quando l'utente chiede di impostare un valore, collegare o scollegare un pin, aggiungere un blocco o un passo SFC, o preparare in blocco le modifiche di una commessa.
---

# Scrittura di chart CFC e SFC

`cfc_apply_changes` scrive direttamente nel database CFC del progetto, con la stessa API usata
dall'editor. Tutte le modifiche di una chiamata vanno in **una sola transazione**: o passano tutte o
nessuna. Funziona con l'agente per PCS 7 V8 (Pcs7AgentXp, tutte le operazioni) e con l'agente/il server per
PCS 7 V9/V10 (le operazioni verificate su CFC V9: vedi "Versioni" sotto).

## Regole

- **Prima l'anteprima.** `confirm=false` (default) esegue tutto e poi annulla: la risposta mostra per
  ogni modifica cosa è stato risolto, il valore vecchio e quello nuovo, oppure l'errore.
  `confirm=true` solo dopo l'ok esplicito dell'utente in chat, sullo stesso elenco di modifiche.
- **Editor CFC/SFC chiuso** sul progetto. Niente compilazioni in corso.
- **Versione:** il CFC installato deve essere uguale a quello del progetto (un progetto V8.0 SP1 non si
  modifica con CFC V8.0: lo dice anche CFC aprendolo).
- **Tracciabilità:** le scritture non passano dal registro modifiche dell'ES (Version Trail / SIMATIC
  Logon). Su impianti validati: salvare la risposta dell'anteprima e quella del commit (file
  `changesFile`/`resultFile`) e fare un `cfc_export_charts` prima e dopo.
- **Dopo il commit:** `s7_compile_charts`, controllo a vista nell'editor, poi il caricamento lo decide
  e lo fa l'utente. Lo strumento non carica mai nel PLC.
- **Mai** usare nomi presi a caso: leggere prima con `cfc_read_charts` i nomi esatti di chart, blocchi
  e pin.

## Operazioni

Percorsi dei pin nella forma `chart\blocco.pin`; i membri di struttura con il punto
(`TIC101\PID.SP_Ext.Value`).

| op | campi | note |
|---|---|---|
| `setValue` | `path`, `value` (o `reset:true`) | rifiutato se il pin è collegato o è un'uscita |
| `connect` | `from` (uscita), `to` (ingresso) | anche tra chart diversi |
| `disconnect` | `to` (ingresso), `from` facoltativo | senza `from` usa la sorgente attuale |
| `setComment` | `path` (pin) oppure `chart`+`block` oppure solo `chart`, `comment` | commento max 80 caratteri |
| `createBlock` | `chart`, `name` (max 16), `type`, `x`+`y` oppure `near`(+`dx`,`dy`) oppure niente, `comment`, `visible`, `archive` (`default`/`none`), `avoidOverlap` | il tipo deve essere già nella cartella chart; il blocco va in coda alla sequenza del chart (es. OB35); senza x/y trova da solo un posto libero |
| `deleteBlock` | `chart`, `block` | cancella il blocco e i suoi collegamenti |
| `renameBlock` | `chart`, `block`, `name` (max 16) | i collegamenti restano; cambiano i nomi delle variabili OS del blocco: compilare anche l'OS |
| `connectSymbol` | `path`, `symbol` | collega il pin a un simbolo della tabella simboli; un'uscita non può scrivere un simbolo già scritto da un'altra |
| `disconnectSymbol` | `path`, `symbol` facoltativo | toglie il collegamento al simbolo (se `symbol` è dato deve coincidere) |
| `setInputCount` | `chart`, `block`, `count` | numero di ingressi di un blocco espandibile (AND, OR, ADD...); anche `createBlock` con `inputs` |
| `setVisible` | `chart`, `block`, `pins` (`'all'`, `'connected'` o elenco), `visible` | |
| `setPosition` | `chart`, `block`, `x`+`y` oppure `near` oppure niente (posto libero) | x/y espliciti restano dove sono e danno un avviso se in conflitto |
| `getPositions` | `chart` | sola lettura |
| `checkLayout` | `chart`, `fix` (default false) | blocchi che l'editor disegna senza pin; `fix:true` li sposta nel posto libero più vicino |
| `setBlockAttributes` | `chart`, `block`, `operatorControl`, `createBlockIcon`, `blockIcon` (es. `"1"`), `readBack` | servizio e supervisione (`S7_m_c`) = variabili WinCC e icona; ignorato se il tipo non lo prevede (avviso) |
| `setPinAttributes` | `chart`, `block`, `pin`, `archive` none/shortterm/longterm, `unit`, `shortcut`, `text0`, `text1` (max 16 caratteri, "" = togli) | archiviazione del pin (solo pin con `S7_m_c` nel tipo); unità, sigla e testi 0/1 solo dove il tipo li dichiara |
| `getAttributes` | `chart`, `block`, `all` | attributi OS del blocco e dei pin |
| `addInterfacePin` | `chart`, `name`, `dir` IN/OUT/IN_OUT, `type` BOOL/INT/REAL/..., `value` | |
| `createChart` | `name` (max 22), `parent` (chart esistente), `comment`, `sfc` | solo chart **annidati**: i chart di primo livello si creano in SIMATIC Manager |
| `sfcInsertStep` | `chart`, `after` (passo o transizione), `name`, `comment`, `transitionName` | dopo un passo: transizione + passo; dopo una transizione: passo + transizione |
| `sfcInsertBranch` | `chart`, `after` (passo), `transitions` (un nome per ramo, almeno 2), `step` | diramazione alternativa, poi il passo di riunione |
| `sfcInsertJump` | `chart`, `after` (transizione), `target` (passo), `step`, `jumpTransition`, `nextTransition` | passo, salto a `target` con la sua transizione, poi la transizione che prosegue |
| `sfcSetStep` | `chart`, `step`, `name`, `comment`, `supervisionMs`, `minRunMs`, `operatorConfirmation` | |
| `sfcSetTransition` | `chart`, `transition`, `name`, `comment` | |
| `sfcAddAssignment` | `chart`, `step`, `action` init/process/term, `left`, `right` | `left`/`right` = `chart\blocco.pin` o costante |
| `sfcSetCondition` | `chart`, `transition`, `operator` AND/OR, `terms` (max 4) oppure `groups` (2 gruppi da max 2 riquadri) | solo su transizione senza condizione; vedi sotto |
| `sfcClearCondition` | `chart`, `transition` | |

`createBlock` con `visible` assente copia la visibilità dei pin da un'altra istanza dello stesso tipo
nel progetto (se non c'è, li mostra tutti); `visible: 'none'` o un elenco di nomi per sceglierli.

## Posizione dei blocchi (conflitti)

L'editor CFC disegna **senza pin** (riquadro chiaro vuoto) un blocco che tocca il bordo di un foglio o è troppo vicino a
un altro blocco ("conflitto di posizione"): il blocco esiste e compila, ma non si vede né si collega. Regole tarate su
CFC V8.0 (unità di griglia, y verso l'alto, x/y = angolo in alto a sinistra):

- 6 fogli per chart, 3 righe x 2 colonne; righe y 120..179, 60..119, 0..59; x del blocco 34..122 e 199..288;
- altezza = 3 + max(ingressi visibili, uscite visibili); passo orizzontale >= 24 (i blocchi logici piccoli stanno
  anche a 20-22); distanza verticale >= 2.

`checkLayout` distingue conflitti **certi** (bordo del foglio, corpi sovrapposti) e **possibili** (più vicini di 24:
dipende dalla larghezza del tipo); `fix:true` sposta solo i certi. Su un progetto vero usarlo prima senza `fix`.

`createBlock` e `setPosition` senza x/y (o con `near`) scelgono da soli un posto libero; con x/y espliciti segnalano il
conflitto. Dopo modifiche di visibilità o su chart esistenti: `checkLayout` e, se serve, `fix:true`.

## Attributi OS (WinCC)

- Le variabili WinCC di un blocco nascono alla **compilazione OS** se il blocco ha servizio e supervisione
  (`operatorControl`, attributo `S7_m_c`) ed è in una cartella della gerarchia tecnologica assegnata a una OS.
- L'icona di blocco si crea con `createBlockIcon: true` (+ `blockIcon` per la variante) e la compilazione OS con
  "Crea/aggiorna icone di blocco", oppure con `ph_update_block_icons`.
- L'archiviazione si imposta sul pin (`archive`): per i pin strutturati APL il tool la mette sul membro `.Value`
  (variabile d'archivio `blocco.pin#Value`), l'unico che la compilazione OS considera. Le variabili d'archivio si creano
  alla compilazione OS con l'opzione "Variabili d'archivio".
- `cfc_BlockCreate` non copia l'archiviazione di default del tipo: `createBlock` la copia dalle altre istanze dello
  stesso tipo (per ogni membro vale la maggioranza; `archive: "none"` per non farlo). Verificato: un PIDConL nuovo
  riceve alla compilazione OS le stesse 9 variabili d'archivio delle istanze fatte nell'editor. Se nel progetto non c'è
  un'altra istanza del tipo non viene archiviato nulla: il risultato lo dice in `archiving.source`.
- `getAttributes` elenca in `archived` i membri archiviati (`SP.Value`, ...).
- `os_compile` usa le impostazioni del wizard: sulla sandbox era "OS intera con cancellazione totale". Sul progetto
  d'impianto chiedere prima all'utente l'ambito (solo modifiche).
- Sequenza: `cfc_apply_changes` (commit) → `s7_compile_charts` → `os_compile` → controllo del log (TRANSFER.LOG nel
  risultato).

## Condizioni SFC

L'editor organizza la condizione in 4 riquadri da 5 righe (righe 1-5, 6-10, 11-15, 16-20): ogni riquadro combina le
sue righe con AND o OR, i riquadri si combinano a coppie e poi alla radice. `sfcSetCondition` segue la stessa forma:

- `terms` (max 4, uno per riquadro) con `operator` AND oppure OR;
- `groups: [{operator, terms}, {operator, terms}]` con `operator` alla radice; ogni termine di un gruppo può essere un
  riquadro `{operator, terms: [max 5 righe]}`;
- riga: `{left, cmp, right}` con `cmp` = `=`, `<>`, `>`, `>=`, `<`, `<=`; `{left}` per un BOOL (= TRUE);
  `{left, not: true}` per BOOL negato (= FALSE).

Esempio `((A AND B>=2) OR C) AND (D<5)`:
`{"operator":"AND","groups":[{"operator":"OR","terms":[{"operator":"AND","terms":[{"left":"X\\A.Q"},{"left":"X\\B.V","cmp":">=","right":"2"}]},{"left":"X\\C.Q"}]},{"terms":[{"left":"X\\D.V","cmp":"<","right":"5"}]}]}`

## Procedura consigliata

1. `cfc_read_charts` sui chart interessati, `sfc_read_charts` per gli SFC (sequenze, passi, transizioni, salti,
   azioni, condizioni).
2. Preparare l'elenco delle modifiche e mostrarlo all'utente in forma leggibile.
3. `cfc_apply_changes` con `confirm=false`; riportare all'utente gli esiti e i valori vecchi/nuovi.
4. Ok dell'utente → stessa chiamata con `confirm=true`.
5. `cfc_read_charts` di verifica, `s7_compile_charts`, controllo nell'editor.

## Versioni

- **PCS 7 V8 (agente Pcs7AgentXp):** tutte le operazioni, verificate su CFC V8.0 SP1 (le nuove di questa versione con
  anteprima, commit, rilettura e compilazione dei chart senza errori sulla copia di un progetto d'impianto).
- **PCS 7 V9/V10 (agente Pcs7Agent o server locale):** `setValue`, `connect`, `createBlock` (posizione scelta da CFC),
  commento del blocco, `renameBlock`, `connectSymbol`, `disconnectSymbol`, `setInputCount`, `sfcInsertStep`,
  `sfcInsertBranch`, `sfcInsertJump`, `sfcSetStep`/`sfcSetTransition` (nome e commento), `sfcAddAssignment`,
  `sfcSetCondition`. Le operazioni CFC usano le chiamate verificate su CFC V9.0 SP7 da un'altra versione del
  server; quelle SFC usano anche funzioni non provate su V9. Le altre operazioni vengono rifiutate con la
  spiegazione. **Nessuna è ancora stata provata da noi su un CFC V9/V10 vero**: la prima volta solo anteprima,
  e dopo il commit controllo nell'editor.

## Limiti noti (PCS 7 V8.0)

- Chart di primo livello: non creabili via API (vanno fatti in SIMATIC Manager).
- Unità, sigla e testi 0/1 dei pin (`unit`, `shortcut`, `text0`, `text1` di `setPinAttributes`): si scrivono solo sui
  pin il cui tipo di blocco dichiara quell'attributo (es. `RbkUnit` di MotSpdCL, `Logic` di Intlk08, i pin `OBxx_ATTN`
  di CPU_RT); gli altri sono grigi nella Vista oggetti di processo e il tool rifiuta con la spiegazione. Ogni scrittura
  viene riletta. L'unità mostrata dai faceplate APL analogici viene invece da `PV_Unit`/`MV_Unit` (codice APL, es.
  1001 = °C): si cambia con `setValue`. Verificato su PCS 7 V8.0 SP1.
- Testi dei messaggi (Event, Origin, Info text...): non sono nel database CFC ma nel server dei messaggi, quindi
  `cfc_apply_changes` non li tocca.
  - **Leggerli**: `s7_export_texts` (testi per istanza `chart\blocco` e per tipo FB, filtro, lingua). Non dice a
    quale messaggio (MsgEvID/SIG) o colonna appartiene un testo.
  - **Cambiarli ovunque**: `s7_import_texts` con `[{from, to}]`. È una sostituzione **globale per testo**: cambia su
    tutte le istanze che usano quel testo e anche nei tipi FB. Mostrare sempre all'utente l'anteprima (chi usa il
    testo) prima di `confirm=true`; il testo va scritto esatto, `$$BlockComment$$ ` compreso. Dopo, compilare l'OS.
  - **Cambiarli su una sola istanza**: oggi solo a mano, nella scheda Messaggi della Vista oggetti di processo. Un
    testo già diverso su una sola istanza (vedi `s7_export_texts`) si può poi cambiare con `s7_import_texts`, perché
    è usato solo lì.
- Larghezza dei blocchi tarata sull'impostazione standard dell'editor (blocchi normali, non larghi).
- Tipi di blocco nuovi nella cartella chart: si importano una volta dall'editor CFC.
