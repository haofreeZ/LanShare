@echo off
rem 用系统自带的 .NET Framework 4.8 编译器，无需安装任何 SDK
setlocal
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" set CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe

"%CSC%" /nologo /target:winexe /win32icon:LanShare.ico /optimize+ /out:LanShare.exe ^
  /r:System.dll ^
  /r:System.Core.dll ^
  /r:System.Drawing.dll ^
  /r:System.Windows.Forms.dll ^
  /r:System.Web.Extensions.dll ^
  Program.cs Store.cs Net.cs NetScan.cs FolderPicker.cs Icons.cs PairRules.cs SettingsForm.cs MainForm.cs

if errorlevel 1 (
  echo.
  echo 编译失败
  exit /b 1
)
echo.
echo 编译成功: LanShare.exe
endlocal
