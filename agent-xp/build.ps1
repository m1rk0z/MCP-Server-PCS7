# Builds Pcs7XpSetup.exe (single file) in .\dist
#   agent + CFC reader (.NET 2.0) -> setup\payload -> setup exe with embedded payload
# Optional: -BitviseInstaller <BvSshServer-Inst.exe> embeds the SSH server (third-party, own license: not distributed here)
#           -SshPublicKey <id_xxx.pub> embeds the public key allowed to log in over SSH
param([string]$BitviseInstaller = '', [string]$SshPublicKey = '')
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$payload = Join-Path $root 'setup\payload'

foreach ($p in 'agent\Pcs7AgentXp.csproj', 'cfcreader\Pcs7CfcReaderXp.csproj', 'wincctool\Pcs7WinccTool.csproj', 'phtool\Pcs7PhTool.csproj') {
    dotnet build (Join-Path $root $p) -c Release -v q -nologo
    if ($LASTEXITCODE) { throw "build failed: $p" }
}

# payload: rebuilt from scratch every time
if (Test-Path $payload) { Remove-Item $payload -Recurse -Force }
New-Item -ItemType Directory -Force $payload | Out-Null
Copy-Item (Join-Path $root 'setup\bv_config.js') $payload
$agentOut = Join-Path $payload 'agent'
New-Item -ItemType Directory -Force $agentOut, (Join-Path $payload 'ssh') | Out-Null
Copy-Item (Join-Path $root 'agent\bin\Release\net20\Pcs7AgentXp.exe'), (Join-Path $root 'agent\bin\Release\net20\Pcs7AgentXp.exe.config'), (Join-Path $root 'agent\bin\Release\net20\Newtonsoft.Json.dll') $agentOut
# helper programs started by the agent, each in its own folder with its own copy of Newtonsoft.Json
foreach ($t in @(@('cfcreader', 'Pcs7CfcReader'), @('wincctool', 'Pcs7WinccTool'), @('phtool', 'Pcs7PhTool'))) {
    $dir = Join-Path $agentOut $t[0]
    New-Item -ItemType Directory -Force $dir | Out-Null
    $bin = Join-Path $root "$($t[0])\bin\Release\net20"
    Copy-Item (Join-Path $bin "$($t[1]).exe"), (Join-Path $bin "$($t[1]).exe.config"), (Join-Path $root 'agent\bin\Release\net20\Newtonsoft.Json.dll') $dir
}
Copy-Item (Join-Path $root 'LICENSE-pcs7-mcp.txt') $agentOut
if ($SshPublicKey) { Copy-Item $SshPublicKey (Join-Path $payload 'ssh\authorized_key.pub') }
if ($BitviseInstaller) {
    if ((Get-AuthenticodeSignature $BitviseInstaller).Status -ne 'Valid') { throw 'Bitvise installer signature not valid' }
    Copy-Item $BitviseInstaller (Join-Path $payload 'BvSshServer-Inst.exe')
}

dotnet build (Join-Path $root 'setup\Pcs7XpSetup.csproj') -c Release -v q -nologo
if ($LASTEXITCODE) { throw 'build failed: setup' }
$dist = Join-Path $root 'dist'
New-Item -ItemType Directory -Force $dist | Out-Null
Copy-Item (Join-Path $root 'setup\bin\Release\net20\Pcs7XpSetup.exe') $dist -Force
Copy-Item (Join-Path $root 'setup\bin\Release\net20\Pcs7XpSetup.exe.config') $dist -Force
Get-ChildItem $dist | Select-Object Name, Length
