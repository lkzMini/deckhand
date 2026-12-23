"""Renders the design proposal to PNG images with headless Edge. Run: python design/mockups.py"""
import pathlib
import subprocess
import tempfile

HERE = pathlib.Path(__file__).resolve().parent
EDGE = r"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe"

# One set of line icons (24x24) for both apps: vector drawables on Android, path geometry in WinUI.
ICONS = {
    "obs": '<circle cx="12" cy="12" r="9"/><circle cx="12" cy="12" r="3.5"/>',
    "apps": '<rect x="4" y="4" width="6.5" height="6.5" rx="1.5"/><rect x="13.5" y="4" width="6.5" height="6.5" rx="1.5"/><rect x="4" y="13.5" width="6.5" height="6.5" rx="1.5"/><rect x="13.5" y="13.5" width="6.5" height="6.5" rx="1.5"/>',
    "pc": '<rect x="3" y="4" width="18" height="12" rx="2"/><path d="M8 20h8M12 16v4"/>',
    "monitor": '<path d="M3 13h4l3-7 4 12 3-5h4"/>',
    "status": '<path d="M12 3l8 3v6c0 5-3.5 8-8 9-4.500-1-8-4-8-9V6z"/><path d="M8.500 12l2.500 2.500 4.500-5"/>',
    "devices": '<rect x="7" y="3" width="10" height="18" rx="2"/><path d="M11 18h2"/>',
    "settings": '<circle cx="12" cy="12" r="3"/><path d="M12 2v4M12 18v4M2 12h4M18 12h4M5 5l2.800 2.800M16.200 16.200L19 19M19 5l-2.800 2.800M7.800 16.200L5 19"/>',
    "mic": '<rect x="9" y="3" width="6" height="11" rx="3"/><path d="M5.500 11a6.500 6.500 0 0013 0M12 17.500V21"/>',
    "micoff": '<rect x="9" y="3" width="6" height="11" rx="3"/><path d="M5.500 11a6.500 6.500 0 0013 0M12 17.500V21M3 3l18 18"/>',
    "speaker": '<path d="M4 9h4l5-4v14l-5-4H4zM16.500 8.500a5 5 0 010 7"/>',
    "record": '<circle cx="12" cy="12" r="8"/><circle cx="12" cy="12" r="3" fill="currentColor"/>',
    "stream": '<circle cx="12" cy="12" r="2"/><path d="M7.800 16.200a6 6 0 010-8.400M16.200 7.800a6 6 0 010 8.400M5 19a10 10 0 010-14M19 5a10 10 0 010 14"/>',
    "pause": '<path d="M9 6v12M15 6v12"/>',
    "play": '<path d="M7 5l12 7-12 7z"/>',
    "next": '<path d="M6 5l9 7-9 7zM18 5v14"/>',
    "prev": '<path d="M18 5l-9 7 9 7zM6 5v14"/>',
    "stop": '<rect x="6" y="6" width="12" height="12" rx="1.500"/>',
    "lock": '<rect x="5" y="11" width="14" height="9" rx="2"/><path d="M8 11V8a4 4 0 018 0v3"/>',
    "power": '<path d="M12 3v8M7 6a8 8 0 1010 0"/>',
    "moon": '<path d="M20 14A8 8 0 0110 4a8 8 0 1010 10z"/>',
    "restart": '<path d="M20 12a8 8 0 11-2.500-5.800M20 4v4h-4"/>',
    "update": '<path d="M12 4v11M7 11l5 5 5-5M5 20h14"/>',
    "send": '<path d="M4 12l16-8-6 16-3-7z"/>',
    "check": '<path d="M5 12l5 5 9-10"/>',
    "warn": '<path d="M12 4l9 16H3zM12 10v4M12 17v.5"/>',
    "drag": '<path d="M5 8h14M5 12h14M5 16h14"/>',
    "edit": '<path d="M4 20l4-1L19 8l-3-3L5 16zM14 7l3 3"/>',
    "eye": '<path d="M2 12s3.500-6 10-6 10 6 10 6-3.500 6-10 6-10-6-10-6z"/><circle cx="12" cy="12" r="2.500"/>',
    "eyeoff": '<path d="M2 12s3.500-6 10-6 10 6 10 6-3.500 6-10 6-10-6-10-6zM3 3l18 18"/>',
    "plus": '<path d="M12 5v14M5 12h14"/>',
    "folder": '<path d="M3 6h6l2 2h10v11H3z"/>',
    "link": '<path d="M10 14a4 4 0 006 0l3-3a4 4 0 00-6-6l-1 1M14 10a4 4 0 00-6 0l-3 3a4 4 0 006 6l1-1"/>',
    "back": '<path d="M19 12H5M11 6l-6 6 6 6"/>',
    "chevron": '<path d="M9 6l6 6-6 6"/>',
    "search": '<circle cx="11" cy="11" r="6"/><path d="M16 16l4 4"/>',
}


