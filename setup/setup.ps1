# One-click setup: installs what the build needs, asks for your game, builds the port privately.
# Started by Setup.cmd. Safe to run again: finished steps are skipped. Log: setup-log.txt.
# The steps of this game are in setup.json; the same script is shared by every port.
# -Yes answers every question with yes; -Rebuild redoes every step; -ToolsOnly stops after the tools;
# -NoShortcut skips the desktop shortcut; -Jobs sets the number of parallel compile jobs (so does PORT_WORKERS=N;
# PORT_WORKERS=auto runs the build under the RAM and CPU monitor of port_workers.py);
# -PrepareOnly (Prepare-Build.cmd) runs only the steps that prepare the build files from your disc, not the compile.
# -Only python|buildtools|tools|game installs just that part (the launcher's Dependencies tab).
# setup.json "buildtools": false skips the C++ Build Tools (nothing is compiled, e.g. AnyPS5 relinks PS5 games);
# installer.json "mode": "link" makes game_files a junction to the game folder (-Source) instead of a copy.
# Recompiler repositories (one folder per game, e.g. PS2Recomp games/<game>): -GameDir is that game's folder
# (setup.json + installer.json), -ToolsDir the shared portable tools; -Source preselects the disc image.
param([switch]$Yes, [switch]$Rebuild, [switch]$ToolsOnly, [switch]$NoShortcut, [switch]$PrepareOnly, [int]$Jobs = 0,
      [ValidateSet('', 'python', 'buildtools', 'tools', 'game')][string]$Only = '',
      [string]$GameDir = '', [string]$ToolsDir = '', [string]$Source = '')
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$Root = if ($GameDir) { (Resolve-Path -LiteralPath $GameDir).Path } else { Split-Path -Parent $PSScriptRoot }
Set-Location -LiteralPath $Root
$Setup = Get-Content -LiteralPath (Join-Path $Root 'setup.json') -Raw | ConvertFrom-Json
$Install = Get-Content -LiteralPath (Join-Path $Root 'installer.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$Game = $Setup.game
$Pt = (Get-UICulture).Name -like 'pt*'
function Say([string]$en, [string]$pt, [string]$color = 'White') { Write-Host ($(if ($Pt) { $pt } else { $en })) -ForegroundColor $color }
function Step([string]$en, [string]$pt) { Write-Host ''; Say "== $en" "== $pt" 'Cyan' }
function Fail([string]$en, [string]$pt) {
  Write-Host ''; Say $en $pt 'Red'
  Say 'Details are in setup-log.txt. You can run Setup again; finished steps are skipped.' `
      'Os detalhes estao em setup-log.txt. Pode rodar o Setup de novo; as etapas prontas sao puladas.' 'Yellow'
  Stop-Transcript | Out-Null; exit 1
}
function Ask([string]$en, [string]$pt) {
  if ($Yes) { return $true }
  $answer = Read-Host ($(if ($Pt) { "$pt [S/n]" } else { "$en [Y/n]" }))
  return ($answer -eq '' -or $answer -match '^[sSyY]')
}
function Refresh-Path {
  $env:Path = [Environment]::GetEnvironmentVariable('Path', 'Machine') + ';' + [Environment]::GetEnvironmentVariable('Path', 'User')
}
function Winget-Install([string]$id, [string[]]$extra) {
  if (-not (Get-Command winget -ErrorAction SilentlyContinue)) {
    Fail "winget is missing. Install 'App Installer' from the Microsoft Store, then run Setup again." `
         "O winget nao esta instalado. Instale o 'Instalador de Aplicativo' na Microsoft Store e rode o Setup de novo."
  }
  & winget install -e --id $id --accept-package-agreements --accept-source-agreements @extra
  # 0 = installed, 3010 = installed (restart needed), -1978335189 = already installed
  if ($LASTEXITCODE -notin @(0, 3010, -1978335189)) { Fail "Installing $id failed (code $LASTEXITCODE)." "A instalacao de $id falhou (codigo $LASTEXITCODE)." }
  Refresh-Path
}
function Game-Ok {
  # The exact supported revision: SHA-256 of every executable listed in installer.json.
  foreach ($file in $Install.required_files.PSObject.Properties) {
    $path = Join-Path $Root (Join-Path 'game_files' $file.Name)
    if (-not (Test-Path -LiteralPath $path)) { return $false }
    if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $file.Value) { return $false }
  }
  return $true
}

