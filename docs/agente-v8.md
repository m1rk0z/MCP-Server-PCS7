# Agente per PCS 7 V7/V8 (Pcs7AgentXp)

`Pcs7AgentXp` è l'agente per le macchine PCS 7 più vecchie: Windows XP SP2/SP3, Windows Server 2003 e
Windows Server 2008 R2 con PCS 7 V7.x / V8.x, dove c'è solo .NET Framework 2.0 e l'agente normale
(`Pcs7Agent`, .NET 4.8, vedi [agente-remoto.md](agente-remoto.md)) non si installa.

Parla lo stesso protocollo HTTP dell'agente normale, quindi sul PC con Claude Code si usa lo stesso
`Pcs7McpServer.exe` con `--agent http://<macchina>:8765`. In più ha strumenti che per ora esistono solo qui:

| Strumento | Cosa fa | Come lavora |
|---|---|---|
| `cfc_apply_changes` | modifica chart CFC/SFC (valori, collegamenti, blocchi, attributi OS, archiviazione) | API interna del database CFC (`s7jdbmox.dll`), transazione |
| `wincc_status`, `wincc_list_pictures`, `wincc_read_picture`, `wincc_apply_changes` | pagine WinCC | automazione di Graphics Designer |
| `ph_read`, `ph_apply_changes`, `ph_update_block_icons`, `ph_check_consistency` | gerarchia tecnologica | comandi di SIMATIC Manager pilotati dalla sessione |
| `os_compile` | compilazione OS con la procedura guidata | SIMATIC Manager, clic veri del mouse |

Provato su PCS 7 V8.0 Upd1 (CFC V8.0, WinCC 7.0 SP3) su Windows Server 2008 R2.

## Installazione

1. Copiare sulla macchina PCS 7 lo zip `release\agent-xp\Pcs7AgentXp-<versione>.zip` ed estrarlo.
2. Accedere con l'utente che usa SIMATIC Manager (l'agente gira **nella sua sessione**: gli strumenti
   WinCC e gerarchia tecnologica pilotano le finestre di quell'utente) e avviare `Pcs7XpSetup.exe`
   come amministratore.
3. Nella finestra:
   - **Agente PCS7 MCP** (porta 8765): sempre;
   - **Server SSH**: disponibile solo se il setup è stato compilato con l'installer di Bitvise SSH Server
     (vedi sotto); altrimenti è disattivato;
   - **IP del PC client**: l'IP del PC con Claude Code. Vuoto = qualunque PC che conosce il token;
   - **Modalità read-write**: solo se servono le scritture. Default sola lettura.
4. Premere **Installa**. L'agente viene copiato in `C:\Program Files\Pcs7AgentXp`, parte subito (icona
   nell'area di notifica) e a ogni accesso dell'utente. Accanto al setup viene scritto
   `pcs7-agent-client.txt` con il blocco da incollare sul PC.

Installazione senza finestra:

```
Pcs7XpSetup.exe --silent --no-ssh --allow <IP del PC> --access-mode read-only
```

Disinstallazione: `Pcs7XpSetup.exe --uninstall` oppure `"C:\Program Files\Pcs7AgentXp\Pcs7AgentXp.exe" uninstall`
(`--purge` cancella anche configurazione e token in `%ALLUSERSPROFILE%\...\Pcs7Agent`).

Firewall: aprire la porta TCP 8765 in ingresso (su Server 2008 R2:
`netsh advfirewall firewall add rule name="Pcs7AgentXp" dir=in action=allow protocol=TCP localport=8765`).

## Configurazione sul PC

Nel file `.claude.json` (o con `claude mcp add`) il blocco di `pcs7-agent-client.txt`, con il percorso
vero di `Pcs7McpServer.exe`:

```json
"pcs7-v8": {
  "type": "stdio",
  "command": "C:\\percorso\\pcs7-mcp\\release\\Pcs7McpServer.exe",
  "args": ["--access-mode", "read-only", "--agent", "http://<IP della macchina>:8765"],
  "env": { "PCS7_MCP_AGENT_TOKEN": "<token>" }
}
```

