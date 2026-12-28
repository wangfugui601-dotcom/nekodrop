# The native binary set and release profile must match local packaging.
param([switch]$Wpf)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$cargo = (Get-Command cargo -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source)
if (-not $cargo -and (Test-Path "$env:USERPROFILE\.cargo\bin\cargo.exe")) { $cargo = "$env:USERPROFILE\.cargo\bin\cargo.exe" }
if (-not $cargo) { throw 'cargo not found: Rust toolchain is required to build the Rust backend workspace' }
# Drop local-only icon: binary assets cannot travel through the GitHub
# connector push, so they are stored base64 under app/assets/drop-icon-b64
# and materialised here before anything embeds them.
$iconB64 = "$repo\app\assets\drop-icon-b64"
if (Test-Path $iconB64) {
  foreach ($f in Get-ChildItem "$iconB64\*.b64") {
    $dest = "$repo\app\assets\" + $f.Name.Substring(0, $f.Name.Length - 4)
    [IO.File]::WriteAllBytes($dest, [Convert]::FromBase64String((Get-Content $f.FullName -Raw)))
  }
}
Push-Location "$repo\rust"
try {
  $buildArgs = @('build','--release','--locked','--workspace')
  if ($wpf) { $buildArgs += @('--exclude','nekodrop-desktop','--exclude','nekodrop-plugin-host') }
  else {
    # Local-only build ships GPUI client, AirDrop engine/service/CLI, Clash shim.
    # MCP/plugin-host/huaweishare are still compiled only because the upstream
    # CI workflow expects those artifacts; the installer does not package them.
    $buildArgs = @('build','--release','--locked','-p','nekodrop-gpui','-p','nekodrop-mcp','-p','nekodrop-engine',
                   '-p','nekodrop-plugin-host','-p','nekodrop-huaweishare','-p','nekodrop-flclash-shim')
  }
  & $cargo @buildArgs
  if ($LASTEXITCODE -ne 0) { throw 'Rust backend workspace build failed' }
} finally { Pop-Location }
