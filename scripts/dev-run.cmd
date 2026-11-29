@echo off
rem Wrapper for dev-run.ps1 so it can be launched from cmd.exe or by double-click.
rem Usage: scripts\dev-run.cmd [-AdminIdentifier x -AdminPassword y -ConnectionString z]
cd /d "%~dp0.."
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0dev-run.ps1" %*
