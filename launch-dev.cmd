@echo off
rem DEV launcher (DEV-ASM-01). Builds the DEV entry point (CameoDev.proj) into artifacts\dev-bin, checks that the DEV assembly is built and listed,
rem then starts that build with Game.Mod=cameo-dev and the saved Advanced logging preference. Unlike launch-game.cmd (release mod "cameo", no DEV assembly),
rem this is the only launcher that loads OpenRA.Mods.Cameo.Dev.dll. The console is needed only while it builds; it closes when the game starts.
rem   launch-dev.cmd               build, check, start the game
rem   launch-dev.cmd -NoBuild      skip the build (artifacts\dev-bin must exist), check, start
rem   launch-dev.cmd -CheckOnly    only run the DEV-assembly check (no build, no launch)
rem   launch-dev.cmd -SupportDir D:\some\dir -GameArgs Cameo.DevSeed=123,Cameo.DevCashBonus=5000
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0tools\dev\launch_dev.ps1" %*
exit /b %errorlevel%
