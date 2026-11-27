"""Render the same instructions used by WorldMenu into a standalone HTML manual."""
import html
from pathlib import Path
import re

ROOT = Path(__file__).resolve().parents[1]
source = (ROOT / "Assets/SceneGen/Scripts/App/WorldManual.cs").read_text(encoding="utf-8")
pages = re.findall(r'new Page\("([^"\n]+)", "([^"\n]+)", new\[,] \{(.*?)\}\)', source, re.S)
assert pages and len(pages) == source.count("new Page(")
nav = []
sections = []
for i, (title, body, controls) in enumerate(pages):
    nav.append(f'<a href="#page-{i}">{html.escape(title)}</a>')
    rows = []
    for quest, keyboard, description in re.findall(r'\{ "([^"]+)", "([^"]+)", "([^"]+)" \}', controls):
        round_button = quest in ("A", "B", "X", "Y")
        rows.append(f'<div class="row"><div class="buttons"><div><span class="key {"round" if round_button else ""}">{html.escape(quest)}</span><small>Quest / menu</small></div><div><kbd>{html.escape(keyboard)}</kbd><small>Computer</small></div></div><p>{html.escape(description)}</p></div>')
    sections.append(f'<section id="page-{i}"><h2>{html.escape(title)}</h2><p>{html.escape(body)}</p>{"".join(rows)}</section>')

document = '''<!doctype html><html lang="en"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>Scene Generation | User manual</title>
<style>
:root{color-scheme:dark;font-family:Segoe UI,system-ui,sans-serif;color:#e6eae4;background:#161b19;font-size:18px;line-height:1.65}*{box-sizing:border-box}body{margin:0}a{color:#b5dac2}header{max-width:1100px;margin:auto;padding:50px 28px 24px}h1{font-size:2.3rem;margin:.15em 0;line-height:1.2}h2{font-size:1.5rem;line-height:1.25;margin:0 0 20px}header p{max-width:70ch;color:#c5ccc6}.layout{display:grid;grid-template-columns:240px minmax(0,1fr);gap:36px;max-width:1100px;margin:auto;padding:0 28px 60px}nav{position:sticky;top:20px;align-self:start}nav a{display:block;padding:8px 12px;line-height:1.35;font-size:16px;border-radius:5px;text-decoration:none}nav a:hover,nav a:focus{background:#33463b}section{padding:28px;background:#202823;border:1px solid #354038;border-radius:10px;margin-bottom:24px;scroll-margin-top:20px}section>p{max-width:72ch}.row{border-top:1px solid #3b463e;padding:22px 0;display:grid;grid-template-columns:175px minmax(0,1fr);gap:20px}.row:last-child{padding-bottom:0}.row p{margin:0}.buttons{display:flex;gap:12px;align-items:start;text-align:center}.buttons>div{width:80px}kbd,.key{display:flex;align-items:center;justify-content:center;font:600 15px Segoe UI,sans-serif;line-height:1.15;width:80px;min-height:46px;padding:6px;border:1px solid #718b7a;border-bottom-width:3px;border-radius:7px;background:#334b3d;color:#f2f6ee}.round{border-radius:50%;width:46px;height:46px;margin:auto}small{display:block;font-size:11px;line-height:1.3;color:#bdc9c0;margin-top:8px}footer{font-size:14px;color:#b8c5bc;max-width:70ch}.tag{display:inline-block;background:#334b3d;padding:2px 10px;border-radius:5px;font-size:14px}button{font:inherit;background:#334b3d;color:inherit;border:1px solid #718b7a;border-radius:5px;padding:8px 16px;cursor:pointer}svg{display:block;max-width:680px;width:100%;height:auto;margin:24px 0}svg text{font-family:Segoe UI,sans-serif;fill:#e6eae4}svg .shell{fill:#26372d;stroke:#789882;stroke-width:2}svg .button{fill:#476851;stroke:#abc8b3;stroke-width:2}@media(max-width:760px){.layout{grid-template-columns:1fr;gap:16px;padding:0 16px 32px}header{padding:28px 16px 16px}nav{position:static;display:flex;overflow:auto;gap:8px}nav a{min-width:180px;background:#202823}section{padding:20px}.row{grid-template-columns:1fr;gap:14px}.buttons{justify-content:start}h1{font-size:1.9rem}}@media print{nav,button{display:none}.layout{display:block}section{break-inside:avoid}body{background:white;color:black}section{background:white;border-color:#aaa}p,small,footer{color:black}}
</style>
<header><span class="tag">In-world manual and desk reference</span><h1>Build a world through speech</h1><p>Use Voice for Live conversation or typed tests. With Live stopped, close the menu and hold A / Space to record speech. These instructions also appear in <strong>Help</strong>. See the <a href="https://github.com/mokeke02/3d-scene-generation/blob/main/SETUP.md">setup guide</a> for installation and <a href="development.md">developer guide</a> for testing.</p>
<svg viewBox="0 0 680 230" role="img" aria-label="Quest controls: left X opens the menu, left Y deselects, left stick moves; right A edits the scene, right B generates or edits images, right stick turns, right index trigger clicks menus.">
<path class="shell" d="M100 55 Q50 45 50 115 L85 200 Q100 222 125 202 L190 122 Q211 57 170 43 Z"/><path class="shell" d="M480 43 Q439 57 460 122 L525 202 Q550 222 565 200 L600 115 Q600 45 550 55 Z"/>
<circle class="button" cx="170" cy="130" r="22"/><text x="170" y="137" text-anchor="middle" font-size="22">Y</text><circle class="button" cx="155" cy="85" r="22"/><text x="155" y="92" text-anchor="middle" font-size="22">X</text><circle class="button" cx="105" cy="115" r="24"/><text x="105" y="120" text-anchor="middle" font-size="12">MOVE</text>
<circle class="button" cx="490" cy="85" r="22"/><text x="490" y="92" text-anchor="middle" font-size="22">B</text><circle class="button" cx="480" cy="137" r="22"/><text x="480" y="144" text-anchor="middle" font-size="22">A</text><circle class="button" cx="546" cy="115" r="24"/><text x="546" y="120" text-anchor="middle" font-size="12">TURN</text>
<text x="70" y="25" font-size="18">Left controller</text><text x="458" y="25" font-size="18">Right controller</text><text x="243" y="82" font-size="16">X: menu / Y: deselect</text><text x="243" y="113" font-size="16">A: scene edits</text><text x="243" y="144" font-size="16">B: generation</text><text x="222" y="190" font-size="14">Right index trigger: click menu</text></svg>
<button onclick="window.print()">Print or save as PDF</button><p><a href="generated-library.html">Generated library: refinement and sharing guide</a></p></header><div class="layout"><nav aria-label="Manual chapters">''' + "".join(nav) + '</nav><main>' + "".join(sections) + '''<footer>University of Trier. Joel Deffner and Maurice Okeke. Supervisor: Dr. Nico Feld. Instructions match the development application on 6 October 2026. Check microphone, playback, stereo visibility and wrist placement in the headset after a control update.</footer></main></div></html>'''
# The docs live in the sibling research repository.
target = ROOT.parent / "scene-generation-research/resources/app-docs/user-guide.html"
target.write_text(document, encoding="utf-8")
print(target)
