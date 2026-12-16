@echo off
setlocal DisableDelayedExpansion
chcp 65001 >nul
title Proxy Port Manager - Docker
cd /d "%~dp0.." || exit /b 1
set "PPM_COMPOSE=.local/updater/control/deployment.compose.json"
set "PPM_DASHBOARD=http://127.0.0.1:4173"

if "%~1"=="open" goto dashboard
if exist ".local\updater\state\pending.json" (
  echo 网页更新或恢复正在进行，请等待完成后再操作。
  pause >nul
  exit /b 1
)
if not exist "%PPM_COMPOSE%" (
  echo 找不到受管 Docker 部署配置，请检查 %PPM_COMPOSE%。
  pause >nul
  exit /b 1
)
if "%~1"=="stop" goto stop
if not "%~1"=="start" exit /b 1

echo 正在启动 Docker 管理器和代理内核，请稍候...
where node.exe >nul 2>nul
if errorlevel 1 goto startstack
node scripts\ziyoumao-mount.mjs
if errorlevel 11 goto failed
if errorlevel 10 goto remount
if errorlevel 1 goto failed
goto startstack

:remount
docker compose -f "%PPM_COMPOSE%" up -d --no-deps --no-build --pull never proxy-port-manager
if errorlevel 1 goto failed

:startstack
docker compose -f "%PPM_COMPOSE%" up -d --no-recreate --wait --wait-timeout 90
if errorlevel 1 goto failed

:dashboard
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0managed-adb-bridge.ps1" start
if errorlevel 1 echo ADB 桥接未启动，请检查 Node.js 和桥接配置。设备代理可能尚未恢复。
if /i not "%~2"=="--no-open" start "" "%PPM_DASHBOARD%"
exit /b 0

:stop
echo 正在停止 Docker 管理器和代理内核，保留所有数据...
docker compose -f "%PPM_COMPOSE%" stop
if errorlevel 1 goto failed
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0managed-adb-bridge.ps1" stop
exit /b 0

:failed
set "PPM_RESULT=%ERRORLEVEL%"
echo 操作失败，请确认 Docker Desktop 已运行，并查看上方错误。
pause >nul
exit /b %PPM_RESULT%