Start-Transcript -Path (Join-Path $Root 'setup-log.txt') -Force | Out-Null
Say "Setup for $Game (PC port). Your game is never uploaded anywhere." "Setup de $Game (port para PC). Seu jogo nunca e enviado para lugar nenhum." 'Green'
if ($Setup.available -eq $false) {
  Fail "This port cannot be built from this download yet: $($Setup.reason_en)" "Este port ainda nao pode ser montado a partir deste download: $($Setup.reason_pt)"
}
if ($PrepareOnly -and -not @($Setup.steps | Where-Object { $_.prepare }).Count) {
  Say 'Nothing to prepare separately for this game: Setup.cmd prepares and compiles in one step.' 'Nada para preparar separadamente neste jogo: o Setup.cmd prepara e compila numa etapa so.' 'Yellow'
  Stop-Transcript | Out-Null; exit 0
}
if (-not [Environment]::Is64BitOperatingSystem) { Fail 'A 64-bit Windows is required.' 'E preciso Windows de 64 bits.' }
$drive = Get-PSDrive -Name $Root.Substring(0, 1)
$freeGB = [math]::Floor($drive.Free / 1GB)
if (-not $Only -and $freeGB -lt $Setup.disk_gb) {
  if ($Setup.buildtools -eq $false) {
    Say "Only $freeGB GB free on $($drive.Name):. About $($Setup.disk_gb) GB are needed here." `
        "So ha $freeGB GB livres em $($drive.Name):. Sao necessarios cerca de $($Setup.disk_gb) GB aqui." 'Yellow'
  } else {
    Say "Only $freeGB GB free on $($drive.Name):. About $($Setup.disk_gb) GB are needed here, plus about 7 GB on C: for the Build Tools." `
        "So ha $freeGB GB livres em $($drive.Name):. Sao necessarios cerca de $($Setup.disk_gb) GB aqui, mais cerca de 7 GB no C: para o Build Tools." 'Yellow'
  }
  if (-not (Ask 'Continue anyway?' 'Continuar mesmo assim?')) { Stop-Transcript | Out-Null; exit 1 }
}

