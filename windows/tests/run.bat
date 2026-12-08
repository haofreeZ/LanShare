@echo off
rem Self-check for pairing rules: compiles and runs windows\tests\pairing_rules_test.cs
rem Keep this file ASCII-only: cmd misparses UTF-8 Chinese here.
setlocal
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" set CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe
set OUT=%TEMP%\lanshare_pairing_test.exe

"%CSC%" /nologo /out:"%OUT%" "%~dp0..\PairRules.cs" "%~dp0pairing_rules_test.cs"
if errorlevel 1 (
  echo BUILD FAILED
  exit /b 1
)
"%OUT%"
if errorlevel 1 (
  echo SELF-CHECK FAILED
  exit /b 1
)
echo SELF-CHECK OK
endlocal
