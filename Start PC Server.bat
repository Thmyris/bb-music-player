@echo off
setlocal
cd /d "%~dp0"

if not exist "pc_server\config.json" (
    echo First-time setup for BarkBark Music PC Sync Server
    set /p MUSIC_DIR="Enter your PC Music folder path: "
    set /p SYNC_TOKEN="Optional Sync Token (press Enter for none): "
    python -c "import json, sys; json.dump({'music': sys.argv[1], 'port': 8765, 'token': sys.argv[2], 'scan_on_start': True}, open('pc_server/config.json', 'w'), indent=2)" "%MUSIC_DIR%" "%SYNC_TOKEN%"
)

python -c "import json, subprocess, sys; c=json.load(open('pc_server/config.json')); cmd=[sys.executable, 'pc_server/server.py', '--music', c['music'], '--port', str(c.get('port', 8765))]; (cmd.extend(['--playlists', c['playlists']]) if c.get('playlists') else None); (cmd.extend(['--token', c['token']]) if c.get('token') else None); (cmd.append('--scan-on-start') if c.get('scan_on_start', True) else None); raise SystemExit(subprocess.call(cmd))"
pause
