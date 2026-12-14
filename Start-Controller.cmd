@echo off
setlocal
pushd "%~dp0" || exit /b 1
set "DOTNET_CLI_HOME=%CD%\.local"
dotnet publish controller\Controller.csproj -c Release -o .local\controller --nologo
if errorlevel 1 goto fail
".local\controller\Controller.exe" --open
if errorlevel 1 goto fail
popd
exit /b 0
:fail
pause
popd
exit /b 1