def icon(name, size=20, color="currentColor"):
    return (f'<svg width="{size}" height="{size}" viewBox="0 0 24 24" fill="none" stroke="currentColor" '
            f'stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" style="color:{color};flex:none">'
            f'{ICONS[name]}</svg>')


CSS = """
:root{--bg:#0F1115;--s1:#181B21;--s2:#222732;--line:#2D333F;--text:#ECEEF3;--mute:#98A1B2;
--accent:#5B8CFF;--ok:#3ECF8E;--warn:#F5B942;--bad:#F0566A}
*{box-sizing:border-box;margin:0;padding:0}
body{background:#05060A;color:var(--text);font:14px 'Segoe UI',Roboto,sans-serif;padding:24px}
h1{font-size:20px;margin:0 0 16px}
.row{display:flex;gap:24px;align-items:flex-start;flex-wrap:wrap}
.cap{color:var(--mute);font-size:13px;margin:8px 0 0;text-align:center}
.mute{color:var(--mute)} .ok{color:var(--ok)} .warn{color:var(--warn)} .bad{color:var(--bad)}
.grow{flex:1;min-width:0}
/* phone */
.phone{width:360px;height:640px;background:var(--bg);border:1px solid var(--line);border-radius:14px;
display:flex;flex-direction:column;overflow:hidden;position:relative}
.head{height:52px;display:flex;align-items:center;gap:10px;padding:0 16px;font-size:19px;font-weight:600}
.chip{font-size:12px;font-weight:600;padding:3px 9px;border-radius:99px;background:var(--s2);display:inline-flex;gap:6px;align-items:center}
.dot{width:8px;height:8px;border-radius:50%;background:currentColor;display:inline-block;flex:none}
.body{flex:1;overflow:hidden;padding:0 12px 8px}
.nav{height:60px;border-top:1px solid var(--line);background:var(--s1);display:flex}
.nav div{flex:1;display:flex;flex-direction:column;align-items:center;justify-content:center;gap:2px;font-size:12px;color:var(--mute)}
.nav .on{color:var(--accent);font-weight:600}
.sect{font-size:12px;letter-spacing:.8px;font-weight:700;color:var(--mute);margin:10px 2px 6px;text-transform:uppercase}
.grid2{display:grid;grid-template-columns:1fr 1fr;gap:8px}
.tile{background:var(--s1);border:1px solid var(--line);border-radius:12px;min-height:52px;display:flex;align-items:center;gap:10px;padding:0 12px;font-weight:600}
.tile.on{border-color:var(--accent);background:#1B2540}
.tile.live{background:var(--bad);border-color:var(--bad);color:#fff}
.big{height:74px;flex-direction:column;justify-content:center;gap:4px}
.big small{font-size:12px;font-weight:400;opacity:.85}
.btn{height:48px;border-radius:12px;background:var(--s2);display:flex;align-items:center;justify-content:center;gap:8px;font-weight:600}
.btn.primary{background:var(--accent);color:#fff}
.btn.danger{background:transparent;border:1px solid var(--bad);color:var(--bad)}
.card{background:var(--s1);border:1px solid var(--line);border-radius:12px;padding:9px 12px;margin-bottom:8px}
.bar{height:6px;background:var(--s2);border-radius:9px;margin-top:6px}
.bar i{display:block;height:6px;border-radius:9px;background:var(--accent)}
.line{display:flex;align-items:center;gap:10px}
.apps{display:grid;grid-template-columns:repeat(4,1fr);gap:14px 4px;padding-top:8px}
.app{display:flex;flex-direction:column;align-items:center;gap:6px;font-size:12px;text-align:center}
.ico{width:60px;height:60px;border-radius:16px;display:flex;align-items:center;justify-content:center;font-size:24px;font-weight:700;position:relative;background:var(--s2)}
.ico .run{position:absolute;right:-2px;bottom:-2px;width:13px;height:13px;border-radius:50%;background:var(--ok);border:3px solid var(--bg)}
.empty{display:flex;flex-direction:column;align-items:center;text-align:center;gap:12px;padding:120px 24px 0;color:var(--mute)}
.empty b{color:var(--text);font-size:17px}
.scrim{position:absolute;inset:0;background:rgba(0,0,0,.65);display:flex;align-items:center;justify-content:center}
.dialog{background:var(--s2);border-radius:16px;width:300px;padding:20px}
/* windows */
.win{width:1040px;height:680px;background:var(--bg);border:1px solid var(--line);border-radius:10px;overflow:hidden;display:flex;flex-direction:column}
.title{height:36px;display:flex;align-items:center;gap:8px;padding:0 14px;font-size:12px;color:var(--mute)}
.title .x{margin-left:auto;letter-spacing:18px}
.main{flex:1;display:flex;min-height:0}
.side{width:210px;padding:8px}
.side div{height:40px;display:flex;align-items:center;gap:12px;padding:0 12px;border-radius:6px;margin-bottom:2px}
.side .on{background:var(--s2);box-shadow:inset 3px 0 0 var(--accent)}
.page{flex:1;background:var(--s1);border-radius:8px 0 0 0;padding:22px 28px;overflow:hidden}
.page h2{font-size:24px;margin-bottom:4px}
.item{background:var(--s2);border:1px solid var(--line);border-radius:8px;min-height:56px;display:flex;align-items:center;gap:14px;padding:8px 14px;margin-top:8px}
.b{height:32px;padding:0 14px;border-radius:6px;background:#2E3441;border:1px solid var(--line);display:inline-flex;align-items:center;gap:8px;font-size:13px;white-space:nowrap}
.b.primary{background:var(--accent);border-color:var(--accent);color:#fff}
.sw{width:40px;height:20px;border-radius:20px;background:var(--accent);position:relative;flex:none}
.sw:after{content:"";position:absolute;width:12px;height:12px;border-radius:50%;background:#fff;top:4px;right:4px}
.sw.off{background:transparent;border:1px solid var(--mute)}.sw.off:after{left:3px;background:var(--mute);top:3px}
.mono{font-family:Consolas,monospace;font-size:12px}
.sm{font-size:12px;color:var(--mute)}
.box{width:18px;height:18px;border-radius:4px;border:1px solid var(--mute);display:flex;align-items:center;justify-content:center;flex:none}
.box.on{background:var(--accent);border-color:var(--accent);color:#fff}
"""


