@echo off
setlocal
cd /d "%~dp0"
rem Builds LooperStation.exe using the .NET Framework VB compiler, no SDK needed.
set VBC=C:\Windows\Microsoft.NET\Framework64\v4.0.30319\vbc.exe
if not exist "%VBC%" set VBC=C:\Windows\Microsoft.NET\Framework\v4.0.30319\vbc.exe
if not exist "%VBC%" (
  echo vbc.exe not found - .NET Framework 4.x is required.
  exit /b 1
)
"%VBC%" /nologo /target:winexe /out:LooperStation.exe ^
  /reference:System.dll ^
  /reference:System.Core.dll ^
  /reference:System.Drawing.dll ^
  /reference:System.Windows.Forms.dll ^
  /reference:Microsoft.VisualBasic.dll ^
  /main:Looper.Program ^
  WinmmInterop.vb FloatRing.vb LoopGen.vb GreenTrackBar.vb Denoiser.vb DelayFx.vb AudioEngine.vb AudioFiles.vb ChannelRow.vb StationForm.vb Program.vb SelfTest.vb AutoTest.vb
if errorlevel 1 (
  echo BUILD FAILED
  exit /b 1
)
echo BUILD OK - LooperStation.exe