# Run as administrator once. Creates a scheduled task that, every time you sign in, stops ASUS Armoury Crate's
# lighting services and starts OpenRGB as administrator (needed for RAM lighting) — no UAC prompt each time.
# NZXT CAM is left alone. Remove later with:  Unregister-ScheduledTask -TaskName 'PrismLight - OpenRGB (admin)'
param([string]$User = "$env:USERDOMAIN\$env:USERNAME")

$taskName = 'PrismLight - OpenRGB (admin)'
# keep a stable copy of the helper script outside the project folder
$dir = Join-Path $env:APPDATA 'PrismLight'
New-Item -ItemType Directory -Force $dir | Out-Null
$script = Join-Path $dir 'free-rgb-devices.ps1'
Copy-Item (Join-Path $PSScriptRoot 'free-rgb-devices.ps1') $script -Force

$action = New-ScheduledTaskAction -Execute 'powershell.exe' `
    -Argument "-NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File `"$script`""
$trigger = New-ScheduledTaskTrigger -AtLogOn -User $User
$trigger.Delay = 'PT20S'   # let Armoury Crate start first, then take the devices back
$principal = New-ScheduledTaskPrincipal -UserId $User -LogonType Interactive -RunLevel Highest
$settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit (New-TimeSpan -Minutes 5)

Register-ScheduledTask -TaskName $taskName -Action $action -Trigger $trigger -Principal $principal -Settings $settings -Force | Out-Null
Write-Host "Created scheduled task '$taskName' for $User."
Start-Sleep -Seconds 3
