@echo off
setlocal
"%~dp0runtime\node.exe" "%~dp0app\cli.mjs" %*
exit /b %errorlevel%
