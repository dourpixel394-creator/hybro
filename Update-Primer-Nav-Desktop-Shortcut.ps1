# Ярлык на рабочем столе: Primer + Nav (Start_Primer_With_Nav.bat в корне репо)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$bat  = Join-Path $root "Start_Primer_With_Nav.bat"
if (-not (Test-Path -LiteralPath $bat)) { throw "Missing: $bat" }

$desktop = [Environment]::GetFolderPath("Desktop")
$lnkPath = Join-Path $desktop "Primer + Nav.lnk"
$w = New-Object -ComObject WScript.Shell
$s = $w.CreateShortcut($lnkPath)
$s.TargetPath   = "$env:ComSpec"
$s.Arguments    = "/c `"" + $bat + "`""
$s.WorkingDirectory = $root
$s.WindowStyle  = 1
$primerExe = Join-Path $root "SpellFire\Primer\bin\Release\Primer.exe"
if (Test-Path -LiteralPath $primerExe) { $s.IconLocation = "$primerExe,0" }
$s.Description  = "SpellFire: AmeisenNavigation + Primer (Release)"
$s.Save()
Write-Host "OK: $lnkPath"
