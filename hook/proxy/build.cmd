@echo off
rem Builds the proxy python35.dll (x64). Output: hook\proxy\out\python35.dll
rem Finds Visual Studio / Build Tools with C++ via vswhere.
setlocal
cd /d "%~dp0"
set "VSWHERE=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe"
if not exist "%VSWHERE%" (echo vswhere not found - install Visual Studio Build Tools with C++ & exit /b 1)
for /f "usebackq delims=" %%i in (`"%VSWHERE%" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "VSDIR=%%i"
if not defined VSDIR (echo No C++ compiler found & exit /b 1)
call "%VSDIR%\VC\Auxiliary\Build\vcvars64.bat" >nul 2>&1 || exit /b 1
if not exist out mkdir out
cl /nologo /O2 /LD /EHa /std:c++20 /W4 /DUNICODE /D_UNICODE /Foout\ proxy.cpp ^
   /link /OUT:out\python35.dll /IMPLIB:out\python35_proxy.lib kernel32.lib shell32.lib
exit /b %errorlevel%