def phone(title, tab, body, chip="", overlay="", back=False):
    nav = "".join(
        f'<div class="{"on" if name == tab else ""}">{icon(i, 22)}{name}</div>'
        for name, i in (("OBS", "obs"), ("Apps", "apps"), ("PC", "pc"), ("Monitor", "monitor")))
    lead = icon("back", 22) if back else ""
    tail = "" if back else icon("settings", 22, "var(--mute)")
    return (f'<div class="phone"><div class="head">{lead}<span>{title}</span>{chip}<span class="grow"></span>{tail}</div>'
            f'<div class="body">{body}</div>{"" if back else f"<div class=nav>{nav}</div>"}{overlay}</div>')


def labelled(content, caption):
    return f'<div>{content}<div class="cap">{caption}</div></div>'


CONNECTED = '<span class="chip ok"><span class="dot"></span>Connected</span>'


def tile(i, text, cls="", extra=""):
    return f'<div class="tile {cls}">{icon(i)}<span class="grow">{text}</span>{extra}</div>'


obs_tab = phone("OBS", "OBS", f'''
<div class="sect">Stream / Record</div>
<div class="grid2">
 <div class="tile big">{icon("stream", 22)}<span>Start stream</span></div>
 <div class="tile big live">{icon("record", 22)}<span>REC 00:12:34</span><small>Tap to stop</small></div>
 {tile("pause", "Pause")}{tile("play", "Stream mode")}
</div>
<div class="sect">Scenes</div>
<div class="grid2">
 <div class="tile">Starting soon</div><div class="tile on"><span class="grow">Gameplay</span>{icon("check", 18, "var(--accent)")}</div>
 <div class="tile">Just chatting</div><div class="tile">Ending</div>
</div>
<div class="sect">Audio</div>
<div class="tile" style="margin-bottom:8px">{icon("mic")}<span class="grow">Microphone</span><span class="chip ok">ON</span></div>
<div class="btn danger">{icon("power", 18)}Close OBS</div>
''', CONNECTED)

