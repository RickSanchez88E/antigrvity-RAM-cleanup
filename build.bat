@echo off
REM ════════════════════════════════════════════
REM  Build AntigravityCleanup.exe
REM  Uses Windows built-in csc.exe (no Visual Studio needed)
REM ════════════════════════════════════════════

set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
set SRC=%~dp0

echo.
echo  Building AntigravityCleanup.exe ...
echo.

REM Build GUI + CLI dual-mode exe
"%CSC%" /nologo /optimize+ /target:winexe ^
    /reference:System.Windows.Forms.dll ^
    /reference:System.Drawing.dll ^
    /reference:System.Management.dll ^
    /out:"%SRC%AntigravityCleanup.exe" ^
    "%SRC%CleanupGUI.cs"

if exist "%SRC%AntigravityCleanup.exe" (
    echo  [OK] AntigravityCleanup.exe built successfully!
    for %%I in ("%SRC%AntigravityCleanup.exe") do echo  Size: %%~zI bytes
) else (
    echo  [FAIL] Build failed!
)

echo.
pause