La modalità vale due volte: il server sul PC espone gli strumenti di scrittura solo con
`--access-mode read-write`, e l'agente li esegue solo se è stato installato in read-write.

Il token e la configurazione si rivedono dal menu dell'icona (**Configurazione client...**) o con
`Pcs7AgentXp.exe config`.

## Come si comporta

- **Una operazione alla volta**: SIMATIC Manager è a thread singolo, le richieste si accodano.
- **Cartella di lavoro**: `C:\Pcs7Agent\export\<progetto>\...` (export, log, copie di riserva). Il server
  sul PC riceve i file generati e li copia in `%LOCALAPPDATA%\pcs7-mcp\export\remote\...`.
- **Avvisi di SIMATIC**: durante le operazioni `s7_*` e `cfc_*` l'agente preme da solo il pulsante dei
  messaggi con **un solo pulsante** (avvisi senza scelta, per esempio "The data originate from a program
  created with CFC version V8.0 SP1") e li riporta nel risultato (`acknowledgedNotices`). Se lo stesso
  avviso torna più di 100 volte annulla l'operazione e lo dice (`warning`). Le finestre con una scelta
  non vengono mai toccate.
- **Compilazione di sorgenti** (`s7_compile_source`): l'editor STL/SCL chiede "Overwrite block?" anche
  dall'interfaccia di comando. L'agente risponde **Sì** solo per i blocchi del piano mostrato
  nell'anteprima (con `overwrite=true`) e **Annulla** per qualunque altro, poi chiude l'editor.
- **Strumenti che pilotano le finestre** (`ph_*`, `os_compile`, `wincc_*`): SIMATIC Manager / WinCC
  Explorer devono essere aperti nella sessione dell'agente, senza dialoghi aperti, e nessuno deve usare
  quel desktop mentre lavorano. `os_compile` usa clic veri: la sessione deve essere connessa e sbloccata.

## Limiti noti

- La versione di CFC installata deve essere quella del progetto: un progetto CFC V8.0 SP1 aperto con
  CFC V8.0 fa comparire l'avviso di installazione su ogni oggetto e i dati CFC non sono leggibili.
- Unità, sigla e testi 0/1 dei pin sono in sola lettura sui blocchi APL; i testi dei messaggi per istanza
  si leggono con `s7_export_texts` ma non si scrivono per singola istanza
  (vedi [agent-xp/docs/re/cfc_write_api_v80.md](../agent-xp/docs/re/cfc_write_api_v80.md), §14).
- Le firme dell'API CFC sono state ricavate su CFC V8.0: su altre versioni verificarle con un'anteprima.

## Progetto di prova

Per provare le scritture conviene una copia del progetto (o un progetto d'esempio, per esempio l'APL Example)
con un punto di ripristino. `agent-xp/tools/sandbox-reset.ps1` (PowerShell 2.0, sulla macchina PCS 7) salva e
ripristina la cartella del progetto con `robocopy /MIR`:

```
powershell -File sandbox-reset.ps1 -Project D:\Progetti\PROVA -Baseline D:\Backup\PROVA_baseline -Save
powershell -File sandbox-reset.ps1 -Project D:\Progetti\PROVA -Baseline D:\Backup\PROVA_baseline
```

Si ferma se SIMATIC Manager, gli editor CFC/SFC o WinCC Explorer sono aperti. Solo per copie di prova.

## Compilare l'agente

Sorgenti in [`agent-xp/`](../agent-xp). Serve il .NET SDK (8 o successivo, che compila anche per .NET 2.0):

```
cd agent-xp
.\build.ps1                                   # dist\Pcs7XpSetup.exe senza SSH
.\build.ps1 -BitviseInstaller C:\...\BvSshServer-Inst.exe -SshPublicKey C:\...\id.pub
```

L'installer di Bitvise SSH Server non è nel repository (licenza propria del produttore): chi vuole
l'accesso SSH alla macchina lo scarica dal sito di Bitvise e lo passa a `build.ps1`.

Il codice in `agent-xp/agent/core` è una copia di `src/Pcs7Core` adattata a .NET 2.0 (classi al posto dei
record, niente `IReadOnlyList`): una modifica alla logica comune va fatta in entrambe le copie.
