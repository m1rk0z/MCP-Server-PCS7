# Pcs7AgentXp

Agent for PCS 7 V7/V8 machines (Windows XP SP2+, Server 2003, Server 2008 R2) where only .NET Framework 2.0 is
available. Same HTTP protocol as `src/Pcs7Agent`, plus the CFC/SFC write, WinCC picture and plant hierarchy tools.

Guide (Italian): [../docs/agente-v8.md](../docs/agente-v8.md).

| Folder | Content |
|---|---|
| `agent/` | the agent (tray app + HTTP endpoint); `agent/core` = copy of `src/Pcs7Core` adapted to .NET 2.0 |
| `cfcreader/` | CFC database reader/writer (`s7jdbmox.dll`) started by the agent |
| `wincctool/` | WinCC Graphics Designer automation |
| `phtool/` | SIMATIC Manager automation (plant hierarchy, block icons, OS compile) |
| `setup/` | `Pcs7XpSetup.exe`: single-file installer with the agent and the tools embedded |
| `common/` | polyfills for .NET 2.0 (LINQ subset, tuples) |
| `docs/re/` | reverse-engineering notes of the SIMATIC DLLs used (signatures, offsets, verified behaviour) |
| `tools/re/` | the Python scripts used for that analysis (capstone) |

Build: `.\build.ps1` (optional `-BitviseInstaller`, `-SshPublicKey`), output in `dist\`.