obs_off = phone("OBS", "OBS", f'''
<div class="empty">{icon("obs", 64)}<b>OBS is closed</b><span>Open it on your PC to control it from here.</span>
<div class="btn primary" style="width:240px">{icon("play", 18)}Launch OBS</div>
<div class="btn" style="width:240px">Start stream mode</div></div>''',
    '<span class="chip mute"><span class="dot"></span>Closed</span>')


def app(letter, name, color, running=False, glyph=None):
    face = icon(glyph, 28) if glyph else letter
    return (f'<div class="app"><div class="ico" style="background:{color}">{face}'
            f'{"<span class=run></span>" if running else ""}</div>{name}</div>')


apps_tab = phone("Apps", "Apps", f'''<div class="apps">
{app("S", "Steam", "#1F4E79", True)}{app("Sp", "Spotify", "#157A43", True)}{app("Fi", "Firefox", "#B4531D")}{app("Bl", "Blender", "#A8660F")}
{app("VS", "VS Code", "#1D6FB8")}{app("", "Videos", "#3A4252", glyph="folder")}{app("", "Dashboard", "#3A4252", glyph="link")}{app("", "Backup", "#3A4252", glyph="play")}
</div>
<div class="sm" style="text-align:center;margin-top:250px">Tap to open &nbsp;·&nbsp; Hold to close</div>''')

apps_empty = phone("Apps", "Apps", f'''<div class="empty">{icon("apps", 64)}<b>No apps yet</b>
<span>On your PC, open Deckhand, go to <span style="color:var(--text)">Apps</span> and pick what to show here.</span>
<div class="btn" style="width:200px">{icon("restart", 18)}Refresh</div></div>''')

apps_menu = phone("Apps", "Apps", f'''<div class="apps">{app("S", "Steam", "#1F4E79", True)}{app("Sp", "Spotify", "#157A43", True)}</div>''',
    overlay=f'''<div class="scrim" style="align-items:flex-end"><div class="dialog" style="width:100%;border-radius:18px 18px 0 0">
<b style="font-size:17px">Steam</b><div class="sm ok" style="margin-bottom:14px">Running</div>
<div class="btn primary">Bring to front</div><div class="btn" style="margin-top:8px">Close</div>
<div class="btn danger" style="margin-top:8px">Force close…</div></div></div>''')

pc_tab = phone("PC", "PC", f'''
<div class="sect">Audio</div>
<div class="card"><div class="line">{icon("speaker")}<span class="grow">Volume</span><b>35%</b></div><div class="bar"><i style="width:35%"></i></div></div>
<div class="grid2">{tile("speaker", "Mute sound")}{tile("mic", "Mute mic")}</div>
<div class="sect">Media</div>
<div style="display:grid;grid-template-columns:repeat(4,1fr);gap:8px">{''.join(f'<div class="btn">{icon(i)}</div>' for i in ("prev","play","next","stop"))}</div>
<div class="sect">Computer</div>
<div style="display:grid;gap:8px">{tile("lock", "Lock")}{tile("update", "App updates", extra=icon("chevron", 18, "var(--mute)"))}
{tile("send", "Send to PC", extra=icon("chevron", 18, "var(--mute)"))}{tile("power", "Power", extra=icon("chevron", 18, "var(--mute)"))}</div>''', CONNECTED)

power = phone("Power", "PC", f'''
<div class="sm" style="margin:4px 4px 14px">Each action asks you to confirm.</div>
<div style="display:grid;gap:14px">{tile("moon", "Sleep")}{tile("restart", "Restart")}{tile("power", "Shut down", extra="")}</div>''', back=True)