# 1. Python (with Tk for the game-file installer)
Step '1/5 Python' '1/5 Python'
function Find-Python {
  # The Python inside a launcher ZIP (<recompiler>/.local/python) comes first: nothing to install.
  foreach ($b in @($(if ($ToolsDir) { Join-Path (Split-Path -Parent $ToolsDir) 'python\python.exe' }), (Join-Path $Root '.local\python\python.exe'))) {
    if ($b -and (Test-Path -LiteralPath $b)) { return $b }
  }
  foreach ($c in @(@('py', '-3'), @('python', '-B'))) {
    if (-not (Get-Command $c[0] -ErrorAction SilentlyContinue)) { continue }
    $exe = & $c[0] $c[1] -c "import sys, tkinter; assert sys.version_info >= (3, 11); print(sys.executable)" 2>$null
    if ($LASTEXITCODE -eq 0 -and $exe) { return "$exe".Trim() }
  }
  $local = Join-Path $env:LOCALAPPDATA 'Programs\Python\Python312\python.exe'
  if (Test-Path $local) { return $local }
  return $null
}
$Python = Find-Python
if (-not $Python) {
  Say 'Python 3.12 will be installed (for your user only).' 'O Python 3.12 sera instalado (so para o seu usuario).'
  if (-not (Ask 'Install Python now?' 'Instalar o Python agora?')) { Fail 'Python is required.' 'O Python e necessario.' }
  if (Get-Command winget -ErrorAction SilentlyContinue) { Winget-Install 'Python.Python.3.12' @('--scope', 'user') }
  else {
    # No winget (Windows LTSC/Server, clean machines): the pinned portable Python of the release bundles (make_bundle.py).
    $pyUrl = 'https://github.com/astral-sh/python-build-standalone/releases/download/20251014/cpython-3.12.12+20251014-x86_64-pc-windows-msvc-install_only.tar.gz'
    $pySha = '2d670beb3b930d30e3a13cc909923a001dbdfcb5537692d5da40b6b41643ce1c'
    $pyDir = if ($ToolsDir) { Join-Path (Split-Path -Parent $ToolsDir) 'python' } else { Join-Path $Root '.local\python' }
    $pyTmp = Join-Path (Split-Path -Parent $pyDir) 'python-download'
    New-Item -ItemType Directory -Force -Path $pyTmp | Out-Null
    $pyTar = Join-Path $pyTmp 'python.tar.gz'
    $ProgressPreference = 'SilentlyContinue'
    Invoke-WebRequest -Uri $pyUrl -OutFile $pyTar -UseBasicParsing
    if ((Get-FileHash -LiteralPath $pyTar -Algorithm SHA256).Hash.ToLower() -ne $pySha) { Fail 'The Python download is corrupt (SHA-256 mismatch).' 'O download do Python esta corrompido (SHA-256 diferente).' }
    & tar.exe -xzf $pyTar -C $pyTmp
    if (Test-Path $pyDir) { Remove-Item -Recurse -Force $pyDir }
    Move-Item -LiteralPath (Join-Path $pyTmp 'python') -Destination $pyDir
    Remove-Item -Recurse -Force $pyTmp
  }
  $Python = Find-Python
  if (-not $Python) { Fail 'Python was installed but not found. Restart the PC and run Setup again.' 'O Python foi instalado mas nao foi encontrado. Reinicie o PC e rode o Setup de novo.' }
}
Say "OK: $Python" "OK: $Python" 'Green'
if ($Only -eq 'python') { Stop-Transcript | Out-Null; exit 0 }

# 2. Visual Studio Build Tools (C++ compiler libraries and the Windows SDK)
$VsPath = $null
if ($Only -in @('', 'buildtools') -and $Setup.buildtools -ne $false) {
Step '2/5 Visual Studio Build Tools (C++)' '2/5 Visual Studio Build Tools (C++)'
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
function Find-VC {
  if (-not (Test-Path $vswhere)) { return $null }
  $path = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
  $sdk = Test-Path (Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\Include')
  if ($path -and $sdk) { return "$path".Trim() }
  return $null
}
if (-not (Find-VC)) {
  Say 'Microsoft C++ Build Tools will be installed (about 7 GB, needs administrator permission, 10-30 minutes).' `
      'O Microsoft C++ Build Tools sera instalado (cerca de 7 GB, pede permissao de administrador, 10 a 30 minutos).'
  if (-not (Ask 'Install it now?' 'Instalar agora?')) { Fail 'The C++ Build Tools are required.' 'O C++ Build Tools e necessario.' }
  $components = '--add Microsoft.VisualStudio.Workload.VCTools --includeRecommended --passive --wait --norestart'
  $other = if (Test-Path $vswhere) { & $vswhere -latest -products * -property installationPath } else { $null }
  if ($other) {
    # Visual Studio exists without the C++ tools: add them to that install.
    $vsSetup = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\setup.exe'
    $p = Start-Process -FilePath $vsSetup -ArgumentList "modify --installPath `"$other`" $components" -Verb RunAs -Wait -PassThru
    if ($p.ExitCode -notin @(0, 3010)) { Fail "Visual Studio Installer failed (code $($p.ExitCode))." "O instalador do Visual Studio falhou (codigo $($p.ExitCode))." }
  } else {
    Winget-Install 'Microsoft.VisualStudio.2022.BuildTools' @('--override', $components)
  }
  if (-not (Find-VC)) { Fail 'The C++ Build Tools were not found after installing. Restart the PC and run Setup again.' 'O C++ Build Tools nao foi encontrado depois da instalacao. Reinicie o PC e rode o Setup de novo.' }
}
$VsPath = Find-VC
Say 'OK' 'OK' 'Green'
}
if ($Only -eq 'buildtools') { Stop-Transcript | Out-Null; exit 0 }

