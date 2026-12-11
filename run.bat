@echo off
rem Runs the dev (Debug) tray. With one already running, a second run opens its palette.
dotnet run --project "%~dp0src\Remembar.App" -c Debug -- %*
