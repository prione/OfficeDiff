@echo off
setlocal
cd /d "%~dp0"
if /i "%~1"=="test" goto tests
python tools\package-desktop.py
exit /b %errorlevel%

:tests
python tools\package-desktop.py --test
if errorlevel 1 exit /b 1
bin\4.6.9\Tests.exe %2
exit /b %errorlevel%
