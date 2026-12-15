// Configures Bitvise SSH Server (BssCfg COM, 9.6x) after a silent install:
// a local Windows account entry with login allowed and one imported public key.
// Usage: cscript //nologo bv_config.js <windowsAccount> <publicKeyFile>
var args = WScript.Arguments;
if (args.length < 2) { WScript.Echo("uso: bv_config.js <account> <file.pub>"); WScript.Quit(2); }
var account = args(0), keyFile = args(1);

function log(s) { WScript.Echo("[bv_config] " + s); }

var cfg = null, names = ["Bitvise.BssCfg", "BssCfg966.BssCfg966", "BssCfg967.BssCfg967"];
for (var i = 0; i < names.length && cfg == null; i++) {
    try { cfg = new ActiveXObject(names[i]); log("COM object " + names[i]); } catch (e) { }
}
if (cfg == null) { log("ERRORE: oggetto COM BssCfg non trovato (Bitvise SSH Server installato?)"); WScript.Quit(3); }

var LOCAL_ACCOUNT = 1, YES = 1;
var locked = false, rc = 0;
try {
    cfg.settings.Lock(); locked = true;
    cfg.settings.Load();
    var list = cfg.settings.access.winAccounts;
    var entries = new VBArray(list.entries).toArray();
    var entry = null;
    for (var j = 0; j < entries.length; j++) {
        if (String(entries[j].winAccount).toLowerCase() == account.toLowerCase()) { entry = entries[j]; break; }
    }
    if (entry == null) {
        list.NewClear();
        list["new"].winAccountType = LOCAL_ACCOUNT;
        list["new"].winAccount = account;
        list["new"].loginAllowed = YES;
        list["new"].auth.keys.ImportFromFile(keyFile);
        list.NewCommit();
        log("creato account " + account + " con login consentito e 1 chiave pubblica");
    } else {
        entry.loginAllowed = YES;
        entry.auth.keys.ImportFromFile(keyFile);
        log("account " + account + " esistente: login consentito, chiave importata (" + entry.auth.keys.count + " chiavi)");
    }
    cfg.settings.Save();
    try { cfg.SignalServerCfgChanged(); } catch (e) { }
    log("impostazioni salvate");
} catch (e) {
    log("ERRORE: " + (e.description || e.message) + " (0x" + ((e.number < 0 ? e.number + 0x100000000 : e.number).toString(16)) + ")");
    rc = 1;
} finally {
    if (locked) try { cfg.settings.Unlock(); } catch (e) { }
}
WScript.Quit(rc);
