@echo off
setlocal
cd /d "%~dp0"

set "PUBLISH_DIR=%~dp0publish\win-x64"
set "APP_EXE=%PUBLISH_DIR%\GitManager.exe"

echo [1/4] Stopping running GitManager.exe...
taskkill /F /IM GitManager.exe >nul 2>&1
timeout /t 1 /nobreak >nul

echo [2/4] Cleaning publish\win-x64...
if exist "%PUBLISH_DIR%" (
    rmdir /s /q "%PUBLISH_DIR%"
    if exist "%PUBLISH_DIR%" (
        echo [ERROR] Failed to clean publish\win-x64. Close any program locking files in it and retry.
        pause
        exit /b 1
    )
)

echo [3/4] Publishing latest Release build...
dotnet publish ".\GitManager.csproj" -c Release -r win-x64 --self-contained false -o ".\publish\win-x64" --nologo
if errorlevel 1 (
    echo [ERROR] dotnet publish failed.
    pause
    exit /b %errorlevel%
)

if not exist "%APP_EXE%" (
    echo [ERROR] Published executable not found: "%APP_EXE%"
    pause
    exit /b 1
)

echo [4/4] Starting new GitManager.exe...
start "" "%APP_EXE%"
exit /b 0
