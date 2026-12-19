@echo off
setlocal
cd /d "%~dp0"
dotnet run --project "%~dp0src\CodingAssistant.Host\CodingAssistant.Host.csproj"
if errorlevel 1 (
    echo.
    echo CodingAssistant failed to start. Review the message above.
    pause
)
endlocal
