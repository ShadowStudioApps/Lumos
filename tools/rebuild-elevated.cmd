@echo off
call "%~dp0build\rebuild-elevated.cmd" %*
exit /b %errorlevel%