confirm = phone("Power", "PC", f'''<div style="display:grid;gap:14px;margin-top:40px">{tile("moon", "Sleep")}{tile("restart", "Restart")}{tile("power", "Shut down")}</div>''',
    overlay='''<div class="scrim"><div class="dialog"><b style="font-size:18px">Shut down the PC?</b>
<p class="mute" style="margin:10px 0 18px">It waits 30 seconds, so you can still cancel.</p>
<div class="grid2"><div class="btn">Cancel</div><div class="btn" style="background:var(--bad)">Shut down</div></div></div></div>''', back=True)


def meter(name, value, percent, color="var(--accent)"):
    return (f'<div class="card"><div class="line"><span class="grow">{name}</span><b>{value}</b></div>'
            f'<div class="bar"><i style="width:{percent}%;background:{color}"></i></div></div>')


monitor = phone("Monitor", "Monitor", f'''
{meter("CPU", "13%", 13)}{meter("GPU · RX 9070 XT", "41%", 41)}{meter("Memory", "8.0 / 31.9 GB", 25)}
<div class="card"><b>Temperatures</b><div class="line"><span class="grow mute">CPU</span>54 °C</div>
<div class="line"><span class="grow mute">GPU hot spot</span><span class="warn">97 °C</span></div></div>
<div class="card"><b>Network</b><div class="line"><span class="grow mute">↓ 1.5 MB/s</span><span class="mute">↑ 5 KB/s</span></div></div>
<div class="card"><div class="line"><b class="grow">Disk C:</b>400 / 930 GB</div><div class="bar"><i style="width:43%"></i></div></div>
<div class="card line">{icon("check", 18, "var(--ok)")}<span class="grow">No hardware errors</span>{icon("chevron", 18, "var(--mute)")}</div>''',
    '<span class="chip warn"><span class="dot"></span>1 warning</span>')

offline = phone("OBS", "OBS", f'''<div class="empty">{icon("warn", 64, "var(--bad)")}<b>Can't reach your PC</b>
<span>Check that the PC is on, Deckhand is running and both are on the same network.</span>
<div class="btn primary" style="width:200px">Try again</div><div class="btn" style="width:200px">Connection settings</div></div>''',
    '<span class="chip bad"><span class="dot"></span>Offline</span>')


def window(section, content):
    side = "".join(
        f'<div class="{"on" if name == section else ""}">{icon(i, 18)}{name}</div>'
        for name, i in (("Status", "status"), ("Apps", "apps"), ("OBS deck", "obs"), ("Devices", "devices"), ("Settings", "settings")))
    return (f'<div class="win"><div class="title">{icon("apps", 14, "var(--accent)")}Deckhand<span class="x">—▢✕</span></div>'
            f'<div class="main"><div class="side">{side}</div><div class="page">{content}</div></div></div>')


def item(i, color, title, sub, right=""):
    return (f'<div class="item">{icon(i, 22, color)}<div class="grow"><b>{title}</b>'
            f'<div class="sm">{sub}</div></div>{right}</div>')


FIREWALL = ('New-NetFirewallRule -DisplayName "Deckhand Agent" -Direction Inbound -Action Allow -Program …'
            ' -Protocol TCP -LocalPort 47470 -Profile Private')

status = window("Status", f'''<h2>Status</h2><div class="warn line">{icon("warn", 18)}<b>One thing needs attention</b></div>
{item("warn", "var(--warn)", "Firewall: no rule for Deckhand", "Phones on your network may not be able to connect. Run this once in an administrator PowerShell:<br><span class=mono>" + FIREWALL + "</span>", '<span class="b primary">Copy command</span>')}
{item("check", "var(--ok)", "Agent running", "https://192.168.1.23:47470")}
{item("check", "var(--ok)", "OBS connected", "OBS 33.0 · 4 scenes")}
{item("check", "var(--ok)", "Sensor service running", "CPU and drive temperatures available")}
{item("check", "var(--ok)", "Network profile: Private", "Ethernet")}
<div class="sect">Paired devices</div>
{item("devices", "var(--mute)", "Moto G", "Last seen just now", '<span class="chip ok"><span class="dot"></span>Online</span>')}''')


def handle():
    return icon("drag", 16, "var(--mute)")


def app_row(letter, color, name, sub):
    return (f'<div class="item">{handle()}<div class="ico" style="width:36px;height:36px;border-radius:9px;font-size:14px;background:{color}">{letter}</div>'
            f'<div class="grow"><b>{name}</b><div class="sm">{sub}</div></div><span class="b">{icon("edit", 14)}Edit</span><span class="b">Remove</span></div>')


