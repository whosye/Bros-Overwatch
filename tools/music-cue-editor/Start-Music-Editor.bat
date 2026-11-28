@echo off
setlocal
set "MUSIC_EDITOR_NODE="
for /f "delims=" %%N in ('where.exe node.exe 2^>nul') do if not defined MUSIC_EDITOR_NODE set "MUSIC_EDITOR_NODE=%%N"
if not defined MUSIC_EDITOR_NODE for /d %%D in ("%ProgramFiles%\WindowsApps\OpenAI.CodexPrimaryRuntime*") do (
    if exist "%%D\dependencies\node\bin\node.exe" set "MUSIC_EDITOR_NODE=%%D\dependencies\node\bin\node.exe"
)
if not defined MUSIC_EDITOR_NODE (
    echo Nainstaluj Node.js a spust editor znovu.
    pause
    exit /b 1
)
"%MUSIC_EDITOR_NODE%" "%~dp0server.mjs" --open
if errorlevel 1 pause
