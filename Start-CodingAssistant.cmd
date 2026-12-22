@echo off
setlocal
cd /d "%~dp0"
where node >nul 2>nul
if errorlevel 1 (
    if not exist "%~dp0src\CodingAssistant.Host\wwwroot\product\product.html" (
        echo Node.js is required to build the CodingAssistant frontend. Install Node.js 22 or later, then start again.
        pause
        exit /b 1
    )
    echo Node.js was not found, so the existing frontend build is used as it is.
) else (
    node "%~dp0src\CodingAssistant.Web\scripts\ensure-built.mjs"
    if errorlevel 1 (
        echo.
        echo CodingAssistant was not started because its frontend could not be built.
        pause
        exit /b 1
    )
)
dotnet run --project "%~dp0src\CodingAssistant.Host\CodingAssistant.Host.csproj"
if errorlevel 1 (
    echo.
    echo CodingAssistant failed to start. Review the message above.
    pause
)
endlocal
