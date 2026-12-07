@echo off
py -3 "%~dp0sync.py"
if errorlevel 1 (
    pause
    exit /b 1
)
pause
exit /b 0