# 3. Portable tools inside this folder (.local\tools) and the parts a ZIP download leaves out
if ($Only -in @('', 'tools')) {
Step '3/5 Build tools and project parts' '3/5 Ferramentas de build e partes do projeto'
Say "Kept inside this folder; the first download is about $($Setup.download_gb) GB." "Ficam dentro desta pasta; o primeiro download tem cerca de $($Setup.download_gb) GB."
$toolArgs = @('--root', $Root)
if ($ToolsDir) { $toolArgs += @('--dir', $ToolsDir) }
$toolLines = & $Python (Join-Path $PSScriptRoot 'setup_tools.py') @toolArgs
if ($LASTEXITCODE -ne 0) { Fail 'Downloading the build tools failed. Check your internet connection.' 'O download das ferramentas falhou. Confira sua conexao com a internet.' }
$Tool = @{}
foreach ($line in $toolLines) { if ($line -match '^(\w+)=(.*)$') { $Tool[$Matches[1]] = $Matches[2] } }
# The C++ environment of the Build Tools, then the portable tools in front of it.
# setup.json "buildtools": false with "llvm-mingw" in "tools": the compiler comes from .local\tools, nothing is installed.
if (-not $Only) {
if ($VsPath) {
$vcvars = Join-Path $VsPath 'VC\Auxiliary\Build\vcvars64.bat'
foreach ($line in (cmd /c "`"$vcvars`" >nul && set")) { if ($line -match '^([^=]+)=(.*)$') { Set-Item -Path "env:$($Matches[1])" -Value $Matches[2] } }
}
if ($Tool['CC']) { $env:CC = $Tool['CC']; $env:CXX = $Tool['CXX'] }
$front = @($Tool['PATH'] -split ';' | Where-Object { $_ })
if ($Tool['JAVA_HOME']) { $env:JAVA_HOME = $Tool['JAVA_HOME']; $front += (Join-Path $Tool['JAVA_HOME'] 'bin') }
if ($Tool['GHIDRA']) { $env:GHIDRA = $Tool['GHIDRA'] }
$env:Path = (($front + @(Split-Path -Parent $Python)) -join ';') + ';' + $env:Path
}
Say 'OK' 'OK' 'Green'
}
if ($ToolsOnly -or $Only -eq 'tools') { Stop-Transcript | Out-Null; exit 0 }

# 4. Your game files
if ($Only -in @('', 'game')) {
Step "4/5 Your game ($($Setup.disc))" "4/5 Seu jogo ($($Setup.disc))"
if (-not (Game-Ok) -and $Install.mode -eq 'link') {
  # The game stays where it is (a PS5 dump is tens of GB): game_files becomes a junction to that folder.
  if (-not $Source) {
    Add-Type -AssemblyName System.Windows.Forms
    $dialog = New-Object System.Windows.Forms.FolderBrowserDialog
    $dialog.Description = $(if ($Pt) { "Escolha a pasta do jogo ($($Setup.disc))" } else { "Choose the game folder ($($Setup.disc))" })
    if ($dialog.ShowDialog() -ne 'OK') { Fail 'No game folder was chosen.' 'Nenhuma pasta do jogo foi escolhida.' }
    $Source = $dialog.SelectedPath
  }
  if (-not (Test-Path -LiteralPath $Source -PathType Container)) { Fail "Not a folder: $Source" "Nao e uma pasta: $Source" }
  $link = Join-Path $Root 'game_files'
  $item = Get-Item -LiteralPath $link -Force -ErrorAction SilentlyContinue
  if ($item) {
    if (-not $item.LinkType) { Fail "$link exists and is not a link; move it away and run Setup again." "$link existe e nao e um link; mova-a e rode o Setup de novo." }
    $item.Delete()   # removes only the junction, never the folder it points to
  }
  # mklink, not New-Item -Target: Windows PowerShell reads [ ] in the target (common in dump names) as a wildcard.
  $target = (Resolve-Path -LiteralPath $Source).ProviderPath
  cmd /c "mklink /J `"$link`" `"$target`"" | Out-Null
  if ($LASTEXITCODE -ne 0) { Fail "Could not link game_files to $target." "Nao foi possivel ligar game_files a $target." }
  Say "game_files -> $Source" "game_files -> $Source"
}
if (-not (Game-Ok) -and $env:PORT_LAUNCHER -eq '1') {
  # The launcher copies and checks the game files itself before it starts this script; no installer window here.
  Fail "game_files does not hold the supported version: $($Setup.disc). Choose the game's disc in the launcher." `
       "game_files nao contem a versao suportada: $($Setup.disc). Escolha o disco do jogo no launcher."
}
if (-not (Game-Ok)) {
  # Setup.cmd run on its own: the installer window next to this script (port-installer/setup), else the kit's submodule.
  $installer = Join-Path (Split-Path -Parent $PSScriptRoot) 'installer.py'
  if (-not (Test-Path -LiteralPath $installer)) { $installer = Join-Path $Root 'tools\port-installer\installer.py' }
  Say 'A window opens: choose your disc image (.iso) or extracted game folder, then wait for it to finish.' `
      'Uma janela vai abrir: escolha a imagem do disco (.iso) ou a pasta extraida do jogo e espere terminar.'
  $installArgs = @('--config', (Join-Path $Root 'installer.json'))
  if ($Source) { $installArgs += @('--source', $Source) }
  & $Python $installer @installArgs
  if (-not (Game-Ok)) { Fail "game_files does not hold the supported version: $($Setup.disc)." "game_files nao contem a versao suportada: $($Setup.disc)." }
}
Say 'OK' 'OK' 'Green'
}
if ($Only -eq 'game') { Stop-Transcript | Out-Null; exit 0 }

# 5. Build
Step '5/5 Building your PC version' '5/5 Montando sua versao para PC'
Say "This takes a while (about $($Setup.minutes) minutes on a recent PC). Keep this window open." `
    "Isso demora (cerca de $($Setup.minutes) minutos num PC recente). Deixe esta janela aberta."
$Py = $Python
if ($Setup.requirements) {
  # The build's own Python packages, in a private environment inside .local.
  $venv = Join-Path $Root '.local\venv'
  if (-not (Test-Path (Join-Path $venv 'Scripts\python.exe'))) { & $Python -m venv $venv; if ($LASTEXITCODE -ne 0) { Fail 'Creating the Python environment failed.' 'A criacao do ambiente Python falhou.' } }
  $Py = Join-Path $venv 'Scripts\python.exe'
  & $Py -m pip install --disable-pip-version-check -q -r (Join-Path $Root $Setup.requirements)
  if ($LASTEXITCODE -ne 0) { Fail 'Installing the Python packages failed.' 'A instalacao dos pacotes Python falhou.' }
  $env:Path = (Split-Path -Parent $Py) + ';' + $env:Path
}
# Workers (port_workers.py has the whole story): -Jobs N or PORT_WORKERS=N is exactly N jobs; PORT_WORKERS=auto
# starts with the count below and runs each step under the monitor, which follows free RAM and CPU.
$GbPerJob = if ($Setup.gb_per_job) { [double]$Setup.gb_per_job } else { 1 }
$WorkersTool = Join-Path $PSScriptRoot 'port_workers.py'
$WorkersAuto = $false
if ($Jobs -le 0 -and $env:PORT_WORKERS -match '^\d+$' -and [int]$env:PORT_WORKERS -gt 0) { $Jobs = [int]$env:PORT_WORKERS }
elseif ($Jobs -le 0 -and $env:PORT_WORKERS -eq 'auto' -and (Test-Path -LiteralPath $WorkersTool)) { $WorkersAuto = $true }
if ($Jobs -le 0) {
  $freeRAM = (Get-CimInstance Win32_OperatingSystem).FreePhysicalMemory * 1KB
  $Jobs = [math]::Max(1, [math]::Min([Environment]::ProcessorCount - 2, [math]::Floor($freeRAM / ($GbPerJob * 1GB))))
  if ($Setup.max_jobs) { $Jobs = [math]::Min($Jobs, $Setup.max_jobs) }
}
function Expand([string]$text) {
  $text.Replace('{python}', $Py).Replace('{root}', $Root).Replace('{game_files}', (Join-Path $Root 'game_files')).
    Replace('{jobs}', "$Jobs").Replace('{llvm}', "$($Tool['LLVM'])")
}
foreach ($s in $Setup.steps) {
  if ($PrepareOnly -and -not $s.prepare) { continue }
  if (-not $Rebuild -and $s.done_if -and (Test-Path (Join-Path $Root $s.done_if))) { Say "- $($s.name): already done" "- $($s.name): ja feito" 'DarkGray'; continue }
  if ($s.env) { foreach ($e in $s.env.PSObject.Properties) { Set-Item -Path "env:$($e.Name)" -Value (Expand $e.Value) } }
  while ($true) {
    if ($WorkersAuto) { Say "- $($s.name) (automatic workers, starting with $Jobs)" "- $($s.name) (workers automaticos, comecando com $Jobs)" }
    else { Say "- $($s.name) ($Jobs jobs)" "- $($s.name) ($Jobs compilacoes ao mesmo tempo)" }
    $env:PORT_JOBS = "$Jobs"
    $cmd = @($s.run | ForEach-Object { Expand $_ })
    if ($s.reuse_if -and -not $Rebuild -and (Test-Path (Join-Path $Root $s.reuse_if))) { $cmd += $s.reuse_arg }
    if ($WorkersAuto) { $cmd = @($Python, $WorkersTool, 'run', '--start', "$Jobs", '--gb-per-job', "$GbPerJob", '--') + $cmd }
    $exe, $rest = $cmd
    # stdout+stderr of the step go through the transcript too: otherwise setup-log.txt has no reason for a failure.
    # (Continue: with Stop, the first stderr line of a native command would end the script)
    $prevEap = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
    & $exe @rest 2>&1 | ForEach-Object { "$_" } | Out-Host
    $stepExit = $LASTEXITCODE; $ErrorActionPreference = $prevEap
    if ($stepExit -eq 0) { break }
    # Fewer jobs only help once compiling has started (usually memory); other failures repeat the same way.
    if ($Jobs -le 1 -or -not $s.retry_if -or -not (Test-Path (Join-Path $Root $s.retry_if))) { Fail "The build failed at: $($s.name)." "O build falhou em: $($s.name)." }
    $Jobs = [math]::Max(1, [math]::Floor($Jobs / 2))
    Say 'The build stopped; trying again with fewer parallel jobs.' 'O build parou; tentando de novo com menos compilacoes ao mesmo tempo.' 'Yellow'
  }
}

if ($PrepareOnly) {
  Write-Host ''
  Say 'Done: the build files are prepared from your disc. Setup.cmd compiles them (finished steps are skipped).' `
      'Pronto: os arquivos do build foram preparados a partir do seu disco. O Setup.cmd compila (as etapas prontas sao puladas).' 'Green'
  Stop-Transcript | Out-Null; exit 0
}
$play = Join-Path $Root $Setup.play
if (-not $NoShortcut -and (Test-Path $play) -and (Ask 'Create a desktop shortcut to play?' 'Criar um atalho na area de trabalho para jogar?')) {
  $shell = New-Object -ComObject WScript.Shell
  $link = $shell.CreateShortcut((Join-Path ([Environment]::GetFolderPath('Desktop')) "$Game.lnk"))
  $link.TargetPath = $play
  $link.WorkingDirectory = $Root
  $link.Save()
}
Write-Host ''
if ($Setup.pc_menu -eq $false) {
  # No in-game menu (AnyPS5): the PC settings are in the launcher.
  Say "Done! Play with $($Setup.play) (or the desktop shortcut). The PC settings are in the launcher." `
      "Pronto! Jogue pelo $($Setup.play) (ou pelo atalho na area de trabalho). As configuracoes de PC ficam no launcher." 'Green'
} else {
  Say "Done! Play with $($Setup.play) (or the desktop shortcut). F1 in the game opens the PC settings." `
      "Pronto! Jogue pelo $($Setup.play) (ou pelo atalho na area de trabalho). F1 no jogo abre as configuracoes de PC." 'Green'
}
Stop-Transcript | Out-Null
