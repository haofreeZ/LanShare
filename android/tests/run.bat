@echo off
rem Self-check for Android-side pairing rules: javac + java, no Android SDK needed.
rem Keep this file ASCII-only: cmd misparses UTF-8 Chinese here.
setlocal
set OUT=%TEMP%\lanshare_pairing_java

if exist "%OUT%" rmdir /s /q "%OUT%"
mkdir "%OUT%"

if defined JAVA_HOME (
  set JAVAC=%JAVA_HOME%\bin\javac.exe
  set JAVA=%JAVA_HOME%\bin\java.exe
) else (
  set JAVAC=javac
  set JAVA=java
)

"%JAVAC%" -encoding UTF-8 -nowarn -d "%OUT%" "%~dp0..\app\src\main\java\com\lanshare\app\PairRules.java" "%~dp0PairRulesTest.java"
if errorlevel 1 (
  echo BUILD FAILED
  exit /b 1
)
"%JAVA%" -Dfile.encoding=UTF-8 -cp "%OUT%" com.lanshare.app.PairRulesTest
if errorlevel 1 (
  echo SELF-CHECK FAILED
  exit /b 1
)
echo SELF-CHECK OK
endlocal
