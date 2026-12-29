# Pour l'intégration continue : simule un Pereeph 1.2 installé, le met à jour, lance Gaugee, puis désinstalle.
param([string]$Screenshot)
$ErrorActionPreference = 'Stop'
if (-not $env:CI) { throw 'Ce script modifie les réglages de Gaugee : il est réservé à une machine de test.' }
$programs = "$env:LOCALAPPDATA\Programs"
$run = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$uninstall = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall'
function Check($what, $ok) { if (-not $ok) { throw "Échec : $what" }; "ok  $what" }

[void](New-Item "$programs\Pereeph", "$env:APPDATA\Pereeph" -ItemType Directory -Force)
Copy-Item "$env:WINDIR\System32\ping.exe" "$programs\Pereeph\Pereeph.exe"
'{"Margin":21,"Position":0}' | Set-Content "$env:APPDATA\Pereeph\settings.json"
[void](New-Item "$uninstall\Pereeph" -Force)
if (-not (Test-Path $run)) { [void](New-Item $run) }
Set-ItemProperty $run Pereeph "`"$programs\Pereeph\Pereeph.exe`" --tray"
$old = Start-Process "$programs\Pereeph\Pereeph.exe" '-t 127.0.0.1' -PassThru -WindowStyle Hidden

$setup = (Get-Item "$PSScriptRoot\Gaugee-Setup-*.exe").FullName
$p = Start-Process $setup /S -Wait -PassThru
Check 'installation' ($p.ExitCode -eq 0 -and (Test-Path "$programs\Gaugee\Gaugee.exe"))
Check 'ancienne app fermée et retirée' ($old.HasExited -and -not (Test-Path "$programs\Pereeph") -and -not (Test-Path "$uninstall\Pereeph"))
Check 'réglages repris' ((Get-Content "$env:APPDATA\Gaugee\settings.json" | ConvertFrom-Json).Margin -eq 21)
$entries = Get-ItemProperty $run
Check 'démarrage automatique repris' ($entries.Gaugee -like '*\Gaugee\Gaugee.exe" --tray' -and -not $entries.Pereeph)
Check 'version affichée' ((Get-ItemProperty "$uninstall\Gaugee").DisplayVersion -eq (Get-Content "$PSScriptRoot\..\VERSION" -Raw).Trim())

# Faux Claude Code : vérifie la lecture des agents jusqu'à l'écran.
$claude = "$env:USERPROFILE\.local\bin\claude.cmd"
if (Test-Path $claude) { throw 'Claude Code est déjà installé.' }
[void](New-Item (Split-Path $claude) -ItemType Directory -Force)
$json = '[{"pid":1,"cwd":"C:\\Dev\\Site","kind":"interactive","startedAt":1,"sessionId":"a","name":"Refonte du site","status":"busy"},{"pid":2,"cwd":"C:\\Dev\\api","kind":"interactive","startedAt":2,"sessionId":"b","name":"api-25","status":"waiting","waitingFor":"permission prompt"}]'
"@echo off`r`nif not `"%1`"==`"agents`" exit /b 1`r`necho lu> `"%~dp0gaugee-agents.txt`"`r`necho $json" | Set-Content $claude -Encoding ascii

# Fausse publication 99.0 (le même installateur) : signalée d'abord, installée seule plus loin.
$web = Join-Path $env:RUNNER_TEMP 'maj'
[void](New-Item $web -ItemType Directory -Force)
Copy-Item $setup "$web\Gaugee-Setup-99.0.exe"
$digest = 'sha256:' + (Get-FileHash $setup -Algorithm SHA256).Hash.ToLower()
@{ tag_name = 'v99.0'; html_url = 'https://github.com/'; assets = @(@{ name = 'Gaugee-Setup-99.0.exe'; digest = $digest; browser_download_url = 'http://127.0.0.1:8765/Gaugee-Setup-99.0.exe' }) } |
    ConvertTo-Json -Depth 4 | Set-Content "$web\latest.json"
$server = Start-Process python "-m http.server 8765 --bind 127.0.0.1 --directory `"$web`"" -PassThru -WindowStyle Hidden
Start-Sleep 3
$env:GAUGEE_UPDATE_URL = 'http://127.0.0.1:8765/latest.json'

