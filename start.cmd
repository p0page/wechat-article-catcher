@echo off
setlocal
cd /d "%~dp0"
dotnet run --project WechatArticleCatcher.csproj -- %*
set "catcher_exit_code=%ERRORLEVEL%"
echo.
pause
exit /b %catcher_exit_code%
