---
name: wincc-pagine
description: Lettura e modifica delle pagine WinCC (PCS 7 OS) tramite il server MCP pcs7 (wincc_status, wincc_list_pictures, wincc_read_picture, wincc_apply_changes) - oggetti, proprietà, collegamenti ai tag, copia di icone di blocco, nuove pagine. Usala quando l'utente chiede cosa c'è in una pagina, a quali tag è collegato un oggetto, o di aggiungere/spostare/ricollegare oggetti grafici.
---

# Pagine WinCC

Gli strumenti usano l'automazione di Graphics Designer sulla macchina PCS 7, nella sessione
dell'utente. Oggi sono disponibili sull'agente per PCS 7 V8 (WinCC V7).

## Prima di iniziare

- Il progetto OS deve essere **aperto in WinCC Explorer** sulla macchina: verificarlo con
  `wincc_status` (mostra il progetto e la cartella GraCS).
- Le pagine da modificare devono essere **chiuse** in Graphics Designer.
- Nessuno deve usare il desktop della macchina durante le modifiche (finestre modali).

## Lettura

1. `wincc_list_pictures` per l'elenco (le pagine `@` di sistema solo con `all=true`).
2. `wincc_read_picture` con la pagina: oggetti con tipo, posizione, dimensioni e le **dinamiche**
   (tag collegato, ciclo, script). Con `objects` si limita la lettura, con `allProperties=true`
   arrivano tutte le proprietà (risposta grande).
3. Le icone di blocco PCS 7 sono oggetti `HMICustomizedObject` con nome `chart/blocco...` e tag del
   tipo `chart/blocco.pin#Value`.

## Modifica

`wincc_apply_changes` con un elenco di modifiche, raggruppate per pagina:

| op | campi |
|---|---|
| `createPicture` | `picture`, `width`, `height` |
| `addObject` | `picture`, `name`, `type` (`HMIIOField`, `HMIStaticText`, `HMIRectangle`, `HMIButton`...), `left`, `top`, `width`, `height`, `props`, `links` |
| `setProperty` / `setProperties` | `picture`, `object`, `prop`/`value` o `props` |
| `setLink` / `removeLink` | `picture`, `object`, `prop`, `tag`, `cycle` (0 = al cambiamento) |
| `move` | `picture`, `object`, `left`, `top`, `width`, `height` |
| `copyObject` | `picture`, `fromPicture`, `object`, `name`, `left`, `top` (copia con tutte le dinamiche, es. un'icona di blocco) |

- `confirm=false` (default): applica tutto alle pagine aperte e le chiude **senza salvare**; la risposta
  riporta valori vecchi/nuovi o l'errore. `confirm=true` solo dopo l'ok esplicito dell'utente.
- Non esiste l'operazione di cancellazione.

## Attenzione

- "Crea/aggiorna icone di blocco" e la compilazione OS possono sovrascrivere icone e dinamiche
  generate: le modifiche manuali vanno fatte su oggetti non generati o rifatte dopo.
- I nomi dei tag PCS 7 dipendono da gerarchia, chart e blocco: se cambiano, i collegamenti manuali
  vanno rifatti.
- Dopo le modifiche: compilazione OS e controllo in runtime a cura dell'utente.
