@ECHO OFF
SETLOCAL
SET COPYCMD=/Y
SET PSMODULEPATH=
POWERSHELL -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "%~dp0Build.ps1" %*
EXIT /B %ERRORLEVEL%
