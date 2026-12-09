@echo off
rem Run as Administrator (right-click). Enables Wake-on-LAN in Windows and turns off Fast Startup.
powershell -NoProfile -Command "Get-NetAdapter -Physical | ForEach-Object { Set-NetAdapterPowerManagement -Name $_.Name -WakeOnMagicPacket Enabled -ErrorAction SilentlyContinue }"
reg add "HKLM\SYSTEM\CurrentControlSet\Control\Session Manager\Power" /v HiberbootEnabled /t REG_DWORD /d 0 /f
echo.
echo Done. Also enable Wake on LAN in BIOS.
pause
