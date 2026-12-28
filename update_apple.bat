@echo off
setlocal
chcp 65001 >nul
cd /d "%~dp0"
set "PY_EXE=python"
where python >nul 2>nul
if errorlevel 1 (
    if exist "C:\Users\Administrator\AppData\Local\Programs\Python\Python313\python.exe" (
        set "PY_EXE=C:\Users\Administrator\AppData\Local\Programs\Python\Python313\python.exe"
    ) else (
        set "PY_EXE=py"
    )
)
"%PY_EXE%" "%~dp0scripts\update_apple.py" %*
set EXIT_CODE=%ERRORLEVEL%
exit /b %EXIT_CODE%