apps_page = window("Apps", f'''<div class="line"><div class="grow"><h2>Apps</h2><div class="sm">These appear on your devices, in this order. Drag to reorder.</div></div>
<span class="b">{icon("plus", 14)}Add program, folder or link</span><span class="b primary">{icon("search", 14)}Choose installed apps</span></div>
{app_row("S", "#1F4E79", "Steam", "Installed app")}
{app_row("Sp", "#157A43", "Spotify", "Store app")}
{app_row("Fi", "#B4531D", "Firefox", "Installed app")}
{app_row(icon("folder", 18), "#3A4252", "Videos", "Folder · D:\\Videos")}
{app_row(icon("link", 18), "#3A4252", "Dashboard", "Link · https://dashboard.twitch.tv")}
{app_row(icon("play", 18), "#3A4252", "Backup", "Program · backup.exe --now")}''')


def pick(checked, name):
    mark = icon("check", 14) if checked else ""
    return f'<div class="item" style="min-height:44px"><span class="box {"on" if checked else ""}">{mark}</span><span class="grow">{name}</span></div>'


picker = window("Apps", f'''<h2>Choose installed apps</h2><div class="sm">Tick the ones to show on your devices. Nothing is selected for you.</div>
<div class="item line">{icon("search", 16, "var(--mute)")}<span class="mute">Search 87 apps</span></div>
{pick(False, "Blender")}{pick(True, "Firefox")}{pick(False, "GIMP")}{pick(True, "Spotify")}{pick(True, "Steam")}{pick(False, "VLC media player")}
<div class="line" style="justify-content:flex-end;margin-top:20px"><span class="b">Cancel</span><span class="b primary">Add 3 apps</span></div>''')


def deck_row(name, hidden=False, note=""):
    return (f'<div class="item" style="min-height:44px;gap:10px;{"opacity:.55" if hidden else ""}">{handle()}<div class="grow">{name}'
            f'{f"<div class=sm>{note}</div>" if note else ""}</div>{icon("edit", 15, "var(--mute)")}'
            f'{icon("eyeoff" if hidden else "eye", 17, "var(--mute)" if hidden else "var(--accent)")}</div>')


deck = window("OBS deck", f'''<div class="line"><div class="grow"><h2>OBS deck</h2><div class="sm">Drag to reorder, pencil to rename, eye to hide. Phones update by themselves.</div></div>
<span class="chip ok"><span class="dot"></span>OBS connected</span></div>
<div style="display:grid;grid-template-columns:1fr 1fr 1fr;gap:18px;margin-top:8px">
<div><div class="sect">Scenes</div>{deck_row("Starting soon")}{deck_row("Gameplay", note="Scene")}{deck_row("Just chatting")}{deck_row("Ending")}{deck_row("Test scene", True)}</div>
<div><div class="sect">Audio</div>{deck_row("Microphone", note="Mic/Aux")}{deck_row("Desktop Audio", True, "Not in the OBS mixer right now")}</div>
<div><div class="sect">Actions</div>{deck_row("Stream")}{deck_row("Record")}{deck_row("Pause")}{deck_row("Stream mode", note='<span style="color:var(--accent)">Set up…</span>')}</div></div>''')

devices = window("Devices", f'''<div class="line"><h2 class="grow">Devices and pairing</h2><span class="b primary">{icon("plus", 14)}Pair a device</span></div>
<div class="item" style="display:block;padding:18px"><b>On your phone, enter:</b>
<div class="line" style="gap:40px;margin:12px 0"><div><div class="sm">Address</div><b style="font-size:18px">192.168.1.23</b></div>
<div><div class="sm">Code · expires in 1:42</div><b class="mono" style="font-size:30px">K7QM-4XPD</b></div></div>
<div class="sm">Check that this fingerprint matches the one on the phone:</div>
<div class="mono" style="margin-top:4px">3A:9F:1C:77:E2:04:B8:5D:61:AF:90:2E:CC:13:7B:48<br>0D:F5:A6:29:84:3C:EB:52:19:D7:6E:B0:C8:41:FA:95</div></div>
<div class="sect">Paired devices</div>
{item("devices", "var(--ok)", "Moto G", "Paired 12 Dec 2026 · Last seen just now", '<span class="b">Revoke</span>')}
{item("devices", "var(--mute)", "Tablet", "Paired 2 Nov 2026 · Last seen 3 days ago", '<span class="b">Revoke</span>')}''')

