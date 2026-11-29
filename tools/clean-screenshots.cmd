@echo off
rem Clean probe screenshots: moves *.png older than N days (default 7) to the Recycle Bin.
rem   clean-screenshots.cmd            -> 7 days
rem   clean-screenshots.cmd -Days 3    -> 3 days
rem   clean-screenshots.cmd -WhatIf    -> list only, delete nothing
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0clean-screenshots.ps1" %*
exit /b %ERRORLEVEL%
