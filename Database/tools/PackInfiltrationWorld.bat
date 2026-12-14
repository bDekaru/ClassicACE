@echo off
setlocal
set "ROOT=%~dp0..\.."
set "OUT=%~1"
if "%OUT%"=="" set "OUT=%ROOT%\Database\ACE-World-Infiltration.sql"
set "DLL=%ROOT%\Source\ACE.DbTool\bin\Release\net10.0\ACE.DbTool.dll"
if exist "%DLL%" (
    dotnet "%DLL%" pack --in "%ROOT%\Database\World\Infiltration" --out "%OUT%"
) else (
    dotnet run --project "%ROOT%\Source\ACE.DbTool\ACE.DbTool.csproj" -c Release -- pack --in "%ROOT%\Database\World\Infiltration" --out "%OUT%"
)
if errorlevel 1 pause