settings = window("Settings", f'''<h2>Settings</h2>
{item("pc", "var(--mute)", "Start with Windows", "Runs in the notification area", '<span class="sw off"></span>')}
{item("obs", "var(--mute)", "OBS connection", "WebSocket password saved · protected for your Windows account", '<span class="b">Change password</span><span class="b">Test</span>')}
{item("monitor", "var(--mute)", "Sensor service", "Optional; needs administrator to install", '<span class="b">How to install</span>')}
{item("link", "var(--mute)", "Port", "47470 · restarts the agent", '<span class="b">Change</span>')}
{item("status", "var(--mute)", "First-run guide", "Pair a device, connect OBS, choose apps", '<span class="b">Open</span>')}''')

guide = window("Status", f'''<h2 style="margin-top:30px">Welcome to Deckhand</h2><div class="mute">Three short steps. You can do them later.</div>
{item("check", "var(--ok)", "1. Pair a device", "Moto G paired")}
<div class="item" style="border-color:var(--accent)">{icon("obs", 22, "var(--accent)")}<div class="grow"><b>2. Connect OBS</b>
<div class="sm">In OBS: Tools › WebSocket Server Settings › Show Connect Info, then paste the password.</div></div><span class="b primary">Connect</span><span class="b">Skip</span></div>
{item("apps", "var(--mute)", "3. Choose apps", "Pick what your devices can open", '<span class="b">Choose</span>')}''')


def tray(color, label):
    mark = (f'<div style="position:relative;width:40px;height:40px;border-radius:9px;background:var(--s2);display:flex;align-items:center;justify-content:center">'
            f'{icon("apps", 24, "#fff")}<span style="position:absolute;right:-3px;bottom:-3px;width:15px;height:15px;border-radius:50%;background:{color};border:3px solid #05060A"></span></div>')
    return f'<div class="line">{mark}<span>{label}</span></div>'


tray_row = ('<div class="row" style="gap:36px;margin-top:20px"><b>Tray icon:</b>'
            + tray("var(--ok)", "All good") + tray("var(--warn)", "Needs attention") + tray("var(--bad)", "Not working")
            + tray("#666F80", "Starting") + "</div>")

PAGES = {
    "1-android-tabs": (1584, 760, "Android: the four tabs", '<div class="row">' + "".join(
        labelled(p, c) for p, c in ((obs_tab, "OBS (recording)"), (apps_tab, "Apps"), (pc_tab, "PC"), (monitor, "Monitor"))) + "</div>"),
    "2-android-states": (2352, 760, "Android: submenus, confirmations, empty and error states", '<div class="row">' + "".join(
        labelled(p, c) for p, c in ((power, "PC › Power"), (confirm, "Confirmation"), (apps_menu, "Holding an app"), (apps_empty, "No apps yet"), (obs_off, "OBS closed"), (offline, "PC unreachable"))) + "</div>"),
    "3-pc-status-apps": (2152, 860, "PC: Status and Apps", '<div class="row">' + status + apps_page + "</div>" + tray_row),
    "4-pc-deck-devices": (2152, 750, "PC: OBS deck and Devices", '<div class="row">' + deck + devices + "</div>"),
    "5-pc-picker-settings-guide": (3216, 750, "PC: app picker, Settings and first-run guide", '<div class="row">' + picker + settings + guide + "</div>"),
}

with tempfile.TemporaryDirectory() as work:
    for name, (width, height, title, content) in PAGES.items():
        page = pathlib.Path(work) / f"{name}.html"
        page.write_text(f'<!doctype html><meta charset="utf-8"><style>{CSS}</style><h1>{title}</h1>{content}', encoding="utf-8")
        subprocess.run([EDGE, "--headless=new", "--disable-gpu", "--hide-scrollbars", f"--user-data-dir={work}/profile",
                        f"--window-size={width},{height}", f"--screenshot={HERE / f'{name}.png'}", page.as_uri()],
                       check=True, capture_output=True, timeout=60)
        print(name)