$app = Start-Process "$programs\Gaugee\Gaugee.exe" -PassThru
Start-Sleep 20
$app.Refresh()
Check 'fenêtre ouverte' (-not $app.HasExited -and $app.MainWindowTitle -like 'Gaugee*')
Check 'agents demandés à Claude Code' (Test-Path "$(Split-Path $claude)\gaugee-agents.txt")
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$A = [Windows.Automation.AutomationElement]
$mine = New-Object Windows.Automation.PropertyCondition $A::ProcessIdProperty, $app.Id
$texts = foreach ($w in $A::RootElement.FindAll('Children', $mine)) { foreach ($t in $w.FindAll('Descendants', [Windows.Automation.Condition]::TrueCondition)) { "$($w.Current.Name) > $($t.Current.Name)" } }
$texts | Where-Object { $_ -match 'agent|api-25|Refonte' }
Check 'agents dans la fenêtre' ($texts -contains 'Gaugee > 1 agent au travail, 1 agent vous attend.')
Check "agents dans l'indicateur" (($texts -like '*indicateur > api-25') -and ($texts -like '*indicateur > Refonte du site'))
Check "mise à jour signalée dans l'indicateur" ($texts -like '*indicateur > MàJ')
if ($Screenshot) {
    Add-Type -AssemblyName System.Windows.Forms, System.Drawing
    $b = [Windows.Forms.Screen]::PrimaryScreen.Bounds
    $image = New-Object Drawing.Bitmap $b.Width, $b.Height
    [Drawing.Graphics]::FromImage($image).CopyFromScreen(0, 0, 0, 0, $image.Size)
    $image.Save($Screenshot)
}

Remove-Item $claude, "$(Split-Path $claude)\gaugee-agents.txt"
$p = Start-Process $setup /S -Wait -PassThru
Check 'réinstallation par-dessus' ($p.ExitCode -eq 0 -and $app.HasExited)

# Mise à jour automatique : la 99.0 doit s'installer seule, une seule fois.
$file = "$env:APPDATA\Gaugee\settings.json"
$settings = Get-Content $file -Raw | ConvertFrom-Json
$settings | Add-Member AutoUpdate $true -Force
$settings | ConvertTo-Json -Depth 5 | Set-Content $file
$before = Start-Process "$programs\Gaugee\Gaugee.exe" --tray -PassThru
for ($i = 0; $i -lt 120 -and -not ($before.HasExited -and (Get-Process Gaugee -ErrorAction Ignore)); $i++) { Start-Sleep 1 }
$after = Get-Process Gaugee -ErrorAction Ignore
Check 'mise à jour automatique installée, app relancée' ($before.HasExited -and $after)
Start-Sleep 20
Check 'pas de seconde tentative' (-not $after.HasExited -and (Get-Content $file | ConvertFrom-Json).UpdateTried -eq '99.0')
Check "relancée sans ouvrir la fenêtre" ((Get-CimInstance Win32_Process -Filter "ProcessId=$($after.Id)").CommandLine -like '*--tray*')
Stop-Process -Id $server.Id
Remove-Item Env:GAUGEE_UPDATE_URL

Start-Process "$programs\Gaugee\Uninstall.exe" /S -Wait
for ($i = 0; $i -lt 30 -and (Test-Path "$uninstall\Gaugee"); $i++) { Start-Sleep 1 }
Check 'désinstallation' (-not (Test-Path "$programs\Gaugee") -and -not (Test-Path "$env:APPDATA\Gaugee") -and -not (Get-ItemProperty $run).Gaugee)
