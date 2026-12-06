# NZXT CAM is deliberately left running: it drives the Kraken's LCD stats screen.
# Run as administrator. Stops vendor RGB software that locks lighting devices (until the next reboot),
# then restarts OpenRGB elevated as a background SDK server so it can detect everything (RAM needs admin).
# Add -Permanent to also set those services to Disabled so they stay off after reboots (ASUS LightingService is a
# delayed-start service, so stopping it at sign-in alone is not enough). Undo: set them back to Automatic in Services.
param([switch]$Permanent)

$services = 'LightingService', 'ArmouryCrateService', 'Aura Wallpaper Service'
$procs = 'ArmouryCrate', 'ArmouryCrate.UserSessionHelper', 'ArmourySwAgent', 'ArmourySocketServer',
         'ArmouryHtmlDebugServer', 'AacAmbientLighting', 'OpenRGB'

foreach ($s in $services) {
    $svc = Get-Service -Name $s -ErrorAction SilentlyContinue
    if (-not $svc) { continue }
    Stop-Service -Name $s -Force -ErrorAction SilentlyContinue
    if ($Permanent) { Set-Service -Name $s -StartupType Disabled }
    Write-Host "service $s -> $((Get-Service -Name $s).Status)"
}
foreach ($p in $procs) { Get-Process -Name $p -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue }
Start-Sleep -Seconds 2

$exe = 'C:\Program Files\OpenRGB\OpenRGB.exe'
# Start-Process from an elevated window can be closed with that window, so detach via cmd
Start-Process -FilePath cmd.exe -ArgumentList '/c', 'start', '""', "`"$exe`"", '--server', '--startminimized' -WindowStyle Hidden
Write-Host "OpenRGB restarted as administrator. Give it ~10 seconds to detect devices."
Start-Sleep -Seconds 4
