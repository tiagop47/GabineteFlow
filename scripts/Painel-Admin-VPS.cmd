@echo off
rem Opens the window that connects the VPS admin panel through an SSH tunnel.
start "" powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File "%~dp0Painel-Admin-VPS-App.ps1"
