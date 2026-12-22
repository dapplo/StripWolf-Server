@echo off
rem This computer helps a StripWolf Server to search comics for barcodes and ISBNs (docs/helpers.md).
rem The first time it asks for the server's address and a code from the server's page "Helpers". Close the window to stop.
title StripWolf Helper
"%~dp0StripWolf.Server.exe" helper %*
if errorlevel 1 pause
