@echo off
setlocal
set "ROOT=%~dp0..\.."
set "CFG=%~1"
if "%CFG%"=="" set "CFG=%ROOT%\Source\ACE.Server\bin\x64\Debug\net10.0\Config.js"
if not exist "%CFG%" set "CFG=%ROOT%\Source\ACE.Server\bin\x64\Release\net10.0\Config.js"
set "DLL=%ROOT%\Source\ACE.DbTool\bin\Release\net10.0\ACE.DbTool.dll"
if exist "%DLL%" (
    dotnet "%DLL%" export --config "%CFG%" --world-db ace_world_infiltration --out "%ROOT%\Database\World\Infiltration"
) else (
    dotnet run --project "%ROOT%\Source\ACE.DbTool\ACE.DbTool.csproj" -c Release -- export --config "%CFG%" --world-db ace_world_infiltration --out "%ROOT%\Database\World\Infiltration"
)
if errorlevel 1 pause
